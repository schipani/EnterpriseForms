# 05. Shared component and design-token assessment (Agent 2, analysis only)

Scope: `src/frontend/packages/ui` and `src/frontend/packages/design-tokens` as the basis of an application-wide design system. Paths relative to `src/frontend`. "Adoption" = number of non-test `.tsx` files in `apps/`, `packages/form-renderer`, `packages/form-designer` that import or use the export (grep; approximate). No code was changed.

**Styling approach.** Tailwind CSS v4 utility classes inside components, with a `@theme` bridge from `--ui-*` CSS variables defined in `design-tokens/src/tokens.css` (`apps/web/src/app/styles.css:5-35`). Light and dark themes are two variable blocks (`tokens.css` `:root` and `:root[data-theme="dark"]`). Contrast of every theme pair is validated in TypeScript (`design-tokens/src/contrast.ts`, `contrast.test.ts`). No CSS-in-JS and no component library besides Radix primitives and lucide icons. **The proposal below stays inside that approach (Tailwind classes in `packages/ui`, tokens in `tokens.css`); it needs no new dependency.**

## 1. Inventory of `packages/ui` exports

| Export (file) | Purpose | Adoption |
|---|---|---|
| `Button`, `buttonClass` (`Button.tsx`) | 4 variants x 2 sizes, `busy`, `icon`; class helper for links | Button 148 files (~654 uses); `buttonClass` 19 uses |
| `IconButton` | Square icon-only button with label/tooltip | 6 |
| `ActionIcons` (`actionIcons.ts`) | 17 named lucide icons for labelled buttons | 69 uses |
| `NavigationIcons` (`navigationIcons.ts`) | Icons for nav groups/items | 26 uses |
| `FileTypeIcons`, `fileKindOf`, `fileExtension` | File-type icon by extension | 1 feature (Documents) |
| `TextInput`, `TextArea`, `FieldShell`, `FieldLayoutProvider`, `RequiredMarker`, class strings (`Field.tsx`) | Labelled field with help/note/error/actions | TextInput 62, TextArea 35 |
| `Select`, `SearchableSelect` | Radix select; searchable variant | Select 77; SearchableSelect **1** |
| `Checkbox`, `CheckboxGroup`, `RadioGroup` | Choice controls | 58, 3, 12 |
| `Switch` | On/off with text status | **1** (benchmark only) |
| `ToggleButtonGroup` | Segmented radio-like filter | **3** |
| `FieldRow` | Top-aligned row of 1-4 fields | **3** |
| `Dialog` | Modal (default/large), title, description, footer, `locked`, `returnFocusTo` | 52 |
| `Tabs` (horizontal/vertical, density), `SideNavTabs` | Tablist variants | Tabs 4; SideNavTabs **1** (designer) |
| `OverflowMenu`, `RowActions`, `menuContentClass`, `menuItemClass` | Dropdown menus | 6 and 4; classes reused raw in shell/designer |
| `PageHeader`, `Card`, `StatusMessage`, `Badge`, `EmptyState`, `LoadingBlock`, `ProgressBar`, `DescriptionList` (`Surfaces.tsx`) | Page-level surfaces | PageHeader 43, Card ~100 files (242 uses), StatusMessage 127 files, Badge 87, EmptyState 26, LoadingBlock 111, ProgressBar 9, DescriptionList 23 |
| `DataTable`, `DataTableColumn` | Semantic table, row header, standard actions column, sticky actions | 41 |
| `Pager`, `KpiTile`, `useDebouncedValue` (`Collections.tsx`) | Server pagination footer; KPI metric tile; debounce | 9; 7; many |
| `ColumnChart`, `DonutChart` (`Charts.tsx`) | Dashboard charts with data-table view | **2** (dashboard) |
| `PresenceIndicator` | Presence/collaboration dot | 4 |
| `FileDropZone`, `useFileDrop` | Drag-and-drop target | **1** (Documents, preserved) |
| `CatalogOptionPicker`, `UnavailableValue`, availability helpers | Picker honouring organization availability | 6 |
| `FormattingPreview` | Live date/number preview | 2 |
| `VisuallyHidden` (re-export) | Screen-reader text | 3 |
| `useFormatter`, `createFormatter`, formatting + date helpers | Locale/date/number formatting | pervasive |
| `catalogueUiText` (`ui/i18n`) | en/fr strings of the package | internal |

