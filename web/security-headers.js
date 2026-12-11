// One policy for the built web app: used by `npm run preview`, and written to dist/_headers for Netlify (Week 8).
// Not used by `npm run dev`: Vite's live reload needs inline scripts, which this policy blocks on purpose.
const csp = [
  "default-src 'self'",
  "script-src 'self' https://js.stripe.com https://*.js.stripe.com", // our bundle + Stripe's card form
  "style-src 'self'",                                                // no inline <style>: React styles go through the DOM
  "font-src 'self'",                                                 // self-hosted (Day 49): nothing from Google
  "img-src 'self' data: https://*.stripe.com",                      // data: = the 2FA QR code, drawn in the browser
  "connect-src 'self' https://api.stripe.com",                       // the API is same-origin (proxy)
  "frame-src https://js.stripe.com https://*.js.stripe.com https://hooks.stripe.com",
  "object-src 'none'",
  "base-uri 'none'",
  "form-action 'self'",
  "frame-ancestors 'none'",                                          // nobody can put Invoiceflow in a frame (clickjacking)
].join('; ')

export const securityHeaders = {
  'Content-Security-Policy': csp,
  'X-Content-Type-Options': 'nosniff',
  'X-Frame-Options': 'DENY',
  'Referrer-Policy': 'same-origin',
  'Permissions-Policy': 'camera=(), microphone=(), geolocation=(), payment=(self "https://js.stripe.com")',
  'Cross-Origin-Opener-Policy': 'same-origin-allow-popups',
  'Cross-Origin-Resource-Policy': 'same-origin',
}

// Netlify reads dist/_headers: a path, then indented "Name: value" lines
export function netlifyHeaders() {
  return {
    name: 'netlify-headers',
    apply: 'build',
    generateBundle() {
      const lines = Object.entries(securityHeaders).map(([name, value]) => `  ${name}: ${value}`)
      this.emitFile({ type: 'asset', fileName: '_headers', source: `/*\n${lines.join('\n')}\n` })
    },
  }
}