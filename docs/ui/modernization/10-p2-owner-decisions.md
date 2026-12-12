# 10 - Owner decisions OD-UX-7 to OD-UX-13 for confirmation

Status: prepared 2026-12-12 at the owner's request (P1 closure, item 8). **No decision below is made on the owner's behalf.** Each row was recorded in `04-requirements.md` from the owner's message of 2026-12-12; they are presented here in full, with the alternatives, so the owner can confirm, amend or reverse each one. **P2 implementation is not authorized.** Effort figures are working sessions (one session is about a half day of agent work with owner review) and, for the work already done in P1, the actual effort reported by the lanes.

## OD-UX-7 - Individual Dashboard widget refresh controls

| Aspect | Detail |
|---|---|
| Question | Should each Dashboard widget have its own refresh control? |
| Options | **A.** One control per widget; refreshes only that widget (implemented on PR #150, eight controls). **B.** A as well as a "Refresh all" control. **C.** No control; keep only the existing automatic refresh. |
| Recommended | **A.** B reintroduces a whole-Dashboard refresh that the requirement excludes; C leaves a card stuck on an error with no recovery other than reloading the page. |
| User experience | A gives each card an independent loading and error state and an accessible name ("Refresh Summary", "Refresh Records by status chart"). Under B users could trigger eight requests with one click. Under C a failed card requires a full page reload. |
| Architecture | A reuses the existing per-card TanStack Query keys and the request coordinator, so no new transport. A click guard prevents duplicate requests. B adds a fan-out that must respect the coordinator's bounded lanes. |
| Security | No change to authorization: each refresh re-runs the same authorized request as the first load. A control never shows data the viewer could not already load. |
| Dependencies | Shared `IconButton`; the `aria-disabled` busy state (Button refinement authorized in round 3). |
| Effort | A: done (about 3 h against a 10 h estimate). B: about 0.5 h more. C: none. |

## OD-UX-8 - Promoting `KpiStrip` and the chart panel to `packages/ui`

| Aspect | Detail |
|---|---|
| Question | Should the Dashboard's local KPI strip and chart panel become shared components? |
| Options | **A.** Promote now with generic contracts (implemented on PR #150). **B.** Keep them local to the Dashboard until a second screen needs them. **C.** Promote later, during P5. |
| Recommended | **A.** The presentation is already generic, and promotion forced loading, empty and error states, en/fr and gallery coverage that the local copies lacked. |
| User experience | Consistent KPI and chart presentation wherever a later screen needs it; gallery examples at all breakpoints. |
| Architecture | Adds two components to the P0 contract set (recorded in `UX_MODERNIZATION_P0_RECORD.md` §11). They take data and labels as props: no API calls, no authorization decisions, no business logic. The existing `Charts` component is reused, not forked. Risk of B and C: two diverging copies. |
| Security | None directly; the components render whatever the owning feature passes, so authorization stays with the feature. |
| Dependencies | `Charts`, `Section`, `IconButton`; the KPI value typography role authorized in round 3. |
| Effort | A: done. B: removes about 1 session of promotion work now but defers it. C: about 1 session later plus a second migration of the Dashboard. |

## OD-UX-9 - G0 modernization scope

| Aspect | Detail |
|---|---|
| Question | Which of the G0 pages are modernized in P1 and which are deferred? |
| Options | **A.** As recorded: P1 covers Organization Overview, Retention, People, minor Organization Settings pages, the Forms catalogue and Data protection (identified deficiencies only); Countries and Documents preserved; Platform Console, Records list, Import Centre, Export interfaces, Jobs, Help and Security operations pages deferred to P5. **B.** Add one or more deferred pages to P1. **C.** Defer more of P1 until after P2. |
| Recommended | **A.** It keeps each lane small and avoids touching pages without a browser-based assessment. For the Platform Console, Audit Explorer and Security command timeline, run a browser assessment before any P5 design. |
| User experience | A gives consistent Organization pages now; deferred pages keep their current look and may look inconsistent beside them until P5. |
| Architecture | Each deferred page belongs to a different feature owner, so B widens file ownership across more features. |
| Security | Security operations pages hold the most sensitive views; a visual rewrite without assessment risks hiding or reordering status information. |
| Dependencies | The G0 assessment (`UX_P1_G0_ASSESSMENT.md`, 44 rows). |
| Effort | A: delivered. P5 items: the register estimates the Platform Console at S; the others are not yet estimated and need their browser assessment first (about 0.5 session each for assessment). |

## OD-UX-10 - G6 sign-in page

| Aspect | Detail |
|---|---|
| Question | Should the placeholder sign-in page be redesigned now? |
| Options | **A.** Defer; track G6 as an open requirement (as recorded). **B.** Redesign the placeholder with the new frame (logo, one primary "Continue with your organization", help disclosure). |
| Recommended | **A.** The current page is a development persona picker, not the production OIDC sign-in, so the redesign would be discarded. |
| User experience | B would look finished but would not be what users see in production. |
| Architecture | B couples new UI to a flow that PB-08 will replace. |
| Security | The production sign-in must show the real provider and passkey policy messages; designing before PB-08 is implemented risks misstating the assurance. |
| Dependencies | The production OIDC/BFF sign-in (ADR-PB-008), not in this build. |
| Effort | A: none now. B: about 0.5 session, then rework when PB-08 lands. |

## OD-UX-11 - Toast adoption

| Aspect | Detail |
|---|---|
| Question | When may success confirmations switch from inline messages to the shared Toast? |
| Options | **A.** Adopt on two pages on a separate branch (PR #154), merge only after the manual NVDA pass (as recorded). **B.** Merge now and run NVDA afterwards. **C.** Do not adopt; keep inline messages. |
| Recommended | **A.** Toast is a live-region pattern whose real behaviour depends on the screen reader; automated checks cannot establish it. |
| User experience | A gives a short, non-blocking confirmation that keeps focus where it is; errors stay inline and never toast. Esc dismissal is added in round 3. |
| Architecture | One `ToastProvider` in the app shell; features call `useToast()`. A stays reversible per page. |
| Security | Toast text must never include Confidential or Restricted values; the two adopted pages carry only preference confirmations. |
| Dependencies | Owner-side NVDA verification (instructions in `UX_P1_TOAST_ADOPTION.md`). Not claimed as passed. |
| Effort | Implementation done (about 1.25 h). Owner-side NVDA pass: about 30 to 45 minutes. |

## OD-UX-12 - Dashboard responsive refinements and the unmodernized sections

| Aspect | Detail |
|---|---|
| Question | How far should the Dashboard refinement extend into the Welcome guide and Security summary sections? |
| Options | **A.** Fix the KPI layout and leave the two sections for their owning features (current, documented). **B.** Apply the shared open-section presentation to them in P1 with the owning features' agreement. **C.** Leave them permanently as they are. |
| Recommended | **A**, and revisit B when the support and security-operations features are next worked on, so no feature's scope is widened silently. |
| User experience | A leaves two sections with a visibly older presentation at the bottom of an otherwise consistent Dashboard. B removes that seam. |
| Architecture | The two sections are owned by other features; B edits their files and tests. |
| Security | The Security summary shows monitoring state; any change must preserve what is shown and to whom. |
| Dependencies | Owning-feature agreement; the shared `Section`. |
| Effort | A: done. B: about 0.5 session per section including tests and captures. |

## OD-UX-13 - P2 (Record page): planning approved, authorization still open

| Aspect | Detail |
|---|---|
| Question | Should P2 be authorized, and with what scope? |
| Options | **A.** Authorize the full plan (`09-p2-record-plan.md`): expected 6.5 sessions (best 4.5, worst 9). **B.** Authorize a reduced plan that drops C6 related-list summaries and C3 (owner display name); about 5 sessions. **C.** Authorize the frontend only and split C3 (a backend and OpenAPI change) into a separate decision. **D.** Wait until the P1 pull requests are accepted and merged. |
| Recommended | **D**, then **C**: let P1 settle, then start the frontend lanes and treat C3 separately because it changes an API contract and the directory visibility rule. |
| User experience | A or C delivers the compact record header, information panel, toolbar and sections in the approved mockup; B omits the owner line and the related-list summaries. |
| Architecture | C6 changes the shared renderer used by the designer preview, the edit page and version pages, so it needs the regression coverage in §7 (21 e2e specs). C3 adds fields to `RecordProjectionSummaryResponse` and regenerates OpenAPI and the TypeScript client. |
| Security | C3 must reveal an owner name only when the viewer may resolve that person or team through the existing directory rule; otherwise only the kind. The C10 non-disclosure table governs what the record page may show without an unlock. No assertion on authorization or data is weakened. |
| Dependencies | P1 acceptance and merge order (rebase once if P1 merges first); owner review of the toolbar table (plan §4) before work package P2-2; owner-side NVDA pass on the record page. |
| Effort | A: 6.5 sessions. B: about 5. C: about 5.5 frontend plus about 1 for C3. D: no cost, delays P2. |

## Registration and consistency

This document is registered with the Canadian spelling check and the specification manifest.
