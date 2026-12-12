# UX P1 lane L7: Dashboard functional inventory (requirement R10)

Baseline: `main` 20368d8d (merged P0). Scope: presentation only, in `src/frontend/apps/web/src/features/dashboard`. Status column: **kept** means present and unchanged in behaviour after the redesign. Verification codes: U = `DashboardPage.test.tsx` / `DashboardPageFrench.test.tsx` (Vitest), E = Playwright `e2e/dashboard.spec.ts`, `e2e/dashboard-charts.spec.ts`, S = before/after screenshots in `C:/t/ux-p1-evidence/dashboard/`.

## Page frame

| Item | Detail | Status | Verified |
| --- | --- | --- | --- |
| Header | One h1 "Welcome, {name}" through `PageHeader`; lead with organization and long date | kept | U, E, S |
| Period selector | `Select` "Period" (7/30/90 days) with help text; drives KPI counts, record and upload charts and the "Your activity" count | kept | U, E, S |
| Welcome guide card | `WelcomeDashboardCard` (support feature, not owned by this lane) | kept, untouched | S |

## KPI strip (was seven KPI cards; now one open strip, `KpiStrip`)

Each cell keeps its own loading and failed state (one failing source never blanks the others). Data sources: `recordStatistics`, `uploadStatistics`, `forms` (pageSize 1, create access, published), `activity` (pageSize 1, from period start).

| Metric | Source | Detail line | Status | Verified |
| --- | --- | --- | --- | --- |
| Accessible records | record statistics | "Top-level records" or archived count | kept | U, E, S |
| Draft | record statistics | none | kept | U, E |
| Submitted | record statistics | none | kept | U, E |
| Permitted forms | forms total | "Published, you can create records" | kept | U, E |
| Your activity | activity total | period label | kept | E |
| Uploads | upload statistics | period label | kept | E |
| Failed uploads | upload statistics | period label | kept | U, E |

## Charts (shared `DonutChart` / `ColumnChart`, unchanged; headings now open, not cards)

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

## Refresh and interaction notes

* The current Dashboard has **no per-section Refresh buttons** (asserted by a unit test and an E2E test; each section reloads when its own page or filters change, retry on error). Mockup 01 draws refresh icons; adding them would be new functionality, so none were added. Reported for the lead's decision.
* "Refresh all" and "New record" in mockup 01 do not exist today; not added.
* The Security summary section keeps its own Refresh button (security-operations feature).

## Out of scope and untouched

`WelcomeDashboardCard`, `SecurityMonitoringSection`, `SecuritySummarySection` (other features, still cards), AppShellLayout, router, `packages/ui`, `packages/design-tokens`.
