# UX modernization P0: foundation record

Status: implemented on branch `ux/p0-foundation` (draft pull request; not merged; P1 not started). Owner authorization: approval of the proposal revision 4 at commit `15d3792e` on `docs/ux-modernization-proposal` (2026-12-11), with P0 authorized alone.

Authoritative implementation reference: the approved proposal on `docs/ux-modernization-proposal` at `15d3792e`: `docs/ui/modernization/03-visual-design-standard.md` (tokens, typography, actions, containers, lists, panels, enforcement), `04-requirements.md` (A1 to A10, C12), `06-shared-component-architecture.md` (component contracts), `07-implementation-plan.md` section 9 (P0 execution plan) and `08-implementation-readiness.md`. The proposal branch is not merged; this record carries the traceability from each P0 deliverable to those requirement identifiers.

## 1. Scope delivered (requirement identifiers)

| Deliverable | Requirement | Where |
|---|---|---|
| Design tokens: type roles title / section / body copy, spacing scale, hairline, hover, selected, security pair, menu elevation, z-index ladder, motion | A1, A9 | `packages/design-tokens/src/tokens.css`; Tailwind bridges `apps/web/src/app/styles.css`, `apps/platform-console/src/app/styles.css` |
| Contrast validation of the product roles in light and dark | A1, A6 | `packages/design-tokens/src/contrast.ts` (`validateProductPairs`), `contrast.test.ts` |
| `PageHeader` extended (icon, eyebrow or breadcrumb, lead, primary / secondary / utilities / overflow) | A2 | `packages/ui/src/PageHeader.tsx` |
| `Section`; `Card` variants (`plain` default, `form`, `interactive`) | A3 | `packages/ui/src/Section.tsx`, `Surfaces.tsx` |
| `Toolbar`, `FilterBar`, `RowList`, `Pager` (page sizes 25 / 50 / 100, open-ended totals), `LinkButton`, `SecurityBadge`, `Disclosure`, `InfoPopover`, `Skeleton`, `KeyValueList` | A4 | `packages/ui/src/*` |
| `SidePanel` (non-modal, collapsible, resizable, bottom sheet below 900 px, dirty confirmation), `Toast` (one queue in the app shell), `Stepper`, `OverflowMenu` groups and destructive slot | A4, standard section 11 | `packages/ui/src/SidePanel.tsx`, `Toast.tsx`, `Stepper.tsx`, `Menu.tsx`; `ToastProvider` mounted in `apps/web/src/app/AppShellLayout.tsx` |
| Tabs overflow: no scrollbar when the row fits, thin scrollbar and edge fades on overflow, arrow keys, never `overflow: hidden` | C12 | `packages/ui/src/Tabs.tsx` |
| ESLint shared-component standard in warning mode with the violation inventory | A6, standard section 15 | `src/frontend/eslint.config.js` (`enterpriseforms/shared-component-standard`), section 4 below |
| Security glyphs in one shared icon set; the Documents feature's direct `lucide-react` imports re-pointed without glyph changes | A8 | `packages/ui/src/securityIcons.ts`, `apps/web/src/features/documents/components/*` |
| Component gallery PG-069: every shared component in every state, under light, dark, forced colours, a sample organization branding, `en` and `fr`, reduced motion, at 320 / 768 / 1440 px; standalone entry without the API | A7, A9, A10 | `apps/web/src/features/support/pages/GalleryPage.tsx`, `apps/web/gallery.html`, `src/frontend/playwright.gallery.config.ts`, `src/frontend/e2e-gallery/` |

Not in P0, by the owner's authorization: no application page migrated or redesigned (P1 to P5), no backend or API change, no migration, no change to `CLAUDE.md`, no dependency upgrade (the open Dependabot major bumps are deferred).

## 2. Decisions taken during P0

1. **Dark hover colour.** The proposal's dark `--ui-hover` (#111827) equals the dark surface and would be invisible; the next step of the ramp (#1f2937, also the dark hairline) is used. Validated by `validateProductPairs`.
2. **Spacing tokens.** The standard lists six values (4, 8, 12, 16, 24, 32 px) under the name `--ui-space-1..8`; six tokens `--ui-space-1` to `--ui-space-6` are defined. They equal Tailwind's `1, 2, 3, 4, 6, 8` steps, which pages keep using; the tokens exist for stylesheet use and for the lint rule a later phase may add.
3. **Product roles are not themeable.** Hover, selected, hairline and the security pair are fixed per theme and are validated against the theme in effect (default or an accepted organization theme) by `validateProductPairs`; organization branding never overrides them.
4. **`PageHeader` keeps its pre-P0 classes.** A first cut used the `text-title` and `text-body-copy` roles for the h1 and lead; the before-and-after screenshots showed every page shifting by a few pixels, so the legacy classes stay and P1 switches them page by page when it adopts the header. The one intentional visible change on existing pages is the Tabs overflow rule (C12): at narrow widths a long tab row now scrolls with edge fades instead of wrapping to a second line.
5. **Toast queue.** `ToastProvider` is mounted once in the app shell so P1 lanes can call `useToast()`; nothing shows a toast yet. Its `role="status"` region is always present and empty.
6. **Group B strings** live in the package-local catalogue `packages/ui/src/i18n/` (prefix `uiShared.`); Group A strings in `packages/i18n/src/catalogs/ui/` (prefix `ui.`). Both are `en` and `fr`, AI-reviewed per C-233.
7. **`SidePanel` width memory** uses localStorage under `ef.sidePanel.<storageKey>`; callers include the user id in the key so one person's layout is not another's (C11 pattern).
8. **Breakpoint `sheet`** (56.25 rem = 900 px) is added to both Tailwind bridges for the side panel's bottom-sheet rule (standard section 4).

