import { useEffect, useState } from 'react'
import { Link, useSearchParams } from 'react-router'
import { CaretLeft, CaretRight } from '@phosphor-icons/react'
import { SkeletonRows } from '../components/Skeleton.jsx'
import { getInMyTimeZone } from '../api.js'
import { formatMoney, formatMonth, formatWhen, initials } from '../format.js'
import '../styles/invoices.css'

const PAGE_SIZE = 20

// The URL is user input: only a sensible page number gets through
const readPage = (params) => Math.min(Math.max(Number.parseInt(params.get('page'), 10) || 1, 1), 100_000)
const href = (page) => (page > 1 ? `/payments?page=${page}` : '/payments')

export default function Payments() {
  const [params] = useSearchParams()
  const page = readPage(params)
  const url = `/api/payments?page=${page}&pageSize=${PAGE_SIZE}`

  // Each result remembers which URL it came from, so a slow old reply is never shown as the current one
  const [result, setResult] = useState({ url: null, data: null, failed: false })

  useEffect(() => {
    const controller = new AbortController()
    getInMyTimeZone(url, controller.signal)
      .then((res) => setResult({ url, data: res.ok ? res.data : null, failed: !res.ok }))
      .catch((err) => { if (err.name !== 'AbortError') setResult({ url, data: null, failed: true }) })
    return () => controller.abort()
  }, [url])

  const loading = result.url !== url
  const data = result.data
  const total = data?.totalCount ?? 0
  const pages = Math.max(1, Math.ceil(total / PAGE_SIZE))
  const first = (page - 1) * PAGE_SIZE + 1
  const last = first + (data?.items.length ?? 0) - 1
  const month = data ? formatMonth(data.month, 'long') : ''

  return (
    <>
      <div className="page-head">
        <h1 className="page-title">Payments</h1>
        {data && <span className="page-count">{total} total</span>}
      </div>
      {data && (
        <p className="page-lede">
          {data.countThisMonth > 0
            ? data.collectedThisMonth == null
              ? <>{data.countThisMonth} {data.countThisMonth === 1 ? 'payment' : 'payments'} in {month}. Amounts are hidden for your role.</>
              : <>Collected in {month}: <strong>{formatMoney(data.collectedThisMonth)}</strong> from {data.countThisMonth} {data.countThisMonth === 1 ? 'payment' : 'payments'}.</>
            : <>Nothing collected in {month} yet.</>}
        </p>
      )}

      {result.failed && !loading && <p className="alert" role="alert">Couldn’t load your payments. Refresh to try again.</p>}

      {loading && !data && (
        <div className="table-card">
          <p className="sr-only" role="status">Loading payments…</p>
          <SkeletonRows rows={6} />
        </div>
      )}

      {data?.items.length === 0 && (
        <div className="empty">
          {total > 0
            ? <p>Nothing on this page. <Link to={href(1)}>Go to the first page</Link></p>
            : <p>No payments yet. When a client pays an invoice by card, it shows up here.</p>}
        </div>
      )}

      {data?.items.length > 0 && (
        <div className={loading ? 'table-card is-loading' : 'table-card'} aria-busy={loading}>
          <div className="table-scroll">
            <table className="table">
              <thead>
                <tr>
                  <th scope="col">Paid</th>
                  <th scope="col">Invoice</th>
                  <th scope="col">Client</th>
                  <th scope="col" className="num">Amount</th>
                  <th scope="col">Stripe reference</th>
                </tr>
              </thead>
              <tbody>
                {data.items.map((p) => (
                  <tr key={p.invoiceId}>
                    <td className="muted">{formatWhen(p.paidAt)}</td>
                    <td className="mono inv-number"><Link className="inv-link" to={`/invoices/${p.invoiceId}`}>{p.number}</Link></td>
                    <td>
                      <span className="client-cell">
                        <span className="avatar-sm" aria-hidden="true">{initials(p.clientName)}</span>
                        <span className="client-name">{p.clientName}</span>
                      </span>
                    </td>
                    <td className="num mono amount">{formatMoney(p.amount)}</td>
                    <td className="mono inv-number">
                      {/* undefined = left out for a viewer; null = marked paid by hand */}
                      {p.stripeReference === undefined
                        ? <span className="muted">Hidden</span>
                        : p.stripeReference ?? <span className="muted" title="Marked paid without a card payment">—</span>}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          <footer className="pager">
            <span>Showing {first}–{last} of {total}</span>
            {pages > 1 && (
              <nav className="pager-pages" aria-label="Pages">
                {page > 1
                  ? <Link className="page-btn" to={href(page - 1)} aria-label="Newer payments"><CaretLeft size={14} /></Link>
                  : <span className="page-btn is-off" aria-hidden="true"><CaretLeft size={14} /></span>}
                {page < pages
                  ? <Link className="page-btn" to={href(page + 1)} aria-label="Older payments"><CaretRight size={14} /></Link>
                  : <span className="page-btn is-off" aria-hidden="true"><CaretRight size={14} /></span>}
              </nav>
            )}
          </footer>
        </div>
      )}
    </>
  )
}