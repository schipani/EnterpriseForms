# UX P1 lane L7: Dashboard functional inventory (requirement R10)

Baseline: `main` 20368d8d (merged P0). Round 1 and 2 (commits 08a736a5, a523167a): presentation only, in `src/frontend/apps/web/src/features/dashboard`. Round 3 (owner decisions 2026-12-12, sections 1 to 9 below the original inventory): shared-component promotion to `packages/ui`, per-widget refresh controls (new functionality), responsive fixes, verification and the mockup comparison. Status column: **kept** means present and unchanged in behaviour after the redesign. Verification codes: U = `DashboardPage.test.tsx` / `DashboardPageFrench.test.tsx` (Vitest), E = Playwright `e2e/dashboard.spec.ts`, `e2e/dashboard-charts.spec.ts`, S = before/after screenshots in `C:/t/ux-p1-evidence/dashboard/`.

## Page frame

| Item | Detail | Status | Verified |
| --- | --- | --- | --- |
| Header | One h1 "Welcome, {name}" through `PageHeader`; lead with organization and long date | kept | U, E, S |
| Period selector | `Select` "Period" (7/30/90 days) with help text; drives KPI counts, record and upload charts and the "Your activity" count | kept | U, E, S |
| Welcome guide card | `WelcomeDashboardCard` (support feature, not owned by this lane) | kept, untouched | S |

## KPI strip (was seven KPI cards; now one open strip, the shared `KpiStrip` since round 3)

Each cell keeps its own failed state (one failing source never blanks the others); while any source loads, the strip has one polite `role="status"` ("Loading summary") with `aria-busy`, and the per-cell placeholders are decorative, so first paint has one live region, not seven. The same seven metrics show for every role (owner, designer, clerk, reader, security): the code does not gate any cell by capability and the before/after screenshots of all five personas confirm it; what differs per role is the data, not the metric set. Data sources: `recordStatistics`, `uploadStatistics`, `forms` (pageSize 1, create access, published), `activity` (pageSize 1, from period start).

| Metric | Source | Detail line | Status | Verified |
| --- | --- | --- | --- | --- |
| Accessible records | record statistics | "Top-level records" or archived count | kept | U, E, S |
| Draft | record statistics | none | kept | U, E |
| Submitted | record statistics | none | kept | U, E |
| Permitted forms | forms total | "Published, you can create records" | kept | U, E |
| Your activity | activity total | period label | kept | E |
| Uploads | upload statistics | period label | kept | E |
| Failed uploads | upload statistics | period label | kept | U, E |

## Charts (shared `DonutChart` / `ColumnChart`, unchanged; headings now open, not cards; the shared `ChartPanel` frame since round 3)

| Widget | Behaviour kept | Verified |
| --- | --- | --- |
| Records by status | donut, legend with counts and percentages, "Other" slice only when present, unavailable-records note | U, E, S |
| Record activity | stacked-free column chart, created and submitted series, shared axis (labels under their own data points, B4), tooltip, "Show data table" disclosure | E (dashboard-charts), S |
| Upload activity (chart) | stacked columns by outcome, shared axis, table disclosure | E, S |
| Per-chart loading and error | skeleton while pending; `ErrorPanel` with retry on failure | U |
| Scope statement | `DASHBOARD_RECORD_SCOPE` sentence, English fallback marked `lang="en"` | S |

## Data sections (`DashboardSection`; was `Card`, now `Section` with hairline separation)

Every section: server paging of 15 rows, opaque cursor reset to page 1 on any filter change, cursor-restart on `CURSOR_INVALID` / `CURSOR_SCOPE_MISMATCH` / `LIST_CHANGED`, debounced search, "Clear filters", `Pager`, own loading and error with retry, region named by its title, link to the full page.

| Section | Gate | Filters | Link | Status | Verified |
| --- | --- | --- | --- | --- | --- |
| My records | capability `records.discover` | record reference or ID, status, form | Advanced search in My Records | kept | U, E, S |
| Upload activity | all roles | file name, status, from, to | Upload Centre | kept | U, E, S |
| Recent personal activity | all roles | type, outcome, from, to | My activity | kept | U, S |
| Permitted forms | all roles | form name, access, status | All forms | kept | U, S |

## Role variants (gates unchanged)

