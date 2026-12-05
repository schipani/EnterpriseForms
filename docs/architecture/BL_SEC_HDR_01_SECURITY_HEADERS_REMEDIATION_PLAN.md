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
| Business API (`Program.cs:136-138`) | `UseExceptionHandler()` runs **before** (outside) `UseSecurityHeaders()`, which sets headers eagerly. On an unhandled exception ASP.NET Core clears the response, including those headers, before writing the problem response, so **500 responses probably lack** `nosniff`, `X-Frame-Options` and `Referrer-Policy`. (The exception handler sets its own `Cache-Control: no-cache,no-store`.) Suspected from the code; test T3 confirms or refutes it. The API also sends no CSP. |
| Platform Console BFF (`ConsoleHosting.cs:42-58`) | Complete header set on normal responses; the same exception-path question applies and is covered by T3. |
| Authorization Authority | Not browser-facing (private network, workload identity). Out of scope, except that T3 confirms it sends `nosniff` and `no-store`. |

**Duplicated headers:**
- `/health/*`: nginx server headers plus the API middleware headers.
- `/api/*`: `Cache-Control` from both nginx and the API.
- `/console-api/*`: `Cache-Control` from both, and two **different** CSP values.

**Assets 404 caching:** on `/assets/`, `Cache-Control "public, max-age=31536000, immutable" always` also applies to 404 responses, in
both front ends. An asset missing during a deployment can therefore be cached as a 404 for a year.

**Not set anywhere:** `Strict-Transport-Security` (TLS terminates in front of the containers; see §2.4), `Permissions-Policy`, and
`Cross-Origin-Opener-Policy` on the business web front end.

### 1.2 Related pre-existing defect found by the review (not a header)

`nginx.web.conf` sets no `client_max_body_size`, so nginx's 1 MiB default applies to `/api/`. Upload chunks are 4 MiB
(`UploadSessionHandlers.cs:19`). Through the nginx image, uploads larger than 1 MiB therefore **probably fail with 413**. This is
inferred from configuration and not run; developers using the Vite server would not see it. The 413 response would also carry only
`Cache-Control`. It is proposed for the same package (OD-HDR-5), because it is the same file and T2 covers it.

### 1.3 Practical impact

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

### 2.1 nginx: shared header includes (document and proxied) per front end

- Move the security headers into include files copied into each image next to `default.conf`. **Two includes per image** (corrected
  after the C-251 re-review), because documents and proxied API responses need different CSP values:
  - `security-headers.document.conf`: the document CSP set below, for the SPA shell, client routes, assets and nginx error pages;
  - `security-headers.proxied.conf`: the API set, `Content-Security-Policy: default-src 'none'; frame-ancestors 'none'`,
    `Cross-Origin-Resource-Policy: same-origin`, `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff` and
    `Referrer-Policy: no-referrer`, for **every proxied location** (`proxy_pass`): `/api/` (downloads included), `/health/` and
    `/console-api/`.

  A single include would give API responses and downloads the weaker document CSP, and would weaken today's `/console-api/` value.
- `include` the document file at `server` level, and in every `location` that declares any `add_header` **or** contains `proxy_pass`
  (named locations included) include **exactly one** of the two files, according to the route class. `/health/` declares no
  `add_header` today, so without this rule it would inherit the document set and, with the API's own headers, carry duplicated
  headers and two CSPs. This works with the nginx 1.27 image in
  use. The newer `add_header_inherit` directive is not relied on.
- Header values:
  - **Document responses** (`/`, client routes, console `= /` and `/platform`): the existing approved CSP
    `default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none';
    base-uri 'self'; form-action 'self'`, plus `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`,
    `Referrer-Policy: no-referrer` and `Cross-Origin-Opener-Policy: same-origin`.
  - **Static assets and error pages:** the same set. The CSP is harmless on non-documents and protects an error page that is opened
    directly.
  - **Proxied API and BFF routes:** nginx hides the upstream security headers (`proxy_hide_header` for each header in the proxied
    include, `Cross-Origin-Resource-Policy` included) and adds the proxied set itself with `always`. Each header then appears exactly
    once with the API value, and nginx's own 502, 504 and 413 responses on these routes carry the same set. `Cache-Control` has a
    single source too: on proxied locations nginx hides the upstream `Cache-Control` and sends `no-store` itself with `always`, as it
    already does on `/api/`. Browsers already receive nginx's `no-store` on every `/api/` response, downloads included, so the
    effective policy does not change; only the duplicate disappears. Direct (non-nginx) deployments keep the API's own values.
  - nginx answers an oversized request line or header (400, 414) **before** location matching, so those responses carry the server
    level document set even on `/api/` URIs. This is acceptable (they carry no content) and T2 exempts them from the proxied-CSP
    assertion. The API and BFF keep
    setting their headers for direct (non-nginx) deployments, and T3 tests them there.
- `Cache-Control` stays per location, as today, except that the long-lived asset caching drops `always`, so 404s are not cached for a
  year. The asset 404 is additionally given an explicit `Cache-Control: no-store` (a named `error_page` location), which is
  stronger than having no caching header.
