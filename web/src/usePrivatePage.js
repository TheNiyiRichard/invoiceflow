import { useEffect } from 'react'

// Pages opened from a link with a secret in it (pay, verify email, reset password):
// never pass the address on as a referrer, and keep the page out of search results
export function usePrivatePage(title) {
  useEffect(() => {
    document.title = `${title} · Invoiceflow`
    const tags = [['referrer', 'no-referrer'], ['robots', 'noindex']].map(([name, content]) =>
      Object.assign(document.createElement('meta'), { name, content }))
    document.head.append(...tags)
    return () => tags.forEach((t) => t.remove())
  }, [title])
}