| Variant | Persona (dev stack) | What shows | Verified |
| --- | --- | --- | --- |
| No `records.discover` | reader (no grants) | no My records section | U (capability mock), S |
| `records.discover` | owner, designer, clerk | all four sections | U, E, S |
| `security.summary.view` | owner (Organization Owner) | `SecuritySummarySection` (security-operations feature, not owned by this lane) | S |
| `security.administer` | security | `SecurityMonitoringSection` (security-operations feature) | U, E, S |

## Accessibility structure changes

* KPI loading: one `role="status"` for the strip (previously one per tile through `KpiTile`); failed cells show "Unavailable" text.
* Chart and list loading use the shared `Skeleton`, which is `role="status"` with an accessible label (was `LoadingBlock`, also a status).
* Shared `Section` adds a group "{title} actions" / « Actions de la section {title} » (`ui.section.actions`) around each section's full-page link, which did not exist before.
* Review fixes (PR #150): the "Records by status" and "Record activity" chart panels are now `region` landmarks (the upload chart stays a plain section because the upload list already owns the name "Upload activity"); the KPI strip is linked to its scope statement ("Counts cover every top-level record you can discover…") with `aria-describedby`. Region names stay unique: Summary, Records by status, Record activity, My records, Upload activity, Recent personal activity, Permitted forms.
* Section heading ids changed from `{id}-title` to `{id}-heading` (generated by `Section`); nothing else references them.

## Refresh and interaction notes

* Round 1 and 2: the Dashboard had **no per-section Refresh buttons** (asserted by a unit test and an E2E test). Reported for the lead's decision.
* Round 3: the owner approved **per-widget refresh controls** (2026-12-12) as new functionality; see section 2 below. "Refresh all" and "New record" in mockup 01 still do not exist and were not added (the owner approved per-widget controls only).
* The Security summary section keeps its own Refresh button (security-operations feature).

## Out of scope and untouched

`WelcomeDashboardCard`, `SecurityMonitoringSection`, `SecuritySummarySection` (other features, still cards), AppShellLayout, router, `packages/ui`, `packages/design-tokens`.

## Deliberate deviations (round 1 and 2; resolved in round 3)

* The local `KpiStrip`, the local `ChartPanel` heading and the hairline wrapper in `DashboardSection` existed instead of shared components because the P0 component contracts were frozen and this lane could not edit `packages/ui`. Round 3 promoted `KpiStrip` and `ChartPanel` (section 1 below); the hairline wrapper in `DashboardSection` stays local (it is one `border-t` above a shared `Section` with `rule={false}`, not a component).
* The KPI placeholder bar is a locally styled decorative span (not `Skeleton`) so that the strip has a single live region; the promoted component keeps this.

---

# Round 3 (owner decisions 2026-12-12)

Branch `ux/p1-dashboard`, draft PR #150 (do not merge), based on `origin/main` 20368d8d. Vite for the after state: port 5392 against the docsux-accept API :5481; baseline (before): port 5391, `origin/main` source, same API.

## 1. Requirements

| Kind | Requirement | Where it is satisfied | Verified |
| --- | --- | --- | --- |
| PRESERVED | Seven metrics (Accessible records, Draft, Submitted, Permitted forms, Your activity, Uploads, Failed uploads) from `recordStatistics`, `uploadStatistics`, `forms` (pageSize 1) and `activity` (pageSize 1); per-cell loading and failed states; one polite status | `DashboardAnalytics` → shared `KpiStrip` | U, E, S |
| PRESERVED | Period selector drives KPI counts, record and upload charts and the activity count; filter and period changes refetch as before; no polling | `DashboardPage`, `DashboardAnalytics` | U, E |
| PRESERVED | Three charts (`DonutChart`, `ColumnChart`), legends, keyboard reading, tooltip, "Show data table" disclosure, scope statement, unavailable-records note | `DashboardAnalytics` → shared `ChartPanel` around the unchanged charts | U, E (dashboard, dashboard-charts), S |
| PRESERVED | Four list sections: 15 rows, opaque cursors, restart on `CURSOR_INVALID` / `CURSOR_SCOPE_MISMATCH` / `LIST_CHANGED`, debounced search, Clear filters, `Pager`, own loading and error with retry, region named by title, full-page link | `DashboardSection`, `DashboardSections` | U, E, S |
| PRESERVED | Role variants and gates: `records.discover` for My records; `security.administer` → `SecurityMonitoringSection`; `security.summary.view` → `SecuritySummarySection`; `forms.design` for the Design filter; the server decides what a session sees | `DashboardPage`, `FormsSection` | U, E, S |
| PRESERVED | Navigation links (Advanced search in My Records, Upload Centre, My activity, All forms, New record / Design per form, record links) | `DashboardSection`, `DashboardSections` | U, E |
| PRESERVED | Accessibility structure: one h1, h2 per widget, chart accessibility (group with summary, legend list, table alternative), section `search` landmarks, `aria-busy` on busy bodies | shared `Section`, `ChartPanel`, `KpiStrip`, charts | U, E (axe), axe script |
| PRESERVED | Responsive layouts: one column on a phone, two-column section grid from `xl`, no horizontal overflow at 320/640/768/1440 | `DashboardPage`, `DashboardAnalytics` | E, S |
| PRESERVED | French catalogue parity for every dashboard string; form names bidi-isolated; audit descriptions marked `lang="en"` | `i18n/en.ts`, `fr.ts` | U (French test) |
| NEWLY APPROVED | Per-widget refresh controls (owner decision 2026-12-12): one icon-only button per dashboard-owned widget, refetching only that widget's queries, `aria-disabled` (still focusable) while fetching, keyboard operable, `aria-busy` on the widget; no page-wide refresh | `WidgetRefreshButton`, `DashboardAnalytics`, `DashboardSection` | U, E, S |
| NEWLY APPROVED | `KpiStrip` and `ChartPanel` promoted to `packages/ui` with generic contracts, tests and gallery examples | `packages/ui/src/KpiStrip.tsx`, `ChartPanel.tsx`, `GalleryPage.tsx` | U (packages/ui), gallery |
| NEWLY APPROVED | Balanced KPI rows at 320 and 768 px (2 + 2 + 2 + 1 full-width; 4 + 3 shared) | `kpiStripLayout` | U, S |

## 2. Per-widget refresh controls (new functionality)

| Widget | Control name (en / fr) | Refetches | Notes |
| --- | --- | --- | --- |
| KPI strip | Refresh Summary / Actualiser Résumé | `record-statistics`, `upload-statistics`, `forms-total`, `activity-total` | Placed in the strip's actions row (the strip has no visible heading, so the control sits right-aligned above the hairline); busy while any of the four fetches |
| Records by status | Refresh Records by status chart / Actualiser le graphique Fiches par état | `record-statistics` | Shares one cache entry with the strip's record cells and the Record activity chart: refreshing any of the three sends one request and, for its duration, marks the sibling refresh controls `aria-disabled` and the sibling panels `aria-busy` (by design: one query, one fetch) |
| Record activity | Refresh Record activity chart / Actualiser le graphique Activité des fiches | `record-statistics` | Same shared query as above |
| Upload activity (chart) | Refresh Upload activity chart / Actualiser le graphique Activité de téléversement | `upload-statistics` | Shares the query with the strip's upload cells |
| My records | Refresh My records / Actualiser Mes fiches | `records` list (current filters and page) | `aria-disabled` while the lookup text is invalid (the query is disabled then), so the control is not a silent no-op (review m2) |
| Upload activity (list) | Refresh Upload activity / Actualiser Activité de téléversement | `uploads` list | |
| Recent personal activity | Refresh Recent personal activity / Actualiser Activité personnelle récente | `activity` list | |
| Permitted forms | Refresh Permitted forms / Actualiser Formulaires autorisés | `forms` list | |

Behaviour: `IconButton` (`size="sm"`, `ActionIcons.refresh`) in the widget's existing actions group (`Section` / `ChartPanel` / `KpiStrip` `actions`), before the full-page link as in mockup 01; `aria-disabled` (not native `disabled`, so keyboard focus survives the fetch, WCAG 2.4.3; review M1) and `aria-busy` while `isFetching`, click ignored meanwhile (no duplicate request); the icon spins under `motion-safe` only; the widget body carries `aria-busy` (`DashboardSection` and `ChartPanel` `busy`); errors keep the existing `ErrorPanel` with its own retry; a refresh is a refetch, so authorization and visibility are unchanged (the server decides; query keys stay scoped as before). No "Refresh all" header action was added: the owner approved per-widget controls only (deviation from mockup 01's header). No polling was introduced. The Welcome guide (support feature) and the Security summary / monitoring sections (security-operations feature) are not dashboard-owned and were not given new controls (section 7); the Security summary keeps its own labelled Refresh button.

