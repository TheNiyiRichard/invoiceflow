import {
  ArrowDownLeft, BellRinging, DownloadSimple, EnvelopeSimple, Eye, FilePlus, Key, LinkSimple, LockKey,
  NotePencil, PaperPlaneTilt, ShieldCheck, ShieldWarning, SignIn, SignOut, Trash, UserPlus, UsersThree, WarningCircle,
} from '@phosphor-icons/react'

// The server stores fixed codes ("invoice.sent"). Only this file turns them into words.
// tone: 'sec' = a security event (green), 'bad' = a failed or blocked attempt (red)
const ACTIONS = {
  'account.created': { Icon: UserPlus, text: () => 'Account created' },
  'email.verified': { Icon: EnvelopeSimple, text: () => 'Email verified', tone: 'sec' },
  'signin.password': { Icon: SignIn, text: (t) => `Signed in · ${t}` },
  'signin.2fa': { Icon: ShieldCheck, text: (t) => `Signed in with 2FA · ${t}`, tone: 'sec' },
  'alert.new_device': { Icon: ShieldWarning, text: (t) => `New-device alert sent · ${t}`, tone: 'sec' },
  'signin.failed': { Icon: WarningCircle, text: () => 'Failed sign-in: wrong password', tone: 'bad' },
  'signin.code_failed': { Icon: WarningCircle, text: () => 'Failed sign-in: wrong 2FA code', tone: 'bad' },
  'signin.recovery_failed': { Icon: WarningCircle, text: () => 'Failed sign-in: wrong recovery code', tone: 'bad' },
  'signin.locked': { Icon: LockKey, text: () => 'Sign-in locked for 15 minutes', tone: 'bad' },
  signout: { Icon: SignOut, text: () => 'Signed out' },
  'session.ended': { Icon: SignOut, text: () => 'Signed out a device', tone: 'sec' },
  'sessions.signed_out_others': { Icon: SignOut, text: () => 'Signed out everywhere else', tone: 'sec' },
  'password.reset_requested': { Icon: Key, text: () => 'Password reset requested', tone: 'sec' },
  'password.reset': { Icon: Key, text: () => 'Password changed with a reset link', tone: 'sec' },
  '2fa.enabled': { Icon: ShieldCheck, text: () => 'Two-factor sign-in turned on', tone: 'sec' },
  '2fa.disabled': { Icon: ShieldWarning, text: () => 'Two-factor sign-in turned off', tone: 'sec' },
  'recovery_codes.replaced': { Icon: Key, text: () => 'New recovery codes made', tone: 'sec' },
  'recovery_code.used': { Icon: Key, text: () => 'Recovery code used', tone: 'sec' },
  'client.created': { Icon: UserPlus, text: (t) => `Added client ${t}` },
  'client.updated': { Icon: NotePencil, text: (t) => `Edited client ${t}` },
  'client.deleted': { Icon: Trash, text: (t) => `Deleted client ${t}` },
  'invoice.created': { Icon: FilePlus, text: (t) => `Created draft ${t}` },
  'invoice.updated': { Icon: NotePencil, text: (t) => `Edited ${t}` },
  'invoice.deleted': { Icon: Trash, text: (t) => `Deleted draft ${t}` },
  'invoice.sent': { Icon: PaperPlaneTilt, text: (t) => `Sent ${t}` },
  'invoice.reminded': { Icon: BellRinging, text: (t) => `Reminder sent for ${t}` },
  'invoice.viewed': { Icon: Eye, text: (t) => `Client opened ${t}` },
  'invoice.paid': { Icon: ArrowDownLeft, text: (t) => `${t} paid by card` },
  'invoice.pdf_downloaded': { Icon: DownloadSimple, text: (t) => `Downloaded ${t} as a PDF` },
  'payment_link.created': { Icon: LinkSimple, text: (t) => `Payment link made for ${t}` },
  'team.invited': { Icon: UserPlus, text: (t) => `Invited a team member as ${t}`, tone: 'sec' },
  'team.joined': { Icon: UsersThree, text: (t) => `${t} joined the team`, tone: 'sec' },
  'team.role_changed': { Icon: UsersThree, text: (t) => `Changed a role: ${t}`, tone: 'sec' },
  'team.removed': { Icon: Trash, text: (t) => `Removed ${t} from the team`, tone: 'sec' },
  'team.left': { Icon: SignOut, text: (t) => `${t} left the team`, tone: 'sec' },
}
const UNKNOWN = { Icon: NotePencil, text: () => 'Account activity' }

// Who did it, for the audit log's "By" column. Only owners read the log, so "user" is them.
export const ACTORS = { user: 'You', member: 'Team member', client: 'Client', stripe: 'Stripe' }

// withActor: the dashboard adds "· by a team member" to the line; the audit table has its own "By" column
export function describe(entry, { withActor = true } = {}) {
  const a = ACTIONS[entry.action] ?? UNKNOWN
  const by = withActor && entry.actor === 'member' && !entry.action.startsWith('team.') ? ' · by a team member' : ''
  return { Icon: a.Icon, text: a.text(entry.target ?? '') + by, tone: a.tone ?? null }
}