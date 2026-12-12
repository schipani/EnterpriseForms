# Phased implementation plan, dependencies, risks and estimates

Status: revision 4 (2026-12-11). The owner approved the visual direction with refinements and resolved OD-UX-1..6; P0 starts only on explicit authorization. Estimates are for one Fable lead plus at most two Sonnet implementation agents, with the owner's 95 % usage rule and the two-to-three concurrent agent limit (see memory). A "session" is one working day of agent time with owner review at the end.

## 1. Phases

| Phase | Scope (requirement IDs) | Class | Exit gate |
|---|---|---|---|
| **P0 Foundation** | A1 tokens, A2 PageHeader, A3 Section/Card variants, A4 (Toolbar, FilterBar, RowList, Pager, LinkButton, IconButton, SecurityBadge, Disclosure, InfoPopover, Skeleton, KeyValueList, Tabs overflow C12), A6 lint/tests, A7 gallery, A8 icons, A9 theme/preference/branding matrix, A10 | Frontend only | Gallery shows every component in light, dark, forced-colours and a branded theme, in `en` and `fr`; contrast tests green; axe green; lint rules on; no page changed yet |
| **P1 Frame adoption** | B1–B3 shell, Dashboard redesign and notifications (per-widget refresh new, OD-UX-7), G0 deficiency assessment, G1 Organization Settings sections that do not meet the standard, G7 Toast adoption on its own branch (OD-UX-11), A5 button hierarchy on the approved pages, G8. G5 Platform Console moved to P5 and G6 sign-in deferred (OD-UX-9, OD-UX-10) | Visual + Frontend | Every changed page has one h1 through PageHeader; grouping-only cards gone from the assessed areas; Dashboard accepted by the owner against mockup 01 with its existing unit and Playwright tests green; screenshots at 320/768/1440 reviewed by the owner |
| **P2 Record experience** | C1–C12 (C3 with the visibility rule), A4 SidePanel + Toast (needed by P3/P5) | Frontend (+ one additive API field) | Record page and edit page accepted by the owner in the browser; Stage B focused tests green; NVDA/VoiceOver pass on the record page |
| **P3 Activity Log** | D1–D4, D8, D9, D10, D12, D13 frontend; D5, D7, D14 backend/API; D6 if approved | Frontend + API + Backend | Record activity paginates and filters server-side with filters preserved across pages; "changed n fields" names fields; before/after on demand from version history for authorized Public/Internal fields only; no value in the log or its metadata; evidence states distinct; audit contract tests, cursor, count-parity and permission negative tests green |
| **P4 Designer sections and field panel** | E1–E4, E6–E11, F1–F12 | Frontend | Designer accepted in the browser; published forms from v1/v2/v3 fixtures still load and render; publish/restore/version tests green; keyboard model documented and tested |
| **P5 Remaining surfaces** | G2 sharing panel, G3 search, G4 import/export, residual cleanup, removal of deprecated exports | Frontend | ESLint forbids the old patterns repository-wide; PB-14 screenshot set complete; French review of all new strings |
| **P6 (approved in principle, separate authorization)** | E5 explicit `sectionType` (option B) | API + Backend | Only after Thoughts or another specialized section is designed; E8 keeps the change to the resolver, schema and validator |

Scope rule: modernization is driven by the G0 deficiency assessment; pages that already meet the standard are not touched. The Dashboard redesign (B2) is in scope by owner decision, limited to its original proposed form.

Order rationale: P0 and P1 are low-risk and make every later screen cheaper. P2 before P3 because the Activity tab lives inside the new record frame. P4 last among the mandatory phases because the designer carries the most state and the largest test surface.

## 2. Dependencies

