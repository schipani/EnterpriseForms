# UX modernization P1, lane L6: Organization Settings modernization (G1)

Status: implemented on branch `ux/p1-org-settings` (draft pull request, do not merge); awaiting the owner's acceptance. Base: `origin/main` `20368d8d` (P0 foundation, pull request #149). Authorization: the owner's P1 round-2 lane brief of 2026-12-12 (G1, G0 rows 3 to 13), deficiency-driven: each page corrects the deficiency recorded in the G0 assessment (`docs/ui/UX_P1_G0_ASSESSMENT.md` on `ux/p1-shell`) and keeps everything else. The visual standard is the approved proposal (`docs/ui/modernization/03-visual-design-standard.md` on `docs/ux-modernization-proposal`); the P0 foundation record is `docs/ui/UX_MODERNIZATION_P0_RECORD.md`.

Scope: the pages under `features/organizations` and the People page under `features/identity` listed below. Not touched: Teams, Search approvals, Offboarding, the Forms catalogue, the Dashboard, the app shell, Notifications, the Countries and catalogue sections (the reference implementation `CatalogueSectionPage.tsx`), the Setup page, the user preferences pages, `OrganizationLayout` (side navigation), `packages/ui`, `packages/design-tokens`, `packages/i18n`, `CLAUDE.md`, dependencies.

## 1. Per-page deficiency and change

