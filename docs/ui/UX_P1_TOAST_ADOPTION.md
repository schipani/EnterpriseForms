# UX modernization P1 (round 2), lane L9: Toast adoption in the user preferences (G7, OD-UX-11)

Status: implemented on branch `ux/p1-toast-adoption` (based on `origin/main` `20368d8d`, the merged P0 foundation), draft pull request only, **not merged**. Owner authorization: P1 round 2 of 2026-12-12, lane D brief (G7, first production-facing adoption of `Toast`, deliberately limited to the `user-preferences` feature). References: `docs/ui/UX_MODERNIZATION_P0_RECORD.md` (Toast contract; sections 7 and 8, the NVDA deferral and script) and the approved standard `docs/ui/modernization/03-visual-design-standard.md` on `docs/ux-modernization-proposal`, section 11: "Toast (new): success and info after an action, one link, 8 s, pausable, `role=status`. Errors never toast: they stay in place as `StatusMessage`."

The review in this document is self-review by the implementing lane; it is not an independent review.

**Manual NVDA verification: NOT PERFORMED; mandatory acceptance and merge gate before this PR can merge.** See section 7.

## 1. Scope

The `user-preferences` feature only: `pages/PreferencesPage.tsx` (the text-size card), `components/RegionalPreferencesCard.tsx` (regional settings and language pages) and their tests. `components/ThemePreferenceCard.tsx` was inspected and left unchanged (section 2). Not touched: `packages/ui` (`Toast.tsx` is used as built in P0, no change), `packages/design-tokens`, the app shell (`AppShellLayout.tsx` already mounts the one `ToastProvider`), the router, the i18n package, every other feature, dependencies, `package.json`, `CLAUDE.md`.

## 2. What moved to a toast, what stayed inline, and why

| Page and route | Before | After | Why |
|---|---|---|---|
| Text size `/app/user/text-size` (`TextSizeCard` in `PreferencesPage.tsx`) | After a successful save, an inline success `StatusMessage` "Preference saved and applied" appeared above the Save button and stayed until the next render change | `useToast().show({ tone: "success", text: t("userPreferences.textSize.saved") })` in the mutation's `onSuccess`, once per successful save; the inline message is gone | Post-action success (standard section 11, G7). The text-size application (`session.applyPreferences`) and the query invalidation are unchanged. |
| Text size, failed save | `ErrorPanel` under the form | Unchanged `ErrorPanel` | Errors never toast. |
| Regional settings `/app/user/regional` and Language `/app/user/language` (`RegionalPreferencesCard.tsx`) | `saved` state set in `onSuccess`, cleared by any edit, rendered as an inline success `StatusMessage` "Preferences saved and applied" | Toast in `onSuccess`; the `saved` state is removed because it drove nothing else (inspected: only the inline message read it) | Same rule. The text of the toast is resolved in the language the **saved** preferences resolve to (`resolveFormatting` on the saved result, then `renderedInterfaceLanguage`), because the shell applies a saved language change to the formatting store only on its next render; a person who saves French is confirmed in French, as the inline message was after it re-rendered. |
| Regional, the "Choose an available option…" refusals, the per-setting "disabled by organization" notices, the "held on another page" warning, the `CATALOG_POLICY_PENDING` retry notice, the generic `ErrorPanel` | Inline `StatusMessage` / `ErrorPanel` | Unchanged | Actionable states and errors stay in place (standard section 11, last bullet). |
| Theme `ThemePreferenceCard.tsx` (on `/app/user/text-size`) | A `role="status"` paragraph "Currently applied: Light/Dark" that follows the radio choice; no save action and no post-action success message | Unchanged | There is nothing to toast: the paragraph is a live state description of a setting applied instantly in the browser, not a confirmation of a completed action. Adopting a toast here would add a notification the standard does not ask for. |

Preserved: every save request and its payload (each area still saves its own settings and carries the others as last saved), the revision carried on the regional save, the §4G availability validation and blocking, the catalogues and their order, the text-size application, French, the Reset action, the live preview, the routes and the accessible names.

Incidental changes required by the common rule "remove the `enterpriseforms/shared-component-standard` warnings of every touched file": in `PreferencesPage.tsx` the text-size `Card` is `variant="form"`, the intro paragraph uses `text-body-copy` and the "Currently effective" line `text-help`; in `RegionalPreferencesCard.tsx` the settings `Card` is `variant="form"`, the intro paragraph uses `text-body-copy`, the "held on another page" link is a `LinkButton as={Link}` (same route, same label, same size and variant, no button inside a link), and the Preview card is a `Section` (`rule={false}`, same title as its h2, the intro as its summary, same `FormattingPreview`; it still is a region named "Preview" next to the form in the same grid). `ThemePreferenceCard.tsx` was not touched, so its three warnings remain.

## 3. Live-region policy

