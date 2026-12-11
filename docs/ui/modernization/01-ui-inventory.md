# 01. UI inventory and inconsistencies (Agent 2, analysis only)

Scope: `src/frontend` (apps/web, apps/platform-console, packages/ui, packages/design-tokens). Paths are relative to `src/frontend` unless they start with `docs/`. Counts come from `grep` over non-test `.tsx` files on branch `docs/ux-modernization-proposal`; they are indicative (multi-line JSX can hide a few matches). No code was run and nothing under `src/` was changed.

**Styling approach.** Tailwind CSS v4 (`@tailwindcss/vite`, `apps/web/package.json:36`) with a `@theme` bridge from `--ui-*` CSS variables in `packages/design-tokens/src/tokens.css` (`apps/web/src/app/styles.css:5-35`, `apps/platform-console/src/app/styles.css:5-30`). Page-scoped plain CSS exists only for `.records-search` (`apps/web/src/app/styles.css:74-90`). Organization branding is applied at runtime by overriding five colour tokens plus `--ui-font-scale` (`packages/app-runtime/src/branding.ts:27-33`).

## 1. The benchmark: what Catalogues and Availability does that other pages do not

Code: `apps/web/src/features/organizations/components/catalogues/workspace/CatalogueSectionPage.tsx` (and `CatalogueWorkspaceLayout.tsx`, `organizations/components/OrganizationLayout.tsx`).

| Trait | Benchmark behaviour (file:line) | Typical elsewhere |
|---|---|---|
| Page header | Page-local `<header>`: small eyebrow/breadcrumb line (`text-help text-muted`, :230-232), one `h1` with the section's navigation icon inline (`text-2xl font-semibold`, :234-237), `sm` secondary utility buttons right-aligned on the same row (:238-247), then a one-line `max-w-prose text-control text-muted` description (:249). The h1 is focus-managed (`tabIndex=-1`, `headingRef`). | `PageHeader` (title, lead, actions at `md` size, bottom margin baked in) or hand-built h1 |
| Cards | None around content. The page is a vertical `flex flex-col gap-4` stack (:228). The only boxed element is the list itself (one hairline-bordered container with `divide-y`, :390-397). KPI counts are two small `KpiTile`s in a 2-column grid (:274-277). | `Card` around every group |
| Filter row | One row: `FieldRow` with the primary filter `Select` and a search `TextInput` (:287-290); a second row with the status `ToggleButtonGroup` (legend hidden) on the left and bulk actions on the right (:296-306). | Filters inside a titled Card, own grid, mixed widths |
| List treatment | Column header strip (`bg-page`, `text-label font-semibold`, `aria-hidden`, :383-386) over `<ul>` rows separated by `divide-y divide-line` (:392). Each row: name (control, medium), secondary line (code, badges, counts in `text-help text-muted`), the explanation text beside it and the `Switch` with a text status. No table markup, no per-row buttons. | `DataTable` with row-action column, or a stack of bordered per-item boxes |
| Scope sentence | One `text-help` sentence says what is shown ("N of M ... shown") (:311-314), instead of a card title or empty heading. | Absent |
| Pager | `Pager` plus a page-size `Select` on one line (:326-347). | Often ad hoc Previous/Next buttons (section 5) |
| Button hierarchy | Utility actions (Refresh, Preview, bulk) are `secondary` + `size="sm"`; the single primary action (Review changes) lives in the sticky `SaveBar` (`CatalogueWorkspaceLayout.tsx:108-120`); Cancel/Close are secondary; leave-page is `danger`. | Primary and secondary both `md`; Cancel sometimes `ghost` |
| Staged changes | Edits are staged and shown as `Badge tone="warning"` on the row ("will enable"), applied by a sticky review bar and a review dialogue, not per-row Save. | Per-form Save buttons |
| Progressive disclosure | Technical explanations are one-line `text-help` hints under the row; detail is in the review dialogue and a Preview dialogue (:355-373). | Long always-visible `StatusMessage` blocks |
| Security integrated | The explanation of why a switch is locked sits next to the option in words (:451-452), not in a banner. | Separate banner/cards |
| Left navigation | `SideNavLayout` (`support/components/GroupedSideNav.tsx:30-68`): groups with icon headings and indented items, active state is a 3 px bottom-border on the label. The nav itself is a bordered `rounded-panel` box (:35). | n/a |

