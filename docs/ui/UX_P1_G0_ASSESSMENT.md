# UX modernization P1: lane L5 delivery record and G0 deficiency assessment

Status: lane L5 of P1 (application frame, notifications, G0 assessment) implemented on branch `ux/p1-shell`, based on `origin/main` `20368d8d` (the merged P0 foundation). Not merged, no pull request. The G0 assessment is **assessment only**: no page other than the shell and Notifications was changed. The owner reviews section 5 before any other page is modified.

Authoritative references: `docs/ui/UX_MODERNIZATION_P0_RECORD.md`, and the approved proposal on `docs/ux-modernization-proposal` at `15d3792e` (`03-visual-design-standard.md`, `04-requirements.md` A5, B1, B3, G0 to G8, `07-implementation-plan.md`).

## 1. Delivered in this lane

| Item | Requirement | Change |
|---|---|---|
| App shell | B1 | `apps/web/src/app/AppShellLayout.tsx`, tokens only: hairline bottom rule on the header and the compact bar, `text-control` for the navigation, Notifications link and account labels, `hover:bg-hover`, `text-help` for the unread count and menu labels, `text-section` for the organization name and the session-expiry dialogue title, `shadow-menu` elevation on the pinned compact bar. Unchanged: the seven navigation links and their capability gating, the Menu overflow, the logo slot and branding, the skip link, the compact-header logic, the measured link fit, the unread badge, the empty `ToastProvider` Notifications status region. |
| Notifications page | B3 | `features/support/pages/NotificationsPage.tsx`: the notification list is a `RowList`; the five task groups and the notification group are `Section`s (the grouping-only `Card`s are gone); body text uses the type roles. Unread badge, mark as read, dismiss, paging, empty and error states and every link are unchanged. There is no bell menu in this product (the header holds a text link with a count), so B3 applies to the page only. No new functionality; BL-MSG-01 is not touched. |
| Not done by design | G7 | `Toast` is not adopted anywhere (gated on the manual NVDA pass); no `StatusMessage` or banner was removed. |

Shared components (`packages/ui`, `packages/design-tokens`) were not changed. No shared-component need was found for these two tasks.

## 2. Verification of the delivered change

| Check | Result |
|---|---|
| `npx vitest run apps/web/src/app apps/web/src/features/support` | 15 files, 93 tests passed (two assertions in `AppShellLayout.test.tsx` moved from the class `text-lg` to `text-section`) |
| `npm run typecheck` | exit 0, all workspaces |
| `npx eslint .` | 0 errors; 860 warnings, all `enterpriseforms/shared-component-standard` (874 at P0; the shell and Notifications removed their own) |
| `npm run build` | exit 0 |
| `scripts/ci/check_canadian_spelling.py` | passed (this document is registered in `scripts/ci/canadian-spelling.json`) |
| axe (wcag2a, 2aa, 21a, 21aa, 22aa) on `/app/notifications` and `/app/forms` at 320, 768 and 1440 px, light and dark | 0 violations in all 12 combinations; no horizontal scroll (script `_axe.mjs`, run against the changed build) |

Before-and-after screenshots (shell and Notifications, 320, 768 and 1440 px, light and dark, English and French): 24 pairs in `C:/t/ux-p1-evidence/shell/before` (main build on :8291) and `.../after` (the changed build served by Vite on :5391 against the same API). Named `<page>-<width>-<theme>-<lang>.png`. French was produced by setting the throw-away test persona's language to "browser settings" with a `fr-CA` browser locale, then restoring "organization default".

Not verified: forced-colours rendering of the shell (unchanged structure, no change to the forced-colours rules) and NVDA / VoiceOver (not available; not claimed).

## 3. Method of the G0 assessment