Single-page components (flag): `Switch`, `SearchableSelect`, `SideNavTabs`, `FileDropZone` (1 each); `ColumnChart`/`DonutChart` (dashboard only); `ToggleButtonGroup`, `FieldRow` (3). `Switch` and `FieldRow` are used by the benchmark, which is exactly why they are strategic rather than dead code. `FileDropZone` and `FileTypeIcons` are tied to the preserved Documents experience; keep unchanged.

Missing from the public index although referenced by the ESLint rule: `controlSurfaceClass` (`eslint.config.js:136`) is not exported; `inputClass` is exported but restricted. Minor.

## 2. What pages re-implement locally (gaps)

| Needed pattern | Where re-implemented | Evidence |
|---|---|---|
| Benchmark page header (eyebrow, icon, sm actions, description) | `CatalogueSectionPage.tsx:229-250`; `DependencySectionPage.tsx:22-30`; `TranslationsPage.tsx:147`; Console x13 | 8 header patterns, one shared (inventory section 3) |
| Back/breadcrumb eyebrow | Link in `actions` (`RecordPage.tsx:98`), `ghost` Button (`OnboardingDetailPage.tsx:165`), designer link (`DesignerPage.tsx:1032`), plain `<p>` (`CatalogueSectionPage.tsx:231`) | 4 forms |
| Toolbar / action bar (utility `sm` buttons + filters) | `DocumentsToolbar`, `CatalogueSectionPage.tsx:296-306`, `RecordsPage.tsx`, `DashboardSection` | No shared component |
| Filter bar (search + selects + clear + count sentence) | `.records-search` CSS, `FieldRow` rows, `DashboardSection` filters prop | |
| Side panel / drawer (non-modal detail) | none; `Dialog size="large"` stands in | 52 dialogues |
| Section / "open group" (heading + hairline, no card) | none; benchmark hand-codes `flex flex-col gap-4` | `Card` is the only grouping surface |
| Hairline list (rows with `divide-y`, optional header strip, row actions) | `EntryList` (`CatalogueSectionPage.tsx:379-399`), `NotificationsPage.tsx:128`, `DocumentRow`, 37 bordered-box lists | |
| Key-value metadata list | `DescriptionList` exists (23 files) but pages also hand-write `<dl>` (`DesignerPage.tsx:914`) | partly |
| Inline record header (name, status, security, owner) | `RecordPage.tsx:93`, Designer header, sharing page | none shared |
| Pagination with page size | `Pager` + local `Select` (`CatalogueSectionPage.tsx:326-347`, `RecordsPage.tsx:247`); ad hoc paging in 9 places | `Pager` lacks page-size and has no "first/last" |
| Badge / status / **security badge** | `Badge` tone only; header count pill (`AppShellLayout.tsx:165`); designer pill (`DesignerPage.tsx:1395`); lock/shield only in Documents | |
| Disclosure (expandable details) | 13 native `<details>` (`FieldSecuritySection`, `ExportJobCard`, Console pages), 8 `aria-expanded` buttons | styled differently each time |
| Empty state | dashed `EmptyState` (26) vs inline muted text | |
| Loading skeleton | one (`KpiTile`); everything else spinner `LoadingBlock` | |
| Toast / transient confirmation | none; success is a persistent `StatusMessage` | |
| Link as button | `buttonClass` (19) vs `<Link><Button>` (54) | accessibility defect |
| Stepper / wizard header | `ImportCenterPage`, `NewExportPage`, Setup | hand-built |
| Sticky action bar | `SaveBar` (`CatalogueWorkspaceLayout.tsx:108`), designer toolbars | |
| Dialog close icon | inline `<svg>` (`Dialog.tsx:77`), not `IconButton`/`ActionIcons` | | <!-- canadian-spelling: allow: Dialog is the component identifier -->

