# Implementation-readiness report — revision 4 (2026-12-11)

Status: **proposal approved in visual direction; implementation not authorized.** Nothing in the application, its migrations or `CLAUDE.md` has been changed. This report answers the owner's revision 4 review: resolved decisions, remaining blockers, scope changes, revised estimates, concurrent development and the recommended P0 plan. Details live in `04-requirements.md` (sections I and J), `07-implementation-plan.md` (§5, §7–9) and the updated mockups 01, 02, 03 and 05.

## 1. Resolved owner decisions

| ID | Outcome | Where applied |
|---|---|---|
| OD-UX-1 | Visual direction approved with refinements 1–7 | A9–A10, B4, C10–C12, D12–D14, E8–E11, F9–F12; mockups 01, 02, 03, 05; gallery |
| OD-UX-2 | Field-level evidence with permission-controlled historical comparisons | D7 (names, never values), D8 (on demand from the existing per-revision version view, client-side comparison, now M), D11–D14 |
| OD-UX-3 | Option A then B, subject to extensibility and minimal rework | E4 in P4; E8 kind resolver and registry; E5 (option B) as P6 under separate authorization; Thoughts not implemented |
| OD-UX-4 | Owner-name projection, subject to identity visibility permissions | C3 with the existing directory visibility rule; otherwise owner kind only |
| OD-UX-5 | Live-apply with undo and redo within the unpublished draft | F9 (undo covers layout-draft properties; catalogue and security commands keep explicit confirm), F10, F11 |
| OD-UX-6 | Standardized shared Toast | A4, G7; errors never toast |

## 2. Refinements that add API, backend, schema, security or migration requirements

Checked against the code on main `f3b48712`:

| Refinement | Finding | Requirement class |
|---|---|---|
| Before/after values on demand from verified version history | `GET /api/v1/form-records/{id}/versions/{contentRevision}` already returns an authorized projection per accepted revision; two reads and a client-side comparison suffice | Frontend only (D8). No new API |
| Page sizes 25/50/100, filters preserved during pagination | The record activity route takes only `limit` today | API + Backend (D5): parameters and a cursor bound to caller and filter set; no schema change |
| Actual changed field names | `RECORD_UPDATED` metadata does not carry field identities | Backend (D7): additive JSONB metadata at write time, names only; no table or migration |
| Equivalent authorization for searches, filters, counts and exports | Must be verified on the activity handler; counts may need scoping | Backend (D14): negative tests, possibly open-ended counts; no schema change |
| Owner name subject to identity visibility | `DirectoryUserResponse` is the existing gate | API + Backend (C3): two optional projection fields and a visibility check; no schema change |
| Remembered Record information disclosure | `localStorage` pattern exists (theme preference) | Frontend only (C11); no user-preference API |
| Chart axis alignment | `Charts.tsx` already aligns labels to plot columns; the mockup was wrong | None (B4 keeps `Charts`; mockup corrected) |
| Upload settings not stricter than large-file requirements | Designer default is 50 MB for a document collection; ceiling comes from policy | Frontend (E11): no new limit constant; no backend change |
| Collapsible/resizable panel, error auto-expand, unsaved indicator, undo/redo | Undo stack (`setLayoutTracked`, 100 steps) exists | Frontend only (E9, F10, F11, F9) |
| Light/dark, en/fr, accessibility preferences, branding on all components | Theme and branding infrastructure exists | Frontend (A9): gallery matrix |

No new database table, migration, Authority command, permission key or security control is required by the refinements. No deferred security decision (M-2 and others) is reopened.

## 3. Remaining blockers

