# Consolidated requirements — Application-wide UI/UX Modernization

Status: **revision 4 (2026-12-11): owner-approved visual direction with refinements; OD-UX-1..6 resolved (section I); nothing implemented, P0 not authorized.** Sources: owner assignment of 2026-12-11, `01-ui-inventory.md` (Agent 2), `02-designer-record-assessment.md` (Agent 3), `05-shared-component-assessment.md` (Agent 2), lead verification of the backend findings (activity endpoint takes only `limit`; `AuditFieldChanges` is absent from `src/backend`; field keys are already auto-generated in `AddFieldDialog.tsx:64`).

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
| A9 | Every shared component ships light and dark themes, `en` and `fr` strings, honours `prefers-reduced-motion`, `prefers-contrast` and `forced-colors`, and renders under organization branding (validated primary pair, logo) with no component-local override; verified in the gallery for all three themes before adoption (owner refinement 1) | Frontend | packages/ui, design-tokens | M |
| A10 | One shared design system: no page-specific component implementation where a shared component exists or can be extended; exceptions require a documented deficiency the shared component cannot cover (owner refinements 1 and 7; §4Z) | — | every feature | M |

## B. Application shell, dashboard, navigation

| ID | Requirement | Class | Owner | Pri |
|---|---|---|---|---|
| B1 | Keep the seven navigation links, capability gating, overflow menu and logo slot; restyle only through tokens | Visual | app shell | M |
| B2 | Dashboard redesign in its original scope (owner-approved visual direction, revision 3): KPI strip instead of KPI cards; widgets as `Section`; chart table view behind a disclosure. All existing functionality, metrics, data, permissions, role variants and interactions preserved; built only from the shared components and tokens; the only new Dashboard functionality is the per-widget refresh control approved by OD-UX-7 (2026-12-12) | Visual + Frontend | dashboard | M |
| B3 | Notifications page and bell menu adopt `RowList`; unread count badge unchanged | Visual | app shell, notifications | S |
| B4 | Chart axis labels are placed under their own data points: the existing `Charts` shared axis/plot columns and `axisLabelIndices` behaviour are kept; the redesign may not replace the chart with a hand-laid bar row as mockup 01 revision 3 drew. Per-widget refresh controls are new functionality approved by OD-UX-7 (the pre-P1 Dashboard had none) | Visual | dashboard, packages/ui Charts | M |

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
| C10 | Non-disclosure: tab counts, "n of n fields shown", related-list summaries, document counts, integrity and protection indicators are computed only from the viewer's authorized projection, never from the form's full field set or the record's full document set. A partial-projection reader sees no total that implies hidden items; protection indicators name no hidden document. Rule table and negative tests per state (owner refinement 3) | Frontend (+ review of projection fields) | form-records | M |
| C11 | Record information collapsed by default; the disclosure state is remembered per user and browser (`localStorage` keyed by user id, the pattern the theme preference uses); no server preference, no API (owner refinement 3) | Frontend | form-records | M |
| C12 | Tabs: no visible scrollbar on desktop when the tab row fits; when it overflows (narrow screens, 400 % zoom, long French labels) the row scrolls with edge fades, arrow-key navigation (`tablist` pattern) and `scrollbar-width: thin`; never `overflow: hidden` that hides a tab (owner refinement 3) | Visual + Frontend | packages/ui Tabs | M |

## D. Activity Log

