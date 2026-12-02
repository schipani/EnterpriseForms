# C14 lane L-PW (Playwright authoring) — requests and assumptions for the orchestrator

Lane L-PW wrote the English/French browser specs only; it did not run Playwright or Docker. Everything below needs the orchestrator's
check when the lanes are integrated and the specs run on the isolated stack (`E2E_PORT=5201`; never 5173/5199).

## R-PW-1 — Console spec location (deviation from the brief, following the existing Console layout)

The Platform Console specs live in `src/frontend/e2e-console/` and run with `playwright.console.config.ts` (Console Vite server,
`/console-api` proxy, operator isolation proof). A `src/frontend/e2e/console-c14-*.spec.ts` file would be picked up by the main
`playwright.config.ts` (testMatch `.*\.spec\.ts$`) and run against the business web app, where it cannot work. The Console spec is
therefore `src/frontend/e2e-console/c14-console-language.spec.ts`. Please accept this file into the orchestrator-owned folder.

## R-PW-2 — existing English spec that must change because the English wording intentionally changes (L-WEB-3)

`src/frontend/e2e/regional-preferences.spec.ts` asserts the pre-C14 help text "…planned but not available yet…" on the two Language
pages. C14 makes the interface translation available, and the L-WEB-3 catalogs replace that sentence
(`userPreferences.language.help`, `organizations.language.help`). Exact change (once those catalog texts are final):

- line 75 (`/app/user/language`): replace
  `await expect(page.getByText(/planned but not available yet/)).toBeVisible();`
  with
  `await expect(page.getByText(/English and French/).first()).toBeVisible();`
- line 96 (`/app/organization/language`): the same replacement.

(`/English and French/` occurs in both new help texts as drafted by L-WEB-3; adjust if their final wording differs.) No other existing
spec was edited by L-PW.

## Assumptions about routes, hooks and controls (verify on the integrated tree)