- `client_max_body_size` is set on `/api/` **equal to** Kestrel's `MaxRequestBodySize` (5 MiB, `Program.cs:132`), so that nginx
  never refuses a request the API accepts and the API never sees a larger one; 4 MiB chunks then pass (OD-HDR-5). T1 checks that
  the two values stay equal.
- **The approved CSP would break the SPA as it stands (review finding, confirmed).**
  - Radix UI creates inline `<style>` elements: `react-style-singleton` for scroll locking in `Dialog`, `Select` and `DropdownMenu`, and
    `@radix-ui/react-select` through `dangerouslySetInnerHTML`. `style-src 'self'` blocks both, so dialogues would lose background
    scroll locking and T4 would fail.
  - The Platform Console's `/platform` route already sends this CSP, so its violations can be inspected today.
  - The branding code's CSSOM `style.setProperty` calls are permitted.
- **Fix (OD-HDR-4).** Per-response **nonces**:
  - nginx generates a nonce per HTML response from `$request_id`, places it in the CSP (`style-src 'self' 'nonce-…'`) and injects it
    into `index.html` with `sub_filter`, for example as a `<meta property="csp-nonce">` element;
  - the app passes it to `get-nonce`'s `setNonce` at start-up and to Radix's `nonce` props (for Select, on `SelectViewport`);
  - `get-nonce` is added as a **direct dependency at exactly the version already in the lockfile** (a single copy today, as is
    `react-style-singleton`), so `setNonce` reaches the same module instance that `react-style-singleton` reads; T1 checks that
    the lockfile keeps a single copy;
  - the nonce comes from `$request_id` (128 bits from OpenSSL `RAND_bytes` in the official image). `location /` already sends
    `Cache-Control: no-store`, so a cached `index.html` can never carry a stale nonce;
  - `script-src` stays `'self'`.
  - The alternative is `'unsafe-inline'` for `style-src-elem` only, as an explicit owner risk acceptance. It is weaker but simpler.

### 2.2 ASP.NET Core: headers that survive error paths

- Business API: add `Content-Security-Policy: default-src 'none'; frame-ancestors 'none'` and
  `Cross-Origin-Resource-Policy: same-origin` to the existing middleware, matching the console BFF.
- Make the headers survive the exception handler by registering them with `Response.OnStarting`, so they are applied when the
  headers are actually sent, after any `Response.Clear()` (which does not remove registered callbacks). Moving the middleware outside
  `UseExceptionHandler` would not help, because the headers would still be set before the handler clears them. Apply the same
  treatment to the console BFF.
- **Limits of this fix (stated, not solved here):** an exception thrown before the header middleware runs gets no headers, so the
  middleware is registered first in the pipeline; and in direct (non-nginx) deployments, Kestrel's own parser-level 400 and 431
  responses never reach any middleware. Such deployments must put a header-setting proxy in front (§2.3 deployment table, T5).