| ID | Requirement | Class | Owner | Pri |
|---|---|---|---|---|
| D1 | One `ActivityLog` component used by the record Activity tab and the organization Activity page (extra Record filter there) | Frontend | audit | M |
| D2 | Layout: filter row (search, date range, person, activity group, outcome), results sentence, day grouping, rows with time, icon, actor + plain-language sentence, sub-line, expand control | Visual + Frontend | audit | M |
| D3 | Views (`RECORD_VIEWED`) hidden by default with an "include views" link | Frontend first (window-local), reliable with D5 | audit | M |
| D4 | Group document upload stages (started, processed, ready) into one row by attachment id; version replacement as one row | Frontend | audit | M |
| D5 | Record activity endpoint gains cursor pagination, `pageSize` (25, 50, 100; max 100), and filters `from`, `to`, `actorUserId`, `category`, `outcome`, `includeViews`, mirroring the Audit Explorer's cursor contract; opaque cursors bound to the caller **and the filter set**, so filters are preserved across pages and a cursor cannot be replayed with different filters (PB-06; owner refinement 4) | API + Backend | audit | M |
| D6 | Metadata search over authorized event metadata (document name, field display names, actor) server-side; never over sensitive search terms or values | API + Backend | audit | S |
| D7 | `RECORD_UPDATED` events carry the changed field identities and display-name snapshots in `EventMetadataJson` at write time; the UI says "changed n fields: …" and names them where the viewer may see those fields. **Field values are never duplicated into event metadata**, for any classification (owner refinement 4) | Backend (additive metadata) | form-records writes, audit reads | M |
| D8 | On expand, before/after values are retrieved **on demand** from verified version history: the client reads the two accepted revisions (`GET …/versions/{contentRevision}`, existing, each an authorized projection) and compares them locally; shown only for fields the viewer may read in both revisions and after any required record unlock. Confidential and Restricted values are never shown in the Activity Log, even to a viewer who could open them in History: the row says "Changed" with a History link. No new API; a server-side diff read is a later optimization decision, not a prerequisite (OD-UX-2 approved) | Frontend (existing version-view API) | audit, form-records (History) | M |
| D9 | Trust note becomes a collapsed "About this log" disclosure: plain-language first paragraph, precise projection-vs-Authority-journal statement second, link to Security → Audit for auditors | Visual + Frontend | audit | M |
| D10 | Export log keeps the existing authorized audit export path | Frontend | audit, exports | C |
| D11 | Non-requirement: plaintext or decrypted Confidential or Restricted values never appear in the log, its export, its metadata or its on-demand comparisons; deferred security architecture decisions (M-2 and others) are untouched | — | — | M |
| D12 | Long text values: the inline comparison shows the first lines with an "Expand comparison" disclosure that opens the full before and after side by side (stacked below 768 px), changed passages marked by text and colour, never colour alone (owner refinement 4) | Frontend | audit | M |
| D13 | Evidence states are distinct in text and icon: **Unchanged** (both revisions readable, value equal), **Changed** (value differs, or protected so values withheld), **Evidence unavailable** (a prior revision cannot be retrieved: not retained, quarantined, or not readable by the viewer); unavailable is never rendered as unchanged (owner refinement 4) | Frontend | audit | M |
| D14 | Searches, filters, result counts, "include views" and exports of the Activity Log apply the same authorization as the rows: the server evaluates filters and counts over the viewer's authorized events only; a partial-projection reader never learns of events on fields or documents outside their scope through a count, a filter option or an export. Negative tests in P3 (owner refinement 4) | Backend + Frontend | audit, exports | M |

## E. Form Designer: sections

