# Application-wide visual design standard (proposal)

Status: **proposed, not approved, not implemented.** Part of the UI/UX Modernization work package (decision placeholder C-256; see `README.md` in this folder). Supersedes nothing until the owner approves; when approved it becomes a new section of `docs/ui/UI_CONSISTENCY_STANDARD.md` and the ESLint rules in `src/frontend/eslint.config.js` are extended to enforce it. Rendered reference: `mockups/00-design-standard-sheet.html`.

Visual references (owner decisions 2026-12-11): the **redesigned Dashboard** (mockup `mockups/01-shell-dashboard.html`, PG-006; approved visual direction) and the **Countries** page (`apps/web/src/features/organizations/components/catalogues/workspace/CatalogueSectionPage.tsx`). Everything below generalizes what those two pages already do; a page that already matches them is preserved, not redesigned.

## 1. Principles (owner direction, 2026-12-11)

1. Open layouts that blend into the page: headings and hairlines, not cards, group read-only content.
2. A container has a border only when it is interactive or modal (list, table, drop zone, dialogue, side panel, menu, selectable tile).
3. One primary action per view. Secondary, utility and destructive actions each have one treatment.
4. Keep the existing icons (`actionIcons.ts`, `navigationIcons.ts`, `fileTypeIcons.ts`); never import an icon library directly in a page.
5. Progressive disclosure: explanations live behind a disclosure or an info popover, never as permanent paragraphs.
6. Security is shown where it applies (a badge on the field, the document, the record), in one colour role, and never as a banner that stays.
7. Organization branding changes only the validated primary pair and the logo. Status, security, focus and danger colours are product constants.
8. Every string ships `en` and `fr` together (C-229). Layout must survive 30 % longer French labels.
9. WCAG 2.2 AA at 320, 768 and 1440 px and at 200 % and 400 % zoom. Visual inspection in the browser is part of "done" (CLAUDE.md §4Z).

## 2. Tokens

Existing tokens stay unchanged. Proposed additions to `packages/design-tokens/src/tokens.css` and the Tailwind `@theme` bridge in `apps/web/src/app/styles.css` (and the Platform Console copy):

| Token | Light | Dark | Purpose |
|---|---|---|---|
| `--ui-text-title` | 1.5rem / 1.2 / 600 | same | h1 (replaces ad hoc `text-2xl`, `text-xl`, `text-lg`, `text-base` h1s) |
| `--ui-text-section` | 1.125rem / 1.3 / 600 | same | h2 section headings |
| `--ui-text-body` | 0.9375rem / 1.45 | same | record values and prose |
| `--ui-space-1..8` | 4, 8, 12, 16, 24, 32 px (rem) | same | the only spacing values pages may use |
| `--ui-hairline` | `#e2e8f0` | `#1f2937` | row dividers and section rules (decorative; never a control boundary) |
| `--ui-hover` | `#f1f5f9` | `#111827` | hover for rows and ghost buttons |
| `--ui-selected` | `#eef2ff` | `#1e1b4b` | selected tile or segment background |
| `--ui-security` / `--ui-security-bg` | `#4c1d95` / `#f5f3ff` | `#ddd6fe` / `#2e1065` | protection indicators only |
| `--ui-elevation-menu` | `0 8px 24px rgba(15,23,42,.12)` | darker | menus, popovers, toasts |
| `--ui-z-sticky/-panel/-dialog/-toast` | 10 / 30 / 50 / 60 | same | one z-index ladder |
| `--ui-motion-fast` | 150 ms | same | disclosure and menu transitions; respects `prefers-reduced-motion` |

All new colour pairs must pass `packages/design-tokens/src/contrast.ts` (`validateThemePairs`) in both themes before they can be merged. The security pair above is 9.9:1 in light.

## 3. Typography

| Role | Size / line / weight | Where |
|---|---|---|
| Title | 24 / 1.2 / 600 | one h1 per page, with its navigation icon |
| Section | 18 / 1.3 / 600 | h2, followed by content, separated from the previous section by a hairline and 24 px |
| Body | 15 / 1.45 / 400 | record values, prose, menu and list text |
| Control | 14 / 20 / 500 | button labels, inputs, table cells |
| Label | 13 / 20 / 500 | field labels, table headers, eyebrow |
| Help | 12 / 18 / 400 | help, counts, timestamps in lists |
| Mono | 13 | references, keys, identifiers |

Rules: no `text-sm`/`text-xs` in pages (use the role classes); max line length 65ch for prose; tabular numerals for times and counts.

## 4. Spacing and layout

- Page width 80rem (1280 px) centred; organization and record pages use the full width, settings pages 64rem.
- Page padding 16 px, 24 px from 1024 px. Header to content 20 px. Between sections 24 px. Inside list rows 10 × 12 px. Between related controls 8 px, between fields 16 px.
- Record and form grids keep the four-column logical grid (CLAUDE.md §4I): one column below 640 px, two to 1023 px, four from 1024 px.
- Side panels are 22rem on desktop and become a bottom sheet below 900 px.

## 5. Page frame

Every page uses the shared `PageHeader` (extended):

```
eyebrow (organization · context)                          
[icon] Title                           [utility] [secondary] [primary]
lead, one sentence, max 65ch
```

- Breadcrumb replaces the eyebrow on nested pages (record, designer, catalogue section).
- Actions: at most one primary, any number of secondary (but prefer two), utilities as icon buttons after a separator, the rest in an overflow menu.
- Status text ("Last saved 2 min ago", "212 results") is help text under the header or in the toolbar, not a banner.

