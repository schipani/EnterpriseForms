# Consolidated requirements — Application-wide UI/UX Modernization

Status: **proposal for owner approval; nothing implemented.** Sources: owner assignment of 2026-12-11, `01-ui-inventory.md` (Agent 2), `02-designer-record-assessment.md` (Agent 3), `05-shared-component-assessment.md` (Agent 2), lead verification of the backend findings (activity endpoint takes only `limit`; `AuditFieldChanges` is absent from `src/backend`; field keys are already auto-generated in `AddFieldDialog.tsx:64`).

Each requirement carries: **Class** = Visual (CSS/markup only) · Frontend (component or state logic, no contract change) · API (additive contract change, OpenAPI regenerated) · Backend (handler, schema or DB change) · and the owning feature per ADR-ARCH-001. Priority: M = must for the modernization to count as done, S = should, C = could.

## A. Foundation (design system)

| ID | Requirement | Class | Owner | Pri |
|---|---|---|---|---|
| A1 | Add the tokens in `03-visual-design-standard.md` §2 to `design-tokens` and both Tailwind bridges; validate with `contrast.ts` in light and dark | Frontend | packages/design-tokens | M |
| A2 | Extend `PageHeader` with eyebrow/breadcrumb, icon, utility slot and overflow menu; adopt it on every page that has its own h1 today (8 patterns → 1, 13 Console pages included) | Frontend | packages/ui, every feature | M |
| A3 | Add `Section` (h2 + hairline, optional actions and summary) and restrict `Card` to `interactive` / `form` variants; migrate grouping-only `Card` uses (about 70 % of 242) | Frontend | packages/ui, every feature | M |
| A4 | Add `Toolbar`, `FilterBar`, `RowList`, `Pager` with page size, `LinkButton`, `SecurityBadge`, `Disclosure`, `InfoPopover`, `Skeleton`, `KeyValueList`, `EmptyState` (extend), `SidePanel`, `Toast`, `Stepper` | Frontend | packages/ui | M (SidePanel, Toast last: screen-reader testing) |
| A5 | Button hierarchy: one primary per view; `Link`+`Button` nesting removed (54 uses); icon-only utilities with accessible names; destructive items last in menus | Visual + Frontend | every feature | M |
| A6 | ESLint rules from standard §15; Vitest contrast tests; Playwright screenshot set at 320/768/1440 for the representative screens | Frontend | src/frontend | M |
| A7 | Gallery PG-069 shows every shared component in default, sample-branded and dark themes; remains internal/dev-only | Frontend | gallery | S |
| A8 | Move the 7 direct `lucide-react` imports in Documents into `actionIcons`/`fileTypeIcons` without changing the glyphs | Frontend | packages/ui, documents | S |

## B. Application shell and navigation (Dashboard excluded)

| ID | Requirement | Class | Owner | Pri |
|---|---|---|---|---|
| B1 | Keep the seven navigation links, capability gating, overflow menu and logo slot; restyle only through tokens | Visual | app shell | M |
| B2 | **Dashboard excluded** (owner decision 2026-12-11): no redesign or restructuring; layout, components, typography, spacing, widgets, interactions and functionality preserved. Shared component and token work must not alter its appearance or behaviour; any unavoidable change is identified in the phase PR and separately approved before implementation. Dashboard regression tests (screenshots 320/768/1440, light and dark; existing unit and Playwright tests) run every phase | — | dashboard (frozen) | M |
| B3 | Notifications page and bell menu adopt `RowList`; unread count badge unchanged | Visual | app shell, notifications | S |

## C. Record experience