- Every candidate page was opened as the seeded owner persona (and, for the security pages, as the seeded System Administrator persona) on the baseline stack `docsux-accept` (web :8291, API :5481, built from main `f3b48712`, i.e. before P0 merged, so token-level visuals differ from current main; lint counts are measured on `20368d8d`). Full-page screenshots at 1440 and 390 px: `C:/t/ux-p1-evidence/g0/shots` (owner) and `.../shots-sam` (System Administrator); contact sheets in `.../sheets` and `.../sheets-sam`. The 390 px captures show no horizontal scroll on any page.
- Shared-component ESLint warnings per feature and per file come from `npx eslint . -f json` (`g0/eslint.json`, `eslint-by-area.json`, `eslint-by-file.json`). A DOM probe (`g0/dom-primary.txt`) counted primary buttons per view and bordered panels per page. Lint counts are a lower bound (P0 record, section 5.2).
- The standard is `03-visual-design-standard.md`; "Significant" means the page's structure itself departs from it (grouping and nested cards, several primary actions, permanent explanatory banners, ad hoc step navigation), "Minor" means a targeted fix keeps the layout (one `Card` to `Section`, `Link`+`Button` to `LinkButton`, type roles, one banner to a `Disclosure`).
- Not captured (stated, not assumed): the Platform Console (the isolated test stack serves no console at the port that was tried; assessed from code and lint only), the Audit Explorer and the Security command timeline (they need the Security Auditor capability, which no seeded persona holds; assessed from code only), the organization setup page, and record sub-pages that need data.

Per-feature shared-component warnings after this lane (before in brackets, from P0): form-designer 155, platform-console pages 138, imports 94, organizations 83, form-records 70, sharing 44, security-operations 43, support 39 (50), exports 36, jobs 35, documents 28, audit 15, search 13, identity 12, `form-catalog` 11, organization-offboarding 11, user-preferences 11, related-forms 8, teams 7, dashboard 4, platform-console app 3. Forms: `text-sm` / `text-xs` utilities account for roughly two thirds, ungrouped `Card` for about a quarter, `Link`+`Button` nesting 54, raw `<details>` 12, raw hex 4.

## 4. Summary by class

Counts are table rows in section 5 (row 27 is two pages, row 36 is thirteen Platform Console pages, row 42 is two pages); the table is authoritative.