## 3. Compatibility

Every existing export keeps its signature and output for current props: `Card` without a variant renders as before (it now carries `data-card-variant="plain"`), `Pager` with `totalCount` renders the same strings, `DescriptionList` keeps its structure, `Tabs` roles and locators are unchanged, `OverflowMenu` with `items` is unchanged, `PageHeader` with `title` / `lead` / `actions` renders the same classes and structure (decision 4 above). Existing unit tests, the shell tests and the gallery responsive spec pass unchanged.

## 4. Enforcement and adoption plan (how P1 to P5 adopt the standard)

The rule `enterpriseforms/shared-component-standard` (`src/frontend/eslint.config.js`) reports, as warnings in P0:

| Check | Meaning | Inventory on this branch |
|---|---|---|
| `lucideImport` | `lucide-react` imported outside `packages/ui` | see section 5 |
| `linkWrapsButton` | a `Link` or `a` containing a `Button` | see section 5 |
| `hexColour` | a raw hex colour in `className` or `style` | see section 5 |
| `textSizeUtility` | `text-sm` / `text-xs` in an application file | see section 5 |
| `cardWithoutVariant` | a grouping `Card` (no `variant`) | see section 5 |
| `rawDetails` | a raw `<details>` outside `Disclosure` | see section 5 |

Adoption: each phase PR that migrates a feature folder removes that folder's warnings and the lead adds a flat-config block that sets the rule to `error` for that folder (ESLint flat config: a later block for a narrower `files` glob overrides the severity). After P5 the rule is an error repository-wide and the deprecated exports (`DescriptionList`, the old `Pager` signature without page sizes, plain `Card`) are removed. The gallery is the acceptance reference: a component is adopted by a feature only after its gallery cell set (light, dark, forced colours, branded, `en`, `fr`, reduced motion) and its axe scan are green, and after the NVDA pass for `SidePanel` and `Toast` is recorded.

## 5. Verification record

Run on 2026-12-11 in the `ux/p0-foundation` worktree against the final P0 change set (base `origin/main` `f3b48712`).

### 5.1 Automated checks

| Check | Command | Result |
|---|---|---|
| Unit and component tests | `npx vitest run` (src/frontend) | 242 files, 1 758 tests passed |
| Type check | `npm run typecheck` | exit 0, all workspaces |
| Lint | `npx eslint .` | 0 errors; 874 warnings, all from `enterpriseforms/shared-component-standard` (see 5.2) |
| Production build | `npm run build` | exit 0; `apps/web/dist/gallery.html` is absent, so the gallery is not in the production bundle |
| Design-token contrast tests | `contrast.test.ts` | 21 tests passed, including the twelve new product-role pairs in light and dark |
| Gallery matrix | `npx playwright test -c playwright.gallery.config.ts` | 48 passed at 320, 768 and 1440 px (axe scan per section, keyboard specs) |
| Canadian spelling | `scripts/ci/check_canadian_spelling.py` | passed, 59 files |

### 5.2 Lint inventory (warning mode, no remediation in P0)

| Check | Warnings |
|---|---|
| `textSizeUtility` (`text-sm` / `text-xs` in application files) | 572 (487 + 85) |
| `cardWithoutVariant` | 232 |
| `linkWrapsButton` | 54 |
| `rawDetails` | 12 |
| `hexColour` | 4 |
| `lucideImport` | 0 (the Documents feature was moved to the shared icon sets in P0) |

By area: form-designer 155, platform-console pages 138, imports 94, organizations 83, form-records 70, support 50, sharing 44, security-operations 43, exports 36, jobs 35, documents 28, audit 15, search 13, identity 12, `form-catalog` 11, organization-offboarding 11, user-preferences 11, related-forms 8, teams 7, dashboard 4, console app 3, web app 3. The adoption plan in section 4 escalates each folder to `error` in the phase that migrates it. Known gaps of the warning-mode checks (review finding 9): `linkWrapsButton` inspects direct children only, `textSizeUtility` does not match line-height suffixes such as `text-sm/5`, `cardWithoutVariant` reports a spread `<Card {...props}>`, and `hexColour` ignores template literals; the counts above are therefore a lower bound.

### 5.3 Before-and-after evidence for existing pages