## 3. Props and API inconsistencies

| Issue | Detail |
|---|---|
| Change-handler naming | `Select.onValueChange`, `Checkbox/Switch.onCheckedChange`, `ToggleButtonGroup.onValueChange`, `Tabs.onValueChange`, `TextInput.onChange(event)`, `Pager.onPrevious/onNext`. Radix-style is consistent among the Radix wrappers; `TextInput` differs by design. Document it. |
| Label prop type | `Select.label` string/ReactNode, `Switch.label` string, `ToggleButtonGroup.legend` + `hideLegend`, `Pager.label` (landmark name), `Tabs.label`. Four names for "accessible name". |
| Accessible description | `Switch.describedBy` + `statusId`, `Checkbox.describedBy`; `Select` has `helpText/note/error` instead. Not uniform. |
| Size vocabulary | Button `md/sm`, Dialog `default/large`, Tabs `density`, IconButton `md/sm`, hard-coded `h-8`/`h-9`/`h-control`. | <!-- canadian-spelling: allow: Dialog is the component identifier -->
| Tone vocabulary | `StatusTone` = info/success/warning/danger; `Badge` adds `neutral`; `IconButton.tone` = default/danger; `Button.variant` has `danger`. |
| `PageHeader` | no `eyebrow`, `icon`, `size`, `id`/focus ref, `as` heading level; bottom margin `mb-4` hard-coded (`Surfaces.tsx:19`). |
| `Card` | `as` supports section/article/div; heading level fixed at h2 (`Surfaces.tsx:11`); padding fixed `p-5`; no `variant` ("plain", "flat", "outlined"). |
| `EmptyState` | `title` must be string while `Card.title` is ReactNode; no icon, no tone. |
| `DataTable` | no selection, no sort, no density, no row click; `emptyMessage` string only; `min-w-[32rem]` arbitrary. |
| `Dialog` | footer ordering left to callers; `locked` and `returnFocusTo` are good; no `side` option. |
| i18n | `Pager` accepts `noun` or `summary` render prop, other components read `uiText` internally. Fine, but callers pass strings in three styles. |

## 4. Token gaps (`design-tokens/src/tokens.css`)

Present: colour (primary, secondary, page, surface, text, muted, border, input-border, focus, danger, four status tone triplets), chart colours, control height (2), control and panel radii, three text sizes, font family, font scale. Dark theme overrides.

| Missing | Evidence in code | Proposal |
|---|---|---|
| Spacing scale (named gaps: stack, section, page) | `gap-1..6` ad hoc (103 x `gap-3`, 70 x `gap-4`, 5 x `gap-6`) | `--ui-space-*` and `--spacing-section` in `@theme`, applied by `Section`/`PageHeader` |
| Heading scale | `text-2xl` (page), `text-xl` (dialogue, wizard), `text-lg`, `text-base` (card) | `--ui-text-page-title`, `--ui-text-section-title`, `--ui-text-body` mapped in `@theme` |
| Body text token | `text-sm` 508 uses vs `text-control` 28 | alias `text-body-sm` or migrate to `text-control` |
| Elevation | `shadow-sm/lg/xl` (9 uses) | `--ui-shadow-raised`, `--ui-shadow-overlay` |
| z-index scale | `z-10, 20, 40, 50, [60]` | `--ui-z-sticky, -overlay, -dialog, -skip-link` |
| Motion | `duration-150`, `animate-spin/pulse`, `motion-reduce:` in 2 files; global reduce rule (`styles.css:63`) | `--ui-motion-fast`, one reduced-motion rule |
| Semantic surface tones | `bg-page` used for header strips, hover, chips | `--ui-surface-subtle`, `--ui-surface-hover`, `--ui-surface-selected` |
| Semantic colours for security | none | `--ui-security-*` (protected, restricted, step-up) validated by `contrast.ts` like status tones |
| Layout widths | `max-w-7xl`, `max-w-[100rem]`, `max-w-prose`, `w-44`, `[13.5rem]`, `[18rem]`, `[20rem]` | `--ui-width-page`, `-wide`, `-prose`, `-side-nav` |
| Border hairline | `border-line` doubles as decoration (tokens comment says decorative only) | explicit `--ui-hairline` vs `--ui-border-strong` |
| Hard-coded hex in app code | Console banner/alert (`App.tsx:139,145`), designer dot (`DesignerPage.tsx:1059`) | use status tone tokens |

