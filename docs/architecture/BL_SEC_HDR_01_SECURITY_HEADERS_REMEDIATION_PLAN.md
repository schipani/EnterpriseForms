# BL-SEC-HDR-01 — Application-wide security response headers: remediation plan

**Status:** proposed backlog item, **not implemented** (owner assignment 2026-12-05, decision C-250). Priority **High**.
**Independence:** this item does **not** depend on BL-DOCSEC-01 (document security levels) or on any of its decisions. It may be
approved, implemented and accepted on its own. BL-DOCSEC-01 Sealed documents depend on it, not the reverse.
**Scope of this document:** findings, remediation design, regression tests, estimates and owner decisions. No configuration, code
or deployment is changed by it.

## 1. Finding

The business web front end (`infrastructure/docker/nginx.web.conf`) declares `Content-Security-Policy`, `X-Frame-Options`,
`X-Content-Type-Options` and `Referrer-Policy` at `server` level. In nginx, `add_header` directives are inherited from the enclosing
level **only if the current level defines no `add_header` of its own**. The `location /`, `location /assets/` and `location /api/`
blocks each add `Cache-Control`, so none of the server-level security headers is sent on those routes. The SPA shell, every client
route and every static asset are therefore served without a CSP, without framing protection and without `nosniff`.

The same mechanism affects the Platform Console front end (`nginx.platform-console-web.conf`) more narrowly, because some of its
locations repeat a subset of the headers. A review of the ASP.NET Core pipelines found two further gaps, listed below.

### 1.1 Effective headers by deployable and route (derived from the configuration; to be confirmed by test T2)

**Business web image (`Dockerfile.web`, `nginx.web.conf`)**

| Route class | CSP | X-Frame-Options | nosniff | Referrer-Policy | Notes |
|---|---|---|---|---|---|
| `/` and every client route (`index.html`) | **missing** | **missing** | **missing** | **missing** | Highest impact: the application document itself |
| `/assets/*` (hashed JS/CSS) | **missing** | **missing** | **missing** | **missing** | `nosniff` matters for script and style MIME enforcement |
| `/assets/*` not found (404) | **missing** | **missing** | **missing** | **missing** | nginx error page |
| `/api/*` (proxied) | **missing** | DENY (from API) | yes (from API) | yes (from API) | The API sets no CSP |
| `/api/*` when the API is unavailable (502/504) | **missing** | **missing** | **missing** | **missing** | nginx error page, location headers only |
| `/health/*` | present | present | present | present | No `add_header` in the location, so server headers apply |

**Platform Console web image (`nginx.platform-console-web.conf`)**

| Route class | Missing |
|---|---|
| `= /` (SPA shell) | CSP, X-Frame-Options, Referrer-Policy, Cross-Origin-Opener-Policy |
| `/platform*` (SPA shell) | Referrer-Policy, Cross-Origin-Opener-Policy |
| `/assets/*` | CSP, X-Frame-Options, Referrer-Policy, Cross-Origin-Opener-Policy |
| `/console-api/*` | Referrer-Policy from nginx (the BFF sets it); X-Frame-Options, nosniff and CSP are sent **twice** (nginx and BFF) |
| any other path (404) | none (server headers apply) |

**ASP.NET Core services**

| Service | Finding |
|---|---|
| Business API (`Program.cs:136-138`) | `UseExceptionHandler()` runs **before** (outside) `UseSecurityHeaders()`. On an unhandled exception ASP.NET Core clears the response, including headers set by inner middleware, before writing the problem response, so **500 responses probably lack** `nosniff`, `X-Frame-Options`, `Referrer-Policy` and `Cache-Control: no-store`. Suspected from the code; test T3 confirms or refutes it. The API also sends no CSP. |
| Platform Console BFF (`ConsoleHosting.cs:42-58`) | Complete header set on normal responses; the same exception-path question applies and is covered by T3. |
| Authorization Authority | Not browser-facing (private network, workload identity). Out of scope, except that T3 confirms it sends `nosniff` and `no-store`. |

**Not set anywhere:** `Strict-Transport-Security` (TLS terminates in front of the containers; see §2.4), `Permissions-Policy`, and
`Cross-Origin-Opener-Policy` on the business web front end.