Caveat: the benchmark header is not reusable code. `OrganizationLayout` renders the shared `PageHeader` unless `showPageHeader={false}` (`OrganizationLayout.tsx:119`), and the catalogue pages switch it off and hand-write their own header; a second copy sits in `catalogues/dependencies/DependencySectionPage.tsx:22-30`.

## 2. Area-by-area inventory

Severity = distance from benchmark x how widely the pattern repeats.

| Area | Patterns in use | Divergence from benchmark / example | Sev. |
|---|---|---|---|
| App shell and main navigation | Top bar: logo, links as underlined-tab buttons (`AppShellLayout.tsx:226-228`), account area; a second compact pinned bar with its own measuring logic and `Menu` fallback (:311-395); skip link; `max-w-7xl` or `max-w-[100rem]` main (:130). Notification count is a hand-built `rounded-full bg-primary` pill (:165). | Shell is coherent, but two navigation implementations (full and compact) and a hand-built count badge (not `Badge`). Organization/User areas use a second, left `SideNavLayout`; the Form Designer uses `SideNavTabs` (a third vertical nav); `Tabs` a fourth. | Med |
| Dashboard | `PageHeader` with a `Select` placed in `actions` (`dashboard/pages/DashboardPage.tsx:25-32`), `WelcomeDashboardCard`, `DashboardAnalytics` (KpiTile, ColumnChart, DonutChart), list sections in `Card` + `DashboardSection` with title, "full page" link, filters, `Pager` (`dashboard/components/DashboardSection.tsx`). | Every widget is a Card; each Card carries its own title row, refresh and filters. `gap-6` between sections while other pages use `gap-4`. Closest to the benchmark in using shared `Pager`. | Med |
| Form Designer shell | Hand-built header: back link, `text-xl font-bold` product label as `<p>`, then the form name as an `h1 text-base` (`form-designer/pages/DesignerPage.tsx:1030-1040`); `SideNavTabs` plus 20 rem inspector grid (:729); six `Card`s on the Versions/Settings/Relationships views (:774, :880, :913, :984, :1299, :1352); a local count pill `rounded-full bg-page` (:1395); hard-coded `bg-[#b45309]` dot (:1059). Internals are Agent 3's. | The only page where the h1 is `text-base` and a `<p>` carries the visual title. Local hex colour. | High |
| Record pages (shell) | `PageHeader` with Back link and action buttons (`form-records/pages/RecordPage.tsx:93-99`), `Tabs` for sections (:160), `Card` per tab block. Edit/New pages: `PageHeader` plus `Card`s. | Back navigation is a `Link` inside `actions` here, an eyebrow in the benchmark, a `ghost` Button in the Platform Console. | Med |
| Documents (preserved) | `Card` + `FileDropZone` + `UploadList` + `DocumentsToolbar` + `DocumentRow` list with hairlines, `IconButton`, `OverflowMenu`, `FileTypeIcons`, lucide icons imported directly (`documents/components/DocumentRow.tsx:3`, `UploadList.tsx:3`). See `docs/ui/DOCUMENTS_SECTION_REDESIGN.md` section 3. | Positive reference: list rows with hairlines, one primary action per row, overflow menu, security status only where meaningful, no table headers, no horizontal scroll. Divergence: it bypasses `ActionIcons` for ~15 lucide icons, and security glyphs (lock, shield) exist only here (see section 9). | Low (preserve) |
| Activity Log / history | `AuditExplorerPage`, `MyActivityPage`, `SecurityCommandTimelinePage`: `PageHeader` + filter `Card` + results with ad hoc Previous/Next (`audit/pages/AuditExplorerPage.tsx:171-174`). Record history in `RecordVersionPage`/`RecordComparePage`. | Ad hoc paging (no totals, no page size); filter group boxed; header patterns differ (`PageHeader` omitted in permission-denied branch :62). | Med |
| Sharing | `RecordSharingPage` (`PageHeader` x3 branches), `RecordAccessPanel`: three `Card`s (permissions, shares table, add; `RecordAccessPanel.tsx:120,146,202`), `DataTable` + `Badge`, create/edit as `Dialog`. Request pages (`AccessRequestsPage`, `MyAccessPage`) with `Card`s. | Cards as mere grouping; row actions via `RowActions`; no side panel for share detail although a share has a detail page (`ShareDetailsPage`). | Med |
| Search and results | `RecordsPage`: `PageHeader`, a `records-search__panel` `Card` for filters (:208), results `Card` (:292), `DataTable`, local Previous/Next (:364-367, :470-473). `AdvancedFieldSearch`, `CrossFormSearch`, `SearchApprovalsPage`. | The approved "My Records" reference of `UI_CONSISTENCY_STANDARD.md` is itself card-per-block; the benchmark replaces that with an open layout. Filter controls split between `.records-search` CSS and shared `FieldRow`. | High |
| Organization Settings (all) | Overview (cards), Setup (stepper), Branding (2 `Card`s), Regional settings (`RegionalSettingsCard`, 2 Cards), Data protection (`DocumentSecurityPolicyCard`, `SecurityPolicyCard`), Retention (5 `Card`s), Security administrators (`SecurityAdministratorsCard`), Catalogues (benchmark), Dependencies (benchmark clone). Nav: `OrganizationLayout` -> `PageHeader` + `SideNavLayout`. | Seven `*Card` components under `organizations/components/` (`grep "<Card"` finds one or two each) and Retention five. Only the Catalogue workspace removed the cards, so within one Settings area there are two visual languages. Page title is in `PageHeader` (above the nav) except Catalogues, which hides it (`showPageHeader={false}`) and puts its own h1 inside the content column. | High |
| Platform Console | Own shell: dark `bg-primary` top bar (`platform-console/src/app/App.tsx:85`), development banner with hard-coded hex (:139), alert with hard-coded hex (:145). 13 page files, every one hand-builds `h1.text-2xl` (e.g. `OnboardingDetailPage.tsx:168`, `ApprovalsPage.tsx:168`), often with a `ghost` "Back" button above. Queue pages use `Pager`, `Card`, `DataTable`. | The Console never uses `PageHeader`; h1 spacing is `mt-1` in detail pages and nothing in queues. 4 hard-coded hex colours that bypass the status tokens. | Med |
| Authentication / sign-in | Web: `LoginPage` (`PageHeader` + `Card` for dev personas, persona `li` as bordered boxes, `identity/pages/LoginPage.tsx:29-71`) - dev only; production sign-in is the BFF/IdP. Console: `SignInPage` with its own h1 (`pages/SignInPage.tsx:43`). | Branding not visible before sign-in (logo exists only in authenticated shell); two unrelated sign-in layouts. | Low |
| Messages / notifications | `StatusMessage` (544 call sites, left-border block, `role=alert/status`); `Badge` (87 files); `NotificationsPage` (Card list with `divide-y`, `ghost` Buttons, local Previous/Next, `support/pages/NotificationsPage.tsx:114-165`); header bell pill. 35 ad hoc `role="alert"`/`status` elements. No toast or snackbar exists (grep for toast/snackbar: 0). | Success feedback after a save is a persistent `StatusMessage` that pushes content (e.g. `CatalogueWorkspaceLayout.tsx:68-72`); no transient confirmation pattern. | Med |
| Import / Export Centres | `ImportCenterPage` (`PageHeader`, six `Card`s, a stepper of `ImportMappingStep`, `ImportReviewStep`; `imports/components/*`), `NewExportPage` (seven Cards), `JobsPage` (two `h2 text-xl` sections `JobsPage.tsx:52,154`), `UploadCenterPage`, `DataGovernancePage`. Wizard step headings are `h2 text-xl` (`ImportCenterPage.tsx:312`). | `Link > Button` nesting is common in headers (`NewExportPage.tsx:195-197`, `JobsPage.tsx:41-42`) = interactive-in-interactive, 54 call sites by grep. Step content in nested Cards (Card inside Card). | High |
| Dialogues | `Dialog` (52 files). Radix, `size` default/large, title `text-xl`, inline `<svg>` close icon (`packages/ui/src/Dialog.tsx:77`), footer right-aligned. | Used for confirmations, creates, previews, histories and even multi-step flows. No panel alternative. | Med |
| Side panels | None as a component. `DesignerInspector` (fixed column in the designer grid), `RecordSecurityCard`, and the vertical `Tabs`. | Dialogue is used where a side panel would keep context (share edit, version history, document security). | Med |
| Tables | `DataTable` (41 files); raw `<table>` in `security-operations/components/OverviewWidgets.tsx:105`, `support/help/HelpPages.tsx:85`, `Charts.tsx:320` (chart's data view, fine). Hairline `divide-y` lists in 11 places; 37 per-item bordered boxes `rounded-control border border-line p-*` as lists. | The benchmark's "hairline list" is not a shared component; many pages hand-roll bordered per-item boxes. | Med |
| Filters | `Select`, `TextInput type=search`, `ToggleButtonGroup` (3 files only), `FieldRow` (3 files only), `.records-search` CSS, `DashboardSection` filters prop. | Each page arranges its own. Clear-filters pattern differs (`DashboardSection` `onClear`, `RecordsPage` own button). | Med |
| Pagination | `Pager` (9 files: dashboard, directory, approvals, catalogue, security incidents, Console queues). Ad hoc Previous/Next in `RecordsPage`, `AuditExplorerPage`, `SecurityCommandTimelinePage`, `ChildRecordList`, `CrossFormSearch`, `NotificationsPage`, `MigrationImport`, `RecordComparePage`, Console `OffboardingPages`. | At least 9 further call sites duplicate paging with different button variant (`secondary` vs `ghost`), labels and no total. Page size `Select` only in the benchmark and `RecordsPage`. | High |
| Contextual menus | `OverflowMenu`, `RowActions` (6 and 4 files) built on Radix Dropdown; the shell and designer import `menuContentClass`/`menuItemClass` and raw Radix (`AppShellLayout.tsx:377`; `DesignerPage.tsx:6`). | Menu styling is shared, wiring is not. | Low |
| Empty and loading states | `EmptyState` (26 files, dashed box) vs inline `text-muted` paragraphs; `LoadingBlock` spinner (111 files); one skeleton (`KpiTile`, `animate-pulse`, count = 1). | Dashed-border box is itself a card; benchmark passes `EmptyState` without actions. Loading is always a spinner line, never a skeleton, so lists jump. | Med |
| Badges / status / security | `Badge` (tones info/success/warning/danger/neutral) used for status in tables; `PresenceIndicator` (4 files); lock/shield lucide icons only in Documents (7 files). | No shared security badge (classification, protected, PIN-locked, encrypted, step-up required). | High |

## 3. Page header patterns found

| # | Pattern | Where | Notes |
|---|---|---|---|
| H1 | `PageHeader` (h1 `text-2xl`, `lead` `max-w-prose text-muted`, `actions`, `mb-4`) | 43 files in apps/web (`packages/ui/src/Surfaces.tsx:19-29`) | Default. Actions are `md` buttons. |
| H2 | Benchmark header: eyebrow + h1 with icon + `sm` actions + description | `CatalogueSectionPage.tsx:229-250`, `DependencySectionPage.tsx:22-30` | The target. Not reusable. |
| H3 | Console h1: `text-2xl font-semibold`, optional `ghost` Back above, `mt-1` | 13 Console pages | No lead, no actions slot. |
| H4 | Designer header: back link, `text-xl font-bold` p, h1 `text-base`, inline rename ghost button | `DesignerPage.tsx:1030-1040` | Visual title is not the h1. |
| H5 | Translations page own `h1.m-0 text-2xl` | `form-designer/translations/TranslationsPage.tsx:147` | Near-copy of H2 without icon. |
| H6 | Section `h2 text-xl` with focus ref (wizard steps, job lists) | `ImportCenterPage.tsx:312`, `JobsPage.tsx:52,154` | Second heading scale between 2xl and base. |
| H7 | `Card` `h2 text-base font-semibold` | `Surfaces.tsx:11` (242 Card call sites) | Third heading scale. |
| H8 | No header in permission-denied branches or only a heading + `StatusMessage` | `OrganizationLayout.tsx:110`, `AuditExplorerPage.tsx:62` | Fine, but uses H1 differently in each branch (RecordSharingPage renders `PageHeader` in 3 branches). |

Result: 8 patterns, of which only H1 is shared code. Heading sizes in use: `text-2xl` (20), `text-xl` (10), `text-lg` (9), `text-base` (32), plus `text-sm` (508 uses, most of them as body/secondary text).

## 4. Button and action hierarchy

Variants available: `primary`, `secondary`, `danger`, `ghost`; sizes `md` (40 px), `sm` (36 px). `buttonClass()` for links (19 uses); `IconButton` (6 files).

| Pattern | Count (approx.) | Observation |
|---|---|---|
| `secondary` | 354 of ~654 `<Button>` | Dominant. Many pages have only secondary buttons, so the primary action is not visible. |
| default `primary` | ~190 (11 explicit) | Used for main action; also used for Refresh/Close in places. |
| `ghost` | 71 | Used as Back, Dismiss, "Mark read", pager buttons (`NotificationsPage.tsx:142-165`). Underlines on hover only. |
| `danger` | 30 | Destructive action; solid fill. Benchmark uses it for "Leave". |
| `size="sm"` | 321 (49 %) | Half of all buttons are small, including page-level actions (benchmark does this deliberately for utilities). |
| `icon=` prop | 73 | Icon-left, text-right. Only 73 of 654 buttons have icons although `ActionIcons` defines 17 keys. |
| `<Link><Button>` | 54 | Anchor containing a button: invalid HTML, double tab stop. `buttonClass()` exists to avoid this but has 19 uses. |
| Native `<button>` | 17 (7 files) | Mostly Documents and designer tiles; `eslint.config.js` restricts only select/textarea/input. |
| Icon-only | `IconButton` 6 files; Dialog close hand-built (`Dialog.tsx:75-80`); designer tile tools (`packages/form-designer/src/DesignerCanvas.tsx`) | | <!-- canadian-spelling: allow: Dialog is the component identifier -->

Distinct "action hierarchy" patterns found in page headers: (a) one primary + one secondary (Forms, Records), (b) only secondary (Jobs, Import Centre), (c) primary inside an `OverflowMenu` trigger (`RecordsPage.tsx:196-199`), (d) `Select` in actions (Dashboard), (e) back `Link` in actions (Record, Sharing), (f) sticky bar (benchmark). Six.

## 5. Cards and containers

`Surfaces.tsx` exports `Card`, `PageHeader`, `StatusMessage`, `Badge`, `EmptyState`, `LoadingBlock`, `ProgressBar`, `DescriptionList`. Card-like boxes, all with a border and radius:

| Wrapper | Where defined | Uses |
|---|---|---|
| `Card` (`rounded-panel border border-line bg-surface p-5`, `Surfaces.tsx:7`) | ui | 242 call sites, biggest: GalleryPage 8, Console RecoveryDetailPage 8, SecurityIncidentPage 7, ImportMappingStep 7, NewExportPage 7 |
| `KpiTile` (`rounded-panel border ... p-4`) | `Collections.tsx:10` | 7 files |
| `EmptyState` (dashed `rounded-control border`) | `Surfaces.tsx:58` | 26 files |
| `StatusMessage` (left border + tinted bg) | `Surfaces.tsx:49` | 544 sites |
| `DataTable` region (`rounded-control border`) | `DataTable.tsx:38` | 41 files |
| `SideNavLayout` nav box (`rounded-panel border`) | `support/components/GroupedSideNav.tsx:35` | Organization, User, Help |
| `SideNavTabs` box, `FileDropZone`, `Dialog` | ui | 1, 1, 52 |
| Page-local: `.records-search__panel`, `MemberTable`, `ApprovalsPanel`, `DesignerInspector`, designer panels, Console `OrganizationsPage` x2, queue pages | various | 12 `rounded-panel` outside ui |
| Per-item bordered boxes `rounded-control border border-line p-*` as list rows | 37 sites | Login persona list (`LoginPage.tsx:45`) etc. |

About 111 `rounded-control border` and 20 `rounded-panel` occurrences in total. Cards as pure grouping with no interaction of their own (title + paragraph + one form) include: Retention (5), Branding (2), `OverviewCards`, `DocumentSecurityPolicyCard`, `OrganizationTextSizeCard`, `SecurityPolicyCard`, `RegionalSettingsCard`, `SecurityAdministratorsCard`, Help pages (6), `WelcomePage` (5), Sharing panel (3), and Cards nested in Cards in Import and Export wizards (`ImportMappingStep.tsx`, `NewExportPage.tsx`). Estimated 70 % of the 242 are grouping-only.

## 6. Typography and spacing drift

- Token type scale exists (`text-control` 14 px, `text-label` 13, `text-help` 12; `tokens.css:35-37`) but Tailwind's default `text-sm` (14 px) is used 508 times, against `text-control` 28, `text-label` 11, `text-help` 127. `text-xs` 96, `text-base` 32.
- Arbitrary values outside tokens: 19 `[Npx|Nrem]` (AppShellLayout, GroupedSideNav, Charts, Dialog, Tabs); 8 `bg-[#..]/text-[#..]/border-[#..]` (Console banner and alert; designer dot). <!-- canadian-spelling: allow: Dialog is the component identifier -->
- Vertical rhythm: `flex flex-col gap-3` 103 times, `gap-4` 70, `gap-2` 64, `gap-1` 36, `gap-6` 5; ad hoc `mt-1` 47, `mt-2` 42, `mb-4` 21 (PageHeader's own margin), `mt-0` 11. No spacing token or named gap (page, section, stack).
- Width: `max-w-7xl` or `max-w-[100rem]` main (`AppShellLayout.tsx:130`), `max-w-2xl` login, `max-w-prose` leads. Dialog widths via arbitrary `[1200px]`. <!-- canadian-spelling: allow: Dialog is the component identifier -->
- Elevation: `shadow-sm` 3, `shadow-lg` 4 (SaveBar), `shadow-xl` 2 (Dialog); z-index `z-10/20/40/50/[60]` with no scale. <!-- canadian-spelling: allow: Dialog is the component identifier -->

## 7. Dialogue vs side panel

52 files use `Dialog`; none use a panel. Typical misuse: share edit and version-history dialogues, document security, per-field edit dialogue (`form-designer/components/EditFieldDialog.tsx`) and 'large' dialogues (`size="large"`, 85vh) acting as pages. A shared right-hand `SidePanel` (non-modal detail, keeps list context) is absent. Benchmark uses dialogue correctly for review/confirm only.

## 8. Icons

`ActionIcons` (17 entries) used 69 times; `NavigationIcons` 26 times (organization nav groups, shell menu). Direct `lucide-react` imports outside `packages/ui`: 7 files, all in Documents. `fileTypeIcons.ts` is used only by Documents. Buttons mostly have text only: 73 of 654 carry an icon; `Add`, `Refresh`, `Save` are not consistent across pages (the benchmark's Refresh has an icon, `FormsPage.tsx:39` Refresh has none). Icons in headings: only the benchmark and nav.

## 9. Localization and branding hooks

- Localization: every app string goes through feature catalogues (`useText`) with an ESLint rule `noLiteralInterfaceText` (`eslint.config.js:~60-110`). `packages/ui` has its own catalogue (`ui/src/i18n`). Dates/numbers through `useFormatter`. Hard-coded text found only in glyphs: `←` in `DesignerPage.tsx:1037`, `·` in Pager.
- Branding: five colour tokens plus font scale (`branding.ts:27-33`); logo in shell header (`AppShellLayout.tsx:183`); accessible pair validation in `design-tokens/src/contrast.ts`. Branding does not reach: the sign-in page, the Platform Console (own `bg-primary` bar), status colours (fixed), chart colours (fixed, deliberate).
- Hard-coded colours that bypass dark theme: Console banner and alert hex values (`platform-console/src/app/App.tsx:139,145`), designer dot (`DesignerPage.tsx:1059`).

## 10. Ten most valuable inconsistencies to fix, ranked

1. **Cards as default grouping** (242 `Card`s; Organization Settings, Import/Export, Help, Sharing): adopt the benchmark's open section (heading + hairline) as the default and keep `Card` for genuinely independent widgets (dashboard).
2. **No reusable benchmark page header**: 8 header patterns, only one shared. Create a `PageHeader` variant with eyebrow, icon, sm utility actions, description; migrate Console and Designer.
3. **Ad hoc pagination** in about 9 pages next to the shared `Pager` (no totals, different variants).
4. **`<Link><Button>` nesting** (54 sites): `buttonClass`-based `LinkButton`.
5. **Flat button hierarchy**: 354 secondary vs ~190 primary, pages with no visible primary; define header-action rules (one primary, utilities small secondary, back as eyebrow link).
6. **No shared security indicator**: lock/shield exist only inside Documents; add `SecurityBadge` for classification, protection and step-up.
7. **Typography drift**: `text-sm` 508 vs token sizes; heading scale `2xl/xl/lg/base` unmapped; no token for spacing between page sections.
8. **Dialogue used for detail work**; no side panel.
9. **Dashed `EmptyState` and spinner-only loading** (`LoadingBlock` 111) create jumpy layouts; add skeleton and open empty state.
10. **Console and Designer bypass tokens** (hex colours, own h1 styling, no `PageHeader`).
