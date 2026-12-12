# UX modernization P1 (round 2), lane L8: G0 minor-deficiency pages outside the organizations feature

Status: implemented on branch `ux/p1-g0-minor-pages` (based on `origin/main` `20368d8d`, the merged P0 foundation), draft pull request only, **not merged**. Owner authorization: approval of 2026-12-12 of rows 12, 14, 15 and 17 of the G0 assessment (`docs/ui/UX_P1_G0_ASSESSMENT.md` on `ux/p1-shell`), deficiency-driven only. References: `docs/ui/UX_MODERNIZATION_P0_RECORD.md` (component contracts and decisions) and the approved standard `docs/ui/modernization/03-visual-design-standard.md` on `docs/ux-modernization-proposal`.

The review in this document is self-review by the implementing lane; it is not an independent review.

## 1. Scope

Four pages, each corrected only for the deficiency named in the G0 assessment and approved by the owner. Everything else on each page (columns, filters, sorting, links, permission gates, data sources, test ids, accessible names, workflow steps, messages) is preserved. Not touched: `FormDetailsPage.tsx`, `NewFormPage.tsx`, the designer, `TeamDetailPage.tsx`, every file under `features/organizations`, `features/identity`, `features/dashboard`, `features/support`, `features/user-preferences`, the app shell, the router, `packages/ui` and `packages/design-tokens`. No dependency, `package.json` or `CLAUDE.md` change.

## 2. Deficiency to change, per page

| Row | Page and route | Deficiency (G0) | Change | Files |
|---|---|---|---|---|
| 17 | Forms catalogue `/app/forms` | A5: a primary "New record" on every row next to the page primary "New form"; three `Link` + `Button` nestings; the table inside a grouping card | "New record" is a secondary row action (`LinkButton`, `variant="secondary"`, same icon, same route); "Design" and the header "New form" are `LinkButton as={Link}` (the header one stays the single primary); the grouping `Card` is replaced by the open page frame (the shared `DataTable` is the only bordered container). A small `formLink` helper carries the typed `to` and `params` of the two row routes onto the `LinkButton`. | `features/form-catalog/pages/FormsPage.tsx`, new `FormsPage.test.tsx` |
| 12 | Teams `/app/organization/teams` | The source note as a permanent paragraph; the table in a card; `text-sm` | The table is in a `Section` (h2 "Teams (n)", hairline); the provenance statement sits behind a `Disclosure` whose summary is the new string `teams.directory.sourceDisclosure` ("Where this list comes from" / « Provenance de cette liste »); the statement text is unchanged and uses the `text-help` role. | `features/teams/pages/TeamsPage.tsx`, `teams/i18n/en.ts`, `teams/i18n/fr.ts`, `TeamsFrench.test.tsx` |
| 14 | Search approvals `/app/organization/search-approvals` | G7: a persistent informational banner ("Security administrators only") that asks for no action | The refusal for a role without `security.administer` is the shared `EmptyState` (the presentation My access and Access requests already use), with the existing keys `search.approvals.adminsOnlyTitle` / `adminsOnlyBody` (no wording change). Because the file was touched, its two grouping `Card`s became `Section`s (the published-forms table, h2 with the same count; each field's panel inside the review, `level={3}` so the review's h2 is followed by h3s) and the review heading uses the `text-section` role. The table, its columns, the "Review fields" action, the field review, the searcher / exporter / importer panels and the two policy and environment notices (they describe states) are unchanged. | `features/search/pages/SearchApprovalsPage.tsx`, `SearchApprovalsPage.test.tsx` |
| 15 | Organization offboarding `/app/organization/offboarding` | Two stacked grouping cards; `text-sm` | The status, closure-receipt, withdrawal and request cards are `Section`s with the same titles and the same Refresh action; paragraphs and the status list use the `text-body-copy` role. The danger-toned "Request offboarding" and "Withdraw the request" buttons, the explanation and step-up form, the confirmation after the server recorded a request (`aria-live` region and success message), every state badge, notice and timestamp are unchanged. | `features/organization-offboarding/pages/OrganizationOffboardingPage.tsx` |

Row 14 persona note: among the seeded development personas only the two System Administrator personas (`security`, `acc-security`) hold `security.administer`; the Organization Owner persona (`owner`) does not, so the owner persona shows the empty state and the `security` persona shows the approvals table. Both were captured.

## 3. Preserved behaviour (checked)

- Forms: capability gate `forms.design` for "New form" and the archived-forms checkbox; per-row `canDesign` / `canCreateRecord` / published-version gates; the overflow menu (Details, Rename, Archive / Unarchive, Records using this form); the rename and archive dialogues and their success messages; sorting and columns of the shared table; the archived badge.
- Teams: `organization.manage` / `security.administer` gate, `canManage` gate on "Create team", the create dialogue, the pending notice, the row link to the team, member count, status and created date; the roster and the team detail page are untouched.
- Search approvals: the `security.administer` gate still loads nothing for other roles (test "nothing is requested from the server"); the Organization navigation item stays hidden for roles without the permission; the policy and environment notices, the table and the field review are unchanged.
- Offboarding: the request is possible only with 10 to 500 characters and the step-up, the withdrawal only while `canWithdraw`, the receipt only on demand; the non-owner message; the frozen and revoked notices.

