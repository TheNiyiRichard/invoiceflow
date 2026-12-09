import { useEffect, useState } from 'react'
import { Link } from 'react-router'
import { ArrowRight, Plus } from '@phosphor-icons/react'
import { useAuth } from '../auth/AuthContext.js'
import { describe } from '../activity.js'
import { getInMyTimeZone, getJson } from '../api.js'
import { dueInfo, formatMoney, formatMoneyShort, formatMonth, greeting, initials, moneyParts, timeAgo, todayLong } from '../format.js'
import Skeleton, { SkeletonRows } from '../components/Skeleton.jsx'
import '../styles/invoices.css'
import '../styles/dashboard.css'
import { canEdit } from '../auth/roles.js'

const RECENT = 5
const ACTIVITY = 6

// The Activity panel reads the audit log, which only the account's owner can see (Day 45)
async function loadDashboard(signal, owner) {
  const [stats, flow, recent, audit] = await Promise.all([
    getInMyTimeZone('/api/dashboard/stats', signal),
    getInMyTimeZone('/api/dashboard/cash-flow', signal),
    getJson(`/api/invoices?page=1&pageSize=${RECENT}`, signal),
    owner ? getJson(`/api/audit?pageSize=${ACTIVITY}`, signal) : null,
  ])
  if (!stats.ok || !flow.ok || !recent.ok || (audit && !audit.ok)) throw new Error('Dashboard failed to load')
  const now = Date.now() // worked out once, here, never while rendering
  const activity = audit ? audit.data.items.map((e) => ({ ...e, ...describe(e), when: timeAgo(e.at, now) })) : null
  return { stats: stats.data, flow: flow.data, recent: recent.data, activity }
}

// Rounds the tallest bar up to a friendly top, split into 3 lines: $6K, $12K, $18K
function chartTop(max) {
  if (max <= 0) return 0
  const step = max / 3
  const pow = 10 ** Math.floor(Math.log10(step))
  return [1, 2, 2.5, 5, 10].map((n) => n * pow).find((n) => n >= step) * 3
}

const count = (n, word) => `${n} ${word}${n === 1 ? '' : 's'}`

function Amount({ value }) {
  const [whole, cents] = moneyParts(value)
  return <p className="kpi-value">{whole}<span className="kpi-unit">{cents}</span></p>
}

export default function Overview() {
  const { user } = useAuth()
  const first = user?.fullName?.trim().split(/\s+/)[0]
  const [result, setResult] = useState({ data: null, failed: false })

  const owner = user?.role === 'Owner'
  const editor = canEdit(user)

  useEffect(() => {
    const controller = new AbortController()
    loadDashboard(controller.signal, owner)
      .then((data) => setResult({ data, failed: false }))
      .catch((err) => { if (err.name !== 'AbortError') setResult({ data: null, failed: true }) })
    return () => controller.abort()
  }, [owner])

  return (
    <>
      <div className="dash-head">
        <div>
          <p className="dash-date">{todayLong()}</p>
          <h1 className="page-title">{greeting()}{first ? `, ${first}` : ''}.</h1>
        </div>
        {editor && <Link className="page-action" to="/invoices/new"><Plus size={16} />New invoice</Link>}
      </div>

      {result.failed && <p className="alert" role="alert">Couldn’t load your dashboard. Refresh to try again.</p>}
      {!result.data && !result.failed && <DashboardSkeleton owner={owner} />}
      {result.data && <Dashboard {...result.data} editor={editor} />}
    </>
  )
}