Branding hook (`app-runtime/src/branding.ts:27-33`) sets only primary, secondary and font scale; any new token that must follow organization branding (for example an accent for selected nav) should go through `validateThemePairs`.

## 5. Accessibility conventions

Present and good: global `:focus-visible` outline (`styles.css`), skip link, `forced-colors` and `prefers-reduced-motion` blocks (`styles.css:56-72`), 40 px control height (exceeds WCAG 2.5.8), `StatusMessage` text prefix so colour is never the only cue plus live-region role (`Surfaces.tsx:41-53`), `DataTable` scroll region keyboard-focusable with caption, `Pager` live position text, `Button busy` keeps focus and `aria-busy`, `IconButton` requires `label`, dialogue focus return, chart data-table views, ESLint rules for native controls and literal text, axe checks documented in the PB-14 plan.

Absent or inconsistent: no shared skeleton with `aria-busy` semantics; no shared disclosure component (13 native `<details>`, 8 custom); `Link > Button` nesting (54); two ways to expose "current page" in navigation (underline-border on label in shell `AppShellLayout.tsx:226` and sidebar `GroupedSideNav.tsx:59`, both fine but duplicated); `Switch` status text is good but not required by type; `Badge` has no accessible-name guidance for icon-only use; `motion-reduce` applied in only two component files (global rule covers the rest); heading level of `Card` fixed at h2 so nested cards produce skipped or repeated levels.

## 6. Proposed target list (add or extend), inside Tailwind + tokens