## 4. Verification (run from `src/frontend` unless stated)

| Check | Command | Result |
|---|---|---|
| Unit tests of the four features | `npx vitest run apps/web/src/features/form-catalog apps/web/src/features/teams apps/web/src/features/search apps/web/src/features/organization-offboarding` | 21 files, 99 tests passed (before this lane: 20 files, 98 tests; one new file `FormsPage.test.tsx`; two existing tests extended for the changed presentation) |
| Typecheck | `npm run typecheck -w apps/web` | exit 0 |
| ESLint on the four feature folders | `npx eslint apps/web/src/features/form-catalog apps/web/src/features/teams apps/web/src/features/search apps/web/src/features/organization-offboarding` | 0 errors; `enterpriseforms/shared-component-standard` warnings 42 before, 23 after. In the four touched page files: `FormsPage.tsx` 4 to 0, `TeamsPage.tsx` 2 to 0, `SearchApprovalsPage.tsx` 2 to 0, `OrganizationOffboardingPage.tsx` 11 to 0. The 23 remaining are in files outside this lane's scope (`FormDetailsPage.tsx` 6, `NewFormPage.tsx` 1, `TeamDetailPage.tsx` 5, search components 11). |
| Build | `npm run build -w apps/web` | exit 0 (pre-existing chunk-size and dynamic-import notes only) |
| axe (wcag2a, 2aa, 21a, 21aa, 22aa) on the four routes at 320, 768 and 1440 px, light and dark, as the owner persona, plus Search approvals as the System Administrator persona | `node _axe-minor.mjs http://127.0.0.1:5394` (script in `C:/t/ux-p1-evidence/scripts`) | 30 runs, 0 violations, no horizontal scroll in any run |
| Canadian spelling | `py -3 scripts/ci/check_canadian_spelling.py` (repo root) | passed: 60 files, 119 variants (this document is registered in `scripts/ci/canadian-spelling.json`) |
| Specification registry | `py -3 scripts/validate-specifications.py --strict` (repo root) | STRICT VALIDATION PASS (tracked 368; the digest of `canadian-spelling.json` in `spec-files.json` was refreshed) |

Playwright specs were not run (another lane runs the suite serially). Nothing was run against port 5173 or the owner's development stack.

## 5. Screenshots

`C:/t/ux-p1-evidence/minor/before` (baseline Vite on :5391, `origin/main` `20368d8d`, API `docsux-accept` :5481) and `.../after` (this branch served by Vite on :5394 against the same API): 70 files each, named `<route>[-security]-<width>-<theme>-<lang>[-forced-colours|-reduced-motion].png`, full page.

| Route | Owner persona | System Administrator persona |
|---|---|---|
| `forms` | 12 (3 widths × light / dark × en / fr) + forced colours 1440 + reduced motion 1440 | — |
| `teams` | 12 + 2 | — |
| `search-approvals` | 12 + 2 (the empty state: the owner lacks the approval capability) | `search-approvals-security`: 12 + 2 (the table) |
| `offboarding` | 12 + 2 | — |

French was produced by switching the persona's language preference to "Use browser settings" with a `fr-CA` browser locale and restoring the recorded value afterwards. Both personas (`owner`, `security`) are back at "Use organization default" (verified by reading the language page after the last run). During the first "after" run another lane switched the shared owner persona's preference back while the French pass was in progress, so the French "after" set was re-captured with an in-script check of the French h1; the files in `after` are the re-captured ones.

Forced colours were rendered (Chromium `forcedColors: "active"`): the secondary row actions, the primary and the table borders keep visible outlines; the empty state's dashed border and the disclosure's chevron remain visible.

## 6. Deviations

- Row 14: the two grouping `Card`s and the `text-lg` heading of `SearchApprovalsPage.tsx` were converted (not named in the row), because the common rule requires removing the shared-component warnings of every touched file; the table and the actions are unchanged.
- Row 17: the grouping card became the open page frame rather than a `Section`, because the page already has its h1 ("Forms") and a second heading would only repeat the table caption; this is the "open frame with the shared table" option of the brief.

## 7. Coordination requests

- `LinkButton` (`packages/ui`) types `to` as `unknown` and does not declare `params`; a router link with path parameters needs a spread (`{...{ to, params }}`). A typed `params` prop (or a documented `linkProps` pattern) in `LinkButton` would let the other 50 `Link` + `Button` sites migrate without a per-page helper. Not changed here (shared component).
- `EmptyState` (`packages/ui`) still uses `text-sm` internally; it is a shared-component matter for the lint sweep, not visible as a warning in application files.

## 8. Open items and what was not verified

- NVDA and VoiceOver were not run (not available); not claimed.
- Organization branding and the text-size preference were not captured separately: the changed elements use only shared components and tokens, and the branded primary pair is unchanged.
- The review in this document is self-review. Independent review and the owner's visual acceptance are outstanding.

## 9. Effort

Estimate in the brief: 0.75 session (about 5 hours of agent time). Actual: about 2 hours of agent time, including the before and after captures, the axe runs and the French re-capture.