| G0 row | Page and route | Deficiency (G0) | Change | Files |
|---|---|---|---|---|
| 3 (Significant) | Organization overview, `/app/organization` | Read-only overview groups presented as a grid of bordered cards with description lists | Each group is a `Section` (h2, hairline) with a `KeyValueList` (three columns, two on tablet, one on phone); the "Open ..." links are `LinkButton` (ghost, small) in the section's action slot; the header "Open setup" link is a secondary `LinkButton`; groups stack on the open frame | `pages/OverviewPage.tsx`, `components/OverviewCards.tsx`, `components/OwnerRecoveryNotice.tsx` (type roles, explicit card variants) |
| 4 (Minor) | Regional settings, `/app/organization/regional` | Preview panel as a grouping card | Preview is a `Section` (`regional-preview`, no rule) beside the form card, which keeps the form variant | `components/RegionalSettingsCard.tsx` |
| 5 (Minor) | Language, `/app/organization/language` | Long explanatory paragraph above the radio group | The paragraph is behind an `InfoPopover` ("About the default language") next to the short intro; the radio group keeps its accessible name "Default language" | `components/RegionalSettingsCard.tsx`, `i18n/en.ts`, `i18n/fr.ts` (`organizations.language.helpLabel`) |
| 6 (Minor) | Text size, `/app/organization/text-size` | Type utilities instead of type roles | `text-help` for the intro; form card variant | `components/OrganizationTextSizeCard.tsx` |
| 7 (Minor) | Branding, `/app/organization/branding` | Type utilities; contrast panel as an unlabelled group | Both form cards carry the form variant; logo status uses `text-help`; the contrast message and sample buttons are a level-3 `Section` "Preview" (`branding-preview`); the sample buttons keep their inline colours because those are the draft input values under validation, not styling | `pages/BrandingPage.tsx` |
| 8 (Minor) | Data protection, `/app/organization/data-protection` | Two primary Save buttons in one view (A5); type utilities | The Document security "Save policy" is secondary, and, as an **authorized cross-feature change** (lead decision after the review of pull request #153), the sharing feature's Record security policy "Save policy" is secondary too, so the page has exactly one primary: the data-protection floor Save. The sharing feature has active DS-2b work, so that change is deliberately one prop (`variant="secondary"`) and nothing else in `features/sharing` was touched; its tests query the button by name only and needed no change. `text-help` for intros and the impact note; form card variants | `components/SecurityPolicyCard.tsx`, `components/DocumentSecurityPolicyCard.tsx`, `sharing/components/RecordSecurityPolicyCards.tsx` (one prop) |
| 9 (Significant) | Retention and legal holds, `/app/organization/security/retention` | One form-card per concern with a primary Save per retention period | Policies are a `Section` with a `RowList` of periods (empty state "No retention periods", new key `organizations.retention.policies.none` in `en` and `fr`); each row is a fieldset (period legend, keep checkbox, days input, validation) with a **secondary** per-row Save (saves are per period, so no single primary exists in that section); Holds, Propose purge, Proposals and Runs are `Section`s; "Propose purge" remains the page's single primary; "Place a legal hold" and "Decide on the purge" are secondary | `pages/RetentionPage.tsx` |
| 10 (Minor) | Security Administrators, `/app/organization/security-administrators` | Grouping card; type utilities | `Section` (`security-administrators`) with the count in the title, the intro as the summary and the "Add" action in the action slot; `text-help` | `components/SecurityAdministratorsCard.tsx` |
| 11 (Significant) | People, `/app/organization/users` | Card-wrapped directory with a bespoke filter grid and clear button; approvals card with bespoke sub-headings and filter rows | Directory is a `Section` (`people-directory`, count in the title, coverage statement as the summary) with a shared `FilterBar` (search, role, membership, sign-in; Clear only while a filter is set), the member table and the shared `Pager`; Approvals is a `Section` with two level-3 `Section`s (owner proposals, membership requests), each with its own `FilterBar`; the first inner section has `rule={false}` so no second hairline is drawn under the outer summary; type roles | `pages/PeopleDirectoryPage.tsx`, `components/ApprovalsPanel.tsx`, `components/MemberTable.tsx`, `components/EditProfileDialog.tsx`, `components/MemberChangeDialog.tsx`, `identity/i18n/en.ts`, `fr.ts` (`identity.people.filtersLabel`, `identity.approvals.proposalFilters`, `identity.approvals.requestFilters`) |
| 13 (Minor) | Passphrase recovery, `/app/organization/passphrase-recovery` | Empty table inside a grouping card; type utilities | `EmptyState` when no request is waiting, otherwise the `DataTable` on the open frame; `text-label` for identifiers, `text-help` for the own-request note | `pages/PassphraseRecoveryPage.tsx` |

Rows 1, 2 and 12 of the G0 assessment are not in this lane.

## 2. Preserved behaviour

- Every value, link target, permission gate (`allowed`, owner-only and security-administrator checks), dialogue, action menu, approval flow, step-up checkbox, validation message, legal-hold rule, status message and `data-testid` is unchanged. No API call, query key, mutation or request payload changed. No Confidential or Restricted value is rendered anywhere new; the pages show the same fields as before.
- Side navigation (`OrganizationLayout`) is untouched.
- Form cards remain cards: a card wrapping a single form keeps the `form` variant (Regional defaults, Default language, Text size, Identity, Button colours, Data protection policy, Document security). The sharing feature's `OrganizationRecordSecurityPolicyCard` on the Data protection page is unchanged except its Save button's variant (row 8 above).
- The Owner recovery notice at the top of the Overview keeps its bordered card on purpose (`variant="form"` for the objection form, `variant="plain"` for the recorded-objection notice) so a live recovery case stands apart from the page sections.
- Translations: all new strings ship in `en` and `fr` with identical keys (three in `identity`, one in `organizations`); existing French assertions in `OrganizationsFrench.test.tsx` pass unchanged.

## 3. Pager and cursor decision (owner decision, P0 deviation 2)

The owner decided that a filter change returns the list to the first page and that a stale cursor is never reused. The People directory already did this, so the lane adopted the shared stateless `Pager` without changing the cursor model, and documented it in the page's module comment:

- `restart(apply)` clears the cursor state (`setCursor(undefined)`) in the same render as every search or filter change, including Clear; the next request therefore carries no cursor.
- The query key is `[...membersKey, query, cursor]`: the cursor is bound to the filter set that produced it, so a token from one filter set can never be sent with another.
- When the server refuses a cursor (`CURSOR_INVALID`, `CURSOR_SCOPE_MISMATCH`, `LIST_CHANGED`, `AUTHORIZATION_STATE_CHANGED`) the page drops the cursor and reloads from the first page.
- The `Pager` is stateless: `hasPrevious` / `hasNext` and the tokens come from the server response; it holds no cursor of its own. The two approval lists (`useApprovalList`) follow the same rule.

## 4. Verification

Run in the `C:/t/ux-p1-org` worktree on 2026-12-12 at the final change set. Vitest runs from `src/frontend`.

| Check | Command | Result |
|---|---|---|
| Unit and component tests | `npx vitest run apps/web/src/features/organizations apps/web/src/features/identity` | 25 files, 199 tests passed (final run on an idle machine; see the test notes for two timing-sensitive tests that time out under parallel load) |
| Type check | `npm run typecheck -w apps/web` | exit 0 |
| Lint | `npx eslint apps/web/src/features/organizations apps/web/src/features/identity` | 0 errors; shared-component warnings 95 before, 37 after (all remaining warnings are in files outside this lane's scope) |
| Production build | `npm run build -w apps/web` | exit 0 |
| Canadian spelling | `py -3 scripts/ci/check_canadian_spelling.py` | passed, 60 files, 119 variants (this document registered) |
| Specification register | `py -3 scripts/validate-specifications.py --strict` | STRICT VALIDATION PASS (the pinned digest of `scripts/ci/canadian-spelling.json` in `spec-files.json` refreshed for the registration) |
| axe (wcag2a, 2aa, 21a, 21aa, 22aa) | harness, ten routes at 320 / 768 / 1440 px in light and dark (60 runs), also checks no horizontal scroll | 60 runs, 0 violations, no horizontal scroll on any run |
| Keyboard focus order | harness, People and Retention at 1440 px: Tab through the main region once; each focused element must come later in document order than the previous | PASS: People 28 tabbable elements visited in source order, Retention 40, none missing, none unexpected |

Lint inventory in the two feature folders: before 95 warnings (in-scope files 58: ApprovalsPanel 3, EditProfileDialog 1, MemberChangeDialog 1, MemberTable 1, PeopleDirectoryPage 3, DocumentSecurityPolicyCard 3, OrganizationTextSizeCard 2, OverviewCards 7, OwnerRecoveryNotice 4, RegionalSettingsCard 4, SecurityAdministratorsCard 6, SecurityPolicyCard 2, BrandingPage 3, OverviewPage 1, PassphraseRecoveryPage 3, RetentionPage 14); after 37 (in-scope files 0), all in files outside this lane's scope (the catalogue components 31, LoginPage 2, MyProfilePage 1, SetupPage 3). No warning was introduced.

Test notes, stated honestly:

- `RetentionPage.test.tsx` "picks a form from the forms list and validates a record identifier before placing a hold" times out (5 s) when the whole folder runs with 25 parallel workers on this machine; it also times out on the unmodified baseline under the same load (verified by checking out the baseline page), and passes alone. Pre-existing timing sensitivity, not a behaviour change.
- `PeopleDirectoryPage.test.tsx` "cannot start overlapping refreshes ..." is timing-sensitive (a 1 s `waitFor` after a debounced search): on this branch it failed in 1 of 8 isolated runs and passed 5 of 5 consecutive runs on an idle machine; on the baseline it passed 4 of 4. Under 25-worker load, other `PeopleDirectoryPage` tests also crossed the 1 s `findBy` threshold in one of the reviewer's runs (the two membership-request actions tests); isolated runs of the file were 22/22 in each of five runs. Attribution to the added `Section` / `FilterBar` render cost is unproven either way: the baseline was not run under identical load. Test timeouts were not changed. The behaviour the tests assert (an older response never overwrites a newer one; the request actions) is unchanged and passes.
- No test was deleted or weakened; tests were not changed at all in this lane (the presentation changes kept every queried role, label and text).

## 5. Screenshot index

Output outside the repository: `C:/t/ux-p1-evidence/org/before` (baseline web on port 5391, `origin/main` `20368d8d`) and `C:/t/ux-p1-evidence/org/after` (this branch, Vite on port 5393 against the same API on port 5481), same organization and "(owner)" persona. File name pattern `org-<route>-<width>-<theme>-<lang>.png` (and `org-<route>-1440-forced-colours-<theme>.png`, `org-<route>-1440-reduced-motion-<theme>.png`), full page.

| Set | Routes | Widths | Variants | Files |
|---|---|---|---|---|
| Matrix | overview, people, branding, regional, language, textsize, dataprot, secadmin, passphrase, retention | 320, 768, 1440 | light and dark, `en` and `fr` | 120 per set |
| Forced colours (`forcedColors: "active"` in Playwright, not a Windows high-contrast session) | overview, people, retention | 1440 | light and dark | 6 per set |
| Reduced motion (`reducedMotion: "reduce"`) | overview, people, retention | 1440 | light and dark | 6 per set |
| Inspection shots taken during the work | all ten, 1440, light, `en` | | | `C:/t/ux-p1-evidence/org/peek` |

After-set counts: 120 matrix files plus 12 forced-colours and reduced-motion files (three pages, light and dark each) = 132 files; the before set has the same 132 names. Visual inspection of the after set by the lane (not an independent review): the sections, hairlines, filter bars, row list with secondary Save, single primary per in-scope view and the stacked one-column layout at 320 px render as intended in both themes and languages; nothing overflows horizontally.

French captures were taken by setting the persona's language preference to "Use browser settings" with a `fr-CA` browser context; the harness restores the preference to "Use default (organization)" at the end of each run (confirmed in the run log).

## 6. Coordination requests

1. **Sharing lane / P5 G2 (`OrganizationRecordSecurityPolicyCard`)**: resolved by the lead's authorization of the one-prop change recorded in row 8 (section 1). The sharing lane should keep the button secondary while the card stays on the Data protection page.
2. **`packages/ui` `RadioGroup`**: no way to render the group with a visually hidden legend; the Language page therefore keeps the visible "Default language" legend under the card title. Acceptable as is; noted for the component backlog.
3. **Passphrase recovery row actions**: each pending request row has a primary Approve and a secondary Reject. With several rows that is several primaries in one table; the lane left them unchanged because approve-or-reject per row is the page's purpose and the brief limits the row to the empty state and type roles. Owner decision requested: keep, or make Approve secondary too.

## 7. Owner visual acceptance items

- Overview "Open ..." links are now ghost `LinkButton`s in the section action slot; their link affordance is weaker than the previous underlined links (reviewer nit 7). The owner decides whether to keep the ghost style or use the link style.
- The Passphrase recovery per-row primary Approve (section 6, item 3).

## 8. Not verified

- No screen reader pass (NVDA, VoiceOver) was performed or is claimed.
- Forced colours were rendered through Playwright's `forcedColors: "active"` emulation, not a Windows high-contrast session.
- Playwright test suites were not run (the brief forbids it); only the capture, axe and focus-order harness scripts ran, against this lane's own Vite server, never against port 5173 or the owner's dev stack.
- Review: an independent review of pull request #153 returned "accept with minor changes, no functional regression"; the changes are applied in this revision (routes in section 1, the French term « demandes d'appartenance », the retention empty-state string, the inner-section rule, the sharing Save variant, this test note). The harness scripts were removed from the worktree with the untracked `.evidence-org/` folder and were not preserved; the captures, the axe log and the focus-order result stand as taken before this revision, and were not re-taken for the three visual changes of this revision (hairline, empty-state string, one button variant).
- The System Administrator persona was not needed; the "(owner)" persona (Organization Owner + Designer) saw every page. The Security Administrators "Add" action and the pending passphrase-recovery rows were therefore not captured in a populated state.

## 9. Effort

Estimate in the brief: 3 sessions (about 20 h agent time). Actual: about two agent sessions (one context compaction), under the estimate; wall-clock time was not measured, so no hour figure is claimed.
