# 09 - P2 Record experience: detailed implementation plan

Status: planning deliverable authorized by the owner on 2026-12-12 (OD-UX-13). **P2 implementation is not authorized.** This plan refines the P2 row of `07-implementation-plan.md` using the approved requirements C1 to C12 (`04-requirements.md`), the record assessment (`02-designer-record-assessment.md`, part 1 and part 3 rows R1 to R6) and mockup `02-record-page.html` (variants A and B). It was written against `main` at `20368d8d` (P0 merged) with the P1 branches still open.

## 1. Goal and exit gate

Replace the Record Summary card and the seven-button action row of `features/form-records/pages/RecordPage.tsx` with the compact header, the collapsed Record information panel, the one-primary toolbar, tabs with authorized counts and open Details sections, and give the edit page the same header and toolbar. Everything the page shows today stays reachable; availability of every action stays server-driven (`permissions.*`, `lifecycle.allowedTransitions`, `lifecycle.contentEditable`, capabilities). No data path, authorization gate, encryption or challenge behaviour changes.

Exit gate (from `07-implementation-plan.md` §1, made testable): the owner accepts the record page and the edit page in the browser for each state in §6; vitest for `form-records`, `form-renderer`, `sharing` and `documents` green; the e2e specs in §7 updated and green against the isolated Testing stack; axe 0 violations at 320/768/1440 light and dark; the manual NVDA pass on the record page recorded by the owner (never claimed by an agent); focused Stage B record tests green **only if the owner authorizes that run** (Stage B is release-only by standing rule).

## 2. Dependencies and preconditions

| Dependency | State on 2026-12-12 | Effect on P2 |
|---|---|---|
| P0 components on `main` (`PageHeader`, `OverflowMenu` groups, `Section`, `KeyValueList`, `Disclosure`, `SecurityBadge`, `Tabs` with C12 overflow, `SidePanel`, `Toast`) | merged (`20368d8d`) | P2 branches from `main`; no further shared component is required for C1 to C12 |
| P1 branches (`ux/p1-dashboard`, `ux/p1-shell`, `ux/p1-org-settings`, `ux/p1-g0-minor-pages`, Toast adoption) | open draft PRs | No file overlap with `form-records` or `form-renderer`; P2 does not need them merged. If the owner merges P1 first, P2 rebases once |
| Manual NVDA pass for `Toast` and `SidePanel` | open (owner-side) | The record page's "saved" confirmation stays a `StatusMessage` until the pass is recorded; the Sharing tab keeps its current entry (the `SidePanel` sharing flow is G2, P5) |
| BL-DOCSEC-01 DS-2a/DS-2b (documents and sharing UI, worktrees `C:/t/ds2a*`, `C:/t/ds2b*`) | active, unmerged | C7 touches nothing in `documents` beyond tokens; the lane that changes `RecordPage.tsx` must not edit `features/documents` or `features/sharing` components. `RecordChallengeStatus` (sharing) is consumed as is |
| C3 owner display name (API, additive) | approved (OD-UX-4) with the directory visibility rule | Backend lane; frontend renders "Owner" in the information panel only when the field is present, otherwise `ownerKind` |
| Isolated Testing stack (`enterpriseforms-sectest`, API :5180) | running | Needed for every e2e run; never the owner's dev stack |
| Form-renderer FD-01 layout fidelity (`packer.ts`, `layout.ts`, `FormRenderer.fd01.test.tsx`) | merged | C6 must not change packing: sections change their chrome, not their grid |

## 3. Work packages

Sizes: a session is one working day of agent time (as in `07-implementation-plan.md`). "Owns" lists the only files a package may edit.

