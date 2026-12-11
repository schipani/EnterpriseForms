# Proposed shared component architecture

Status: proposal. Builds on `05-shared-component-assessment.md` (Agent 2) and the ADR-ARCH-001 frontend rules (CLAUDE.md §4U.4, §4Z). No new frontend dependency; Tailwind v4 over the `--ui-*` token bridge stays the only styling system; Radix primitives already present (DropdownMenu, `Dialog`) are reused.

## 1. Package layout (unchanged packages, new modules)

```
packages/design-tokens/src/tokens.css        + spacing, heading, hairline/hover/selected, security, elevation, z-index, motion tokens
packages/design-tokens/src/contrast.ts       + new pairs validated in light and dark
packages/ui/src/
  Surfaces.tsx        PageHeader (extended), Section (new), Card (variants: interactive | form), StatusMessage
  Toolbar.tsx         Toolbar, FilterBar (new)
  RowList.tsx         RowList, RowListHeader (new; the Countries list extracted)
  Pager.tsx           Pager + page-size (moved out of Surfaces, extended)
  Button.tsx          Button (unchanged API) + LinkButton (new) + IconButton (new, thin wrapper)
  Badge.tsx           Badge + SecurityBadge (new; lock/key/unlock glyphs move here from Documents)
  Disclosure.tsx      Disclosure, InfoPopover (new)
  SidePanel.tsx       SidePanel, Stepper (new; Radix `Dialog` non-modal mode, bottom sheet < 900 px)
  Toast.tsx           ToastProvider, useToast (new; role=status queue, one at a time)
  Skeleton.tsx        Skeleton (new)
  KeyValueList.tsx    DescriptionList renamed/extended with columns
  Menu.tsx            OverflowMenu groups + destructive slot (extend)
  Tabs.tsx            counts and hidden-when-unpermitted (extend)
  index.ts            exports; nothing from apps
packages/ui/src/i18n/  en + fr for every new string (close, dismiss, show more, loading, page size…)
```

## 2. Component contracts (summary)

| Component | Props (essentials) | Accessibility | Replaces |
|---|---|---|---|
| `PageHeader` | `title`, `icon?`, `eyebrow? \| breadcrumb?`, `lead?`, `primary?`, `secondary?`, `utilities?`, `overflow?` (menu items) | one h1; actions in a `toolbar` role group with a name | 8 header patterns; Console h1s; designer `<p>` title |
| `Section` | `title`, `level=2`, `summary?`, `actions?`, `rule=true` | heading hierarchy; actions named by the section | grouping-only `Card`, `h2 text-xl` ad hoc |
| `Toolbar` / `FilterBar` | children slots `start`, `end`; `FilterBar` takes `search`, `filters[]`, `onClear`, `resultsText` | `search` landmark optional; Clear announces | ad hoc filter rows (Records, Audit, Users, Imports) |
| `RowList` | `items`, `renderRow`, `header?`, `emptyState`, `loading` (skeleton), `selectable?` | `ul`/`li`, optional `aria-label`, row focus for selectable | Countries hand-coded list, Documents list markup, Sharing list |
| `Pager` | `cursorState`, `pageSize`, `pageSizes=[25,50,100]`, `onPageSize`, `total?` (open-ended "of many" when the server cannot scope a count) | `nav` with name; disabled Previous keeps focus; cursor carries the filter set | 9 hand-rolled Previous/Next |
| `LinkButton` | `to`, `params`, `variant`, `size`, `icon` | an `a` styled as a button | 54 `Link`+`Button` nestings |
| `IconButton` | `label` (required), `icon`, `variant=ghost\|outlined`, `size` | `aria-label` enforced by type; tooltip optional | ad hoc icon buttons |
| `SecurityBadge` | `kind: pin \| encrypted \| unlocked \| protected \| classification`, `expiresAt?` | text always present, colour never alone | Documents local badges, record summary badges |
| `Disclosure` | `summary`, `detail?` (closed-row summary), `defaultOpen`, `onToggle` | native `details`/`summary`, chevron is decorative | 13 raw `<details>`, permanent help paragraphs |
| `InfoPopover` | `label`, `children` | opens on hover and focus, Esc closes, hoverable (1.4.13) | inline paragraphs under controls |
| `SidePanel` | `title`, `icon?`, `open`, `onClose`, `footer?`, `dirty?` (confirm on close), `size=md`, `collapsible?`, `resizable?` (min 20 rem, max 50 vw, remembered per user) | `dialog` non-modal with `aria-labelledby`; focus trap optional; returns focus; resize handle is a `separator` with `aria-valuenow` and arrow keys | large `Dialog` uses (sharing, field config modal) |
| `Tabs` (existing, extended) | `overflow="scroll"` | arrow keys, edge fades, thin scrollbar only on overflow | ad hoc tab rows |
| `Stepper` | `steps[]`, `current` | `ol` with `aria-current=step` | wizard headers in Imports/Exports/Sharing |
| `Toast` | `useToast().show({ tone, text, link?, duration=8000 })` | `role=status`; errors refused at type level | none (new) |
| `Skeleton` | `lines`, `width?` | `aria-busy` on the container, text alternative | `LoadingBlock` in lists and cards |
| `KeyValueList` | `items[{term, detail}]`, `columns=1..3` | `dl` | `DescriptionList` |
| `OverflowMenu` | `groups[{label?, items[]}]`, `destructive?` | Radix menu; destructive last | ad hoc action rows |