| Dependency | Needed by | Note |
|---|---|---|
| Tokens validated in `contrast.ts` (light and dark) | everything | P0 blocker |
| `SidePanel` screen-reader pass | P2 (record info is a disclosure, not a panel; P2 only needs it for sharing entry), P4, P5 | build in P0/P2, verify in gallery |
| Audit Explorer cursor contract (existing) | D5 | reuse its cursor encoding and permission binding |
| `RECORD_UPDATED` metadata (D7) | D7 UI | additive `EventMetadataJson` fields; event catalogue version bump; no new table |
| Version view per content revision (D8) | D8 UI | exists: `GET /api/v1/form-records/{id}/versions/{contentRevision}` returns an authorized projection; the client compares two of them; no new read |
| Activity count and filter parity (D14) | P3 | confirm the record activity handler scopes events to the viewer's projection today; add server negative tests; if counts cannot be scoped cheaply, show "1–25 of many" rather than an unscoped total |
| Owner visibility rule (C3) | P2 | reuse the directory projection gate (`DirectoryUserResponse`); `ownerKind` only when the viewer may not resolve the person |
| Layout reader tolerance (E5 only) | P6 | backend reader deployed before any writer |
| Generated TypeScript client (PB-06) | D5–D8, C3 | regenerate and typecheck in the same PR as the contract |
| en/fr catalogues | every phase | AI linguistic review per C-233 before merge |
| Demo and dev stacks (`devstack.py`, :8091/:8095) | every phase | visual inspection before "done" (§4Z) |

## 3. Migration requirements

- No database migration in P0–P5. D7 is metadata inside an existing JSONB column; D5 adds query parameters; C3 adds projection fields. All additive, regenerated into OpenAPI with contract diff review.
- Published forms: untouched. Option A sections are a designer presentation. Option B (P6) requires fixtures for schema v1, v2, v3 layouts and the reader-first rollout.
- Deprecated UI exports (`DescriptionList`, old `Pager` signature, plain `Card`) kept for one phase with lint warnings, removed in P5.
- Playwright: the C10-era e2e specs that assert the Record Summary card and the Add Field dialogue will need updating in P2 and P4; list them in the phase PR.
- Memory/docs: `UI_CONSISTENCY_STANDARD.md` gains the §3 standard on approval; `SCREEN_IMPLEMENTATION_MATRIX.md` updated per phase.

## 4. Risks

| # | Risk | Likelihood | Impact | Mitigation |
|---|---|---|---|---|
| R1 | Card removal changes dozens of pages at once and masks regressions | Medium | Medium | P1 by feature folder, one PR each, screenshot diff per PR |
| R2 | Record toolbar: choosing the single primary from server state hides an action a user expects | Medium | Medium | Rule table in the record feature; overflow always lists every permitted action; owner review of states (draft, submitted, archived, locked, shared view) |
| R3 | Activity filters need server work that competes with other backlog | Medium | High for D-items | D1–D4, D9 ship first (frontend); D5/D7 are small additive handlers in Audit; D6/D8 optional |
| R4 | Field panel replaces four surfaces; a property path gets lost | Medium | High | Property inventory from `02-…` §2.2 as a checklist; feature parity test per property; keep the Configure modal available behind a flag for one phase |
| R5 | Documents section gesture confuses existing designers (documents still render in the Documents tab) | Low | Low | Panel states where it appears; preview shows it |
| R6 | Screen-reader behaviour of SidePanel/Toast | Medium | Medium | Gallery first, manual NVDA/VoiceOver, then adoption |
| R7 | French strings overflow the compact header and toolbar | Medium | Low | fr-CA screenshot runs; wrap rules in the standard |
| R8 | Visual acceptance drift ("looks different from the mockup") | Medium | Medium | Mockups are the acceptance reference; per-phase owner review in the running app at 1440 and 390 |
| R9 | Agent usage limits (owner rule) | High | Medium | Two agents max in parallel, one phase at a time |
| R10 | Dashboard redesign drops a metric, role variant or refresh behaviour while re-presenting the widgets | Low | Medium | Functional inventory of the current Dashboard (widgets, metrics, role variants, refresh, links) checked off in the PR; existing Dashboard unit and Playwright tests kept and green; no new functionality; `Charts` kept for axis alignment (B4) |
| R11 | Activity counts or filter options reveal events outside a partial reader's scope (D14) | Medium | High | Server-side scoping with negative tests before the UI exposes counts; fall back to open-ended counts |
| R12 | Client-side comparison of two version views (D8) shows a value the viewer may read in History but should not see in the log | Low | High | Comparison renders only fields classified Public or Internal in the projection metadata and present in both views; Confidential/Restricted always "Changed"; unit tests per classification |
| R13 | Live-apply on catalogue properties that are server commands (F9) surprises designers | Medium | Low | Those rows keep explicit confirm; the panel labels them; undo covers only the layout draft |
| R14 | Concurrent work packages touch the same folders (DS-2a offboarding console in `SecurityOperations`/`Organizations`, Documents backlog in `documents`, BL-LANG-02 catalogues) | Medium | Medium | Lane ownership table (§8); rebase before merge; no lane edits a folder owned by an active package without the owner's go-ahead |