Tests changed from prohibition to positive assertions: `DashboardPage.test.tsx` (every widget has exactly one control, placed in its actions group; refreshing Upload activity sends one `dashboard.uploads` call and no other endpoint call, the control is `aria-disabled` but not `disabled` during the fetch, keeps focus across it and a second click is ignored; the strip's control refetches exactly its four endpoints and a chart its one; "Refresh My records" is `aria-disabled` while the lookup text is invalid and the record chart regions and the strip's accessible description are present), `DashboardPageFrench.test.tsx` (French names, eight controls), `e2e/dashboard.spec.ts` (each name has count 1, the eight dashboard-owned controls total eight while the security-operations Refresh is excluded, no "refresh all", a keyboard-activated refresh of Permitted forms sends requests to `/api/v1/dashboard/forms?…pageSize=15` only, which distinguishes the list from the strip's forms total at `pageSize=1`, and the control keeps focus; each of the four list regions shows exactly one pager or one exact empty-state notice). The header comments of `DashboardPage.tsx`, the unit test and the spec no longer state that there are no refresh buttons.

## 3. Shared-component promotion record

| Item | Result |
| --- | --- |
| `packages/ui/src/KpiStrip.tsx` | New export `KpiStrip`, `kpiStripLayout`, types `KpiStripItem`, `KpiStripProps`; contract in `UX_MODERNIZATION_P0_RECORD.md` section 11.1 |
| `packages/ui/src/ChartPanel.tsx` | New export `ChartPanel`, `ChartPanelProps`; contract in section 11.2 |
| Catalogue | `ui.kpi.loadingAll` (en, fr) in `packages/i18n/src/catalogs/ui/`, the Group A approach that `Pager` / `EmptyState` / `DataTable` use (`uiText.useText()`); `ui.kpi.unavailable` reused |
| Tests | `KpiStrip.test.tsx` (5 tests: region and values, single status and no zero, actions/error/empty slots, seven-metric layout, other counts), `ChartPanel.test.tsx` (3 tests: heading/summary/actions/not a landmark, level-3 region, loading/error/busy) |
| Gallery | New section "KPI strip and chart panel (P1 extensions)" with a Ready / Loading / Failed toggle, a seven-metric strip with a refresh control, a four-metric strip, an empty strip, a panel with an error node and a level-3 region panel; synthetic data only. The gallery Playwright matrix (`playwright.gallery.config.ts`) was not run by this lane (the rules limit lane A to `dashboard.spec`); the reviewer ran it on port 5198: 48 passed |
| Dashboard | `DashboardAnalytics` imports `KpiStrip` and `ChartPanel` from `@enterpriseforms/ui`; the local `components/KpiStrip.tsx` and the local `ChartPanel` function are deleted; the Dashboard reads the shared loading and unavailable defaults (the local keys `dashboard.analytics.kpiLoadingAll` / `kpiUnavailable` existed only within this branch before the promotion, never on `main`) |
| Existing contracts | None changed. `KpiTile` (used by security-operations and catalogue pages) is untouched |

## 4. Responsive fixes

* KPI strip at 320 px (2 columns): seven metrics render 2 + 2 + 2 + 1, the seventh cell spanning the full row (before: a lone half-width cell with empty space beside it). At 768 px (4 columns): 4 + 3 with the last three sharing the row equally (before: 4 + 3 with an empty quarter). At 1440 px: one row of seven, unchanged. The separators clip correctly at every count: the grid is shifted `-ms-px -mt-px` inside an `overflow-hidden` wrapper, so the first cell of any row has no visible left border and no row has a dangling separator; verified in the screenshots of all five personas at the three widths, light and dark, en and fr.
* Welcome guide (`WelcomeDashboardCard`, support feature) and Security summary / Security monitoring (security-operations feature): reviewed, not changed (section 7).

## 5. Mockup 01 comparison (after state against `docs/ui/modernization/mockups/01-shell-dashboard.html`)

| Mockup element | After state | Deviation and reason |
| --- | --- | --- |
| Page header with eyebrow, icon in the h1, lead, right-aligned actions | `PageHeader` with title "Welcome, {name}", lead with organization and date, Period select as the action | No eyebrow or icon: the header is the shell-level `PageHeader` pattern (P0 decision 4, legacy classes); adding an eyebrow or icon is not in this lane's brief |
| "Refresh all" and "New record" header actions | Absent | Owner approved per-widget refresh only; "New record" was never dashboard functionality (records are created from Permitted forms or the forms catalogue) |
| KPI strip of four metrics (My records, Shared with me, Uploads in progress, Unlocked records) | Open strip of the seven real metrics | The metric set is preserved functionality (real data sources); the mockup's invented metrics (shared-with-me, unlock expiry) have no API |
| Widget head: h2 + refresh icon + ghost link | h2 + refresh icon + underlined text link (`DashboardSection`); h2 + refresh icon (`ChartPanel`) | The link keeps the existing text-link style of the P1 sections; a ghost `LinkButton` would change the P1 round-2 decision |
| "Recent records" hairline list with integrity check and security badges | "My records" filtered `DataTable` (reference, form, status, last changed) | Preserved functionality: filters, paging and the table disclosure stay; badges for protection/integrity are not part of the records list API shown here |
| "Needs attention" widget | Absent | Does not exist as a feature (no API); not in scope |
| "Activity this week" chart with a segmented 7 / 30 range control | Three charts driven by the page-level Period select (7 / 30 / 90) | Preserved functionality: one period control for the whole page, as before |
| Chart with "View as table" disclosure | Same (`ColumnChart` "Show data table") | None |
| Hairline-separated open sections, no cards | Same for the dashboard-owned widgets | The Welcome guide (`StatusMessage`) and the Security summary / monitoring (`Card`) keep their containers: other features (section 7) |

## 6. Verification (round 3, real runs)

| Check | Command (from `src/frontend` unless noted) | Result |
| --- | --- | --- |
| Unit and component tests | `npx vitest run apps/web/src/features/dashboard apps/web/src/features/support packages/ui` | 34 files, 211 tests passed (dashboard 10, including 3 new refresh tests and the French assertion; packages/ui includes the 8 new tests) |
| Typecheck | `npm run typecheck -w apps/web`; `npx tsc -p packages/ui/tsconfig.json --noEmit` | exit 0, exit 0 |
| Lint | `npx eslint` on `packages/ui/src/{KpiStrip,ChartPanel}.tsx` and tests, `packages/ui/src/index.ts`, `apps/web/src/features/dashboard`, `apps/web/src/features/support/pages/GalleryPage.tsx`, `e2e/dashboard.spec.ts`, `packages/i18n/src/catalogs/ui` | 0 errors, 0 warnings (baseline on the same dashboard and gallery paths before the change: 0 warnings) |
| Production build | `npm run build -w apps/web` | built, exit 0 |
| Canadian spelling | `py -3 scripts/ci/check_canadian_spelling.py` (repository root) | passed (see section 9 for the count after registering this document) |
| Playwright | `E2E_PORT=5199 API_TARGET=http://127.0.0.1:5180 npx playwright test e2e/dashboard.spec.ts` (port 5199 confirmed free first; sectest stack on 5180) | 4 passed, 0 failed (1.0 m) |
| axe (dashboard route) | ad-hoc script from `src/frontend` (adapted `_axe.mjs`): owner and security personas, 320/768/1440, light and dark, WCAG 2.2 AA tags | 12 cells, 0 violations, no horizontal scroll in any cell |
| Screenshots | adapted harness `C:/t/ux-p1-evidence/scripts/_dash_r3.mjs` (copied into `src/frontend` to resolve `@playwright/test`, then removed) | before 62 files, after 62 files (section 8) |

Playwright corrections that are not part of the refresh work: (a) the chart locator `/^Record activity/` now matched the new "Record activity actions" group as well and was tightened to `/^Record activity, /`; (b) two assertions were stale against `main` before this round (the incidents permission text now ends "…and Security Auditors…", and the Organization sidebar has three newer links: Passphrase recovery, Retention and Legal Holds, Offboarding); (c) the pager count assertion depended on the sectest persona owning data, which it does not after the stack was recreated, so it now accepts an empty-state notice per section instead; after review m4 it is scoped to the four list regions and matches the exact empty texts (the earlier regex also matched the chart's "No records were created or submitted in this period."). These were failing before this lane's change (pre-existing, PX-L7-1..3) and are corrected because the file is lane-owned; no coverage was removed.

## 7. Deferred sections (owned by other features; reviewed, not changed)

| Section | Owner | Reason |
| --- | --- | --- |
| Welcome guide card | `support` (`WelcomePage.tsx`, `WelcomeDashboardCard`) | Query-backed (`preferences.welcome`) but not dashboard-owned; a `StatusMessage` with Open the guide / Dismiss. Visually consistent with the P0 message component; no refresh control added (it is a one-time checklist state, not a data widget) |
| Security summary | `security-operations` (`SecuritySummarySection`) | `Card` with `KpiTile` cells and its own Refresh button; the open-strip presentation (`KpiStrip`) would apply, but the feature is outside this lane's ownership and under separate governance (C16 SD-2) |
| Security monitoring | `security-operations` (`SecurityMonitoringSection`) | `Card` with `KpiTile`, charts and an incidents list; same ownership reason; the security persona screenshots show it unchanged under the redesigned dashboard |

## 8. Screenshot index

`C:/t/ux-p1-evidence/dashboard/r3/before` (baseline :5391, `origin/main`) and `C:/t/ux-p1-evidence/dashboard/r3/after` (:5392, this branch), full page: `{owner,reader,clerk,designer,security}-{light,dark}-{en,fr}-{320,768,1440}.png` (60 per state), plus `owner-forced-colors-1440.png` (Playwright `forcedColors: "active"`, rendered) and `owner-reduced-motion-1440.png` (`reducedMotion: "reduce"`). French was obtained by setting each persona's language preference to Use Browser Settings with a `fr-CA` browser locale; every persona's preference was restored to Use Default (Organization Settings) afterwards by the harness (the preference-update audit rows in the Recent personal activity screenshots are those changes).

## 9. Deviations, coordination requests, open items, effort

**Deviations.** (1) No "Refresh all" (owner decision). (2) The KPI strip's refresh control sits alone, right-aligned above the strip, because the strip has no visible heading row to host it; it is grouped and named "Summary actions" / « Actions de la section Résumé ». (3) At 1440 px the "My records" header wraps its actions group (refresh + "Advanced search in My Records", 236 px) under the title because the summary sentence (389 px) plus the group no longer fit the 616 px column; the other three sections keep their actions on the heading line. Cause: the shared `Section` header lets the title block keep its max-content width under `flex-wrap`, so the actions wrap before the summary does. Not patched locally (it would need a width hack on the summary); see the coordination request.

**Coordination requests (shared components, not changed by this lane).**
1. `Section` (P0, `packages/ui/src/Section.tsx`): let the title block shrink before the actions wrap, for example `flex-1 basis-0 min-w-[min(100%,16rem)]` on the title `div`, so a long summary wraps to a second line and the actions stay on the heading line. Visual only; no API change. Needed by deviation (3).
2. Gallery Playwright matrix (`playwright.gallery.config.ts`): the new gallery section is covered by the lead's serial run (axe, overflow, forced colours, reduced motion at 320/768/1440); this lane did not run it; the reviewer's run passed 48 on port 5198.
3. `KpiStrip` value cells use a raw `text-2xl`; the proper home is a display type role in `packages/design-tokens` / the typography scale (reviewer nit, no code change in this lane).
4. The 4 + 1 tablet layout for five metrics (`kpiStripLayout(5)` at `md`) leaves a lone full-width cell; a better split belongs in the shared layout function (reviewer nit, no code change in this lane).
5. `Charts.tsx` (`ColumnChart`): bars are nearly invisible in forced colours (pre-existing, reviewer nit); a `forced-colors` outline or `CanvasText` fill belongs in the shared chart component.

**Open items.** NVDA and VoiceOver: not performed, not claimed (no screen reader on the build machine). Forced colours: rendered through Playwright (`owner-forced-colors-1440.png`), rules reviewed for the new icon buttons (border from the user agent) and the strip placeholder (bordered box). The `uiCatalogue`-style French review of the new strings is AI-reviewed per C-233, not human-certified.

**Effort.** Estimate: 1.5 sessions (about 10 hours). Actual: about 2.5 hours of agent time (one session).