| ID | Requirement | Class | Owner | Pri |
|---|---|---|---|---|
| E1 | "Add section" menu: Standard, Documents, Related records; "New document collection" leaves the Add Field menu | Frontend | form-designer | M |
| E2 | Documents section recognisable on the canvas (kind chip, policy summary, "appears in the Documents tab"); created in one gesture (File field + `documentCollection`) | Frontend | form-designer | M |
| E3 | Section properties in the shared `SidePanel`: title, description, type-specific settings (uploads, document security via the existing DS-2b `DocumentSecuritySection`; repeat for standard; summary and bounds for related), Advanced (key, field, classification read-only), remove with confirmation | Frontend | form-designer | M |
| E4 | Option A first: a Documents section is a `LayoutSection` whose only element is the existing `documentCollection`; no layout key renamed; published forms untouched | Frontend | form-designer | M |
| E5 | Option B after A (OD-UX-3 approved): additive `sectionType` (omitted when standard) and `settings`, read as standard by older readers; backend reader deployed before any writer; fixtures for v1/v2/v3 layouts; validator rule "documents section contains only `documentCollection`"; unknown types fail on publish, tolerate on read. Scheduled as P6 once a specialized section (Thoughts) is designed; no Thoughts implementation in this program | API + Backend | form-definitions (layout), form-designer | S (separate authorization) |
| E6 | Extension point for future specialized sections (Thoughts) is the `sectionType` slot only; Thoughts is not designed or implemented | — | — | M |
| E8 | Minimize A→B rework: the designer resolves a section's kind through one `sectionKind(section)` resolver and a per-kind registry (canvas chip, panel settings, add-menu entry, validation hints). In option A the resolver derives the kind from shape (a section whose only element is `documentCollection` or `relatedFormList`); in option B it reads `sectionType` first and falls back to shape. A future kind (Thoughts) registers one entry; no page code branches on kind (owner refinement 5) | Frontend | form-designer | M |
| E9 | Section and field properties panel is collapsible (to a rail showing the selected item's name) and resizable between 20 rem and 50 % of the viewport, width remembered per user and browser; keyboard: a resize handle with arrow keys and `aria-valuenow` (owner refinement 5) | Frontend | packages/ui SidePanel, form-designer | S |
| E10 | The Documents section reuses the approved Documents section (PR #141) and the DS-2b `DocumentSecuritySection` without forking either; any change to those components is made in their owning feature and reviewed with the Documents backlog (#142–#144) (owner refinement 5) | — | form-designer, documents | M |
| E11 | Upload settings in the section panel (max files, max size, types) may not introduce limits stricter than the established large-file requirements (PB-09: 500 MB standard, 2 GB controlled uploads, two concurrent uploads per user, resumable chunks); the panel's default and ceiling come from the existing layout policy and organization limits, not from a new UI constant (owner refinement 5) | Frontend | form-designer, documents | M |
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
| F9 | Live-apply with undo and redo (OD-UX-5 approved): layout-draft properties (label, help, width, new row, control, required, validation, rules, visibility) apply on change through the existing `setLayoutTracked` path and are undoable (100 steps). Field catalogue properties that are server commands today (display name, description, lifecycle, concept, options, classification and protection) keep their explicit confirm and revision check and are **not** in the undo stack; the panel states this on those rows. Publication boundaries unchanged: nothing reaches a published version before Publish | Frontend | form-designer | M |
| F10 | Categories containing a validation error expand automatically when the error appears and when the field is selected; the category row shows an error count; the first invalid control receives focus from the error summary (owner refinement 6) | Frontend | form-designer | M |
| F11 | Unsaved changes are indicated in the designer header ("Unsaved changes" quiet text with a dot, `aria-live=polite`), in the document title (`•`) and by the existing confirm-on-leave; the panel shows a per-field pending state only while a server command is in flight (owner refinement 6) | Frontend | form-designer | M |
| F12 | Preserved unchanged: security, classification, encryption, declassification and Authority-backed protection workflows, their modals, step-up, reasons and approvals (owner refinement 6) | — | form-designer | M |

## G. Rest of the application (deficiency-driven; pages already meeting the standard are preserved)

| ID | Requirement | Class | Owner | Pri |
|---|---|---|---|---|
| G0 | Each candidate page is assessed against the standard before any change; only identified deficiencies are corrected. Pages that already match the references (the redesigned Dashboard and Countries) (Countries and the other BL-UX-02 catalogue sections, the Documents section from PR #141, Security Home, Audit Explorer where already aligned) are preserved. The assessment list is part of each phase PR | — | every feature | M |
| G1 | Organization Settings: sections that do not yet meet the standard adopt the Countries frame (header, filter row, `RowList`/`DataTable`, `Pager`); nested cards removed; side navigation unchanged | Visual + Frontend | organizations | M |
| G2 | Sharing: create/edit share in a `SidePanel` with Who/What/Review stepper; sharing list as `RowList`; revoke as destructive confirm | Frontend | sharing | S |
| G3 | Search and results: filter row + results list; advanced builder behind a disclosure; retained-field notice as info popover | Visual + Frontend | search | S |
| G4 | Import and Export Centres: wizard steps use `Stepper`, mapping tables use `DataTable`, status as badges, job progress through the existing jobs components | Visual | imports, exports, jobs | S |
| G5 | Platform Console: same header, tables, filters and status components; replace the 8 hard-coded hex colours. Deferred to P5 (OD-UX-9); a browser-based assessment precedes any change | Visual | platform-console | S |
| G6 | Authentication: sign-in page uses the frame (logo, one primary "Continue with your organization", help disclosure); no new flow. Deferred (OD-UX-10): the production OIDC sign-in is not in this build; tracked, not dropped | Visual | identity | S |
| G7 | Messages and notifications: `Toast` for post-action success; `StatusMessage` only for actionable states; banners removed where the state is not actionable | Frontend | every feature | S |
| G8 | Dialogues, menus, tables, contextual menus everywhere use the shared components (no page-local styling), checked by ESLint | Frontend | every feature | M |

## H. Preservation (non-negotiable)

Dashboard functionality, metrics, data, permissions, role variants and interactions (B2, B4; per-widget refresh is new, OD-UX-7); security guarantees, Authority enforcement, permissions, encryption and classification floors, document PIN protection, audit integrity, published forms and historical records, API contracts (only additive changes C3, D5–D7, E5; D8 uses the existing version view), organization configuration, localization, accessibility floors, the approved Documents upload experience, and all deferred security decisions. No Sealed documents, Thoughts, C19 or unrelated backlog work.

## I. Owner decisions (resolved 2026-12-11, revision 4)

| ID | Decision | Owner outcome | Applied as |
|---|---|---|---|
| OD-UX-1 | Visual direction of mockups 00–06 | **Approved**, with the refinements in sections 1–7 of the owner's review | A9, A10, B4, C10–C12, D12–D14, E8–E11, F9–F12; mockups 01, 02, 03, 05 updated |
| OD-UX-2 | Activity Log field-level evidence | **Approved**: field-level evidence with permission-controlled historical comparisons | D7 (names, never values), D8 now M (on demand from version history, client-side comparison), D11–D14 |
| OD-UX-3 | Sections | **Approved**: option A followed by B, subject to architectural extensibility and minimal rework | E4 (P4), E8 resolver and registry, E5 as P6 under separate authorization; Thoughts not implemented |
| OD-UX-4 | Owner display name on the record projection | **Approved**, subject to identity visibility permissions | C3: `ownerDisplayName` returned only when the viewer may resolve that person or team through the existing directory projection (the `DirectoryUserResponse` rule used by the people pickers); otherwise `ownerKind` only ("a person", "a team") |
| OD-UX-5 | Field properties editing model | **Approved**: live-apply with undo and redo within the unpublished draft | F9 (scope of the undo stack stated), F10, F11 |
| OD-UX-6 | Toast | **Approved**: standardized shared Toast | A4, G7; errors never toast |

### Owner decisions of 2026-12-12 (P1 round 2)

| ID | Decision | Owner outcome | Applied as |
|---|---|---|---|
| OD-UX-7 | Individual Dashboard widget refresh controls | **Approved as new functionality** (distinct from preserved functionality): refresh only the associated widget; preserve authorization and visibility boundaries; independent loading and error states; no duplicate requests; no full-page or full-Dashboard refresh; existing automatic refresh behaviour preserved; accessible names and keyboard interaction; consistent across role variants | B2, B4, H; tests that prohibited refresh controls updated; lane L7 (`ux/p1-dashboard`) |
| OD-UX-8 | Promotion of the Dashboard's local `KpiStrip` and chart-panel presentation to `packages/ui` | **Approved**: generic contracts, no business logic, API calls or authorization decisions; loading, empty and error states; responsive; light and dark; branding; `en`/`fr`; accessibility; gallery examples and tests; the existing `Charts` component is reused | A4 extension recorded in `docs/ui/UX_MODERNIZATION_P0_RECORD.md` |
| OD-UX-9 | G0 modernization approval | **Approved for P1**: Organization Overview, Retention, People, the Organization Settings pages with minor deficiencies, Forms catalogue and Data protection (identified deficiencies only). **Preserved**: Countries and Documents. **Deferred to P5**: Platform Console, Records list, Import Centre, Export interfaces, Jobs, Help, Security operations pages; the Platform Console, Audit Explorer and Security command timeline need browser-based assessments before modernization | G0, G1, A5, G5; lanes L6 (`ux/p1-org-settings`) and L8 (`ux/p1-g0-minor-pages`) |
| OD-UX-10 | G6 sign-in | **Deferred**: the placeholder authentication experience is not the production sign-in flow; G6 stays an explicitly tracked deferred requirement | G6 |
| OD-UX-11 | Toast adoption | **Authorized on a separate branch and draft PR**; implementation and automated verification proceed; the manual NVDA pass remains a mandatory acceptance and merge gate for the first production-facing adoption and is never claimed as passed | G7 |
| OD-UX-12 | Dashboard responsive refinements | **Approved**: correct the ragged KPI layout at 320 and 768 px; the strip adapts to each role's metric count; Welcome guide and Security summary sections reviewed for consistency, applying the open-section presentation only where ownership allows, otherwise documented and deferred | B2 |
| OD-UX-13 | P2 planning | **Authorized** (planning only; P2 implementation is not) | `09-p2-record-plan.md` |

## J. Scope changes introduced by the refinements (revision 4; none applied silently)

| Change | Was | Now | Effect |
|---|---|---|---|
| D8 before/after comparisons | S, possibly a new diff API | M, client-side comparison of two existing authorized version views | +1 session in P3; no API |
| D12 long-text comparison, D13 evidence states, D14 authorization parity for filters, counts and exports | not listed | M | +0.5 session P3 frontend; D14 adds server negative tests (+0.5) |
| C10 non-disclosure rule table, C11 remembered disclosure, C12 tab overflow | partly implicit | explicit M | +0.5 session P2 |
| E8 kind resolver and registry, E9 collapsible and resizable panel, E11 upload-limit floor | not listed | E8 and E11 M, E9 S | +1 session P4 |
| F10 error auto-expand, F11 unsaved indicator | not listed | M | +0.5 session P4 |
| A9 themes, preferences and branding on every component; A10 one design system | implicit | explicit M | +0.5 session P0 (gallery matrix: light, dark, forced colours, branded, fr) |
| B4 chart axis alignment | not listed | M (keep `Charts`) | none (mockup corrected) |
| E5 option B | C | S, P6, separate authorization | none now |

No new database table, migration, Authority command, permission or security change is introduced by the refinements. Backend work remains D5 (route parameters and cursor binding), D6 (optional), D7 (additive metadata), D14 (filter and count parity tests, possibly a count semantics change) and C3 (two optional projection fields with the visibility rule).