Specs locate controls by role, stable values and `data-*` hooks, and take every interface text from the catalogs at run time
(`e2e/c14-catalogs.ts` parses `**/i18n/{en,fr}.ts` and `packages/i18n/src/catalogs/*/{en,fr}.ts`; keys of lanes not yet merged —
`translationEditor.*` of L-PG036 — are looked up by key and fail with the key's name if absent).

1. Form region: the renderer root carries `data-form-language`, `lang` and `dir` (L-PG036 `FormRenderer.tsx`); fallback texts carry
   their own `lang`; grid cells carry `data-field-key="<fieldKey>"`; a field's validation message is a `[role=alert]` inside its cell.
2. Form display language selector: `[data-form-language-selector] select` (native `<select>`, option `value` = code, own `lang`/`dir`),
   on the record view (`/app/records/{id}`) **and** the record edit page (`/app/records/{id}/edit`); the choice is the URL parameter
   `formLang` on both. Keyboard: Tab reaches it, ArrowDown changes the value (Chromium closed-select behaviour).
3. Option lists opened from a form dropdown (Radix portal, outside the region) mark each option with the form language (`lang`).
4. PG-036 route: `/app/forms/{id}/translations`, else `/app/designer/{id}/translations` (both tried; CLAUDE-DESIGN.MD lists the latter).
   Controls: target language and preview language labelled `translationEditor.language.target` / `translationEditor.preview.language`;
   rows are `listitem`s of the list named `translationEditor.table.caption`, each containing its source text and one textbox;
   form-name editor: "add a language" control, `names.addButton`, inputs labelled `names.name`, `names.save`.
5. Language preference page `/app/user/language`: mode radios with values `OrganizationDefault`/`BrowserDefault`/`Explicit`; the explicit
   language either as radios with value = language code (L-WEB-3 draft) or a combobox of native names; save is the form's
   `button[type=submit]`.
6. Preferences/organization API: `GET/PUT /api/v1/me/preferences` and `GET/PUT /api/v1/organization/settings` with `If-Match: "<revision>"`.
7. `<html lang>` is set from the browser language on `/login` (pre-sign-in) and from the resolved preference after sign-in; cross-tab
   propagation reaches another tab of the same context without reload; another device re-resolves on `visibilitychange`/`focus`.
8. Designer: rename dialog opened by the button whose English template is "Edit name of {…}" (dialog "Rename form", "Save name",
   validation "Enter a form name."); "Save draft" sends `PUT /api/v1/form-definitions/{id}/draft` and a stale save is refused with a
   Problem Details `title` code shown in `main [role=alert|status]`.
9. Record tabs by URL: `?tab=history|activity|sharing`.
10. Console: `data-testid="console-language"` group of two buttons named "English"/"Français" (`aria-pressed`), `localStorage`
    `ef-console-language`, channel `ef-console-language`; a duplicate onboarding organization name is refused and rendered with
    `console.error.organizationNameConflict.*` (assumes the Authority checks pending requests' names at creation).

## Data setup the specs perform (no seed changes needed)

All data is synthetic and unique per run, created through the business API by the dev-seed personas (designer, clerk, owner, security,
reader) or the Console helpers (`createOrganization`). Personas' language preferences and the organization default language are
restored (OrganizationDefault / `en`) in `finally`. The audit explorer content page needs a Security Auditor appointment (not done:
the spec checks its French "no permission" state as the Security Administrator); two-organization re-resolution (AC-C14-25) is left to
Stage B (the web dev login offers one organization).

## Phase 2 (after the integration of all lanes) — reader fix, assumptions verified, corrections

- `e2e/c14-catalogs.ts` now follows object spreads (`...renameEn`, `...designerEn`) to objects of the same file and to relative named
  imports (`./designer.en`), recursively (`parseCatalogFile`); unit test extended (form-designer en/fr equal to the imported modules,
  a synthetic local/resolved spread, an unresolvable spread refused): 15/15.
- Verified against the integrated tree (components read): `[data-form-language]` with `lang`/`dir` (FormRenderer root);
  `[data-form-language-selector] select` (native, option `value`, `lang`, `dir`) on the record view (Details tab), the edit page,
  new-record and version pages; `formLang` read on view and `/edit` (`recordTabs.ts`, `EditRecordPage.tsx`; the default language
  removes the parameter); `data-field-key` on cells; field validation `[role=alert]` inside the cell's field shell; PG-036 route
  `/app/forms/{id}/translations` (router); `translationEditor.*` keys present; Language page radios (`OrganizationDefault`,
  `BrowserDefault`, `Explicit`, and the ten languages as radios with value = code, each label a `span[lang][dir]`); submit button in
  the form; Console `data-testid="console-language"`, storage key and channel `ef-console-language`; `<html lang dir>` from
  `useDocumentLanguage` in `FormattingSync` (browser fallback before sign-in); persona button label `… ({personaKey})` in both
  languages; designer texts "Edit name of {name}", "Rename form", "Save name", "Enter a form name.", "Save draft".
- Corrections made in the specs: PG-036 heading is "Translations — <form name>" (prefix match); translation rows are matched by
  their own source paragraph (`li[data-translation-row]` › `p[id$="-source"]`, since rows also show section/field context); the save
  button is disabled while a text is invalid (assert disabled + the `role=alert` message instead of clicking); Console create-request
  response matched on the exact `/organization-onboarding` path; another device's next-focus refresh polls focus for up to 90 s
  (preferences `staleTime` is 60 s, so a focus within a minute does not refetch); the refusal test now requires the code to be
  catalogued (AC-C14-03) before asserting its French title.

## R-PW-3 — probable defect found while verifying (owner: L-PG036 / `packages/form-renderer`, with `packages/ui` Select)

Dropdown options of a form field render in the Radix Select portal (`packages/ui/src/Select.tsx`, `RadixSelect.Portal`), i.e.
outside the form region, and `FormRenderer` marks an option with `lang` only when its language differs from the **region** language
(`needsMarking`). An option shown in the form language therefore inherits `<html lang>` (the interface language) — e.g. "Ouvert"
under an English interface is announced as English. AC-C14-05 requires form-content text outside the form region to carry its own
language. `c14-form-languages.spec.ts` ("built-in validation messages and option labels…") asserts `lang="fr"` on those options and is
expected to fail until the options (or the portalled content) carry the form language's `lang`/`dir`.

## Phase 3 — verdicts on the orchestrator's early run (integration cd5a9c16)

1. Arabic RTL form, label not found — **spec bug**: on the edit page the required field's label also contains the required marker,
   so an exact text match on "الاسم الأول" cannot match. Now a substring match inside the form region.
2. "Condition 1" clipped on My Records at 1440 — **spec bug**: it is the visually hidden (`sr-only`) legend of the advanced-search
   condition (`features/search/components/AdvancedFieldSearch.tsx:209`), 1 × 1 px by design. The clipping check now skips `.sr-only`
   and 1 px boxes.
3. zh-Hans native name — fixed in integration (ed8fde03); the spec reads `NATIVE_LANGUAGE_NAMES`, nothing to change.
4. Other-device refresh — **spec bug**: `FormattingSync` relies on TanStack Query v5 `refetchOnWindowFocus` (staleTime 60 s), whose
   `focusManager` listens for `visibilitychange` on **window**; the spec dispatched a non-bubbling event on `document` (and `focus`,
   which is not listened to). It now dispatches a bubbling `visibilitychange`, polled for up to 90 s past the stale time. The app has a
   cross-device path (refetch on visibility change), so no product defect.
5. PG-036 "not found" — **spec bug**: `locator.isVisible({ timeout })` does not wait (the option is ignored), so the lazily loaded page
   was not yet rendered. Now `expect(heading).toBeVisible({ timeout: 30_000 })`. The route and heading are correct.
6. Console `/platform/organizations` 4 px overflow at 320 px in French — **probable product defect** (L-CONSOLE),
   `apps/platform-console/src/pages/OrganizationsPage.tsx:38`: below 768 px each organization is a card whose `<dl>` uses
   `grid-cols-[max-content_minmax(0,1fr)]`; the first column takes the unbreakable max-content width of the longest term, in French
   "Administrateurs de la sécurité" (`console.organizations.securityAdministrators`), which with the 16 px gap exceeds the ≈246 px
   content width of a 320 px card (main `px-4`, Card `p-5` + border). Suggested fix: let the term column wrap
   (`grid-cols-[minmax(0,max-content)_minmax(0,1fr)]` plus `break-words`) or stack term and value at narrow widths. Not measured
   (no run here): `expectNoHorizontalScroll` now names the deepest elements past the viewport in its failure message, so the re-run
   will confirm the element.
7. Console refusal test, `browserContext.close` after the 240 s timeout — **spec bug**: `createRequest` returned the
   `waitForResponse` promise from an async function and the spec clicked "Créer la demande" only after `await`, but awaiting an async
   function also awaits the promise it returns, so the click never happened (the failure snapshot shows the completed form, not
   submitted). The helper now clicks and returns the response.

## Phase 4 — size/zoom evidence (AI accessibility review M2) and M1 assertion

- Web (`c14-french-pages.spec.ts`): one test per page, full matrix (1440/768/320 px, 200% = 720 px, 400% = 320 × 256 px; French,
  no English catalog text, axe, no horizontal scroll, no clipped/overlapping text) over 42 French pages (every migrated route the dev
  personas can open: clerk 25, designer 3 incl. PG-036, owner 10, security 4). English: the same matrix (lang="en", axe, overflow,
  clipping) on 7 representative pages (dashboard, My Records, record details, forms catalog, designer, Language page, People), beside the
  existing English specs. Setup is lazy and per worker (no serial mode, so one failing page does not skip the rest). Not covered: team,
  incident and audit-event details (need ids/data), the audit explorer with content (needs a Security Auditor appointment).
- Console (`e2e-console/c14-console-language.spec.ts`): one test per page, full matrix over all 12 Console routes, including
  organization details, onboarding request and recovery case details (created once per worker through the English Console by operator
  frankie); on the review, onboarding and recovery details every available decision (approve, reject, cancel case) opens its dialog,
  which is checked (French, synthetic-evidence notice, axe, clipping) and closed without deciding.
- `expectNoClippedText` now scans every element: any clipping container (overflow hidden/clip or text-overflow ellipsis, either axis)
  whose text extends outside its box, unless the element or an ancestor names the full text (title/aria-label); text crossing the edge
  of its grid cell; controls past the viewport. `.sr-only`, ≤ 1 px boxes and aria-hidden are skipped.
- M1: `expectInterfaceTextMarkedInRegion` — interface-catalog texts (`ui.*`, `formRenderer.*`, also as aria-label/placeholder/title)
  inside `[data-form-language]` must carry `lang` = the interface language; asserted on the Arabic edit form and on the French and
  Arabic edit forms under an English interface (required marker, dropdown placeholder). Repeating-entry controls: no repeating group in
  the synthetic forms (not cheap to set up through the API), so they are covered only when present.
- Expected run time (one worker): web C14 specs ≈ 60 min (French/English page matrix ≈ 40 min, form languages ≈ 6, preferences ≈ 7,
  PG-036 ≈ 6); Console C14 spec ≈ 13 min.

## Phase 5 — verdicts on the final web run (integration e19ec499; 63 passed, 7 failed)

1. Arabic RTL "Tab reached every control" (4 of 5) — **spec bug**: the helper counted the visually hidden native `<select
   aria-hidden tabindex="-1">` that the Radix dropdown keeps for forms. It now counts only elements with `tabIndex >= 0`, larger than
   1 px and outside `aria-hidden`.
2.–3., 5.–6. regional preferences, Language preference, organization regional settings, data protection — French at 320 px:
   page scroll of 28–69 px — **product defect (L-I18N, `packages/ui/src/Button.tsx:16`)**: the Button base class has
   `whitespace-nowrap`, so long French labels cannot wrap at 320 px: "Rétablir les valeurs par défaut de l'organisation" (ends at
   370 px; `features/user-preferences`, regional and Language pages), "Enregistrer les valeurs régionales par défaut" (348 px;
   `features/organizations` regional settings), "Enregistrer la politique de protection des données" (389 px; data protection). Fix in
   the shared Button (allow wrapping, e.g. `whitespace-normal text-center` with `leading-tight` for text buttons) or per page. The same
   cause gives a latent defect in the app shell (L-I18N, `apps/web/src/app/AppShellLayout.tsx:239`): the compact header's
   "Se déconnecter" button ends at 400 px on a 320 px screen (fixed bar, so it adds no page scroll and was hidden at the time of the
   check, but once the page is scrolled at 320 px the Sign out action is off-screen). The overflow reporter now ignores hidden elements.
4. People at 1440 px: "dev-designer · Fournisseur d'identité de test" clipped — **product defect (L-WEB-3,
   `features/identity/components/MemberTable.tsx:176`)**: the identity line is `truncate`d and its `title` is
   `${identitySubject} · ${identityIssuer}` (the raw issuer URI), not the text shown (`identity.provider.test` in French is longer than
   the English), so the clipped visible text has no equal accessible full text. Fix: `title={identity}` (or wrap with `break-words`).
7. PG-036 "translation save" not ok — **undetermined from the log** (test-results were overwritten; the log has no status). The
   page saved through `PUT /draft` and the server refused. The spec now puts the status and the Problem Details body in the failure
   message (also for the name-translation save); one re-run of `c14-pg036-translations.spec.ts` will say whether it is the spec's flow
   or a product defect.