### 1.2 Practical impact

- **Clickjacking.** Any site can frame the application and overlay deceptive controls on sharing, ownership transfer or deletion
  dialogues. `X-Frame-Options` and `frame-ancestors` exist precisely to prevent this.
- **No CSP defence in depth.** React escapes rendered text, and no unsafe HTML rendering is known. But if a cross-site scripting
  defect were ever introduced, nothing would stop injected script from running in the user's authenticated session.
- **MIME sniffing.** Without `nosniff`, a browser may interpret a response as a different content type than declared.
- **Referrer leakage.** The `<meta name="referrer" content="no-referrer">` in `index.html` mitigates this for the SPA. Assets and error
  pages rely on the header.

No exploitation is known. The defect is a missing defence-in-depth layer, and the approved baseline in the configuration was never
delivered.

## 2. Remediation design

### 2.1 nginx: one shared header include per front end

- Move the security headers into an include file per image, for example `security-headers.web.conf` and
  `security-headers.console.conf`, copied into the image next to `default.conf`.
- `include` it at `server` level **and in every `location` that declares any `add_header`**. This works with the nginx 1.27 image in
  use. The newer `add_header_inherit` directive is not relied on.
- Header values:
  - **Document responses** (`/`, client routes, console `= /` and `/platform`): the existing approved CSP
    `default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none';
    base-uri 'self'; form-action 'self'`, plus `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`,
    `Referrer-Policy: no-referrer` and `Cross-Origin-Opener-Policy: same-origin`.
  - **Static assets and error pages:** the same set. The CSP is harmless on non-documents and protects an error page that is opened
    directly.
  - **Proxied API and BFF routes:** nginx adds only what the upstream does not set, to avoid duplicated headers. nginx's
    `proxy_hide_header` plus a single authoritative source is preferred; the BFF and API remain the authority for their responses
    (§2.2).
- `Cache-Control` stays per location, as today.
- The organization branding (`packages/app-runtime/src/branding.ts`) sets CSS custom properties through the CSSOM
  (`style.setProperty`), which `style-src 'self'` permits. No inline `<script>` or `<style>` exists in `index.html`. Enforcement is
  therefore expected to work, but test T4 must prove it on every route before release.

### 2.2 ASP.NET Core: headers that survive error paths

- Business API: add `Content-Security-Policy: default-src 'none'; frame-ancestors 'none'` and
  `Cross-Origin-Resource-Policy: same-origin` to the existing middleware, matching the console BFF.
- Make the headers survive the exception handler, choosing one of two options:
  - register them with `Response.OnStarting` so they are applied when the headers are actually sent; or
  - move the header middleware outside `UseExceptionHandler`.

  Test T3 decides which works with the existing problem-details pipeline. Apply the same treatment to the console BFF.
- Document downloads keep `Content-Disposition: attachment` and their per-operation `no-store`. A `default-src 'none'` CSP on a
  download also prevents script execution if a browser ever renders the file inline.

### 2.3 Rollout

- The CSP was approved in configuration but never delivered, so enforcing it is a behaviour change. Test T4 is the gate: every
  route, with a CSP violation listener, in Chromium, Firefox and WebKit.
- **Recommended (OD-HDR-1):** enforce directly once T4 passes. A `Content-Security-Policy-Report-Only` period is an alternative, but
  the platform has no violation-report endpoint, and adding one is new scope.

### 2.4 Deployment configurations

| Configuration | Requirement |
|---|---|
| Docker Compose profiles (`compose.yaml`, `compose.dev.yaml`, `compose.dev-persistent.yaml`, `compose.integration.yaml`, `compose.security-test.yaml`) | Use the same images and includes; no per-profile header overrides |
| Vite dev server (developer machines only) | Optionally mirror the CSP through `server.headers` so violations show up during development; never a substitute for T2/T4 |
| Azure Container Apps (PRD-2, not yet in the repository) | Ingress must not strip headers. `Strict-Transport-Security: max-age=31536000; includeSubDomains` is set at the TLS-terminating layer, or by the application when it is certain the request arrived over HTTPS |
| Private cloud and on-premises (reverse proxy or load balancer in front) | Deployment requirement: the proxy must pass the application headers unchanged, terminate TLS and set HSTS. A deployment-verification script runs T2's header matrix against the live endpoint |
| Plain-HTTP local development | HSTS is never sent, because it would pin developer browsers to HTTPS for `localhost` |

