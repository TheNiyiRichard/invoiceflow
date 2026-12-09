import { useEffect, useState } from 'react'
import { SignOut, Trash, UserPlus } from '@phosphor-icons/react'
import Dialog from './Dialog.jsx'
import Skeleton from './Skeleton.jsx'
import TextField from './TextField.jsx'
import { useAuth } from '../auth/AuthContext.js'
import { deleteJson, fieldErrors, getJson, postJson, putJson } from '../api.js'
import { formatWhen, initials } from '../format.js'
import '../styles/clients.css'

const MAX_TEAM = 10
const INVITE_DAYS = 7
const ROLES = {
  Accountant: 'Creates, sends and downloads invoices, and manages clients. Can’t manage the team or read the audit log.',
  Viewer: 'Read-only. Amounts and client contact details are left out on the server, so they never reach the browser.',
}
const article = (role) => (role === 'Accountant' ? 'an' : 'a')
const TROUBLE = {
  403: 'Verify your email first: use the link we sent you, or “Resend email” at the top of the page.',
  429: 'You’ve sent a lot of emails this hour. Try again later.',
  offline: 'Can’t reach the server. Try again in a moment.',
  failed: 'Something went wrong. Try again.',
}

// The server's own words where it has them ("They're already on your team.", "Couldn't send the invite email…")
const problemText = (res) => TROUBLE[res.status] ?? res.data?.title ?? TROUBLE.failed

function withLabels(m) {
  const who = m.name ?? m.email
  const until = formatWhen(new Date(Date.parse(m.invitedAt) + INVITE_DAYS * 86_400_000).toISOString())
  const meta = m.status === 'active'
    ? `${m.name ? `${m.email} · ` : ''}Joined ${formatWhen(m.joinedAt)}`
    : m.status === 'invited'
      ? `Invite sent ${formatWhen(m.invitedAt)} · the link works until ${until}`
      : `Invite sent ${formatWhen(m.invitedAt)} · the link has expired`
  return { ...m, who, meta }
}

