import { useEffect, useState } from 'react'
import { DownloadSimple, ShieldCheck, ShieldWarning } from '@phosphor-icons/react'
import { ACTORS, describe } from '../activity.js'
import { getJson } from '../api.js'
import { formatWhen, today } from '../format.js'
import { SkeletonRows } from './Skeleton.jsx'
import '../styles/invoices.css'
import '../styles/dashboard.css'

const PAGE_SIZE = 20
const EXPORT_PAGE = 50
const EXPORT_MAX_PAGES = 200 // up to 10,000 entries

const row = (e) => ({ ...e, ...describe(e, { withActor: false }), by: ACTORS[e.actor] ?? e.actor, when: formatWhen(e.at) })

// Spreadsheet apps run a cell that starts with = + - @ as a formula. Typed text (a client's name, a device label)
// lands in these cells, so a client named =HYPERLINK(…) has to open as text, never as a working link (CSV injection).
function cell(value) {
  let s = String(value ?? '')
  if (/^[=+\-@\t\r]/.test(s)) s = `'${s}`
  return `"${s.replaceAll('"', '""')}"`
}

// The whole log, oldest page last. Entries written while it downloads can shift the pages, so ids are de-duplicated.
async function auditCsv() {
  const lines = [['Time (UTC)', 'Event', 'Code', 'By', 'Target', 'IP address'].map(cell).join(',')]
  const seen = new Set()
  for (let page = 1; page <= EXPORT_MAX_PAGES; page++) {
    const res = await getJson(`/api/audit?page=${page}&pageSize=${EXPORT_PAGE}`)
    if (!res.ok) throw new Error('Audit export failed')
    for (const e of res.data.items) {
      if (seen.has(e.id)) continue
      seen.add(e.id)
      lines.push([e.at, describe(e, { withActor: false }).text, e.action, ACTORS[e.actor] ?? e.actor, e.target, e.ipAddress].map(cell).join(','))
    }
    if (page * EXPORT_PAGE >= res.data.totalCount) break
  }
  return '\uFEFF' + lines.join('\r\n') + '\r\n' // the BOM makes Excel read accents and arrows correctly
}

function saveText(text, fileName) {
  const href = URL.createObjectURL(new Blob([text], { type: 'text/csv;charset=utf-8' }))
  const a = document.createElement('a')
  a.href = href
  a.download = fileName
  a.click()
  setTimeout(() => URL.revokeObjectURL(href), 1000)
}

// The result of GET /api/audit/verify: every seal and every link, checked on the server with the key
function ChainStatus({ check }) {
  if (check.intact) {
    if (check.checked === 0) return null
    return (
      <p className="chain" role="status">
        <ShieldCheck size={18} weight="fill" />
        <span>
          <strong>Chain verified.</strong> All {check.checked} entries match their seals and link up in order.
          Latest seal <code className="chain-head" title={check.head}>{check.head.slice(0, 16)}…</code>
        </span>
      </p>
    )
  }
  return (
    <p className="chain chain--broken" role="alert">
      <ShieldWarning size={18} weight="fill" />
      <span>
        <strong>Tampering detected at entry #{check.brokenAtId}.</strong>{' '}
        {check.problem === 'entry_changed'
          ? 'It was changed after it was written, or added without the key.'
          : 'An entry before it was removed, or this one was slipped in.'}
        {' '}The {check.checked} entries before it are intact.
      </span>
    </p>
  )
}

export default function AuditLogSection() {
  const [result, setResult] = useState({ items: null, total: 0, page: 1, check: null, failed: false })
  const [loadingMore, setLoadingMore] = useState(false)
  const [exporting, setExporting] = useState(false)
  const [notice, setNotice] = useState('')

  useEffect(() => {
    const controller = new AbortController()
    Promise.all([
      getJson(`/api/audit?page=1&pageSize=${PAGE_SIZE}`, controller.signal),
      getJson('/api/audit/verify', controller.signal),
    ])
      .then(([log, check]) => {
        if (!log.ok || !check.ok) return setResult((r) => ({ ...r, failed: true }))
        setResult({ items: log.data.items.map(row), total: log.data.totalCount, page: 1, check: check.data, failed: false })
      })
      .catch((err) => { if (err.name !== 'AbortError') setResult((r) => ({ ...r, failed: true })) })
    return () => controller.abort()
  }, [])

  async function loadMore() {
    setLoadingMore(true)
    setNotice('')
    try {
      const next = result.page + 1
      const res = await getJson(`/api/audit?page=${next}&pageSize=${PAGE_SIZE}`)
      if (!res.ok) {
        setNotice('Couldn’t load more entries. Try again.')
        return
      }
      setResult((r) => {
        const have = new Set(r.items.map((e) => e.id))
        return { ...r, page: next, total: res.data.totalCount, items: [...r.items, ...res.data.items.filter((e) => !have.has(e.id)).map(row)] }
      })
    } catch {
      setNotice('Can’t reach the server. Try again in a moment.')
    } finally {
      setLoadingMore(false)
    }
  }

  async function download() {
    setExporting(true)
    setNotice('')
    try {
      saveText(await auditCsv(), `invoiceflow-audit-log-${today()}.csv`)
    } catch {
      setNotice('Couldn’t download the audit log. Try again.')
    } finally {
      setExporting(false)
    }
  }

  const { items, total, check } = result

  return (
    <section className="sec-block" aria-labelledby="audit-title">
      <div className="sec-section-head">
        <div>
          <h2 id="audit-title" className="sec-section-title">Audit log</h2>
          <p className="sec-body">Everything that happened in this account. Entries can only be added, and each one is sealed to the one before it, so any change shows up here.</p>
        </div>
        <button type="button" className="btn-secondary" onClick={download} disabled={!items || total === 0 || exporting}>
          <DownloadSimple size={16} />{exporting ? 'Preparing…' : 'Download CSV'}
        </button>
      </div>

      {notice && <p className="notice notice--error" role="alert">{notice}</p>}
      {result.failed && <p className="alert" role="alert">Couldn’t load the audit log. Refresh to try again.</p>}
      {check && <ChainStatus check={check} />}

      {!items && !result.failed && (
        <div className="table-card audit-card">
          <p className="sr-only" role="status">Loading the audit log…</p>
          <SkeletonRows rows={5} />
        </div>
      )}
      {items?.length === 0 && <div className="empty"><p>Nothing logged yet.</p></div>}
      {items?.length > 0 && (
        <div className="table-card audit-card">
          <div className="table-scroll">
            <table className="table audit-table">
              <thead>
                <tr>
                  <th scope="col">Time</th>
                  <th scope="col">Event</th>
                  <th scope="col">By</th>
                  <th scope="col">IP address</th>
                </tr>
              </thead>
              <tbody>
                {items.map(({ id, Icon, text, tone, by, when, at, ipAddress }) => (
                  <tr key={id}>
                    <td className="mono muted"><time dateTime={at}>{when}</time></td>
                    <td>
                      <span className="audit-event">
                        <span className={tone ? `act-icon act-icon--${tone}` : 'act-icon'} aria-hidden="true"><Icon size={15} /></span>
                        <span className={tone === 'bad' ? 'act-text--bad' : undefined}>{text}</span>
                      </span>
                    </td>
                    <td>{by}</td>
                    <td className="mono muted">{ipAddress ?? '—'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <footer className="pager">
            <span>Showing {items.length} of {total}</span>
            {items.length < total && (
              <button type="button" className="btn-secondary" onClick={loadMore} disabled={loadingMore}>
                {loadingMore ? 'Loading…' : 'Load more'}
              </button>
            )}
          </footer>
        </div>
      )}
    </section>
  )
}