- Document downloads keep `Content-Disposition: attachment` and their per-operation `no-store`. A `default-src 'none'` CSP on a
  download also prevents script execution if a browser ever renders the file inline. Behind nginx this holds because `/api/` uses
  the proxied include, not the document one.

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
| **T1** | Static CI check (Python under `scripts/ci/`) | Every `location` (named locations included) in every nginx configuration that declares `add_header` or contains `proxy_pass` includes **exactly one** of the two security includes, and the right one for its route class (proxied locations use the proxied include). Each include contains the required headers with the exact approved values; **two CSP values are allowed**, the document CSP and the API CSP, and no other. Fails the build on a new location without an include. Also checks the single `get-nonce` copy in the lockfile. |
| **T2** | Container integration through a **dedicated header-test Compose overlay** that builds both front ends (the integration and security-test files set the web service to `profiles: [never]` and omit the console web front end), never the developer's running dev stack | A header matrix for both front ends: SPA shell, a deep client route, a real hashed asset, a missing asset (404), API 200/401/404/412/problem responses, API stopped (502), `/health/*`, a document download, an export download, console `/`, `/platform/...`, `/console-api/...` and an unknown console path. It also
covers error paths with the layer that answers each one: nginx 400, 413 (a chunk above the limit, and a 4 MiB chunk accepted), 414
and 502/504. Kestrel 413 and 431 **cannot be reached through nginx** once nginx's limits are at or below Kestrel's (nginx header
buffers are 8 KB against Kestrel's 32 KB), so T2 sends those two cases **directly to the API container** on the overlay's internal
network (the nginx limit is set equal to Kestrel's, so nginx answers first). It asserts that proxied routes, `/health/*`
included, carry the API CSP and document routes the document CSP; nginx's pre-location 400 and 414 responses are exempt. It asserts that an asset 404 is not cached long-term. Asserts each required header is present **once** with the exact value, and that `Cache-Control` matches the route policy. |
| **T3** | In-process ASP.NET Core tests (`WebApplicationFactory`) | API and console BFF: success, validation problem, 401, 403, 404, 412, 429 and **unhandled exception (500)**, plus a document download. Every response carries the header set. Confirms or refutes the suspected exception-path gap. The `WebApplicationFactory` test server does not enforce Kestrel limits, so 413 is tested in T2 against a real Kestrel, not here. |
| **T4** | Playwright with the production build behind nginx | Visits every top-level route of both SPAs in Chromium, Firefox and WebKit with the CSP enforced. Fails on any `securitypolicyviolation` event or CSP console error. Asserts that a cross-origin page cannot frame the application. |
| **T5** | Deployment verification (PRD-2 and private cloud) | The T2 matrix, plus HSTS, run against a deployed environment. Part of the deployment checklist. |

T1 and T3 run in the normal CI. T2 and T4 need built images and run in the integration job.

## 4. Work package, model and estimates

| Package | Content | Model | Best / expected / worst |
|---|---|---|---|
| HDR-1 | Includes for both front ends; nonce injection and the Radix and `get-nonce` wiring; API and BFF header changes; the upload size limit; the header-test overlay; T1, T2, T3, T4 | Sonnet High: configuration and test work with a precise specification (the nonce wiring is reviewed in HDR-R) | 3 / 4.5 / 7 h |
| HDR-R | Review of the header matrix, CSP and error paths; confirmation of browser results | Opus High, short | 0.5 / 1 / 1.5 h |

**Total:** 3.5 / 5.5 / 8.5 h of work, sequential (the review follows the implementation). Recent calibration suggests
the expected figure is conservative.

**Acceptance criteria:**
- T1–T4 pass in CI.
- The T2 matrix shows every required header exactly once on every route class.
- T4 shows zero CSP violations in three browser engines.
- No functional regression in the existing Playwright suites. Dialogues, selects and menus keep scroll locking under the
  enforced CSP.
- The owner visually confirms the application in the running stack (§4Z rule 6).

## 5. Owner decisions

| Id | Question | Options | Recommendation |
|---|---|---|---|
| OD-HDR-1 | How to start enforcing the CSP | **A.** Enforce once T4 passes. **B.** A report-only period first; needs a report endpoint (new scope) | **A.** The policy is already approved and T4 covers every route |
| OD-HDR-2 | Where HSTS is set | **A.** At the TLS-terminating edge (Container Apps ingress, customer reverse proxy), verified by T5. **B.** In the application, when the forwarded scheme is trusted HTTPS | **A.** For Azure, with B available for private-cloud deployments whose proxy cannot set it |
| OD-HDR-3 | Additional headers now | Add `Permissions-Policy` (camera, microphone, geolocation, payment disabled) and COOP to the business front end now, or later | Now. Low risk, and the same test matrix covers them |
| OD-HDR-4 | Inline styles created by Radix UI | **A.** Per-response nonces (§2.1). **B.** `'unsafe-inline'` for `style-src-elem` only, accepted as a risk | **A.** It keeps the approved policy's strength. B weakens it for styles only and is simpler |
| OD-HDR-5 | Include the pre-existing upload size defect (§1.2) | Fix it in HDR-1 (same file, T2 covers it), or separately | Include it in HDR-1. Confirm it first in the T2 overlay, since it is inferred |

## 6. Review

One independent read-only AI review checked this plan against the configuration and code (C-251 review, with BL-DOCSEC-01).
- **Confirmed:** the route-by-route claims of §1.1 match nginx `add_header` inheritance, including `always`, 404 and 502.
- **Added from its findings:**
  - the Radix inline-style conflict and the nonce design (§2.1, OD-HDR-4);
  - the corrected exception-path detail (`OnStarting` only);
  - the duplicated headers and the single-source proxy design;
  - the 404 asset caching;
  - the header-test overlay for T2;
  - the 413/414/431 error paths;
  - the upload size defect (§1.2, OD-HDR-5).
- **Targeted re-review of the corrections** (same day): the nonce design was found workable; one new Material defect was found and
  fixed: a single include with `proxy_hide_header` would have given API responses and downloads the document CSP instead of
  `default-src 'none'`. Now two includes per image (§2.1). Also fixed: T2 sends Kestrel 413/431 directly to the API container, T3 no
  longer claims a 413 case, the nginx body limit is at least Kestrel's, `get-nonce` is pinned as a direct dependency, the
  `OnStarting` limits are stated, and the asset 404 gets an explicit `no-store`.
- **Second check of those corrections:** one further Material defect, fixed: `/health/` is proxied but declares no `add_header`, so it
  would have carried both CSPs; every `proxy_pass` location now takes the proxied include, and T1 keys on `proxy_pass` and named
  locations. Minor fixes: a single `Cache-Control` source on proxied routes, the pre-location 400/414 exemption, and the nginx body
  limit set equal to Kestrel's.

This is an AI review, not an independent human security assessment.

## 7. Relationship to other items

- **BL-DOCSEC-01:** its Sealed worker needs a worker-specific CSP containing `'wasm-unsafe-eval'` on one exact file (proposal §7.1).
  That location is added **after** this item, and T1/T2 then cover it. Protected documents do not depend on this item.
- **PB-14 / C19:** independent. T4 also guards future pages.
- **CLAUDE.md §4C.7** ("strict CORS, CSP, XSS-safe rendering"): this item delivers the CSP that section requires. No `CLAUDE.md`
  change is needed.