## 5. Estimates (implementation, after approval)

| Phase | Best | Expected | Worst | Main driver of the spread |
|---|---|---|---|---|
| P0 Foundation | 2 sessions | 3.5 | 5 | SidePanel/Toast accessibility; A9 theme and preference matrix |
| P1 Frame adoption | 3 | 5 | 8 | Dashboard redesign plus the deficient pages after the G0 assessment (already-aligned pages excluded), screenshot review loops |
| P2 Record experience | 2 | 3.5 | 5 | toolbar state rules, C10 non-disclosure table, e2e spec updates |
| P3 Activity Log | 2 | 4 | 6 | D5/D7/D14 backend tests; D8 comparison, D12/D13 states; D6 if in scope adds 1 |
| P4 Designer | 3 | 6 | 9 | property parity, E8 registry, E9 panel, F10/F11, designer tests, keyboard |
| P5 Remaining surfaces | 2 | 3 | 5 | sharing panel, import/export wizards |
| **Total (P0–P5)** | **14 sessions** | **25 sessions** | **40 sessions** | revision 3 was 14 / 22 / 36; the refinements add 3 expected sessions (section J of the requirements) |
| P6 option B (separate) | 1 | 2 | 3 | backend reader/validator + fixtures |

Calendar: sequential, with owner review between phases, expected is roughly six weeks; best four; worst ten. With two lanes in parallel after P0 (§7) the expected wall time is about four and a half weeks.

## 6. Browser acceptance and accessibility criteria (every phase)

Each phase closes only when all of the following are recorded in the phase PR with screenshots and logs:

1. **Widths**: 320, 768, 1440 px with no horizontal page scroll, no clipped controls, tab order equal to visual order.
2. **Zoom**: 200 % and 400 % at 1280 px: content reflows to one column, all actions reachable.
3. **Keyboard**: every action reachable; visible focus ring; Esc closes panels/menus and returns focus; disclosure toggles with Enter/Space.
4. **Screen reader**: NVDA (Windows) and VoiceOver (macOS, when available) on the phase's representative screen: headings navigable, one h1, actions named, status changes announced, no "button button".
5. **axe**: zero serious/critical in Playwright for the phase's pages, light and dark.
6. **Contrast**: new token pairs pass `contrast.test.ts`; manual spot check of badges on hover/selected backgrounds.
7. **Localization**: en-CA and fr-CA screenshots; no truncation; AI French review recorded.
8. **Branding**: default theme and one sample organization theme render; invalid pairs are refused as today.
9. **Regression**: feature unit tests, contract tests, focused Stage B classes for touched features (never full Stage B without release authorization), relevant Playwright specs.
10. **Owner visual acceptance** in the running dev stack, compared against the corresponding mockup.
11. **Dashboard functional regression** (P1): every existing widget, metric, role variant, link and refresh action present and working; existing Dashboard unit and Playwright tests green; chart axis labels under their data points at 320/768/1440 (B4); owner visual acceptance against mockup 01.
12. **Themes and preferences** (every phase): light, dark, forced-colours and one branded theme screenshots; `prefers-reduced-motion` honoured (A9).
13. **Non-disclosure** (P2, P3): partial-projection reader screenshots show no count, label, filter option or comparison that implies hidden fields, documents or events (C10, D14); negative tests recorded.