## 6. Actions

| Weight | Look | Use |
|---|---|---|
| Primary | filled `primary` pair | the one thing the page is for (Edit, Save, Publish, Create) |
| Secondary | outlined with `input` border | alternatives and frequent actions (Share, Cancel, Export on list pages) |
| Utility (ghost) | no border; icon-only allowed with accessible name and tooltip | Refresh, Clear filters, Copy, Preview, undo/redo |
| Destructive | danger text; filled danger only inside the confirmation dialogue | Delete, Remove, Deactivate, Revoke |

- Heights 40 px, 36 px in table rows and dense toolbars. Target size ≥ 24 px always (WCAG 2.5.8), 40 px wherever space allows.
- A `Link` never wraps a `Button` (invalid HTML, 54 occurrences today): use `LinkButton`.
- Disabled buttons appear only with a visible reason next to them; otherwise the action is absent.
- Overflow menu groups: item groups with labels, then a rule, then the destructive item last.

## 7. Status, integrity and security indicators

- Lifecycle: `Badge` with tone (neutral Draft, info Submitted, warning Archived, danger Deleted). Shown once per entity, next to the title.
- Integrity: quiet (icon + text in success colour) when verified; filled danger badge when not. Never a permanent "Verified" badge in every row (Documents already follows this).
- Security: the `security` colour role, with lock, key or unlock icons, only when protection exists: PIN protected, Encrypted, Unlocked with time left, Protected document, Restricted classification. No other use of that colour.
- Access scope: neutral badge with the eye or users icon ("Shared view · 4 of 12 fields", "Team owned").

## 8. Containers

Allowed: `RowList` (hairline rows, optional header strip), `DataTable`, `SidePanel`, `Dialog`, `Menu`, `FileDropZone`, selectable tiles, `StatusMessage` for a state the person must act on. Not allowed: `Card` as a grouping of read-only text under a heading (replace with h2 + hairline); nested cards; cards inside dialogues.

## 9. Forms and validation

Shared `Field`, `FieldRow`, `TextInput`, `Select`, `SearchableSelect`, `Checkbox`, `RadioGroup`, `Switch`, `ToggleButtonGroup` only (ESLint already forbids native controls). Label above, help below, error below the help in danger text with the icon. Required marked with the existing marker. Immutable values are read-only text with a lock icon and one `aria-describedby` sentence.

## 10. Lists, filters, pagination

Filters in one row (search first, then selects/segments, Clear last), results count as help text, `RowList` or `DataTable`, `Pager` with page size (25/50/100) and server cursors. Row actions: one icon-only overflow menu per row; one inline secondary action at most. Empty state: icon, one sentence, one action. Loading: `Skeleton` for lists and cards, `LoadingBlock` spinner only for whole-page waits.

## 11. Dialogues, side panels, menus, notifications

- `Dialog` for confirmations and short forms (≤ 5 controls). Title is a question or a verb phrase; consequence in one paragraph; primary or filled-danger on the right.
- `SidePanel` for multi-step or property editing that needs the page behind it (Sharing, section and field properties). Esc closes; dirty state asks first; focus returns to the trigger.
- `Menu` (existing Radix dropdown) for contextual actions; groups and a last destructive item.
- `Toast` (new): success and info after an action, one link, 8 s, pausable, `role=status`. Errors never toast: they stay in place as `StatusMessage`.
- Persistent notices (`StatusMessage`) only for states the person must act on (unsaved staged changes, locked content, fail-closed error).

## 12. Progressive disclosure and help

- `Disclosure` (new, wraps `<details>`): closed by default, heading states what it explains, optional summary text on the closed row ("· max 100 characters").
- `InfoPopover` (new): info icon next to a label; opens on hover and focus, dismissible with Esc, stays while hovered (WCAG 1.4.13); one paragraph.
- Trust and technical explanations (projection vs Authority journal, ADR references, correlation ids) go behind a disclosure with plain-language first paragraph and the precise statement second; auditors get the full detail in Security → Audit.

## 13. Accessibility and responsive behaviour (unchanged floors, restated)

Focus ring 2 px `focus` at 2 px offset on every interactive element; visible order equals DOM order (no CSS `order`); live regions for async results; no information by colour alone; 320 px without horizontal scroll; 400 % zoom reflows to one column; reduced motion honoured; `prefers-contrast` and `forced-colors` respected (borders and focus remain visible under Windows high contrast); every shared component verified in light and dark before adoption; NVDA and VoiceOver passes on the representative screens before each phase closes (PB-14).

Tab rows: no visible scrollbar when the row fits; on overflow the row scrolls with edge fades, arrow keys move between tabs, `scrollbar-width: thin`; a tab is never hidden by `overflow: hidden`.

## 14. Localization and branding

All visible text through the feature catalogues with `en` and `fr`; French reviewed by the §9 AI linguistic review of `docs/governance/CANADIAN_LANGUAGE_STANDARD.md`. Date, number and time-zone rendering through `useFormatter`. Branding: logo top-left, validated primary pair; the gallery (PG-069) shows every component in the default theme, a sample organization theme and dark.

## 15. Enforcement

ESLint (`src/frontend/eslint.config.js`): forbid `Link` wrapping `Button`, raw hex colours in `className`/style, direct `lucide-react` imports outside `packages/ui`, `text-sm`/`text-xs` in `apps/*`, `Card` without an `interactive` or `form` variant, raw `<details>`. Vitest: `contrast.test.ts` extended for the new pairs. Playwright: the PB-14 screenshot set extended with the record page, Activity Log and designer at the three widths.