| ID | Requirement | Class | Owner | Pri |
|---|---|---|---|---|
| C1 | Replace the Record Summary card with the compact header: breadcrumb, title + lifecycle badge once, meta line (reference + copy, form/version, quiet integrity, last change), "Record information" toggle | Frontend | form-records | M |
| C2 | Record information panel: owner, created, last changed, form and viewing layout (with the version-behaviour notice moved here), content revision, your access, integrity statement, protection summary. No value duplicated elsewhere on the page | Frontend | form-records | M |
| C3 | Owner display name on the record projection summary (`ownerDisplayName`, `ownerKind`), additive | API + Backend | form-records | S |
| C4 | Toolbar: one primary chosen from server state (Edit; Submit for a submittable draft; Unlock when PIN-locked), Share secondary (or Request access), Refresh icon, overflow menu with Record / Lifecycle / destructive groups; every item still gated by `permissions.*`, `allowedTransitions` and `contentEditable` | Frontend | form-records | M |
| C5 | Tabs with counts: Details, each related list, Documents, Sharing, Activity, History; hidden when not permitted (never disabled) | Frontend | form-records | M |
| C6 | Details rendered as open sections (h2 + hairline) on the four-column grid; encrypted values show lock, Reveal and classification badge; related lists show a two-item read-only summary with a link to their tab | Visual + Frontend | form-records, form-renderer | M |
| C7 | Documents tab keeps the approved Documents section unchanged (PR #141) apart from inheriting tokens | Visual | documents | M |
| C8 | 390 px: stacked title, full-width primary, icon-only Share, scrolling tabs, one column; no horizontal scroll at 320 px | Visual | form-records | M |
| C9 | Edit page gets the same header and toolbar (Save primary, Cancel secondary, unsaved-changes notice as `StatusMessage`) | Frontend | form-records | M |

## D. Activity Log

| ID | Requirement | Class | Owner | Pri |
|---|---|---|---|---|
| D1 | One `ActivityLog` component used by the record Activity tab and the organization Activity page (extra Record filter there) | Frontend | audit | M |
| D2 | Layout: filter row (search, date range, person, activity group, outcome), results sentence, day grouping, rows with time, icon, actor + plain-language sentence, sub-line, expand control | Visual + Frontend | audit | M |
| D3 | Views (`RECORD_VIEWED`) hidden by default with an "include views" link | Frontend first (window-local), reliable with D5 | audit | M |
| D4 | Group document upload stages (started, processed, ready) into one row by attachment id; version replacement as one row | Frontend | audit | M |
| D5 | Record activity endpoint gains cursor pagination, `pageSize` (25/50/100, max 100), and filters `from`, `to`, `actorUserId`, `category`, `outcome`, `includeViews`, mirroring the Audit Explorer's cursor contract; opaque permission-bound cursors (PB-06) | API + Backend | audit | M |
| D6 | Metadata search over authorized event metadata (document name, field display names, actor) server-side; never over sensitive search terms or values | API + Backend | audit | S |
| D7 | `RECORD_UPDATED` events carry the changed field identities and display-name snapshots (never values) in `EventMetadataJson` at write time; the UI says "changed 3 fields: …" | Backend (additive metadata) | form-records writes, audit reads | M |
| D8 | On expand, show before/after for Public and Internal fields by reading the verified diff between the two accepted content revisions (existing History/Compare evidence), only for complete-projection readers and after any required record unlock; Confidential/Restricted show "Changed" and a History link. Values are fetched on demand, never stored in the log | API (diff between two accepted revisions, if not already exposed) + Frontend | form-records (History) consumed by audit | S |
| D9 | Trust note becomes a collapsed "About this log" disclosure: plain-language first paragraph, precise projection-vs-Authority-journal statement second, link to Security → Audit for auditors | Visual + Frontend | audit | M |
| D10 | Export log keeps the existing authorized audit export path | Frontend | audit, exports | C |
| D11 | Non-requirement: plaintext Confidential or Restricted values never appear in the log, its export or its metadata; deferred security architecture decisions (M-2 and others) are untouched | — | — | M |

## E. Form Designer: sections

| ID | Requirement | Class | Owner | Pri |
|---|---|---|---|---|
| E1 | "Add section" menu: Standard, Documents, Related records; "New document collection" leaves the Add Field menu | Frontend | form-designer | M |
| E2 | Documents section recognisable on the canvas (kind chip, policy summary, "appears in the Documents tab"); created in one gesture (File field + `documentCollection`) | Frontend | form-designer | M |
| E3 | Section properties in the shared `SidePanel`: title, description, type-specific settings (uploads, document security via the existing DS-2b `DocumentSecuritySection`; repeat for standard; summary and bounds for related), Advanced (key, field, classification read-only), remove with confirmation | Frontend | form-designer | M |
| E4 | Option A first: a Documents section is a `LayoutSection` whose only element is the existing `documentCollection`; no layout key renamed; published forms untouched | Frontend | form-designer | M |
| E5 | Option B later, if the owner wants an explicit type: additive `sectionType` (omitted when standard) and `settings`, read as standard by older readers; backend reader deployed before any writer; fixtures for v1/v2/v3 layouts; validator rule "documents section contains only `documentCollection`"; unknown types fail on publish, tolerate on read | API + Backend | form-definitions (layout), form-designer | C (owner decision OD-UX-3) |
| E6 | Extension point for future specialized sections (Thoughts) is the `sectionType` slot only; Thoughts is not designed or implemented | — | — | M |
| E7 | Designer header: Publish primary, Save draft secondary, Preview/undo/redo utilities, save state as quiet text; preview width segmented control in the toolbar; "Add Row/Add Column" move into the section's own controls | Frontend | form-designer | M |

## F. Form Designer: field creation and maintenance

| ID | Requirement | Class | Owner | Pri |
|---|---|---|---|---|
| F1 | One contextual field panel (`SidePanel`) for create and maintain; categories General, Appearance, Validation, Rules, Security, Advanced with closed-row summaries; replaces Add Field dialogue, quick inspector and the duplicated Configure/Edit tabs | Frontend | form-designer | M |
| F2 | Create mode: display name, type picker, dropdown choices when relevant, security status line, Create; everything else after creation | Frontend | form-designer | M |
| F3 | Key generation: fold diacritics (NFD), fallback `field_n`, local collision suffix `_2`, derived from the source-language name; "Edit key" reveals the input; server pattern, uniqueness and immutability unchanged | Frontend | form-designer | M |
| F4 | Immutable properties (type, key, group membership, field id) shown read-only with lock icon and one `aria-describedby` sentence; strengthen-only properties say so in one line | Frontend | form-designer | M |
| F5 | Security category keeps `defaultClassification`, `resolveEncryption`, organization floors and the Authority-backed protection workflows (modal, unchanged); search impact behind an info popover | Frontend | form-designer | M |
| F6 | Modals remain for: protection workflows needing reason/step-up/approval, publish review, destructive confirmations | — | form-designer | M |
| F7 | Catalogue Edit dialogue reduced to catalogue name/description, lifecycle, concept (no duplicate validation/security tabs) | Frontend | form-designer | S |
| F8 | Panel is a bottom sheet below 900 px; Esc closes; focus returns to the tile; keyboard model surfaced (help popover on the canvas) | Frontend | form-designer | M |

## G. Rest of the application (deficiency-driven; pages already meeting the standard are preserved)

| ID | Requirement | Class | Owner | Pri |
|---|---|---|---|---|
| G0 | Each candidate page is assessed against the standard before any change; only identified deficiencies are corrected. Pages that already match the Dashboard and Countries references (Countries and the other BL-UX-02 catalogue sections, the Documents section from PR #141, Security Home, Audit Explorer where already aligned) are preserved. The assessment list is part of each phase PR | — | every feature | M |
| G1 | Organization Settings: sections that do not yet meet the standard adopt the Countries frame (header, filter row, `RowList`/`DataTable`, `Pager`); nested cards removed; side navigation unchanged | Visual + Frontend | organizations | M |
| G2 | Sharing: create/edit share in a `SidePanel` with Who/What/Review stepper; sharing list as `RowList`; revoke as destructive confirm | Frontend | sharing | S |
| G3 | Search and results: filter row + results list; advanced builder behind a disclosure; retained-field notice as info popover | Visual + Frontend | search | S |
| G4 | Import and Export Centres: wizard steps use `Stepper`, mapping tables use `DataTable`, status as badges, job progress through the existing jobs components | Visual | imports, exports, jobs | S |
| G5 | Platform Console: same header, tables, filters and status components; replace the 8 hard-coded hex colours | Visual | platform-console | S |
| G6 | Authentication: sign-in page uses the frame (logo, one primary "Continue with your organization", help disclosure); no new flow | Visual | identity | S |
| G7 | Messages and notifications: `Toast` for post-action success; `StatusMessage` only for actionable states; banners removed where the state is not actionable | Frontend | every feature | S |
| G8 | Dialogues, menus, tables, contextual menus everywhere use the shared components (no page-local styling), checked by ESLint | Frontend | every feature | M |

## H. Preservation (non-negotiable)

The Dashboard in its entirety (B2); security guarantees, Authority enforcement, permissions, encryption and classification floors, document PIN protection, audit integrity, published forms and historical records, API contracts (only additive changes C3, D5–D8, E5), organization configuration, localization, accessibility floors, the approved Documents upload experience, and all deferred security decisions. No Sealed documents, Thoughts, C19 or unrelated backlog work.

## I. Owner decisions requested

| ID | Decision | Recommendation |
|---|---|---|
| OD-UX-1 | Approve mockups 00–06 as the visual direction (with any refinements) | Approve |
| OD-UX-2 | Activity Log before/after values for Public/Internal fields (D8) in scope, or field names only (D7) | D7 in phase 3; D8 in phase 4 after the History diff API is confirmed |
| OD-UX-3 | Sections: option A only, or A then B (explicit `sectionType`) | A in phase 4; B as a follow-on decision once Thoughts is designed |
| OD-UX-4 | Owner display name on the record projection (C3) | Yes, additive |
| OD-UX-5 | Keep Apply/Cancel edit sessions for field properties, or live-apply with undo | Live-apply with undo (today's inspector model) |
| OD-UX-6 | Toast component for post-action success | Yes, errors never toast |
