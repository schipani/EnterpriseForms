# UX modernization P0: foundation record

Status: implemented and closed out on branch `ux/p0-foundation` (draft pull request #149; not merged; P1 not started; awaiting the owner's acceptance). Closure record: sections 7 to 10. Owner authorization: approval of the proposal revision 4 at commit `15d3792e` on `docs/ux-modernization-proposal` (2026-12-11), with P0 authorized alone.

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

**Closure finding on the 28 px designer-phone difference.** All 28 differing pixels are one-grey-level changes (for example 133 to 134) on the rounded corners of the Form Designer toolbar buttons, with no layout movement. Cause: run-to-run anti-aliasing noise in the capture harness, not a P0 change. Evidence: (1) the P0 production build, served by `vite preview`, still showed 28 px against the main baseline, which rules out the earlier suspicion that dev-server versus production CSS caused it; (2) a second capture of the unchanged main baseline differs from its own first capture by the same 28 px on the same page; (3) compared with that second baseline capture, the P0 production build has 0 px difference on the designer, so no component, token or class change is involved (Button, radius and border tokens are unchanged in the P0 diff). Nothing needed correcting. Remaining differences against the fresh baseline: 17 of 20 pages pixel-identical; dashboard desktop and phone differ by live activity data (the unchanged main baseline differs from itself between captures: 3 223 px versus 3 151 px tall); record phone is the approved tab-overflow change.

### 5.4 Accessibility verification

- Automated: axe scans pass on every gallery section at all three widths; keyboard specs cover Tabs arrow keys, Disclosure Enter/Space, InfoPopover Esc, Pager page-size select, RowList selection and FilterBar Clear; component tests cover SidePanel focus return, resize keyboard handling and the unsaved-changes prompt, Toast live region and dismissal, Stepper `aria-current`.
- Reduced motion, forced colours, dark theme, 200 % text size and sample branding are exercised through the gallery controls.
- **Manual NVDA pass for SidePanel and Toast: NOT PERFORMED.** NVDA is not installed on the build machine. The owner has approved deferring it from a P0 exit requirement to a mandatory acceptance requirement before first production-facing adoption (section 7). It is not claimed as passed.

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

## 7. Owner-approved deferral of the manual NVDA verification

Decision (owner, 2026-12-11, in reply to the P0 completion report): the manual NVDA verification of SidePanel and Toast is deferred from a P0 exit requirement to a **mandatory acceptance requirement before their first production-facing adoption**.

- Status of the verification: **not performed, not passed, not complete.** Nothing in this record, the pull request or any later report may describe it as passed until the owner or a named tester records the result of the script in section 8.
- Component under test, first adoption (Revision 4 plan): Toast is first used by G7 (post-action success messages) in P1, so the Toast part of the script gates G7. SidePanel is first used for sharing entry in P2 or by the designer and sharing panels in P4 and P5, so the SidePanel part gates that adoption. The VoiceOver pass remains a separate item for when a Mac is available.
- What exists today instead: component tests for roles, names, focus return, live-region content and keyboard resizing, and axe scans of the gallery at 320, 768 and 1440 px. These do not replace a screen-reader pass.
- Production-facing surface today: `ToastProvider` is mounted once in the application shell, so every signed-in page contains one empty `role="status"` region named "Notifications". No feature calls `useToast` yet, so nothing is announced. The owner can decide whether to keep the mount (recommended, so G7 needs no shell change) or to move it to the first adopting PR.
- Result template: record the date, tester, NVDA version, browser and pass or fail per step in this section; do not edit the script.

## 8. Manual NVDA test script (Windows)

Setup: NVDA (current release) with Firefox or Chrome. From `src/frontend` run `npm run dev -w apps/web -- --host 127.0.0.1 --port 5198 --strictPort` and open `http://127.0.0.1:5198/gallery.html` (standalone gallery, no sign-in, synthetic data). Use the default NVDA speech settings. Find the controls with Tab or with NVDA browse mode (`B` for buttons); Esc must not be consumed by NVDA, so use focus mode where noted.

**Toast** (section "Dialogue, side panel, toast and overflow menu", buttons "Info toast" and, in the page header, "Show a toast")

| Step | Action | Expected |
|---|---|---|
| T1 | Focus "Show a toast" and press Enter | NVDA announces the toast text ("Saved. This toast is synthetic.") without moving focus; focus stays on the button |
| T2 | Press Enter again twice quickly | Only the latest toast is read; no repeated or overlapping announcements |
| T3 | Press Tab until a toast is visible, then Tab into it | A "Dismiss" button is reachable and named; the toast does not disappear while focus is inside it |
| T4 | Activate "Dismiss" with Enter | Toast closes; focus returns to a sensible control (not lost to the page start) |
| T5 | Show a toast and wait about 8 seconds without interacting | Toast disappears on its own; nothing is announced on removal |
| T6 | In browse mode, search for the "Notifications" region | It exists, is named, and is empty when no toast is showing |
| T7 | Turn on "Reduce motion" in Windows (Settings, Accessibility, Visual effects, Animation effects off) and repeat T1 | Toast appears without animation and is announced the same way |

**SidePanel** (button "Open side panel")

| Step | Action | Expected |
|---|---|---|
| S1 | Activate "Open side panel" | NVDA announces a dialogue named "Sample panel" with its description ("Collapsible and resizable."); focus moves into the panel |
| S2 | Press Tab repeatedly | Focus visits Close, Collapse, the resize handle, then the footer "Done" button; it can also leave the panel (non-modal), and Shift+Tab returns |
| S3 | Focus the resize handle | NVDA announces "Resize panel" (or the localized name), separator, vertical, with a width value and the hint |
| S4 | Press Left Arrow, then Right Arrow, then Home and End | The announced value changes with each press (Left widens, Right narrows, Home and End jump to the limits) and never goes below the minimum |
| S5 | Activate "Collapse panel" | The panel shrinks to a rail; NVDA announces the state change; an "Expand panel" button is reachable; the panel content is no longer read |
| S6 | Activate "Expand panel", then press Esc in the panel | Panel reopens, then Esc closes it and focus returns to "Open side panel" |
| S7 | Open the panel, activate "Done" | Panel closes; focus returns to "Open side panel" |
| S8 | Narrow the window below 900 px and reopen the panel | It appears as a bottom sheet; name, description and order of controls are unchanged; no horizontal scrolling |

Record any step that fails, with the NVDA output heard, as a defect against the component before its first adoption. The unsaved-changes prompt of SidePanel is not demonstrated in the gallery; test it at the first adopting page.

## 9. P0 closure record (2026-12-11)

| Item | Result |
|---|---|
| Latest `origin/main` | `f3b48712`, unchanged since the P0 branch was created; no commits to integrate |
| DS-2a PR #139 | Merged on 2026-12-11 as `3addb032`, already contained in `f3b48712`; PR #131 to #133 and #128 to #130 are drafts or documents that do not touch these frontend files |
| Integration | Branch is 0 behind and 1 ahead of main before closure; no merge or rebase was needed and no conflicts exist |
| Code commit | `75b51f18`. The closure commit (this record, the manifest digest fix) is the head of the pull request |
| CI on `75b51f18` | Analyze (actions, csharp, javascript-typescript, python), CodeQL, .NET build and tests, Frontend lint, typecheck, tests, build and client drift, Docker Compose profiles: all passed. "Specifications, manifest and integrity vectors": **failed** |
| Cause and fix | `scripts/ci/canadian-spelling.json` is pinned by digest in `spec-files.json`, and P0 had registered the new record in it without refreshing the digest. The closure commit updates that one digest, the same step earlier commits take when they edit this file. `scripts/validate-specifications.py --strict` now passes locally. The CI result of the closure commit is recorded in the pull request description |
| Branch protection | Repository ruleset "main, Level 2 protected branch": required signatures, linear history, pull request required (no approvals required, thread resolution required), strict required status checks: Specifications, .NET, Frontend, Docker Compose. The legacy branch-protection endpoint reports "not protected"; the ruleset is the active control. The pull request stays blocked until all four checks pass on the final head |
| Re-verification after closure edits | Full `npx vitest run` (242 files, 1 758 tests), typecheck, `npx eslint .` (0 errors, 874 warnings), production build and the 48-test gallery matrix were all re-run on the final code and passed before the closure commit; the closure commit changes only documentation and one manifest digest |
| Visual regression | Section 5.3: the 28 px difference is capture noise; all other differences are approved changes or live data |
| Independent review | Completed (section 6): 14 findings, all material resolved, minor items fixed or recorded. The closure changes since the review are documentation, one manifest digest and the removal of the leftover evidence server; they do not alter reviewed code |
| Housekeeping | `C10ShareExpiryRestoreTests.cs` and `C10ShareNaturalExpiryTests.cs` were confirmed zero-byte and untracked, then deleted from the main checkout; no other file outside the P0 scope was removed. The leftover Vite dev server I started for screenshots was stopped by process id |
| Remaining blockers | (1) Manual NVDA verification: deferred by the owner, mandatory before first adoption (section 7). (2) Owner acceptance of P0 and explicit authorization of P1. (3) Required checks on the final head. No other open blocker |
| Merge readiness | Not merged and not to be merged without the owner's instruction. Technically ready once the four required checks pass on the final head and the owner accepts; a pull request is required by the ruleset and a signed squash or merge is the owner's choice |

## 10. Reconciliation of the recommended P1 plan with Revision 4

### 10.1 Correction to the completion report

The P1 plan in the P0 completion report mislabelled the approved lanes and must be disregarded. It assigned the records list and record workspace to L1 and L3, the forms catalogue and designer panels to L2 and L4, and the Platform Console to L6. In Revision 4 (`07-implementation-plan.md` sections 1 and 7): L1 is the record frame (P2), L2 the Activity Log (P3), L3 designer sections and L4 the field panel (both P4), L5 admin pages (P1 and P5), L6 the sharing panel (P5) and L7 the Dashboard (P1). The report also implied redesigning the Countries page and migrating the records list and forms catalogue, which Revision 4 does not do: Countries remains a visual reference, and a page changes only if the G0 deficiency assessment finds a deficiency.

### 10.2 Approved phases (unchanged)

| Phase | Scope (Revision 4) | Lane |
|---|---|---|
| P0 Foundation | Tokens, shared components, gallery, lint in warning mode | Done (this record) |
| P1 Application frame | B1 to B3 shell, Dashboard redesign and notifications; G0 deficiency assessment; G1 Organization Settings sections that do not meet the standard; G5 Platform Console; G6 sign-in; G7 banners and Toast adoption; A5 button hierarchy; G8 shared dialogues, menus and tables, checked by lint | L7 and the P1 part of L5 |
| P2 Record page | C1 to C12 (C3 with the visibility rule); SidePanel for sharing entry only | L1 |
| P3 Activity Log | D1 to D4, D8 to D10, D12, D13 frontend; D5, D7, D14 backend; D6 only if approved | L2 |
| P4 Designer sections and field properties | E1 to E4, E6 to E11, F1 to F12 | L3, then L4 |
| P5 Remaining deficient pages and shared patterns | G2 sharing panel, G3 search, G4 import and export, residual cleanup, lint to `error`, removal of deprecated exports | L5 remainder, L6 |
| P6 | E5 explicit `sectionType`, separate authorization | none yet |

### 10.3 Recommended P1 execution (aligned with Revision 4, needs authorization)

1. **Lane L7, Dashboard (B2, B4).** Starts immediately. Original scope only, all functionality and permissions preserved, existing `Charts` axis behaviour kept, no new features. Exit: owner accepts it against mockup 01 in the browser; existing unit and Playwright tests green; screenshots at 320, 768 and 1440 px.
2. **Lane L5, P1 part.** Step 1, G0 deficiency assessment of the candidate pages (read-only, no code changes), now including the offboarding and security-operations pages because #139 has landed. Step 2, in separate pull requests: B1 shell restyle through tokens, B3 notifications and the bell menu on `RowList`, G1 non-conforming Organization Settings sections, G5 Platform Console and its eight hard-coded colours, G6 sign-in, G7 Toast adoption and removal of non-actionable banners, with A5 and G8 applied only to the pages that change. G4 (import and export wizards) stays in P5 even though lane L5 spans both phases.
3. **Two lanes at once**, with the lead integrating: L7 and L5 touch disjoint folders (`dashboard` versus the app shell, `notifications`, `organizations`, `identity`, Platform Console), the owner's limit of two concurrent Sonnet agents holds, and the Dashboard lane does not touch the shell files L5 owns.
4. **Estimate and exit gate** are Revision 4's: 3 / 5 / 8 sessions; every changed page has one `h1` through PageHeader, grouping-only cards gone from the assessed areas, Dashboard accepted by the owner, screenshots reviewed by the owner.
5. **Phase boundaries.** Revision 4's suggested pairing (L5 with L7, then L1 with L3, then L2 with L4, then L6 with P5 cleanup) spans phases. Each later phase still needs its own explicit authorization, and a cross-phase pairing is possible only when both phases are authorized. P3 stays after P2 because the Activity tab lives in the record frame; L4 does not run with L3 until the designer header and section panel host has merged.

### 10.4 Deviations from Revision 4 and why

| # | Deviation | Reason | Owner decision |
|---|---|---|---|
| 1 | SidePanel, Toast, Stepper and OverflowMenu were built in P0, although the Revision 4 phase table lists SidePanel and Toast under P2 | Revision 4 section 9 step 3 and the owner's P0 authorization both place them in P0; the phase table is inconsistent with its own P0 plan | None needed; recorded for traceability |
| 2 | `Pager` does not yet carry filter-bound cursor state (P0 plan step 2); it keeps `hasPrevious` / `hasNext` | No consuming page exists yet and the cursor contracts live in each feature (Audit Explorer); designing it without a consumer risks a wrong shape | Implement with the first list adoption in P1 or with D5 in P3, whichever comes first |
| 3 | `EmptyState` was not extended (A4 says "extend") | No deficiency was identified during P0; the gallery shows the existing component | Revisit under G0; extend only for an identified deficiency |
| 4 | Exit gate says "lint rules on" and "no page changed yet"; P0 ran lint in warning mode and changed Tabs and the shell wrapper | The owner instructed warning mode; C12 tab overflow lives in the shared `Tabs`, and the plan's Toast queue lives in the shell | None; both are intended and documented |
| 5 | NVDA pass on SidePanel and Toast recorded in P0 (plan step 3) is deferred | Owner-approved on 2026-12-11 (section 7) | Already decided |
| 6 | Proposed addition: share the G0 assessment with the owner before any P1 page change, even though Revision 4 only says assessment precedes change | The assessment decides which pages P1 touches; a checkpoint avoids work on already-conforming pages | Owner may waive; not required by Revision 4 |

Not changed: phase names and scope, requirement identifiers, lane ownership, the rule that already-conforming pages are not touched, and the Countries page, which stays a visual reference.

## 11. P1 approved extensions (owner decision 2026-12-12)

Two presentation components built locally by the Dashboard lane (L7) in P1 were promoted to `packages/ui` on the owner's decision of 2026-12-12. Both are generic: no business logic, no API call, no authorization decision; every visible string is passed in by the caller or comes from the shared catalogue (`packages/i18n/src/catalogs/ui/`, prefix `ui.`, the Group A approach that `Pager`, `EmptyState` and `DataTable` use). No existing P0 contract changed. Gallery section "KPI strip and chart panel (P1 extensions)" in PG-069 shows ready, loading and failed states, a four-metric strip, an empty strip, a panel with an error node and a level-3 region panel. Unit tests: `packages/ui/src/KpiStrip.test.tsx`, `ChartPanel.test.tsx`.

### 11.1 `KpiStrip` (`packages/ui/src/KpiStrip.tsx`)

Summary metrics as one open strip: hairlines above, below and between cells, no cards (standard section 5). The strip is a `section` named by `label`; while any cell loads it carries `aria-busy` and exactly one polite `role="status"` (the cell placeholders are decorative), so first paint has one live region, not one per metric. A failed cell shows "Unavailable" and never a zero.

| Prop | Type | Meaning |
|---|---|---|
| `label` | `string` (required) | Accessible name of the strip (no visible heading) |
| `items` | `KpiStripItem[]` (required) | `{ key, label, value: ReactNode, detail?: ReactNode, loading?: boolean, failed?: boolean }` per metric |
| `actions` | `ReactNode` | Controls above the strip, right-aligned, in a `group` named `"{label} actions"` (`ui.section.actions`) |
| `loadingLabel` | `string` | Text of the single status; default `ui.kpi.loadingAll` ("Loading summary" / « Chargement du résumé ») |
| `describedBy` | `string` | Id of a caller-owned element that describes the strip (`aria-describedby`), for example a scope statement under it |
| `unavailableLabel` | `string` | Text of a failed cell; default `ui.kpi.unavailable` |
| `error` | `ReactNode` | Caller's error presentation under the strip (an error panel with its own retry); nothing is fetched inside |
| `empty` | `ReactNode` | Shown instead of the cells when `items` is empty |

Responsive layout (`kpiStripLayout(count)`, exported and unit-tested): two cells per row below `md` (768 px), four from `md`, every metric on one row from `xl` (1280 px) for up to seven metrics (six per row beyond that). A short last row is shared equally by its cells when twelve divides evenly (seven metrics: 2 + 2 + 2 + 1 full-width on a phone, 4 + 3 on a tablet), so no row ends with empty space and no cell starts a row with a dangling separator; the separators use the `-ms-px -mt-px` clip that the local strip already used. Light and dark through `border-hairline`, `bg-hover`, `text-muted`, `text-body`; forced colours draw the placeholder as a bordered box; the pulse runs under `motion-safe` only.

### 11.2 `ChartPanel` (`packages/ui/src/ChartPanel.tsx`)

A heading, an optional actions slot and a body frame for one chart (`DonutChart` or `ColumnChart` go inside; it is not a new chart). The body shows the shared `Skeleton` while `loading`, otherwise the caller's `error` node above the children, so data already shown stays visible when a refresh fails; `busy` marks a refresh of visible data with `aria-busy`.

| Prop | Type | Meaning |
|---|---|---|
| `title` | `string` (required) | Visible heading |
| `level` | `2 \| 3` | Heading level, default 2 (`text-section`; level 3 uses `text-body-copy`) |
| `summary` | `ReactNode` | Help text under the heading |
| `actions` | `ReactNode` | Controls beside the heading, in a `group` named `"{title} actions"` |
| `region` | `boolean` | Off by default: a dashboard chart often shares its title with a list section that is already a landmark; on, the panel is a `region` labelled by its heading |
| `loading` | `boolean` | Shows `Skeleton` (4 lines) instead of the body |
| `loadingLabel` | `string` | Accessible text of the skeleton; default `ui.loading.label` |
| `error` | `ReactNode` | Caller's error node (with its own retry); nothing is fetched inside |
| `busy` | `boolean` | `aria-busy` on the body during a refresh of visible data |
| `children` | `ReactNode` | The chart and any notes under it |

### 11.3 Catalogue addition

`ui.kpi.loadingAll` in `en` ("Loading summary") and `fr` (« Chargement du résumé »), AI-reviewed per C-233. The Dashboard reads the shared defaults; it has no local loading or unavailable keys for the strip (the branch briefly carried `dashboard.analytics.kpiLoadingAll` / `kpiUnavailable` before the promotion, but neither ever existed on `main`).

### 11.4 `IconButton` `aria-disabled` styling (review M1 of PR #150)

`IconButton` now styles `aria-disabled` like `Button` already did (`aria-disabled:opacity-50 aria-disabled:cursor-not-allowed`), so a control that must stay focusable while unavailable (a refresh control during its fetch; native `disabled` would drop keyboard focus, WCAG 2.4.3) looks unavailable too. Additive, no change for `disabled`; unit-tested in `SharedControls.test.tsx`.

### 11.5 P1 shared-component refinements (owner-authorized 2026-12-12 round 3)

Five targeted refinements in `packages/ui` (no dependency changes). Tests: `Toast.test.tsx`, `RefinementsP1.test.tsx` (vitest) and `e2e/dashboard-charts.spec.ts` (forced-colours emulation).

1. **`Toast` Escape.** Escape dismisses the visible toast. It does nothing when the key is already `defaultPrevented` (Radix layers prevent the default after handling Escape) or when an overlay is open (`[role=dialog]`, `[role=alertdialog]`, `[role=menu]`, `[role=listbox]`, `[data-radix-popper-content-wrapper]`). It never calls `preventDefault` or `stopPropagation` and never moves focus. The component docstring now states exactly this (it previously implied Escape was not handled and over-described the queue).
2. **`LinkButton` typed router props.** `LinkButtonProps<C>` and `LinkButton` are generic in `as`: the props of the given component (for example a router `Link`'s `to`, `params`, `search`) are accepted with that component's own types; the former `to?: unknown` is gone. Without `as` it is an anchor and `to` is a type error. Existing call sites (`href`, `as` with `to`) compile unchanged.
3. **`Button` busy.** `busy` now sets `aria-busy` and `aria-disabled` (not native `disabled`), blocks activation with a click guard (`preventDefault`, caller `onClick` not called, so a busy submit button cannot submit), keeps focus, and shows a decorative (`aria-hidden`) spinner. The busy button is conveyed to assistive technology as unavailable through `aria-disabled`; there is deliberately no live region in `Button` (review of PR #150: a per-button region added noise on every Button, announced "Working" on every background refetch where `busy={isFetching}`, and polluted the accessible name). Progress announcement is the caller's responsibility (a status message or Toast). Non-busy behaviour and a native `disabled` button are unchanged. Behaviour change to note: a busy button is no longer matched by `toBeDisabled()`.
4. **KPI display type role.** New `--ui-text-kpi` (1.5rem, design tokens) wired as `--text-kpi` (line-height 1.25) in the web and platform-console stylesheets; the utility is `text-kpi`. `KpiStrip` values and the donut centre total use it instead of `text-2xl`; appearance is the same (24px, tabular, semibold).
5. **Forced colours in charts.** Under `forced-colors: active`, bars (stacked and grouped), legend and tooltip swatches get `Highlight` fill (important, to beat the inline fill) and a `CanvasText` border; donut slices use a `Highlight` stroke and the track `GrayText`. Series are told apart by the legend and the table view, as before.

