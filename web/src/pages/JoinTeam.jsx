import { useState } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router'
import { ArrowRight, ShieldCheck } from '@phosphor-icons/react'
import AuthLayout from '../components/AuthLayout.jsx'
import { useAuth } from '../auth/AuthContext.js'
import { postJson } from '../api.js'
import { usePrivatePage } from '../usePrivatePage.js'

// Opened from an invite email. Joining is a choice, so it waits for a click: opening the link changes nothing.
export default function JoinTeam() {
  usePrivatePage('Join a team')
  const [params] = useSearchParams()
  const token = params.get('invite') ?? ''
  const { user, refresh } = useAuth()
  const navigate = useNavigate()
  const [problem, setProblem] = useState(token ? '' : 'This invite link is incomplete. Open it again from the email.')
  const [busy, setBusy] = useState(false)

  async function join(e) {
    e.preventDefault()
    setBusy(true)
    setProblem('')
    try {
      const res = await postJson('/api/team/join', { token })
      if (res.ok) {
        await refresh() // now working in the team's account
        navigate('/', { replace: true })
        return
      }
      setProblem(res.status === 429
        ? 'Too many attempts. Wait a minute, then try again.'
        : res.data?.title ?? 'Something went wrong. Try again.')
    } catch {
      setProblem('Can’t reach the server. Try again in a moment.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <AuthLayout topLink={<Link to="/">Back to Invoiceflow</Link>}>
      <p className="auth-eyebrow">Team invite</p>
      <h1 className="auth-title">Join a team</h1>
      <p className="auth-lede">
        You’re signed in as <strong>{user?.email}</strong>. Joining moves you into the team’s account, with the role they chose for you.
        Your own invoices stay as they are, and come back if you leave the team.
      </p>

      {problem && <p className="notice notice--error" role="alert">{problem}</p>}

      <form className="auth-fields" onSubmit={join}>
        <button className="btn-primary" type="submit" disabled={busy || !token}>
          {busy ? 'Joining…' : 'Join team'}<ArrowRight size={16} />
        </button>
      </form>

      <div className="auth-note">
        <ShieldCheck size={18} className="ok" />
        <span>An invite works once, for 7 days, and only for the verified email address it was sent to.</span>
      </div>
    </AuthLayout>
  )
}