// A yes/no step before anything that signs someone out or can't be undone
function Confirm({ text, action, danger, run, onDone, onCancel }) {
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  async function go() {
    setBusy(true)
    setError('')
    try {
      const res = await run()
      if (res.ok || res.status === 404) { // 404: already gone, which is what was wanted
        onDone()
        return
      }
      setError(problemText(res))
    } catch {
      setError(TROUBLE.offline)
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <p className="dialog-text">{text}</p>
      {error && <p className="notice notice--error" role="alert">{error}</p>}
      <div className="dialog-actions">
        <button type="button" className="btn-secondary" onClick={onCancel} disabled={busy}>Cancel</button>
        <button type="button" className={danger ? 'btn-danger' : 'btn-primary'} onClick={go} disabled={busy}>{busy ? 'One moment…' : action}</button>
      </div>
    </>
  )
}

function InviteForm({ onDone, onCancel }) {
  const [email, setEmail] = useState('')
  const [role, setRole] = useState('Accountant')
  const [errors, setErrors] = useState({})
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  async function submit(e) {
    e.preventDefault()
    setBusy(true)
    setErrors({})
    setError('')
    try {
      const res = await postJson('/api/team/invites', { email, role })
      if (res.ok) {
        onDone(`Invite sent to ${res.data.email}. The link works once, for ${INVITE_DAYS} days, and only for that address.`)
        return
      }
      if (res.status === 400) setErrors(fieldErrors(res.data))
      else setError(problemText(res))
    } catch {
      setError(TROUBLE.offline)
    } finally {
      setBusy(false)
    }
  }

  return (
    <form onSubmit={submit}>
      <p className="dialog-text">They’ll get an email with a link. They sign in with that address (or create an account with it), then accept.</p>
      {error && <p className="notice notice--error" role="alert">{error}</p>}
      <div className="dialog-fields">
        <TextField id="invite-email" label="Their email" type="email" value={email} onChange={setEmail} error={errors.email}
          maxLength={254} required autoComplete="off" autoCapitalize="none" spellCheck={false} />
        <fieldset className="role-options">
          <legend>Role</legend>
          {Object.entries(ROLES).map(([value, hint]) => (
            <label key={value} className="role-option">
              <input type="radio" name="invite-role" value={value} checked={role === value} onChange={() => setRole(value)} />
              <span><strong>{value}</strong><span className="role-hint">{hint}</span></span>
            </label>
          ))}
          {errors.role && <p className="field-error">{errors.role}</p>}
        </fieldset>
      </div>
      <div className="dialog-actions">
        <button type="button" className="btn-secondary" onClick={onCancel} disabled={busy}>Cancel</button>
        <button type="submit" className="btn-primary" disabled={busy}><UserPlus size={16} />{busy ? 'Sending…' : 'Send invite'}</button>
      </div>
    </form>
  )
}

// For the owner: everyone invited to this account, and who has joined
export default function TeamSection() {
  const [version, setVersion] = useState(0)
  const [result, setResult] = useState({ members: null, failed: false })
  const [dialog, setDialog] = useState(null) // { kind: 'invite' } | { kind: 'role', member, role } | { kind: 'remove', member }
  const [notice, setNotice] = useState(null) // { ok, text }
  const [resending, setResending] = useState(null)

  useEffect(() => {
    const controller = new AbortController()
    getJson('/api/team', controller.signal)
      .then((res) => setResult(res.ok ? { members: res.data.map(withLabels), failed: false } : { members: null, failed: true }))
      .catch((err) => { if (err.name !== 'AbortError') setResult({ members: null, failed: true }) })
    return () => controller.abort()
  }, [version])

  function open(next) {
    setNotice(null)
    setDialog(next)
  }

  function finish(text) {
    setDialog(null)
    setNotice(text ? { ok: true, text } : null)
    setVersion((v) => v + 1)
  }

  // Inviting the same address again sends a fresh link, and the old one stops working
  async function resend(m) {
    setResending(m.id)
    setNotice(null)
    try {
      const res = await postJson('/api/team/invites', { email: m.email, role: m.role })
      setNotice(res.ok
        ? { ok: true, text: `A new invite is on its way to ${m.email}. The old link no longer works.` }
        : { ok: false, text: problemText(res) })
    } catch {
      setNotice({ ok: false, text: TROUBLE.offline })
    } finally {
      setResending(null)
      setVersion((v) => v + 1)
    }
  }

  const members = result.members
  const full = (members?.length ?? 0) >= MAX_TEAM
  const m = dialog?.member
  const joined = m?.status === 'active'

  return (
    <section className="sec-block" aria-labelledby="team-title">
      <div className="sec-section-head">
        <div>
          <h2 id="team-title" className="sec-section-title">Team &amp; roles</h2>
          <p className="sec-body">People who work in this account with their own sign-in. Viewers can’t see amounts or client contact details.</p>
        </div>
        <button type="button" className="btn-secondary" onClick={() => open({ kind: 'invite' })} disabled={!members || full}
          title={full ? `A team can have up to ${MAX_TEAM} people, invites included` : undefined}>
          <UserPlus size={16} />Invite
        </button>
      </div>

      {notice && <p className={notice.ok ? 'notice notice--ok' : 'notice notice--error'} role={notice.ok ? 'status' : 'alert'}>{notice.text}</p>}
      {result.failed && <p className="alert" role="alert">Couldn’t load your team. Refresh to try again.</p>}

      {!members && !result.failed && (
        <>
          <p className="sr-only" role="status">Loading your team…</p>
          <ul className="sess-list" aria-hidden="true">
            {[160, 130].map((w) => (
              <li key={w} className="sess-row">
                <Skeleton w={36} h={36} className="skeleton--round" />
                <span className="sess-text"><Skeleton w={w} /><Skeleton w={w + 110} h={12} /></span>
              </li>
            ))}
          </ul>
        </>
      )}

      {members?.length === 0 && (
        <div className="empty"><p>Just you so far. Invite an accountant to do the invoicing, or a viewer who can only look.</p></div>
      )}

      {members?.length > 0 && (
        <ul className="sess-list">
          {members.map((t) => (
            <li key={t.id} className="sess-row">
              <span className="sess-icon team-avatar" aria-hidden="true">{initials(t.who)}</span>
              <span className="sess-text">
                <span className="sess-device">
                  {t.who}
                  {t.status === 'invited' && <span className="sec-status">Invited</span>}
                  {t.status === 'expired' && <span className="sec-status sec-status--low">Expired</span>}
                </span>
                <span className="sess-meta">{t.meta}</span>
              </span>
              <span className="team-actions">
                <label className="sr-only" htmlFor={`role-${t.id}`}>Role for {t.who}</label>
                {/* Nothing changes until the dialog is confirmed: the select always shows the saved role */}
                <select id={`role-${t.id}`} className="team-role" value={t.role}
                  onChange={(e) => open({ kind: 'role', member: t, role: e.target.value })}>
                  <option value="Accountant">Accountant</option>
                  <option value="Viewer">Viewer</option>
                </select>
                {t.status === 'expired' && (
                  <button type="button" className="btn-secondary sess-btn" onClick={() => resend(t)} disabled={resending !== null}>
                    {resending === t.id ? 'Sending…' : 'Resend'}
                  </button>
                )}
                <button type="button" className="icon-btn danger" onClick={() => open({ kind: 'remove', member: t })}
                  title={t.status === 'active' ? 'Remove' : 'Cancel invite'}
                  aria-label={t.status === 'active' ? `Remove ${t.who}` : `Cancel the invite to ${t.who}`}>
                  <Trash size={16} />
                </button>
              </span>
            </li>
          ))}
        </ul>
      )}

      <Dialog open={dialog?.kind === 'invite'} title="Invite someone" onClose={() => setDialog(null)}>
        <InviteForm onDone={finish} onCancel={() => setDialog(null)} />
      </Dialog>

      <Dialog open={dialog?.kind === 'role'} title={m ? `Make ${m.who} ${article(dialog.role)} ${dialog.role}?` : ''} onClose={() => setDialog(null)}>
        {m && (
          <Confirm action="Change role"
            text={`${joined ? 'They’re signed out straight away, and get the new role when they sign back in.' : `When they accept, they’ll join as ${article(dialog.role)} ${dialog.role}.`} ${ROLES[dialog.role]}`}
            run={() => putJson(`/api/team/${m.id}`, { role: dialog.role })}
            onDone={() => finish(joined
              ? `${m.who} is now ${article(dialog.role)} ${dialog.role}. They were signed out, and get the new role when they sign back in.`
              : `The invite to ${m.who} now makes them ${article(dialog.role)} ${dialog.role}.`)}
            onCancel={() => setDialog(null)} />
        )}
      </Dialog>

      <Dialog open={dialog?.kind === 'remove'} title={m ? (joined ? `Remove ${m.who}?` : `Cancel the invite to ${m.who}?`) : ''} onClose={() => setDialog(null)}>
        {m && (
          <Confirm danger action={joined ? 'Remove' : 'Cancel invite'}
            text={joined
              ? 'They’re signed out straight away and lose access to this account. Their own Invoiceflow account isn’t touched.'
              : 'The link in their email stops working.'}
            run={() => deleteJson(`/api/team/${m.id}`)}
            onDone={() => finish(joined ? `${m.who} was removed and signed out.` : `The invite to ${m.who} was cancelled.`)}
            onCancel={() => setDialog(null)} />
        )}
      </Dialog>
    </section>
  )
}

// For a team member: whose account they're in, as what, and a way out
export function TeamMembership({ onLeft }) {
  const { user, refresh } = useAuth()
  const [confirm, setConfirm] = useState(false)
  if (!user?.accountName) return null

  return (
    <section className="sec-block" aria-labelledby="team-title">
      <div className="sec-section-head">
        <div>
          <h2 id="team-title" className="sec-section-title">Your team</h2>
          <p className="sec-body">
            You’re working in <strong>{user.accountName}</strong> as {article(user.role)} {user.role}. {ROLES[user.role]}
          </p>
        </div>
        <button type="button" className="btn-secondary" onClick={() => setConfirm(true)}><SignOut size={16} />Leave team</button>
      </div>

      <Dialog open={confirm} title={`Leave ${user.accountName}?`} onClose={() => setConfirm(false)}>
        <Confirm danger action="Leave team"
          text="You go back to your own account straight away. To come back, they’d need to invite you again."
          run={() => postJson('/api/team/leave', {})}
          onDone={async () => {
            await refresh() // a new sign-in, now in your own account
            onLeft?.('You left the team. You’re back in your own account.')
          }}
          onCancel={() => setConfirm(false)} />
      </Dialog>
    </section>
  )
}