Phase-specific additions: P2 states (draft, submitted, archived, PIN-locked, shared view, no-access) each screenshot-reviewed, record information collapsed by default and remembered (C11), no tab scrollbar at 1440 (C12); P3 permission negatives (reader without complete projection sees no field names or values; cursor from another organization or with altered filters rejected; counts scoped), page sizes 25/50/100 with filters preserved, long-text comparison and "Evidence unavailable" state reviewed; P4 published forms from v1–v3 fixtures load, publish, restore and version compare unchanged; keyboard reorder of sections announced; error categories auto-expand; unsaved indicator and undo/redo scope verified; panel collapse and resize keyboard-operable.

## 7. Concurrent execution after the foundation (P0)

P0 is sequential and small. Once the shared components and lint rules exist, the remaining work splits into lanes that touch disjoint feature folders and contracts. With the owner's limit of two concurrent Sonnet agents plus the lead, two lanes run at a time; the table shows which can pair.

| Lane | Work | Feature folders | Contracts touched | Can run with |
|---|---|---|---|---|
| L1 Record frame | P2: C1, C2, C4–C9 (and C3 if approved) | `form-records`, `form-renderer` | projection summary (C3 only) | L3, L4, L5 |
| L2 Activity Log | P3: D1–D5, D7–D9, D12–D14 (D6 if approved) | `audit` frontend; backend `Audit` + `FormRecords` write handler for D7 | activity route, event metadata | L1 after C5 lands (tab host), L4, L5 |
| L3 Designer sections | P4 part 1: E1–E4, E7–E11 | `form-designer` (designer page and canvas), `SidePanel` resize | none (option A) | L1, L2, L5 |
| L4 Field panel | P4 part 2: F1–F12 | `form-designer` (inspector, dialogues) | none | L1, L2; **not with L3** until the designer header and section panel host from L3 are merged (shared `SidePanel` host) |
| L5 Admin pages | P1 and P5: G0 assessment, G1, G4, G5, G6, G7, B3 | `organizations`, `imports`, `exports`, `identity`, Platform Console | none | any lane |
| L7 Dashboard | P1: B2 redesign with the functional inventory | `dashboard` | none | any lane (small; pairs well with L5) |
| L6 Sharing panel | P5: G2 | `sharing` | none | any lane after `SidePanel` is verified |

Suggested pairing: (L5 + L7) → (L1 + L3) → (L2 + L4) → (L6 + P5 cleanup). Each lane is one PR series on its own branch from the P0 head, rebased before merge; the lead integrates and runs the PB-14 screenshot set and the Dashboard functional tests at each merge. Expected calendar effect: with two lanes in parallel the 25-session expectation compresses to roughly four and a half weeks of wall time; the worst case stays bounded by review loops, not by agent capacity.

Hard constraints on concurrency: never two lanes in the same feature folder; backend/API changes (D5, D7, C3) are small and land first in their lane so the generated client is stable; the Dashboard lane adds no functionality; focused Stage B classes only, never a full Stage B run without release authorization.

## 8. Active work packages: dependencies and conflicts (assessed 2026-12-11)