## 3. Regression tests

| Id | Level | What it proves |
|---|---|---|
| **T1** | Static CI check (Python under `scripts/ci/`) | Every `location` in every nginx configuration that declares `add_header` also includes the security include. The include contains the required headers with the exact approved values. Fails the build on a new location without it. |
| **T2** | Container integration (`compose.integration.yaml` images, never the developer's running dev stack) | A header matrix for both front ends: SPA shell, a deep client route, a real hashed asset, a missing asset (404), API 200/401/404/412/problem responses, API stopped (502), `/health/*`, a document download, an export download, console `/`, `/platform/...`, `/console-api/...` and an unknown console path. Asserts each required header is present **once** with the exact value, and that `Cache-Control` matches the route policy. |
| **T3** | In-process ASP.NET Core tests (`WebApplicationFactory`) | API and console BFF: success, validation problem, 401, 403, 404, 412, 429 and **unhandled exception (500)**, plus a document download. Every response carries the header set. Confirms or refutes the suspected exception-path gap. |
| **T4** | Playwright with the production build behind nginx | Visits every top-level route of both SPAs in Chromium, Firefox and WebKit with the CSP enforced. Fails on any `securitypolicyviolation` event or CSP console error. Asserts that a cross-origin page cannot frame the application. |
| **T5** | Deployment verification (PRD-2 and private cloud) | The T2 matrix, plus HSTS, run against a deployed environment. Part of the deployment checklist. |

T1 and T3 run in the normal CI. T2 and T4 need built images and run in the integration job.

## 4. Work package, model and estimates

| Package | Content | Model | Best / expected / worst |
|---|---|---|---|
| HDR-1 | Includes for both front ends, API and BFF header changes, T1, T2, T3, T4 | Sonnet High: mechanical configuration and test work with a precise specification | 2 / 3 / 5 h |
| HDR-R | Review of the header matrix, CSP and error paths; confirmation of browser results | Opus High, short | 0.5 / 1 / 1.5 h |

**Total:** 2.5 / 4 / 6.5 h of work, about 2 / 3.5 / 5.5 h elapsed (the review follows the implementation). Recent calibration suggests
the expected figure is conservative.

**Acceptance criteria:**
- T1–T4 pass in CI.
- The T2 matrix shows every required header exactly once on every route class.
- T4 shows zero CSP violations in three browser engines.
- No functional regression in the existing Playwright suites.
- The owner visually confirms the application in the running stack (§4Z rule 6).

## 5. Owner decisions

| Id | Question | Options | Recommendation |
|---|---|---|---|
| OD-HDR-1 | How to start enforcing the CSP | **A.** Enforce once T4 passes. **B.** A report-only period first; needs a report endpoint (new scope) | **A.** The policy is already approved and T4 covers every route |
| OD-HDR-2 | Where HSTS is set | **A.** At the TLS-terminating edge (Container Apps ingress, customer reverse proxy), verified by T5. **B.** In the application, when the forwarded scheme is trusted HTTPS | **A.** For Azure, with B available for private-cloud deployments whose proxy cannot set it |
| OD-HDR-3 | Additional headers now | Add `Permissions-Policy` (camera, microphone, geolocation, payment disabled) and COOP to the business front end now, or later | Now. Low risk, and the same test matrix covers them |

## 6. Relationship to other items

- **BL-DOCSEC-01:** its Sealed worker needs a worker-specific CSP containing `'wasm-unsafe-eval'` on one exact file (proposal §7.1).
  That location is added **after** this item, and T1/T2 then cover it. Protected documents do not depend on this item.
- **PB-14 / C19:** independent. T4 also guards future pages.
- **CLAUDE.md §4C.7** ("strict CORS, CSP, XSS-safe rendering"): this item delivers the CSP that section requires. No `CLAUDE.md`
  change is needed.