| WP | Scope (requirements) | Owns | Depends on | Size |
|---|---|---|---|---|
| **P2-0 Preparation** (lead) | State matrix and baseline screenshots (§6); toolbar primary rule table (§4); C10 non-disclosure rule table (§5); e2e spec inventory (§7); lane briefs | `docs/ui/UX_P2_RECORD_RECORD.md` (new) | none | 0.5 |
| **P2-1 Compact header and Record information** (C1, C2, C11) | New `components/RecordHeader.tsx`, `components/RecordInformation.tsx` (breadcrumb to the form's records, title, lifecycle badge once, meta line: reference + copy, form/layout version, quiet integrity, last change; `Disclosure` "Record information" with `KeyValueList`: owner, created, last changed labelled unverified metadata, form and viewing layout with the version-behaviour notice, content revision, your access, integrity statement, protection summary from `RecordChallengeStatus`); disclosure state in `localStorage` keyed by user id (the theme pattern); remove the Record Summary card and the "Record" lead; one live region for transient notices | `features/form-records/pages/RecordPage.tsx`, `components/RecordHeader*.tsx`, `components/RecordInformation*.tsx`, `components/VersionLayoutNotice.tsx` (relocation only), `form-records/i18n/*`, their tests | P2-0 | 1 |
| **P2-2 Toolbar** (C4, C8) | `components/RecordToolbar.tsx`: one primary from server state per the §4 table, Share secondary (or Request more access), Refresh `IconButton`, `OverflowMenu` with Record / Lifecycle / destructive groups (Compare versions, Copy link, Export this record, Reopen, Archive last with danger styling); existing `LifecycleActions` dialogues reused unchanged; Parent record as breadcrumb; 390 px: stacked title, full-width primary, icon-only Share, no horizontal scroll at 320 px | `components/RecordToolbar*.tsx`, `components/LifecycleActions.tsx` (export of the dialogue openers only), `RecordPage.tsx` (wiring), i18n, tests | P2-1 (header slot) | 1 |
| **P2-3 Tabs with counts and non-disclosure** (C5, C10, C12 consumption) | Counts on Documents (`documents.length` of the authorized projection) and on each related list only when its count is already in the projection (no extra query for a badge); tabs absent when not permitted; §5 rule table enforced with negative tests per state; `tab=history` deep links unchanged; `Tabs` overflow behaviour from P0 verified at 320 px and with French labels | `RecordPage.tsx`, `components/recordTabs.ts`, i18n, tests | P2-1 | 0.75 |
| **P2-4 Details as open sections** (C6) | `FormRenderer` read-only presentation option `sectionPresentation: "open"` (h2 + hairline, labels over values on the unchanged four-column grid); encrypted values: lock icon, Reveal action (existing decrypt path), classification `SecurityBadge`; related lists and document collections: two-item read-only summary with a link to their tab (replaces the `SectionPointer` row, same target); legacy presentation remains the default so the designer preview, the edit page and the version pages do not change until they opt in | `packages/form-renderer/src/FormRenderer.tsx`, new `OpenSection.tsx`, `index.ts`, renderer tests; `RecordPage.tsx` opts in (one prop) | none (integrates after P2-1) | 1.5 |
| **P2-5 Edit page header and toolbar** (C9) | `EditRecordPage.tsx` uses `RecordHeader` and a toolbar with Save primary, Cancel secondary, the unsaved-changes and shared-edit notices as `StatusMessage`; no change to merge, validation, concurrency or revocation handling | `pages/EditRecordPage.tsx`, its tests, i18n | P2-1, P2-2 | 0.5 |
| **P2-6 Owner on the projection** (C3, OD-UX-4) | Additive `OwnerDisplayName` and `OwnerKind` ("Person" / "Team") on `RecordProjectionSummaryResponse`; resolved in `GetFormRecordHandler` from the Authority-verified owner principal through the existing directory visibility gate (`DirectoryUserResponse` rule); `OwnerDisplayName` null when the viewer may not resolve the principal; OpenAPI regenerated and the TypeScript client regenerated (PB-06 deterministic diff); contract tests; negative tests (reader without directory visibility gets `ownerKind` only; partial-share reader gets the same; never inferred from `createdBy`) | `EnterpriseForms.Contracts/Features/StageBContracts.cs`, `Application/Features/FormRecords/GetFormRecord/*`, OpenAPI artefact, `packages/api-client` generated files, backend tests | none; frontend consumption in P2-1 is optional until merged | 1 |
| **P2-7 Documents tab tokens** (C7) | Verify the Documents section inherits tokens with no visual regression; no code change expected | none (verification); coordination note to DS-2b | P2-1 | 0.25 |
| **P2-8 Verification and closure** | §7 e2e updates run on the Testing stack; axe; state screenshots before/after; forced colours, reduced motion, text size, branding, fr; independent review; closure record | `docs/ui/UX_P2_RECORD_RECORD.md`, e2e specs in §7 | all | 1 |

Estimate: best 4.5 sessions, expected 6.5, worst 9. This is higher than the revision 4 expected 3.5 because (a) 21 e2e specs reference record page elements (§7), (b) C6 changes a shared renderer used by the designer preview, the edit page and the version pages, and (c) C3 is a backend change with contract regeneration. The owner decides whether to accept the new estimate or drop C6's related-list summaries and C3 to approach the original figure (about 5 sessions).

## 4. Toolbar primary rule table (C4; input to P2-2 and its tests)

Exactly one filled button at a time. All inputs come from the projection; no eligibility is inferred.

| State (server inputs) | Primary | Secondary | Overflow (in order) |
|---|---|---|---|
| Draft, `canEdit`, `contentEditable`, transitions contain `Submit` | Edit | Share (if `canManageAccess`) else Request more access; Submit | Compare versions, Copy link, Export (capability `records.discover`), Archive |
| Draft, `canEdit`, no `Submit` transition | Edit | Share or Request more access | Compare versions, Copy link, Export, Archive (if allowed) |
| Draft, no `canEdit`, `canEditSharedFields` | Edit shared fields | Share or Request more access | Compare versions, Copy link, Export |
| Submitted (`contentEditable` false), transitions contain `Reopen` | none filled; Share rendered as the first (secondary) action | Share or Request more access | Reopen, Compare versions, Copy link, Export, Archive |
| Archived, transitions contain `Unarchive` | Unarchive | Share or Request more access | Compare versions, Copy link, Export |
| PIN-locked (challenge required, not unlocked) | Unlock | Share or Request more access | Copy link only (content actions appear after unlock) |
| Partial share, read only | none filled | Request more access | Copy link |
| Child record | as above | as above | Parent record is a breadcrumb, not an action |

Every transition keeps its confirmation `Dialog` and reason field. "Hiding is a convenience, never the control" (`LifecycleActions.tsx` header) stays true: the server rejects anything the UI would not have shown.

## 5. Non-disclosure rule table (C10; input to P2-3 and P2-4)

| Indicator | Source allowed | Forbidden source | Negative test |
|---|---|---|---|
| Documents tab count | `documents` in the viewer's authorized projection | record's full document set, `ReplaceableDocumentIds` length | partial reader with 1 of 3 documents shared sees "Documents 1" and no "of 3" |
| Related list count | count present in the authorized projection for that list | a separate full child query | partial reader without the list sees no Related tab |
| "n of n fields shown" | never rendered as a total; the partial-view badge says "Partial view" only | layout field count | partial reader sees no field total |
| Protection summary | `RecordChallengeStatus` of this record and the classification of fields present in the projection | classification of hidden fields, hidden document names | protection line names no document the viewer cannot see |
| Integrity indicator | `record.integrityStatus` (never hidden when not Verified) | — | non-verified state renders `danger` in every variant |
| Tab list | `permissions.*` | — | a tab the viewer may not open is absent, not disabled |

## 6. State matrix for screenshots and acceptance

Draft (owner), Draft (contributor with shared fields), Submitted, Archived, PIN-locked before and after unlock, partial share read-only, child record with parent link, Hybrid version-behaviour layout notice, no-access (request flow), French labels, 320/768/1440, light and dark, forced colours, reduced motion, text-size large, branded organization. Baseline captures come from a `main` build; after captures from the P2 branch; both against the Testing stack's seeded personas.

## 7. E2E specs to update (reference record page elements today)

`accused-workflow`, `activity-field-scoped`, `c11-pages`, `c12-pages`, `c14-french-pages`, `c5-owner-acceptance`, `contributor-writes`, `dropdowns-rules`, `ds2b-dialogs-a11y`, `ds2b-document-security`, `encryption-downgrade`, `encryption`, `form-management`, `form-rename`, `form-version-acceptance`, `form-version-behavior`, `pb14-accessibility`, `record-history`, `records-workspace`, `repeating-groups`, `reusable-dropdown-list` (21 specs). The C10-era assertions on the Record Summary card and the button row move to the header, panel and toolbar names; no assertion on authorization or data is weakened. `support.ts` helpers that click "Edit" or "Submit" are updated once.

## 8. Concurrency

Three lanes at most (owner limit), disjoint ownership:

| Lane | Packages | Runs with |
|---|---|---|
| R-A frontend record frame | P2-1 → P2-2 → P2-3 → P2-5 (sequential, `form-records` only) | R-B, R-C |
| R-B renderer | P2-4 (`packages/form-renderer` only; integrates into `RecordPage.tsx` through one prop after R-A lands P2-1) | R-A, R-C |
| R-C backend | P2-6 (backend, contracts, generated client) | R-A, R-B |
| Reviewer | independent review per lane (an agent that did not implement) | after each lane |

Integration: R-B and R-C rebase onto R-A's branch for the final verification; one draft PR per lane, none merged without owner authorization.

## 9. Risks

| Risk | Mitigation |
|---|---|
| Toolbar hides an expected action (R2 in `07`) | §4 table reviewed by the owner before P2-2; overflow lists every permitted action |
| Renderer change affects designer preview or edit page | opt-in presentation prop; FD-01 packer tests unchanged; designer e2e specs run |
| C3 leaks a principal name | directory gate reused; negative tests; `ownerKind` fallback |
| 21 e2e specs | inventory in P2-0; update helpers once; run per lane on the Testing stack |
| NVDA pass unavailable | record page acceptance waits for the owner; agents never claim it |
| DS-2b overlap in `documents`/`sharing` | lanes do not edit those folders; C7 is verification only |

## 10. Acceptance criteria (summary)

1. One h1 through `PageHeader`; the Record Summary card is gone; every datum it held is in the header or the information panel (C1, C2).
2. The information panel is collapsed by default and remembered per user and browser (C11).
3. Exactly one filled primary per §4 state; every permitted action reachable; confirmations unchanged (C4).
4. Tabs with counts from the authorized projection only; §5 negatives green (C5, C10).
5. Details as open sections on the unchanged grid; encrypted values lock/Reveal/badge; related summaries link to their tab (C6).
6. Documents section unchanged apart from tokens (C7).
7. 320 px no horizontal scroll; 390 px stacked header (C8).
8. Edit page shares the header and toolbar (C9).
9. Owner shown only when resolvable; `ownerKind` otherwise (C3).
10. Tab row never hides a tab; scroll with fades and arrow keys when it overflows (C12).