function Dashboard({ stats, flow, recent, activity, editor }) {
  const thisMonth = flow.at(-1)
  const top = chartTop(Math.max(...flow.map((m) => m.paid + m.outstanding)))
  const height = (v) => ({ height: `${(v / top) * 100}%` })
  const collected = flow.reduce((sum, m) => sum + m.paid, 0)
  const days = stats.averageDaysToPay
  const masked = stats.outstanding == null // a viewer: the API left the amounts out

  return (
    <>
      <section className="kpis" aria-label="Summary">
        <div className="kpi">
          <p className="kpi-label">Outstanding<span className="kpi-count">{count(stats.outstandingCount, 'invoice')}</span></p>
          <Amount value={stats.outstanding} />
          <p className="kpi-note">
            {masked
              ? 'Amounts are hidden for your role'
              : stats.overdue > 0 ? <><span className="dot" aria-hidden="true" />{formatMoney(stats.overdue)} overdue</> : 'Nothing overdue'}
          </p>
        </div>
        <div className="kpi">
          <p className="kpi-label">Paid in {formatMonth(thisMonth.month, 'long')}</p>
          <Amount value={stats.paidThisMonth} />
          <p className="kpi-note">So far this month</p>
        </div>
        <div className="kpi">
          <p className="kpi-label">Drafts</p>
          <Amount value={stats.drafts} />
          <p className="kpi-note">{stats.draftCount ? `${count(stats.draftCount, 'draft')} not sent yet` : 'No drafts'}</p>
        </div>
        <div className="kpi">
          <p className="kpi-label">Average time to pay</p>
          {days == null
            ? <p className="kpi-value">—</p>
            : <p className="kpi-value">{days}<span className="kpi-unit"> {days === 1 ? 'day' : 'days'}</span></p>}
          <p className="kpi-note">{days == null ? 'Nothing paid in the last 90 days' : 'Invoices paid in the last 90 days'}</p>
        </div>
      </section>

      {/* The chart is all amounts, so viewers don't get it (and only owners get Activity) */}
      {!masked && (
      <div className={activity ? 'dash-row' : 'dash-row dash-row--single'}>
        <section className="chart-card" aria-labelledby="cash-flow-title">
          <div className="card-head">
            <div className="card-title-row">
              <h2 id="cash-flow-title" className="card-title">Cash flow</h2>
              <span className="card-meta">{formatMonth(flow[0].month, 'year')} – {formatMonth(thisMonth.month, 'year')}</span>
            </div>
            <div className="legend">
              <span className="legend-item"><span className="swatch swatch--paid" />Paid</span>
              <span className="legend-item"><span className="swatch swatch--open" />Outstanding</span>
              <span className="legend-total">Collected {formatMoneyShort(collected)}</span>
            </div>
          </div>

          {/* Drawn with plain divs: no chart library. Screen readers get the table below instead. */}
          <div aria-hidden="true">
            <div className="plot">
              {top > 0 && [1, 2, 3].map((n) => (
                <span key={n} className="gridline" style={{ bottom: `${(n * 100) / 3}%` }}>
                  <span className="axis-label">{formatMoneyShort((top * n) / 3)}</span>
                </span>
              ))}
              {top === 0 && <p className="chart-empty">Nothing paid or outstanding in the last 12 months yet.</p>}
              <div className="bars">
                {flow.map((m) => {
                  const current = m === thisMonth
                  return (
                    <div key={m.month} className={current ? 'bar is-current' : 'bar'}
                      title={`${formatMonth(m.month, 'year')}: ${formatMoney(m.paid)} paid, ${formatMoney(m.outstanding)} outstanding`}>
                      {current && top > 0 && <span className="bar-total">{formatMoneyShort(m.paid + m.outstanding)}</span>}
                      {m.outstanding > 0 && <span className="bar-open" style={height(m.outstanding)} />}
                      {m.paid > 0 && <span className="bar-paid" style={height(m.paid)} />}
                    </div>
                  )
                })}
              </div>
            </div>
            <div className="months">{flow.map((m) => <span key={m.month}>{formatMonth(m.month)}</span>)}</div>
          </div>

          {/* A table won't shrink to 1px, so the wrapper div does the hiding */}
          <div className="sr-only">
            <table>
              <caption>Cash flow by month</caption>
              <thead><tr><th scope="col">Month</th><th scope="col">Paid</th><th scope="col">Outstanding</th></tr></thead>
              <tbody>
                {flow.map((m) => (
                  <tr key={m.month}><th scope="row">{formatMonth(m.month, 'year')}</th><td>{formatMoney(m.paid)}</td><td>{formatMoney(m.outstanding)}</td></tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>

        {activity && <Activity items={activity} />}
      </div>
      )}

      <section className="table-card recent" aria-labelledby="recent-title">
        <div className="card-head recent-head">
          <h2 id="recent-title" className="card-title">Recent invoices</h2>
          {recent.totalCount > 0 && <Link className="card-link" to="/invoices">View all {recent.totalCount}<ArrowRight size={13} /></Link>}
        </div>
        {recent.items.length === 0
          ? <p className="card-empty">No invoices yet.{editor && <> <Link to="/invoices/new">Create your first one</Link></>}</p>
          : (
            <div className="table-scroll">
              <table className="table">
                <thead>
                  <tr>
                    <th scope="col">Invoice</th>
                    <th scope="col">Client</th>
                    <th scope="col">Due</th>
                    <th scope="col" className="num">Amount</th>
                    <th scope="col">Status</th>
                  </tr>
                </thead>
                <tbody>
                  {recent.items.map((inv) => {
                    const due = dueInfo(inv.dueDate, inv.status)
                    return (
                      <tr key={inv.id}>
                        <td className="mono inv-number"><Link className="inv-link" to={`/invoices/${inv.id}`}>{inv.number}</Link></td>
                        <td>
                          <span className="client-cell">
                            <span className="avatar-sm" aria-hidden="true">{initials(inv.clientName)}</span>
                            <span className="client-name">{inv.clientName}</span>
                          </span>
                        </td>
                        <td className={due.className}>{due.text}</td>
                        <td className="num mono amount">{formatMoney(inv.total)}</td>
                        <td><span className={`pill pill--${inv.status.toLowerCase()}`}>{inv.status}</span></td>
                      </tr>
                    )
                  })}
                </tbody>
              </table>
            </div>
          )}
      </section>
    </>
  )
}

// The latest entries from the audit log. Names and labels are typed text, so React shows them as text.
function Activity({ items }) {
  return (
    <section className="activity-card" aria-labelledby="activity-title">
      <div className="card-head"><h2 id="activity-title" className="card-title">Activity</h2></div>
      {items.length === 0
        ? <p className="activity-empty">Nothing yet.</p>
        : (
          <ul className="activity-list">
            {items.map(({ id, Icon, text, tone, when, at }) => (
              <li key={id} className="activity-row">
                <span className={tone ? `act-icon act-icon--${tone}` : 'act-icon'} aria-hidden="true"><Icon size={15} /></span>
                <span className={tone === 'bad' ? 'act-text act-text--bad' : 'act-text'} title={text}>{text}</span>
                <time className="act-time" dateTime={at}>{when}</time>
              </li>
            ))}
          </ul>
        )}
    </section>
  )
}

// Fixed heights, so the placeholder chart looks the same on every load
const BAR_HEIGHTS = [30, 45, 38, 55, 42, 60, 48, 66, 52, 70, 58, 74]

function DashboardSkeleton({ owner }) {
  return (
    <>
      <p className="sr-only" role="status">Loading your dashboard…</p>
      <div aria-hidden="true">
        <section className="kpis">
          {[0, 1, 2, 3].map((i) => (
            <div key={i} className="kpi">
              <Skeleton w={i === 0 ? 130 : 90} h={12} />
              <Skeleton w={i === 0 ? '70%' : '60%'} h={i === 0 ? 64 : 40} />
              <Skeleton w={110} h={12} />
            </div>
          ))}
        </section>
        <div className={owner ? 'dash-row' : 'dash-row dash-row--single'}>
          <section className="chart-card">
            <div className="card-head"><h2 className="card-title">Cash flow</h2></div>
            <div className="plot">
              <div className="bars">
                {BAR_HEIGHTS.map((h, i) => (
                  <div key={i} className="bar"><Skeleton h={`${h}%`} className="skeleton--bar" /></div>
                ))}
              </div>
            </div>
          </section>
          {owner && (
          <section className="activity-card">
            <div className="card-head"><h2 className="card-title">Activity</h2></div>
            <ul className="activity-list">
              {[70, 55, 80, 60, 50, 65].map((w, i) => (
                <li key={i} className="activity-row">
                  <Skeleton w={30} h={30} className="skeleton--tile" />
                  <Skeleton w={`${w}%`} />
                  <Skeleton w={40} h={11} />
                </li>
              ))}
            </ul>
          </section>
          )}
        </div>
        <section className="table-card recent">
          <div className="card-head recent-head"><h2 className="card-title">Recent invoices</h2></div>
          <SkeletonRows rows={5} />
        </section>
      </div>
    </>
  )
}