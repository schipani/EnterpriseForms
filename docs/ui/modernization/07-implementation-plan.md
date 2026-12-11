# Phased implementation plan, dependencies, risks and estimates

Status: proposal. Nothing starts until the owner approves `04-requirements.md` and the mockups. Estimates are for one Fable lead plus at most two Sonnet implementation agents, with the owner's 95 % usage rule and the two-to-three concurrent agent limit (see memory). A "session" is one working day of agent time with owner review at the end.

## 1. Phases

| Phase | Scope (requirement IDs) | Class | Exit gate |
|---|---|---|---|
| **P0 Foundation** | A1 tokens, A2 PageHeader, A3 Section/Card variants, A4 (Toolbar, FilterBar, RowList, Pager, LinkButton, IconButton, SecurityBadge, Disclosure, InfoPopover, Skeleton, KeyValueList), A6 lint/tests, A7 gallery, A8 icons | Frontend only | Gallery shows every component in 3 themes; contrast tests green; axe green; lint rules on; no page changed yet; Dashboard screenshot baseline captured and unchanged after the token additions |
| **P1 Frame adoption** | B1, B3 shell and notifications (Dashboard untouched, B2), G0 deficiency assessment, G1 Organization Settings sections that do not meet the standard, G5 Platform Console, G6 sign-in, G7 banners, A5 button hierarchy, G8 | Visual + Frontend | Every changed page has one h1 through PageHeader; grouping-only cards gone from the assessed areas; Dashboard screenshots identical before and after; screenshots at 320/768/1440 reviewed by the owner |
| **P2 Record experience** | C1, C2, C4–C9 (C3 owner name if OD-UX-4 approved), A4 SidePanel + Toast (needed by P3/P5) | Frontend (+ one additive API field) | Record page and edit page accepted by the owner in the browser; Stage B focused tests green; NVDA/VoiceOver pass on the record page |
| **P3 Activity Log** | D1–D4, D9, D10 frontend; D5, D7 backend/API; D6 if approved | Frontend + API + Backend | Record activity paginates and filters server-side; "changed n fields" names fields; no value in the log; audit contract tests, cursor and permission negative tests green |
| **P4 Designer sections and field panel** | E1–E4, E6, E7, F1–F8; D8 if OD-UX-2 approved | Frontend (D8 adds one API read) | Designer accepted in the browser; published forms from v1/v2/v3 fixtures still load and render; publish/restore/version tests green; keyboard model documented and tested |
| **P5 Remaining surfaces** | G2 sharing panel, G3 search, G4 import/export, residual cleanup, removal of deprecated exports | Frontend | ESLint forbids the old patterns repository-wide; PB-14 screenshot set complete; French review of all new strings |
| **P6 (optional, separate decision)** | E5 explicit `sectionType` (option B) | API + Backend | Only after Thoughts or another specialized section is designed |

Scope rule: modernization is driven by the G0 deficiency assessment; pages that already meet the standard (the Dashboard above all) are not touched.

Order rationale: P0 and P1 are low-risk and make every later screen cheaper. P2 before P3 because the Activity tab lives inside the new record frame. P4 last among the mandatory phases because the designer carries the most state and the largest test surface.

## 2. Dependencies

| Dependency | Needed by | Note |
|---|---|---|
| Tokens validated in `contrast.ts` (light and dark) | everything | P0 blocker |
| `SidePanel` screen-reader pass | P2 (record info is a disclosure, not a panel; P2 only needs it for sharing entry), P4, P5 | build in P0/P2, verify in gallery |
| Audit Explorer cursor contract (existing) | D5 | reuse its cursor encoding and permission binding |
| `RECORD_UPDATED` metadata (D7) | D7 UI | additive `EventMetadataJson` fields; event catalogue version bump; no new table |
| Content-revision diff read (D8) | D8 UI | confirm whether History/Compare already exposes a diff between two accepted revisions; if not, one additive read in FormRecords gated like restore-preview |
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
| R10 | Shared component or token changes alter the frozen Dashboard (it uses `PageHeader`, `Card`, `KpiTile`, `Pager`, `Charts`, `DashboardSection`) | Medium | High (owner constraint) | Pixel-diff screenshot baseline of the Dashboard captured in P0 and compared in every phase; `Card` and `PageHeader` changes are additive variants with the default path unchanged; any unavoidable change listed in the phase PR for separate approval before implementation |

## 5. Estimates (implementation, after approval)

| Phase | Best | Expected | Worst | Main driver of the spread |
|---|---|---|---|---|
| P0 Foundation | 2 sessions | 3 | 5 | SidePanel/Toast accessibility |
| P1 Frame adoption | 2 | 4 | 7 | number of deficient pages after the G0 assessment (Dashboard and already-aligned pages excluded), screenshot review loops |
| P2 Record experience | 2 | 3 | 5 | toolbar state rules, e2e spec updates |
| P3 Activity Log | 2 | 3 | 5 | D5/D7 backend tests; D6/D8 if in scope add 1–2 |
| P4 Designer | 3 | 5 | 8 | property parity, designer tests, keyboard |
| P5 Remaining surfaces | 2 | 3 | 5 | sharing panel, import/export wizards |
| **Total (P0–P5)** | **13 sessions** | **21 sessions** | **35 sessions** | |
| P6 option B (separate) | 1 | 2 | 3 | backend reader/validator + fixtures |

Calendar: at the current cadence (owner review between phases) expected is roughly five weeks; best four; worst nine.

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
11. **Dashboard regression**: pixel-diff screenshots of the Dashboard (320/768/1440, light and dark, each role variant) identical to the P0 baseline; its unit and Playwright tests green. Any difference blocks the phase until the owner separately approves it.

Phase-specific additions: P2 states (draft, submitted, archived, PIN-locked, shared view, no-access) each screenshot-reviewed; P3 permission negatives (reader without complete projection sees no field names or values; cursor from another organization rejected); P4 published forms from v1–v3 fixtures load, publish, restore and version compare unchanged; keyboard reorder of sections announced.