One `ToastProvider`, mounted once in `apps/web/src/app/AppShellLayout.tsx` (P0 decision 5). It renders a single, always-present `role="status"` `aria-live="polite"` region named "Notifications" / « Avis », empty until a toast shows, one toast at a time, 8 s, paused while hovered or focused, with a "Dismiss notification" / « Fermer l'avis » button. This lane adds **no** provider and **no** live region: the two cards call `useToast()` and the shell announces. The shared `Toast.tsx` has no entry animation class at all (its docstring says the entry transition is `motion-safe` only; there is none to restrict), so nothing animates with or without `prefers-reduced-motion` (verified in section 5). `useToast()` throws outside a provider, so the unit tests wrap the cards in `ToastProvider` exactly as `packages/ui/src/Toast.test.tsx` does.

## 4. Tests changed and added

| File | Change |
|---|---|
| `pages/PreferencesPage.test.tsx` | Renders inside `ToastProvider`; new test "confirms a successful save with one toast, applies the size" (toast text found inside the status region named Notifications, exactly one occurrence on the page, Dismiss button present, update payload and `applyPreferences(125)` asserted; the jsdom-only focus assertion is commented as such, because a real browser drops focus to the body while the busy Button is disabled, section 5); new test "never toasts an error" (rejected update: an alert is shown, the status region is empty, `applyPreferences` not called). |
| `components/RegionalPreferencesCard.test.tsx` | Renders inside `ToastProvider`; the save test asserts the toast inside the status region (in French, the language the fixture's organization default resolves to) and (jsdom only, not real-browser behaviour, section 5) that focus stays on Save; the stale-revision test additionally asserts the status region is empty. |
| `components/RegionalPreferencesFrench.test.tsx` | Renders inside `ToastProvider`; the language-save test asserts « Préférences enregistrées et appliquées » inside the region named « Avis ». |
| `components/RegionalPreferencesCard.c14b.test.tsx` | Renders inside `ToastProvider` (no assertion change). |

## 5. Verification (run from `src/frontend` unless stated)

| Check | Command | Result |
|---|---|---|
| Unit tests of the feature and the shared components | `npx vitest run apps/web/src/features/user-preferences packages/ui` | 26 files, 169 tests passed (before this lane: 26 files, 167 tests; two tests added in `PreferencesPage.test.tsx`, three existing tests extended) |
| Typecheck | `npm run typecheck -w apps/web` | exit 0 |
| ESLint on the feature folder | `npx eslint apps/web/src/features/user-preferences` | 0 errors; `enterpriseforms/shared-component-standard` warnings 11 before, 3 after. `PreferencesPage.tsx` 3 to 0, `RegionalPreferencesCard.tsx` 5 to 0; the 3 remaining are in the untouched `ThemePreferenceCard.tsx`. |
| Build | `npm run build -w apps/web` | exit 0 (pre-existing dynamic-import notes only) |
| Canadian spelling | `py -3 scripts/ci/check_canadian_spelling.py` (repo root) | passed: 60 files, 119 variants (this document is registered in `scripts/ci/canadian-spelling.json`) |
| Specification registry | `py -3 scripts/validate-specifications.py --strict` (repo root) | STRICT VALIDATION PASS (tracked 368; the digest and byte count of `canadian-spelling.json` in `spec-files.json` were refreshed) |
| axe (wcag2a, 2aa, 21a, 21aa, 22aa) on `/app/user/text-size` and `/app/user/regional` **with the confirmation toast showing**, 320, 768 and 1440 px, light and dark, owner persona | `node _axe-toast.lane-d.mjs http://127.0.0.1:5395` (script in `C:/t/ux-p1-evidence/scripts`, run from `src/frontend`) | 12 runs, toast present in all 12, 0 violations, no horizontal scroll in any run |

Browser behaviour checks (Chromium through Playwright, real timing, script `_toast.lane-d.mjs`, log `C:/t/ux-p1-evidence/toast/after/_run-log.txt`):

| Check | Result |
|---|---|
| Focus after Save | The active element is `document.body`, not the toast. Focus is not on the Save button either: the shared `Button` sets `disabled` while `busy`, which drops focus during the request (pre-existing; identical on the baseline before this lane; section 9). |
| Focus inside the toast pauses the timer | "Dismiss notification" focused, toast still visible after 9.5 s (duration 8 s) |
| Esc | Does **not** close the toast (the shared `Toast` has no Esc handler; the standard asks for "pausable" and a Dismiss button, not Esc; section 9) |
| Dismiss button | Closes the toast at once |
| Hover pauses the timer | Toast still visible after 9.5 s hovered; gone 9 s after the pointer leaves |
| Status region after dismissal | Empty (`childElementCount` 0) |
| Reduced motion | With `prefers-reduced-motion: reduce` and with `no-preference`, the toast element and the region have `animation-name: none`; the only transition values are the browser defaults (`transition-property: all`, duration `0s`, `1e-05s` under the Playwright reduce emulation), so nothing animates in either mode. The class list contains no `animate-*`, `transition` or `motion-safe:` utility. |
| Language of the toast | English on the English pass and French on the French pass for both pages (24 of 24 captures confirmed; no language mismatch was detected by the in-script h1 check, so no re-capture was needed) |

Playwright specs were not run (another lane runs the suite serially). Nothing was run against port 5173 or the owner's development stack; the API was the isolated `docsux-accept` stack on :5481.

## 6. Screenshots and behaviour evidence

`C:/t/ux-p1-evidence/toast/before` (baseline Vite on :5391, `origin/main` `20368d8d`, API `docsux-accept` :5481) and `.../after` (this branch served by Vite on :5395 against the same API). Named `<page>-<width>-<theme>-<lang>.png`, viewport captures taken right after Save with the confirmation showing (the inline message before, the toast after). The before run stops after its forced-colours and motion captures (exit 1 in its keyboard phase, which needs a toast); its 24 matrix and 2 forced-colours captures are complete.

| Capture | Before | After |
|---|---|---|
| `text-size` and `regional`, 320 / 768 / 1440 px, light and dark, `en` and `fr` | 24 | 24 |
| `text-size` and `regional`, 1440 px, forced colours (`forcedColors: "active"`) | 2 | 2 |
| `text-size`, 1440 px, reduced motion | – | 1 |
| Run log (`_run-log.txt`) | – | 1 |

Forced colours were rendered: the toast keeps a `CanvasText` border, its text and the Dismiss icon button are visible with an outline (`text-size-1440-forced-colours-en.png`, `regional-1440-forced-colours-en.png`).

Persona preferences: the captures re-submit the values already stored (the owner persona's text size "Use organization default (100%)", and `OrganizationDefault` for time zone, date format, number format and language), so the saves change nothing. The only value written on purpose is the language preference, switched to "Use browser settings" with a `fr-CA` browser locale for the French pass and restored to the recorded `OrganizationDefault` at the end of each run; the after run read the three pages back and found them identical to the recorded originals (`match= true` in the log). Each page load re-checks the h1 text and re-applies the language if another lane changed the shared persona meanwhile; no such mismatch occurred.

## 7. Manual NVDA verification (owner gate)

**Manual NVDA verification: NOT PERFORMED; mandatory acceptance and merge gate before this PR can merge.** NVDA is not installed on the build machine; nothing in this document, the pull request or any report may describe it as passed until the owner or a named tester records the result below. Execute the Toast part of the script in `docs/ui/UX_MODERNIZATION_P0_RECORD.md`, section 8 (steps T1 to T7, on the gallery), then these two page-specific steps on the running application signed in as a seeded persona:

| Step | Action | Expected |
|---|---|---|
| T8 | On `/app/user/text-size`, focus "Save preference" and press Enter | NVDA announces "Preference saved and applied" without moving focus; focus stays on the button; no inline message is read in the card; Tab reaches "Dismiss notification" in the toast; Enter closes it |
| T9 | On `/app/user/language`, choose "Choose my own", « Français », then "Save preferences" with Enter | The interface changes to French and NVDA announces « Préférences enregistrées et appliquées » (French, the newly saved language), once; the region is named « Avis »; a failed save (for example a stale revision provoked from a second tab) is read as an error message in the card and nothing is announced in the Notifications region |

Record the date, tester, NVDA version, browser and pass or fail per step here (result template of the P0 record, section 7); do not edit the P0 script.

## 8. Deviations

- Lint-driven changes in the two touched files (section 2, last paragraph) are not part of the toast adoption itself; they follow the common rule for touched files and change no behaviour.
- The regional toast resolves its language from the saved result (section 2). The brief did not specify this; it preserves the existing French test ("changes the interface language as soon as the language is saved") and the user-visible behaviour of the inline message.

## 9. Coordination requests

- `Toast` (`packages/ui/src/Toast.tsx`): no Esc handling. If the owner wants Esc to close a focused toast (the lane brief lists it; the standard section 11 does not), it must be added to the shared component, not here.
- `Toast` docstring says the entry transition is `motion-safe` only; the component has no entry transition at all. Either add the `motion-safe:` entry transition the P0 record describes or correct the docstring. Behaviour is correct for reduced motion either way.
- `Button` (`packages/ui/src/Button.tsx`): the comment says "a busy button stays in the tab order", but `disabled={disabled || busy}` removes it and drops focus to `body` during every request; after the toast confirms, keyboard users have lost their place. `aria-busy` with a click guard instead of `disabled` would keep focus on the button. Pre-existing on every page that uses `busy`; not changed here.
- `ThemePreferenceCard.tsx` keeps 3 shared-component warnings (grouping `Card`, two `text-sm`); it was out of scope for this lane and is listed for the lint sweep.

## 10. Open items and what was not verified

- **Manual NVDA verification: NOT PERFORMED; mandatory acceptance and merge gate before this PR can merge** (section 7). VoiceOver: not available, not claimed.
- Organization branding and the text-size preference were not captured separately: the toast uses the shared success tokens only and the two pages' controls are unchanged shared components.
- The review in this document is self-review. Independent review and the owner's visual acceptance are outstanding.

## 11. Effort

Estimate in the brief: 0.5 session (about 3 hours of agent time). Actual: about 1.25 hours of agent time, including the before and after captures, the behaviour checks and the axe runs.