Twenty screenshots (ten pages at 1440 px and 390 px, owner persona, same organization data) were taken from a main build (`f3b48712`, web on port 8291) and from the P0 build served by Vite against the same API, then compared pixel by pixel. Files: `C:/t/ux-p0-evidence/before`, `after` and `diff` (outside the repository).

| Result | Pages |
|---|---|
| Pixel-identical (15) | designer desktop, forms both, help both, notifications both, organization both, preferences both, record desktop, records both, security both |
| Live data only (2) | dashboard desktop and phone: the activity counts changed between the two captures (43 vs 39 events); the layout is unchanged |
| Negligible (1) | designer phone: 28 pixels |
| Intentional, approved (1) | record phone: the Details / Documents / Sharing tab row now scrolls on one line instead of wrapping (C12 tab overflow); the page is 48 px shorter |

An earlier capture showed a shift of a few pixels on every page, caused by the PageHeader adopting the new title and body-copy tokens; the PageHeader was reverted to its pre-P0 classes (decision 4) and the capture repeated.

### 5.4 Accessibility verification

- Automated: axe scans pass on every gallery section at all three widths; keyboard specs cover Tabs arrow keys, Disclosure Enter/Space, InfoPopover Esc, Pager page-size select, RowList selection and FilterBar Clear; component tests cover SidePanel focus return, resize keyboard handling and the unsaved-changes prompt, Toast live region and dismissal, Stepper `aria-current`.
- Reduced motion, forced colours, dark theme, 200 % text size and sample branding are exercised through the gallery controls.
- **Manual NVDA pass for SidePanel and Toast: NOT PERFORMED.** NVDA is not installed on the build machine, so this P0 exit requirement remains an outstanding blocker; it is not claimed as passed.

### 5.5 Independent review

See section 6.

## 6. Independent review (2026-12-11)

A separate reviewer agent that did not implement the change reviewed the full diff against the proposal, the P0 scope and the accessibility, compatibility, test, security and i18n requirements. Fourteen findings; the three material ones and nine of the minor ones were resolved before this record was closed.

| # | Severity | Finding | Resolution |
|---|---|---|---|
| 1 | Material | Section 5 of this record was an empty placeholder | Filled (section 5) |
| 2 | Material | SidePanel resize handle had no `aria-valuenow` until the first resize (focusable separator without a value) | `aria-valuenow` now reports the default width before any resize |
| 3 | Material | Tabs edge fades (`mask-image`) could cover the focus ring of an edge tab and remained active under forced colours | Fades are disabled under `forced-colors`; the active tab is scrolled clear of the fade zone |
| 4 | Minor | In-app gallery controls wrote the real theme preference and replaced the organization branding | Theme, branding, language and text-size controls render only on the standalone page |
| 5 | Minor | Pager does not carry filter-bound cursor state as the architecture document describes | Deviation recorded here: the cursor model is unchanged in P0 (callers keep `hasPrevious` / `hasNext`); P1 decides with the first list migration |
| 6 | Minor | `Toolbar controlsOnly` uses `role="toolbar"` without arrow-key roving focus | Deferred, recorded: use `controlsOnly` for at most two controls; a roving-focus toolbar is a P1 item if a migrated page needs it |
| 7 | Minor | InfoPopover mixed the tooltip and disclosure patterns | Disclosure pattern only (`aria-expanded` / `aria-controls`, panel has no `tooltip` role) |
| 8 | Minor | New Pager and FilterBar rows used `items-end`, which the form control layout standard forbids in applications | FilterBar row uses `items-start`; Pager places its buttons in the page-size field's own actions slot |
| 9 | Minor | Lint rule gaps: `linkWrapsButton` checks direct children only; `textSizeUtility` misses `text-sm/5`; `cardWithoutVariant` flags a spread `<Card {...props}>`; `hexColour` ignores template literals | Recorded in section 4 as known gaps of the warning-mode inventory; tightened when the rule is escalated to `error` |
| 10 | Minor | SidePanel captured the opener in a passive effect that runs after Radix moves focus | Captured in a layout effect |
| 11 | Minor | Unused catalogue key `ui.section.actionsGeneric` | Removed from both languages |
| 12 | Nit | Typographic apostrophe in one French string; OverflowMenu docstring; `primary={null}` treated as a structured action | All three fixed |
| 13 | Nit | Documents feature aliases shared icons under the old glyph names | Kept for the zero-visual-change move; P1 uses the semantic names directly |
| 14 | Nit | In-app gallery mounted a second ToastProvider inside the shell's | The gallery provides its own queue only on the standalone page |

Verified by the reviewer: scope limited to tokens, bridges, `packages/ui`, catalogues, lint, gallery, documentation and the Documents icon re-point; no dependency, lock file, CLAUDE.md, API, authorization or transport change; backward compatibility of PageHeader, Pager, DescriptionList, Card, OverflowMenu and the shell-level ToastProvider; tokens additive; gallery excluded from the production bundle; `en` / `fr` parity; localStorage holds only panel width and collapsed state.

After the fixes: targeted tests 81 passed, full suite re-run (section 5.1), lint 0 errors / 874 warnings, typecheck clean, gallery matrix 48 passed.
