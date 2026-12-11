# OWASP ZAP baseline scan

**When:** Day 49 (Dec 6, 2026), the Week 7 review
**What:** a ZAP baseline scan. It is passive: ZAP requests every public page and API route and inspects the responses
(headers, cookies, what loads from where). It never attacks anything.
**Against:** the production build served by `vite preview` with its real security headers, with the API behind the same-origin `/api` proxy.
**Plan:** [`zap-baseline.yaml`](zap-baseline.yaml) · **Reports:** [before](zap-baseline-before.html) · [after](zap-baseline-after.html)

## Results

| Risk | Before | After |
| --- | --- | --- |
| High | 0 | 0 |
| Medium | 1 | 0 |
| Low | 0 | 0 |
| Informational | 2 | 2 |

## Fixed

| Alert | Risk | What it meant | Fix |
| --- | --- | --- | --- |
| Sub Resource Integrity Attribute Missing | Medium | The fonts stylesheet came from Google with no integrity hash, so a change on Google's side would load straight into the app. Google serves different CSS per browser, so a hash can't be added. | Fonts are self-hosted (`@fontsource`), and the CSP's `style-src` and `font-src` are now `'self'` only. Clients opening a payment link no longer send their IP address to Google. |

Also added, though not flagged: `Cross-Origin-Resource-Policy: same-origin` on every web response, matching the API (Day 47).

## Accepted (informational)

| Alert | Why it stays |
| --- | --- |
| Information Disclosure - Suspicious Comments | A false positive: ZAP matched the word "user" in minified React Router code (a library comment linking to github.com/ungap/url-search-params). None of our own comments ship to the browser, because the build strips them. |
| Modern Web Application | A note that the site is a JavaScript app, so a spider finds few links. Every route is listed in the scan plan for that reason. |

Cross-Origin-Embedder-Policy is deliberately not set: `require-corp` would block Stripe's card form, which loads in a cross-origin frame.

## What a baseline doesn't cover

A baseline scan only sees signed-out responses and never attacks. The rest is covered by the integration tests:
- every route refuses signed-out requests
- no user can reach another user's data
- team roles are enforced on every route
- payment links, webhooks and the audit chain reject tampering

A full active scan, including signed-in pages, is planned before real customers.

## Run it again

1. Start the API: `dotnet run --launch-profile https`.
2. In `web`, run `npm run build`, then `npm run preview -- --host 127.0.0.1`.
3. From the repo root (needs ZAP and Java 17+):

    $env:ZAP_REPORT_DIR = "$PWD\docs\security"
    $env:ZAP_REPORT_NAME = "zap-baseline"
    $plan = "$PWD\docs\security\zap-baseline.yaml"
    Push-Location "C:\Program Files\ZAP\Zed Attack Proxy"; .\zap.bat -cmd -port 8090 -autorun $plan; Pop-Location