| Class | Rows | Count |
|---|---|---|
| Already compliant (preserve) | 1, 2, 25, 26, 31, 32 (rows 1 and 2 are the owner's references) | 6 |
| Minor deficiencies (targeted) | 4 to 8, 10, 12 to 15, 17, 18, 20, 22 to 24, 27 to 30, 33, 34 | 22 |
| Significant deficiencies (modernization required) | 3, 9, 11, 16, 19, 21, 36 | 7 |
| Deferred (another work package or needs authorization) | 35, 37 to 43 | 8 |
| Delivered in this lane | 44 | 1 |
| Total rows | | 44 |

## 5. Assessment table

Estimates: S under half a session, M about one, L two or more (one session is one working day of agent time, as in `07-implementation-plan.md`). "Phase" is the owning phase of the approved plan. All screenshots are `<name>-1440.png` and `<name>-390.png` under `g0/shots` (owner) or `g0/shots-sam`.

| # | Page and route | Class | Key deficiencies (evidence) | Proposed change | Phase | Est. |
|---|---|---|---|---|---|---|
| 1 | Countries and the catalogue sections `/app/organization/catalogs/*` (`org-catalogs-countries`) | Already compliant (reference) | Owner-designated reference (BL-UX-02) | Preserve | none | none |
| 2 | Documents section of the record (PR #141) | Already compliant (reference) | Owner-designated reference | Preserve | none | none |
| 3 | Organization overview `/app/organization` (`org-overview`) | Significant | Seven bordered grouping cards in a grid holding read-only key-values (probe: 7 panels); 16 `text-sm` / `text-xs`; one `Link`+`Button`; six "Open ..." links per card | `Section` + `KeyValueList` on the open frame, hairlines instead of cards; keep side navigation | P1 (G1) | M |
| 4 | Regional settings `/app/organization/regional` | Minor | One form card plus a preview card (allowed: form), 8 `text-` utilities, a persistent "not yet saved" notice (state, acceptable) | Type roles; the preview as `Section` | P1 (G1) | S |
| 5 | Language `/app/organization/language` | Minor | One form card, a long permanent paragraph under the options | Help text to `InfoPopover`; type roles | P1 (G1) | S |
| 6 | Text size `/app/organization/text-size` | Minor | One form card; the disabled grey Save has a visible reason | Type roles only | P1 (G1) | S |
| 7 | Branding `/app/organization/branding` | Minor | Two form cards; hex strings are input values, not styling | Type roles; check contrast panel as `Section` | P1 (G1) | S |
| 8 | Data protection `/app/organization/data-protection` | Minor | Two stacked form cards, each with its own primary Save (A5: two primaries in one view); 8 `text-` utilities | Second Save to secondary or one Save per view; `Section` headings | P1 (G1, A5) | S |
| 9 | Retention and legal holds `/app/organization/security/retention` | Significant | Seven repeated bordered cards each with a checkbox and a primary Save (A5: seven primaries; probe) ; 14 warnings | One `Section` per period inside a single form with one Save, or a `RowList` of periods with row Save as secondary | P1 (G1, A5) | M |
| 10 | Security Administrators `/app/organization/security-administrators` | Minor | Table in a card with a sidebar; one primary (correct) | Type roles; `Card` to `Section` | P1 (G1) | S |
| 11 | People `/app/organization/users` | Significant | 8 panels, 5 nested (probe); two filter groups plus tables each in a card; custom "Showing 1 to 5" pager; 15 `text-` utilities | `FilterBar`, `RowList` or `DataTable`, shared `Pager`; proposals and requests as `Section`s | P1 (G1), uses P0 `FilterBar`/`Pager` | L |
| 12 | Teams `/app/organization/teams` | Minor | Table in a card, a source note as permanent text | Note to `Disclosure`; type roles | P1 (G1) | S |
| 13 | Passphrase recovery `/app/organization/passphrase-recovery` | Minor | Table in a card, empty row | `EmptyState`; type roles | P1 (G1) | S |
| 14 | Search approvals `/app/organization/search-approvals` | Minor | A persistent informational banner that asks for no action (G7) | Replace by the standard "not available to your role" empty state | P1 (G1, G7) | S |
| 15 | Organization offboarding `/app/organization/offboarding` (PR #139 landed) | Minor | Two stacked cards; the primary is a danger-toned "Request offboarding"; 11 warnings | `Section`s; keep the confirmation pattern; no change of workflow | P1 (G1) | S |
| 16 | Records list `/app/records` | Significant | Three primary actions in one view (New record, Search, Search all forms; probe); two side-by-side explanatory cards with permanent paragraphs; filters, sort and rows-per-page in a card (no `FilterBar`); `Link`+`Button` 3; 14 warnings | `FilterBar` + `RowList` or `DataTable` + `Pager`; one primary (New record); explanations to `Disclosure`/`InfoPopover`; advanced search behind a disclosure | P5 (G3) | L |
| 17 | Forms catalogue `/app/forms` | Minor | A primary "New record" on every row plus the primary "New form" (A5); 3 `Link`+`Button`; table inside a card | Row action to secondary; `LinkButton`; `Section` | P1 (A5) | S |
| 18 | New form `/app/forms/new` | Minor | One form card; the persona checkbox list is long | Type roles; no layout change | P1 | S |
| 19 | Import Centre `/app/imports/new` | Significant | Steps are a text line ("1. File and form 2. Map ...") instead of `Stepper`; three stacked cards with long permanent notices; 22 + 20 + 18 + 13 warnings across the step components; 6 `Link`+`Button` | `Stepper`, `DataTable` for mapping, notices to `Disclosure`; keep the dry-run and approval flow | P5 (G4) | L |
| 20 | Import operations `/app/imports/operations` | Minor | Three tables in cards with permanent explanatory banners ("What a release does", "About rotation"); admin only | Banners to `Disclosure`; `Section` | P5 (G4) | M |
| 21 | New export `/app/exports/new` | Significant | Six stacked bordered cards, long radio descriptions inline; 19 warnings; one `Link`+`Button` | Sections on an open frame; descriptions to help text; `Stepper` if the flow is stepwise | P5 (G4) | M |
| 22 | Data-governance approvals `/app/exports/governance` | Minor | Two cards, one primary (correct); 11 warnings | `Section`; type roles | P5 (G4) | S |
| 23 | My jobs `/app/jobs` | Minor | Three section cards, dashed empty boxes, 5 `Link`+`Button`; 35 warnings in the job cards | `Section` + `RowList`; `LinkButton`; existing job components kept | P5 (G4) | M |
| 24 | Upload Centre `/app/uploads` | Minor | Two cards, a table, a permanent "About resumption" banner | Banner to `Disclosure`; `Section` | P5 (G4) | S |
| 25 | My access `/app/me/access` | Already compliant | One table, no cards; 1 warning | Preserve | none | none |
| 26 | My profile `/app/user` | Already compliant | One form card (form variant is allowed) | Preserve; type role only if touched | none | none |
| 27 | User regional settings and Language `/app/user/regional`, `/app/user/language` | Minor | Form card plus preview card, same pattern as 4 and 5 | As 4 and 5, in the same change | P1 (G1) | S |
| 28 | Access requests `/app/access-requests` | Minor | Three stacked cards each with its own Refresh and a dashed empty box | `Section`s; `EmptyState` | P5 (G2) | S |
| 29 | Welcome `/app/welcome` | Minor | Five numbered cards; one primary (correct) | `Section` + `LinkButton` | P5 | S |
| 30 | Help Centre `/app/help` | Minor | 17 bordered boxes of article lists, 45 `text-` utilities (static content, no actions) | `Section` + `RowList`; type roles | P5 | M |
| 31 | Security home `/app/security` (System Administrator) | Already compliant (preserve) | Owner-accepted pattern: independent sections, per-section Refresh; 13 nested tiles are stat tiles; the permanent "What this page shows" banner is the D9 candidate | Preserve; the lint sweep removes mechanical warnings without a visual change | P5 (lint only) | S |
| 32 | Authority trust health `/app/security/authority` | Already compliant (preserve) | Same family as 31 | Preserve | P5 (lint only) | S |
| 33 | Security incidents `/app/security/incidents` | Minor | Filter row and table are standard; a permanent "What this list can and cannot tell you" banner | Banner to `Disclosure` | P5 | S |
| 34 | Job and queue operations `/app/security/operations` | Minor | Three cards side by side plus stacked cards (same family as 31, less aligned) | `Section`s | P5 | S |
| 35 | Sign-in `/login` (G6) | Deferred (needs authorization) | The production state is only a warning ("not configured"): the OIDC "Continue with your organization" flow is not in this build; the development persona list shows twelve primary buttons | Frame and single primary require the production sign-in path; the dev-only persona list is not the target | owner decision | none |
| 36 | Platform Console, 13 pages (G5) | Significant | Every page has a hand-rolled h1 (`text-2xl`), no `PageHeader`; 138 warnings (48 grouping `Card`s, 85 `text-` utilities); 4 raw hex colours in banners (`App.tsx`, `DecisionParts.tsx`); not captured visually | `PageHeader`, `Section`, shared tables and filters, tokens for the status banners | P1 (G5) | L |
| 37 | Dashboard `/app/dashboard` | Deferred (lane L7) | Owned by the Dashboard lane | None here | P1 (B2) | none |
| 38 | Record page and edit `/app/records/$id` | Deferred (P2) | Two primaries (Submit, Edit) at 1440; 70 warnings | Owned by C1 to C12 | P2 | none |
| 39 | Form Designer and translations | Deferred (P4) | 155 warnings; the largest surface | Owned by E and F | P4 | none |
| 40 | Sharing pages and the record sharing panel | Deferred (P5, G2) | 44 warnings; SidePanel flow | Owned by G2 | P5 | none |
| 41 | My activity `/app/activity` | Deferred (P3, D1) | A 25-row list with about 150 small-text utilities | The shared ActivityLog component owns it | P3 | none |
| 42 | Audit Explorer and Security command timeline | Deferred (P3, D1; not captured) | Need the Security Auditor capability; 15 audit-feature warnings (10 `Card`) | The owner direction preserves them where already aligned; revisit with D1 | P3 | none |
| 43 | Organization setup `/app/organization/setup` | Deferred (not captured) | 3 warnings; first-run wizard | Assess with the first-run flows | P1 or P5 | S |
| 44 | Notifications `/app/notifications` and the shell | Delivered | Section 1 | none | P1 | done |


## 6. Cross-cutting findings

- **A5, one primary per view.** Multiple primaries: Records list (3), Retention (7), Data protection (2), Forms catalogue (one per row plus New form), Record page (2, P2). `Link` containing `Button`: 54 in the code base (forms 3, jobs 5, imports 6, form-records 21, related-forms 6, support 6, `form-catalog` 5, exports 2, organizations 2); the shared `LinkButton` removes it without a visual change.
- **G7 banners.** 69 `StatusMessage tone="success"` uses (organizations 19, sharing 8, form-designer 7, form-records 5, imports 4, identity 4); about 115 files use `StatusMessage`. Candidates for `Toast` once the NVDA pass is recorded: post-action success messages. Permanent explanatory banners ("What this page shows", "About resumption", "What a release does") should be `Disclosure`s regardless of Toast.
- **G8.** No native `<select>`/`<textarea>` regressions were found (ESLint already forbids them); the open items are the same type-role and `Card` warnings. 12 raw `<details>` remain.
- **Page frame.** Every assessed page has exactly one h1 through `PageHeader`; they still use the legacy `PageHeader` classes (P0 decision 4), so the title role switch happens page by page in the phase that migrates it.

## 7. Recommendation for owner approval

P1 pages that need changes, in order of value and risk (all frontend-only, each reviewable as its own change with before and after screenshots):

1. **Organization Settings (G1), approve rows 3, 9, 11, 14 first** (Overview, Retention, People, Search approvals notice), then the Minor form pages (4 to 8, 10, 12, 13, 15, 27) as one small mechanical change. Estimate 3 sessions together; People is the largest.
2. **A5 fixes (rows 8, 17):** Forms catalogue row actions, Data protection Save, `LinkButton` on the P1 pages only. About 0.5 session.
3. **Platform Console (G5, row 36):** `PageHeader` on the 13 pages and token-based status banners; about 2 sessions; needs a console visual pass before and after (not captured here).
4. **Decision needed: G6 sign-in (row 35).** The production path does not exist in this build; recommend deferring until the Entra path is authorized.
5. **Defer to P5:** Records list, Import and Export Centres, Jobs, Upload Centre, Help, Welcome, access requests, the Security operations family (rows 16, 19 to 24, 28 to 30, 33, 34). Do not touch the Security home and Authority trust health pages beyond the lint sweep.

Do not propose, and this lane did not touch: Countries and the catalogue sections, the Documents section, the Dashboard, the record and designer pages.

## 8. Open risks and limits

- The assessment is from screenshots of the main baseline plus code and lint; the Platform Console, the Audit Explorer and the Security command timeline were not seen in a browser.
- Lint counts are a lower bound (known gaps of the warning-mode checks, P0 record section 5.2).
- Forced-colours rendering and screen-reader behaviour of the changed shell were not exercised in a browser or with NVDA; axe and the unit tests pass.
- The language of the French screenshots depends on the test persona's preference being switched and restored on the throw-away baseline stack; the stack's owner persona was restored to "organization default".

## Addendum after independent review

Routes not in the table above, to be classified in the next G0 pass: `/app/organization/catalogs/dependencies` and its sections (same family as Countries: reference, preserve), `/organization/teams/$teamId`, `/user/text-size`, `/unavailable`, `/conflict`, `/no-permission`, `/forms/$id` (details, new record, translations), and the record new, version, compare, sharing, ownership and related-form pages (covered implicitly by the Record page and Sharing rows). The Security home row says preserve; its banner is a candidate for the D9/G7 pass only.