## 3. Dependency rules (enforced by ESLint and the architecture tests)

- `packages/ui` and `packages/design-tokens` import nothing from `apps/*`, `packages/api-client`, `form-renderer` or `form-designer`.
- `form-renderer` and `form-designer` consume `packages/ui` only through its public index; the designer's `SidePanel` host lives in `apps/web/src/features/form-designer`, the panel component in `packages/ui`.
- Features compose pages from `packages/ui` + their own `components/`; no page-local button, badge, table or menu styling (rule: no raw control classes, no `text-sm`, no hex).
- Icons: `actionIcons`, `navigationIcons`, `fileTypeIcons` only; new glyphs (lock, key, unlock, shield, section, folder, link, grip) are added there once.
- All server I/O stays on the PB-07 request coordinator; no component in `packages/ui` fetches.

## 4. Migration approach

1. Add tokens and the new components behind their own exports; nothing existing changes behaviour.
2. Gallery PG-069 renders every component in three themes; axe and screenshot tests are added there first.
3. Adopt per feature (phased plan in `07-implementation-plan.md`); each adoption PR removes the local implementation it replaces and adds the ESLint rule that prevents its return.
4. `Card` becomes a thin wrapper that logs a lint error when used without a variant; after the last migration, the plain variant is removed.
5. `DescriptionList` and `Pager` keep backward-compatible exports for one phase, then the old names are deleted.

## 5. Risks specific to the component layer

| Risk | Mitigation |
|---|---|
| `SidePanel` non-modal dialogue semantics vary across NVDA/VoiceOver | Build it first in the gallery; manual screen-reader pass before any feature adopts it |
| Toast live region collides with existing `announce` regions in the designer | One global `role=status` queue owned by the app shell; designer announcements route through it |
| Token additions shift spacing in pages not yet migrated | New tokens are additive; no existing token value changes |
| Dark theme pairs for the security colour | Validated in `contrast.ts` before merge; branding never overrides them |
| French label length in `Toolbar`/`FilterBar` rows | Wrap allowed; screenshot tests run in `fr-CA` as well as `en-CA` |

## 6. One design system, no page-specific exceptions (revision 3)

The redesigned Dashboard is built from the same catalogue as every other page: `PageHeader` (extended), `Section`, `RowList`, `KpiTile` restyled as a strip through tokens, `Pager`, `Charts`, `Disclosure` for the chart table view, and the PB-07 per-card refresh it already has. There is no Dashboard theme, no Dashboard-only component, no conditional branch keyed on the page and no second token set. The guarantees that matter are functional, not visual: the Dashboard's widgets, metrics, data, permissions, role variants, links and refresh behaviour are inventoried before the redesign and checked off in the PR, and its existing unit and Playwright tests stay green. Deprecated defaults (plain `Card` as grouping, old `Pager` signature, `DescriptionList`) are retired once the last page, including the Dashboard, has moved.

## 7. Section kinds without rework (revision 4, OD-UX-3)

The designer resolves a section's kind through one function and one registry in `apps/web/src/features/form-designer`:

```ts
type SectionKind = "standard" | "documents" | "related";            // future: "thoughts"
sectionKind(section: LayoutSection): SectionKind                    // option A: by shape; option B: sectionType ?? shape
sectionKinds: Record<SectionKind, { label, icon, addMenu, canvasChip, panelSettings, validate }>
```

Option A ships the resolver reading shape only. Option B (P6) adds `sectionType` to the layout schema and validator and makes the resolver prefer it; the registry, canvas, panel and add menu do not change. A future Thoughts section registers one entry and its own panel settings; nothing in this program implements it.

## 8. Theme, preference and branding matrix (revision 4, A9)

Every component in `packages/ui` is rendered in the gallery under: light; dark; `forced-colors: active`; one sample organization theme (validated primary pair and logo); `en` and `fr`; `prefers-reduced-motion: reduce`. The matrix is a Playwright project in the gallery, not a per-page test; a component that fails any cell is not adopted by a feature.