| # | Component (new / extend) | Purpose | Replaces | Risk |
|---|---|---|---|---|
| 1 | `PageHeader` **extend**: `eyebrow`/`backTo`, `icon`, `headingRef`, `descriptionMaxWidth`, `compact` (sm actions), remove baked `mb-4` into a `PageLayout` gap | One header for all pages incl. benchmark and Console | H2-H5 patterns; 13 Console h1s; `DependencySectionPage`; `TranslationsPage` | Medium: 43 call sites; keep old props defaults, test snapshots |
| 2 | `Section` (new, open group): heading + optional description + actions + hairline, no border box | Replace Card as default grouping; Card stays for widgets | grouping-only `Card`s in Org Settings, Import/Export, Help, Sharing | Medium: visual change; roll out per feature |
| 3 | `Card` **extend**: `variant="plain"|"outlined"`, `headingLevel`, `padding` | Allow nesting-safe cards; allows gradual migration | local `rounded-panel` wrappers (12) | Low |
| 4 | `Toolbar` / `FilterBar` (new): search + filters + trailing actions + result-count sentence + clear | Benchmark filter row | `.records-search`, Dashboard, Audit, Records, Catalogue filters | Medium |
| 5 | `Pager` **extend**: optional page-size `Select`, `compact` variant; `useCursorPager` hook | One paging pattern | 9 ad hoc pagers, `usePageCursor` in dashboard | Low-Medium: cursor semantics differ (PB-06) |
| 6 | `ListRows` / `RowList` (new): hairline list with optional header strip, `RowActions`, selected/changed state | Benchmark list; notification lists; bordered-box lists | `EntryList`, `NotificationsPage`, 37 bordered boxes | Medium |
| 7 | `SidePanel` (new, the Radix dialogue primitive, non-modal or modal sheet) | Contextual detail/edit without losing list | `Dialog size="large"` uses, share and version dialogues | Medium-High: focus, mobile, a11y testing |
| 8 | `SecurityBadge` (new): classification, protected/PIN-locked, step-up required, shared; icon + text, tokens | Security integrated naturally | Documents' local lock/shield markup, ad hoc Badges | Medium: needs token validation and `NavigationIcons`/`ActionIcons` entries; Documents must not regress |
| 9 | `Badge` **extend**: `icon`, `size`, `dot`; `CountBadge` | Header bell pill, designer count pill | `AppShellLayout.tsx:165`, `DesignerPage.tsx:1395` | Low |
| 10 | `Disclosure` (new, `<details>`-based, styled) | Progressive disclosure of advanced/technical text | 13 `<details>`, 8 `aria-expanded` blocks | Low |
| 11 | `LinkButton` (new, TanStack `Link` + `buttonClass`) | Valid link-as-button | 54 `Link > Button` | Low; mechanical |
| 12 | `Skeleton` + `LoadingBlock variant="skeleton"` | Stable loading | spinner lines (111) | Low |
| 13 | `EmptyState` **extend**: `variant="open"|"dashed"`, `icon`, ReactNode title | Open empty state in lists | 26 uses plus inline paragraphs | Low |
| 14 | `Toast`/`Notice` region (new, one live region in app shell, auto-dismiss, `StatusMessage` tones) | Transient success feedback | persistent success `StatusMessage`s (e.g. catalogue "applied") | Medium: needs a11y policy for timing (2.2.1); keep persistent messages for errors |
| 15 | `StickyActionBar` (new, extracted from `SaveBar`) | Staged changes bar | `CatalogueWorkspaceLayout.tsx:102`, designer | Low |
| 16 | `Tabs` unify with `SideNavTabs` (`variant="underline"|"pills"|"sidebar"`) | One tab/nav-tab API | 2 components | Medium |
| 17 | `SideNavLayout` move from `features/support/components` to `packages/ui` | Navigation is a platform capability but lives in a feature; Organization, User, Help import it | cross-feature import via support | Low (eslint public-API) |
| 18 | `DescriptionList` **extend**: density, `Section` integration; replace hand `<dl>` | Key-value metadata | `DesignerPage.tsx:914` and other hand-written dl | Low |
| 19 | `Dialog` **extend**: use `IconButton` + `ActionIcons.close`, `size="small"` for confirmations | Remove inline svg | `Dialog.tsx:77` | Low |
| 20 | Tokens: spacing, heading scale, elevation, z-index, motion, widths, security colours | Section 4 | ad hoc classes | Medium: Tailwind `@theme` in both apps; validate with `contrast.ts` |
| 21 | ESLint rules: forbid `<Link><Button>`, hard-coded hex, native `<details>` outside `Disclosure`, direct `lucide-react` outside ui (Documents allow-listed) | Keep gains | `eslint.config.js:131-139` extension | Low |

Suggested order: tokens (20) -> `PageHeader` (1) -> `Section`/`Card` variants (2,3) -> `Toolbar`/`Pager`/`RowList` (4-6) -> `LinkButton`, `Badge`, `SecurityBadge`, `Disclosure` (8-11) -> `SidePanel` and `Toast` last (7, 14), because they add new interaction and need screen-reader testing.

## 7. Constraints to respect

- Preserve the Documents redesign (`docs/ui/DOCUMENTS_SECTION_REDESIGN.md`): `FileDropZone`, `FileTypeIcons`, `UploadList`, `DocumentRow` stay as they are; new components should be adoptable there later, not forced.
- Organization branding can only change validated tokens; new surface/accent tokens must be added to `contrast.ts` pairs and to dark theme.
- en/fr: every new component string goes into `packages/ui/src/i18n/{en,fr}.ts`; French labels run longer (test wrapping at 320 px and 400 % zoom).
- Existing standards apply: `FORM_CONTROL_LAYOUT_STANDARD.md` (field order and association) and the ESLint rules against native controls.