| # | Blocker | Blocks | Owner action |
|---|---|---|---|
| B1 | Explicit authorization to start P0 | everything | authorize or defer |
| B2 | Dependency bumps on `main` (zod 4 #18/#19, React Query #24, tooling #145, .NET 11 SDK #53, Node 25 #51): a major bump merged mid-lane forces rebases across `form-renderer` and `form-designer` | P0 branch point | decide which to merge before P0 and hold the rest until P5 |
| B3 | Manual NVDA pass for `SidePanel` and `Toast` (VoiceOver when hardware is available) | P0 exit, P2 close | owner-side screen-reader session, or accept the AI/axe evidence as interim with the manual pass as a P2 condition |
| B4 | DS-2a integration PR #139 (draft, M-2 open) owns the offboarding console pages in `SecurityOperations`/`Organizations` | L5 scope for those pages only | leave those pages out of G1/G5 until #139 lands |
| B5 | Decision on the stray root files `C10ShareExpiryRestoreTests.cs` and `C10ShareNaturalExpiryTests.cs` | none (hygiene) | delete or file |

Not blockers, verified in P3 before exposure: the activity handler's permission scoping (D14) and the version view's classification gating after unlock (D8).

## 4. Changes to implementation scope (none silent)

Section J of `04-requirements.md` lists each change with its effect. Summary: D8 moves from S to M with no API; D12–D14, C10–C12, E8–E11 and F9–F12 are new explicit requirements; A9–A10 make the theme, preference, localization and branding matrix a P0 deliverable; B4 corrects the chart; E5 (option B) moves from C to S as P6 under separate authorization. Out of scope remains unchanged: Sealed documents, Thoughts, C19, M-2 and other deferred security decisions, any change to security, Authority, permissions, encryption, PIN protection, audit integrity, published forms or historical records. Documents backlog items #147 and #148 are absorbed by sections E and F and should be closed as superseded when P4 is authorized.

## 5. Revised estimates (sessions: best / expected / worst)

| Phase | Revision 3 | Revision 4 | Reason |
|---|---|---|---|
| P0 Foundation | 2 / 3 / 5 | 2 / 3.5 / 5 | A9 matrix, Tabs overflow, SidePanel resize |
| P1 Frame adoption and Dashboard | 3 / 5 / 8 | 3 / 5 / 8 | unchanged (B4 is a kept behaviour) |
| P2 Record experience | 2 / 3 / 5 | 2 / 3.5 / 5 | C10 rule table and negatives, C11, C12 |
| P3 Activity Log | 2 / 3 / 5 | 2 / 4 / 6 | D8 comparison, D12/D13 states, D14 parity tests |
| P4 Designer | 3 / 5 / 8 | 3 / 6 / 9 | E8 registry, E9 panel, F10/F11 |
| P5 Remaining surfaces | 2 / 3 / 5 | 2 / 3 / 5 | unchanged |
| **Total P0–P5** | **14 / 22 / 36** | **14 / 25 / 40** | +3 expected sessions from the refinements |
| P6 option B (separate) | 1 / 2 / 3 | 1 / 2 / 3 | unchanged |

Calendar: sequential about six weeks expected (four best, ten worst); with two lanes after P0 about four and a half weeks of wall time. Agent model: Fable lead plus at most two Sonnet agents, never more than two lanes at once, focused Stage B classes only.

## 6. Concurrent development opportunities

After P0 merges, lanes run on separate branches from the P0 head, each as its own PR series (`07-implementation-plan.md` §7):

| Pairing | Lanes | Why they do not collide |
|---|---|---|
| 1 | L5 Admin pages + L7 Dashboard | `organizations`/`imports`/`exports`/`identity`/Console vs `dashboard`; no contracts |
| 2 | L1 Record frame + L3 Designer sections | `form-records`/`form-renderer` vs `form-designer`; only C3 touches a contract |
| 3 | L2 Activity Log + L4 Field panel | `audit` plus two small backend handlers vs `form-designer` inspector (after L3's panel host merges) |
| 4 | L6 Sharing panel + P5 cleanup | `sharing` vs repository-wide lint removal |

Rules: one lane per feature folder; backend/API changes (D5, D7, D14, C3) land first in their lane so the generated client is stable; the lead integrates each merge with the PB-14 screenshot set and the Dashboard functional tests; rebase before merge; never a full Stage B run without release authorization.

## 7. Dependencies and conflicts with active work packages

`07-implementation-plan.md` §8 has the full table. In short: DS-2b (#140) and the Documents redesign (#141) are on main and are consumed, not forked (E10); DS-2a (#139) keeps the offboarding console out of L5 until it lands; BL-SEC-HDR-01 means no inline styles in new components; BL-LANG-02 means plain `en`/`fr` keys only; BL-MSG-01 and BL-SEC-UNLOCK-01 are documentation-only and unaffected; C19 and Sealed stay out of scope; the open Dependabot major bumps are the one scheduling decision needed before P0.

## 8. Recommended P0 execution plan

Branch `ux/p0-foundation` from `main`; lead plus one Sonnet agent; six steps (`07-implementation-plan.md` §9): tokens and contrast tests → group A components (lists, filters, pager, badges, disclosures, Tabs overflow) → group B components (PageHeader extension, SidePanel with collapse and resize, Toast queue, Stepper, OverflowMenu) with the NVDA pass → gallery matrix (light, dark, forced colours, branded, en/fr, reduced motion) → ESLint rules in warn mode and icon moves → PR with inventory, screenshots and logs. No application page changes in P0. Exit gate: every component in the gallery matrix, contrast and axe green, lint rules on, owner review of the gallery in the dev stack. Then pairing 1 (L5 + L7).