| Work package | State | Folders or contracts shared with this program | Conflict | Handling |
|---|---|---|---|---|
| BL-DOCSEC-01 DS-2a integration (PR #139, draft, do not merge) | Authority and backend; M-2 open; offboarding console UI pending | `SecurityOperations`, `Organizations` (offboarding console), Authority contracts | Medium with L5 (G1 Organization Settings) and G5 | L5 does not touch offboarding or security-operations pages until #139 lands; those pages are assessed under G0 afterwards |
| BL-DOCSEC-01 DS-1 (PR #133, draft) | Superseded by DS-2a/2b integration path | none in the UI | None | — |
| DS-2b (PR #140, merged) and Documents redesign (PR #141, merged) | On main | `documents` feature, `DocumentSecuritySection`, Documents section | None if E10 is honoured | Documents section is consumed, not forked; backlog #142–#144 stay with the Documents owner; #147 and #148 are absorbed by E and F of this program and should be closed as superseded when P4 is authorized |
| BL-SEC-HDR-01 security headers (PR #131, docs only) | Not implemented | CSP would affect inline styles and scripts | Low | New components use classes and tokens only, no inline style attributes; gallery and Toast must work under a nonce-based CSP |
| BL-MSG-01 secure messaging (PR #130, docs only) | Not implemented | future notifications surface (B3) | None now | B3 restyles the existing page only; the messaging design will adopt `RowList` and `Toast` later |
| BL-SEC-UNLOCK-01 scoped unlocks (PR #132, docs only) | Not implemented | record unlock state shown in C4/C2 | None now | header reads the server's unlock state as today |
| BL-LANG-02 regional language variants (PR #129, docs only) | Not implemented | `packages/i18n` catalogues, formatting | Low | new strings are plain `en`/`fr` keys; no variant logic in components |
| C19 and Sealed documents | Not started, not authorized | — | None | out of scope |
| Dependabot: zod 4 (#18, #19), React Query (#24), tooling (#145), .NET 11 SDK (#53), Node 25 (#51) | Open | `form-renderer`, `form-designer`, build | Medium if merged mid-phase | Decide before P0: merge the ones the owner wants first, or hold them until P5; never merge a major bump into an open lane branch |
| Stray root files `C10ShareExpiryRestoreTests.cs`, `C10ShareNaturalExpiryTests.cs` | Untracked on the working tree | none | None | owner to delete or file; not part of this program |

## 9. Recommended P0 execution plan (on authorization)

Branch `ux/p0-foundation` from `main` (after any dependency bumps the owner wants in first). Lead (Fable) plus one Sonnet agent; a second agent only for the gallery matrix if the first is blocked on screen-reader findings. Sessions are the estimate's unit (2 / 3.5 / 5).

| Step | Who | Deliverable | Check |
|---|---|---|---|
| 1 | Lead | Tokens A1 in `tokens.css` and both Tailwind bridges; `contrast.test.ts` extended for light and dark | tests green; no existing token value changed |
| 2 | Agent | Group A components: `Section`, `Toolbar`, `FilterBar`, `RowList`, `Pager` (page sizes, filter-bound cursor state), `LinkButton`, `IconButton`, `KeyValueList`, `Skeleton`, `Disclosure`, `InfoPopover`, `SecurityBadge`, Tabs overflow (C12) | unit tests, `en`/`fr` strings, axe in gallery |
| 3 | Lead | Group B components: `PageHeader` extension, `SidePanel` (collapsible, resizable, bottom sheet), `Toast` queue in the app shell, `Stepper`, `OverflowMenu` | NVDA pass on SidePanel and Toast recorded; VoiceOver when available |
| 4 | Agent | Gallery PG-069 matrix: every component in light, dark, forced-colours and a sample branded theme, `en` and `fr`, reduced motion (A7, A9) | Playwright screenshot set at 320/768/1440 for the gallery only |
| 5 | Lead | ESLint rules (§15 of the standard) in warn mode; `Card` variant warning; icon moves A8 | lint runs; zero errors on main; warnings inventoried per feature for P1 |
| 6 | Lead | PR with the component inventory, screenshots, test logs; no application page changed | owner review of the gallery in the dev stack |

P0 exit gate: section 1 of this plan. Only after owner acceptance of P0 do the lanes in §7 start, paired (L5 + L7) first.