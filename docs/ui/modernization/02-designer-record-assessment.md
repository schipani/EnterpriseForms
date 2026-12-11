# 02 - Record experience and Form Designer assessment

Status: analysis for the "Application-wide UI/UX Modernization" proposal (Agent 3). No source file was changed. Paths are relative to the repository root; `FE` = `src/frontend/apps/web/src/features`, `BE` = `src/backend`.

Guardrails respected: no deferred security architecture is reopened; no plaintext Confidential or Restricted value is proposed for any activity log; Authority enforcement, permissions, encryption, document PIN protection, audit integrity, published forms and historical records are unchanged. Everything below is presentation, composition or an additive projection.

Method: static reading of the code and contracts named in each table. Nothing was run. Where something could not be confirmed it is marked **Unverified**.

---

## Part 1 - Record experience

### 1.1 Current record page structure (`FE/form-records/pages/RecordPage.tsx`, 322 lines)

| Order | Element | Evidence | Notes |
|---|---|---|---|
| 1 | `PageHeader`: title (`FormName`), lead "Record" or "Related (child) record", action cluster | RecordPage.tsx:93-130 | The lead is a generic noun, not the reference |
| 2 | Transient notices: saved, lifecycle done, locked (Submitted/Archived) | :132-152 | Each a full `StatusMessage` with a Dismiss button |
| 3 | **Record Summary** card | :153, :245-290 | See 1.1.1 |
| 4 | Layout error banner (rare) | :154-159 | |
| 5 | `Tabs`: Details, Related records (conditional), Documents (conditional), Sharing and access, Activity and History (full readers only) | :160-240; list built at :80 | Tab state is in the URL (`?tab=`), :81-82 |
| 6 | Details tab: language selector plus read-only `FormRenderer`; related lists and document collections show as `SectionPointer` rows that jump to their tab | :168-205, :292-314 | Document and related content is **not** shown where the designer placed it |

#### 1.1.1 "Record Summary" container (RecordPage.tsx:245-290)

| Item | Where shown | Duplicated elsewhere? |
|---|---|---|
| Integrity badge ("Integrity: Verified") | badge row :268 | No. Anything other than Verified renders `danger` |
| Revision badge | :269 | History tab shows "Version N" for the same number (`FE/form-records/components/RecordHistory.tsx:54`) |
| Layout badge ("Layout vN (created with vM)") | :270 via `layoutBadgeText` (`FE/form-records/components/VersionLayoutNotice.tsx:18-22`) | Hybrid banner repeats the numbers (:36-41) |
| Status badge (Draft/Submitted/Archived) | :271 | **Repeated** as the "Status" row (:282) and in the locked banner (RecordPage.tsx:146-152) |
| Partial-view badge | :272 | Repeated by the "Your access" row (:285; text `form-records/i18n/en.ts:148-151`) |
| Passphrase and unlock badges (`RecordChallengeStatus`) | :274; `FE/sharing/components/RecordChallengeGate.tsx:81-102` | Own query |
| `ViewLayoutNotice` (Hybrid, or no edit layout) | :276-278 | Only when relevant |
| Description list: Reference (with Copy), Status, Created (by/time), Last changed, Your access | :279-287 | Status duplicated; "Your access" duplicates whether Edit is shown |

Permanently displayed explanatory text on the page proper: the "Your access" sentence and the locked-record banner. The trust explanation is on the Activity tab (1.4).

Reference and ID: the short reference (`summary.recordReference`) appears only in the description list with a `CopyReference` button (`FE/form-records/components/CopyReference.tsx:8-40`; clipboard write with a select-text fallback and a 4 s "copied" state). The raw GUID appears only in the URL. The **owner is not shown anywhere on the record page**; only the creator is. Ownership is reachable via the Sharing tab and the transfer page (`FE/sharing/components/RecordAccessPanel.tsx:115-117`).

#### 1.1.2 Action toolbar as built (RecordPage.tsx:96-129)

| Action | Variant | Condition (how the UI learns it) | Evidence |
|---|---|---|---|
| Parent record (child records only) | `ghost` | `data.parentFormRecordId` | :98-102 |
| Refresh | `secondary`, busy state | always | :103-105 |
| Submit | `primary` | `lifecycle.allowedTransitions` contains `Submit` | `FE/form-records/components/LifecycleActions.tsx:60`, filter :76 |
| Reopen | `secondary`, reason required | `AllowedTransitions` | LifecycleActions.tsx:61 |
| Archive | `secondary`, reason optional | `AllowedTransitions` | :62 |
| Unarchive | `primary` | `AllowedTransitions` | :63 |
| Edit | default (primary) with icon | `permissions.canEdit && lifecycle.contentEditable !== false` | RecordPage.tsx:107-110 |
| Edit shared fields | default (primary) | partial projection, `canEditSharedFields`, editable | :111-115 |
| Export this record | `secondary` | capability `records.discover` plus an organization id | :118-122 |
| Request more access | `secondary` | `!permissions.canManageAccess` | :123-127 |

Observations: up to seven buttons in one wrapping row; Submit or Unarchive and Edit can all be primary at once (two competing primaries on a Draft). Every transition opens a confirmation `Dialog` (LifecycleActions.tsx:86-150), which is correct and must stay. Hiding a button is documented as a convenience, never the control (LifecycleActions.tsx:10-13).

### 1.2 Data the compact header needs, and where it already comes from

All of it is already in `RecordProjectionResponse` (`BE/EnterpriseForms.Contracts/Features/StageBContracts.cs:307-326`) and `FormRecordResponse` (`StageAContracts.cs:46-58`), consumed through `@enterpriseforms/api-client`. A compact header is a **rendering change**, with one exception (owner).

| Header datum | Source field | Note |
|---|---|---|
| Title | `formDefinitionName` / `FormName` (RecordPage.tsx:94) | Localized form name |
| Reference | `summary.recordReference` (`RecordProjectionSummaryResponse`) | Allow-listed metadata |
| Status | `lifecycle.status` (fallback `record.recordStatus`) | From the Authority-verified signed header |
| Integrity | `record.integrityStatus` | |
| Last modified | `summary.modifiedOn` | Documented as **unverified business metadata** (contract comment); keep that wording in the expanded panel |
| Created by / on | `summary.createdOn`, `createdByDisplayName`, `createdByCurrentUser` | Creator is from the signed header |
| Form version | `layoutVersion.versionNumber`, `createdFormVersionNumber`, `versionBehavior`, `editLayoutVersionNumber` | Via `layoutBadgeText` |
| Revision | `record.contentRevision` | |
| Passphrase protection | separate query (`RecordChallengeStatus`) | Keep independent |
| Your access | `permissions.*`, `sharedFieldAccess` | |
| **Owner** | **Not in the projection** | Needs an additive `ownerDisplayName` on `RecordProjectionSummaryResponse` (API change, Authority-resolved), or stays in the expanded panel via the existing sharing query. Never infer from `createdBy`: ownership can be transferred |

### 1.3 Proposed header, information panel, tabs and toolbar

#### 1.3.1 Compact integrated header (replaces the Record Summary card and the lead line)

```
< My records
Accused                                              [ Edit ]  [ Submit ]  [ ... ]
AC-2041 [copy]   Draft   Verified   Updated 2 Dec 2026, 14:05        [ Record information v ]
```

| Region | Content | Rule |
|---|---|---|
| Title row | Form name as the page heading; reference chip with a copy icon button right after it | The reference becomes the page identity (replaces the generic "Record" lead) |
| Status strip | Status, integrity, passphrase or unlock badge (only when protected), "Partial view" (only when partial), last modified | Badges appear only when they carry information; a non-verified integrity state stays `danger` and is never hidden |
| Info toggle | "Record information" disclosure button with `aria-expanded` | Opens 1.3.2 |
| Banners | Locked, Hybrid layout notice, saved and lifecycle confirmations | One live region; success messages dismiss themselves; locked and layout banners stay inline under the strip |

#### 1.3.2 Expandable "Record information" panel (collapsed by default)

Two-column list: Reference, Status, Created (by/when), Last changed (labelled as record metadata, not independently verified), Owner (see 1.2), Form and version (with "created with" note), Revision, Your access (existing sentences), Integrity detail. Relocated out of the always-visible area: revision badge, layout badge, your-access, the duplicate status row. No datum is deleted.

#### 1.3.3 Tabs

| Change | Detail |
|---|---|
| Keep tab set and URL state | `?tab=` routing and the conditional list (RecordPage.tsx:80-82) are correct and tested |
| Combine Activity and History | Two tabs for two different evidence sources (1.4). Present them as one "Activity and history" tab with a two-option switch (Activity, Versions); tab count falls from up to six to five. Keep `tab=history` deep links working |
| Counts on tab labels | Documents (n) from `documents.length`. Related records needs an extra query (`ChildRecordList`); do not add one just for a badge |
| `SectionPointer` rows | Keep (accessible, tested, RecordPage.tsx:292-314); add the count to each and make the whole row the target. No behaviour change |

#### 1.3.4 Redesigned toolbar

| Tier | Actions | Treatment |
|---|---|---|
| Primary (exactly one filled button at a time) | Edit on an editable Draft; Submit when it is the main next step; Unarchive on an archived record | If both Edit and Submit are allowed, Edit is primary and Submit is secondary (Submit is a deliberate, confirmed step) |
| Secondary, one click away | The allowed forward transition (Submit or Reopen), Export this record, Request more access (only when applicable) | At most three `secondary` buttons. Request more access stays visible because the person has no other route to it |
| Utility | Refresh; Parent record | `ghost` icon button with tooltip and accessible name (`formRecords.view.refreshLabel` already exists); Parent record as a breadcrumb link |
| Overflow (`OverflowMenu`, already exported by `src/frontend/packages/ui/src/index.ts:17`) | Archive, Reopen, Compare versions, Copy link | Menu items opening the same dialogues |
| Destructive | Archive (confirmed, reversible) | Never primary; last in the overflow with danger styling and the existing confirmation. No hard delete exists on this page and none is proposed |

Availability stays server-driven: `permissions.canEdit`, `canEditSharedFields`, `canManageAccess`, `lifecycle.allowedTransitions` (names `Submit`, `Reopen`, `Archive`, `Unarchive`), `lifecycle.contentEditable`, and the `records.discover` capability. The toolbar hides an action only when those say so and never infers eligibility. **Frontend only**, apart from the optional owner field.

### 1.4 Activity Log

#### 1.4.1 What exists

| Layer | Finding | Evidence |
|---|---|---|
| UI | "Activity" tab renders `RecordActivity`: a permanent info `StatusMessage` titled "Trust note", a Refresh button, then `ActivityTimeline` | `FE/audit/components/RecordActivity.tsx:12-41`; mounted at RecordPage.tsx:235 inside a `Card` titled "Activity log" |
| Row | Time, action name, outcome badge, evidence text (`eventDescription`), "by actor" | `FE/audit/components/ActivityTimeline.tsx:14-31` |
| API | `GET /api/v1/form-records/{id}/activity?limit=` (feature owner `Audit`, though the file sits in the Dashboard folder) | `BE/EnterpriseForms.Api/Features/Dashboard/DashboardEndpoints.cs:58-62` |
| Handler | Authority `Read` check, then one query newest first; `limit` clamped 1-500, endpoint default 100; the frontend sends no limit, so it always gets 100 | `BE/EnterpriseForms.Application/Features/Audit/GetRecordActivityHandler.cs:17-34`; `BE/EnterpriseForms.Infrastructure/Persistence/BusinessStore.cs:538-539`; RecordActivity.tsx:12 |
| Response | `AuditEventResponse(AuditEventId, EventOccurredOn, EventCategory, EventAction, EventOutcome, ActorUserId, ActorDisplayName, EventDescription, CorrelationIdentifier, FileAttachmentId, TargetEntityId, SharedEdit)` plus `TrustNote`/`TrustNoteCode` | `StageBContracts.cs:516-520` |

#### 1.4.2 Direct answers

| Question | Answer |
|---|---|
| Server-side pagination (cursor, page size)? | **No** on the record endpoint: only `limit` (max 500). A record with more than 100 events silently shows the newest 100 with no "load more". The organization Audit Explorer **does** have opaque cursors and page size (`AuditExplorerCursor.cs`; `AuditExplorerPageResponse.NextCursor`, `AuditExplorerContracts.cs:34`) |
| Filters (date range, actor, action or category, outcome)? | **None** on the record endpoint. The Explorer supports `from`, `to`, `actorUserId`, `action`, `category`, `outcome`, `entityType`, `entityId` (`AuditExplorerEndpoints.cs:22`), and its query record also takes `FormRecordId` and `CorrelationId` (`AuditExplorerHandlers.cs:15`), but it is gated by organization audit access (`IAuditAccessAuthority`), a different permission from the record owner's Read. Do not reuse it for record owners without a decision |
| Search? | None |
| What does "Record updated" carry? | Action `RECORD_UPDATED`, label "Record edited" ("A new accepted content revision of the record was committed", `BE/EnterpriseForms.Application/Features/Audit/AuditEventCatalog.cs:480`), actor, time, outcome, and the boolean `SharedEdit`. **No field list and no before/after** |
| Does `AuditFieldChanges` exist? | **Not in the backend.** It is specified in CLAUDE.md section 4D and in requirement 41 of `docs/testing/CLAUDE_MD_S11_REQUIREMENTS_REGISTER.csv`, but no entity, table or endpoint exists. A search of `src/backend` for field-change types finds only the restore-preview types (`RestoreFieldChangeResponse`, `StageBContracts.cs:432`; `RestorePlanner.cs`). The only extensible carrier today is `AuditEvent.EventMetadataJson` (Domain `AuditEvent.cs:301`) |
| Historical value evidence that does exist | (a) Authority version history: `GET /form-records/{id}/versions` and `/versions/{n}` (`BE/EnterpriseForms.Api/Features/FormRecords` endpoints, lines :68-76), listed by `RecordHistory.tsx:19-26`. (b) Side-by-side compare of two verified version projections, field by field, with an `encrypted` flag per side, matched by stable identity (`RecordComparePage.tsx:27-33`; `compareModel.ts:1-40`). (c) Restore preview with per-field current and restored values (`RestoreFieldChangeResponse`). All require full-record read plus any record challenge |
| Under which permission could previous or new values be shown? | Only to a complete reader (Authority `Read`, `isCompleteProjection`) after any challenge, which is exactly the gate on (a) to (c). For the Activity Log the proposal is stricter: **changed field names only, never values**. Before/after of `Public` and `Internal` fields stays in the existing Compare page (the client already has `fieldClassification`). Confidential and Restricted values are never added to a log or audit payload |
| Noise | `RECORD_VIEWED` is written on every projection read (`GetFormRecordHandler.cs:22`, :71), so the newest-100 window fills with page loads. Document uploads emit several rows per file (`DOCUMENT_UPLOAD_STARTED`, `DOCUMENT_PROCESSED`, `DOCUMENT_READY`; Domain `AuditEvent.cs:59-62`) |
| Technical events that could be grouped | The audit catalogue has **no** staged, committed or manifest-accepted events; those phases live in the Authority journal and are not in this timeline. Groupable today: document lifecycle by `FileAttachmentId`; protection-migration events; challenge enable, rotate, unlock; share grant and revoke. Every row has `CorrelationIdentifier`; whether upload events share one id is **Unverified**, so `FileAttachmentId` is the dependable key |

#### 1.4.3 Presenting the trust explanation contextually

Today the note is a permanent information banner above every timeline (RecordActivity.tsx:32-34). Its text (`packages/i18n/src/catalogs/presentation/en.ts:182`, French at :178) cites an ADR number, "Authorization Authority journal" and "command ids", which is developer vocabulary for a record owner.

Proposal: keep the exact distinction and move it to where it matters.

| Place | Content |
|---|---|
| Collapsed "About this log" disclosure beside Refresh (`aria-expanded` button) | Plain-language first paragraph: "This list is a convenience view built from the application's own records and can lag or be incomplete. The accepted versions of the record, confirmed by the independent Authorization Authority, are under Versions." Keep the existing statement (code `RECORD_ACTIVITY_LOCAL_PROJECTION`) as the second, technical paragraph. Never delete the technical text and never describe the log as the trusted evidence |
| Inline qualifier where it is true | On version rows, reuse the history wording for provenance (`actionSource`: Authority-recorded intent, or "from the activity log"; `FE/form-records/components/historyModel.ts:25-39`) |
| Empty and error states | Keep the info message for 403 and 404 (RecordActivity.tsx:16-26) |

Visual and copy only; the stable code is unchanged. Needs fr-CA text (rule C-229).

#### 1.4.4 Activity Log improvements, classified

| # | Improvement | Class | Owning feature |
|---|---|---|---|
| A1 | Trust note into an "About this log" disclosure; plainer lead sentence (en and fr) | Visual only | Audit (UI) |
| A2 | Hide `RECORD_VIEWED` by default behind an "Include views" toggle (client side over the loaded window) | Frontend only (the window is still the newest 100, so it can hide events a person wants; see A6) | Audit |
| A3 | Group by day; collapse document lifecycle rows per `FileAttachmentId` into one expandable "Document uploaded and ready" row | Frontend only | Audit |
| A4 | Readable row wording from catalogue labels (existing `AuditActionName`, `AuditEvidenceText`), relative times | Frontend only | Audit |
| A5 | "Show more" by growing `limit` from 100 to 500 | Frontend only (not a real page; capped) | Audit |
| A6 | Cursor pagination and server filters (date range, actor, category, outcome, exclude views) on the record endpoint, reusing the Explorer cursor and filter concepts but with record-Read authorization | API change | Audit |
| A7 | Bounded free-text search over description and action label | API change | Audit |
| A8 | "Changed: first name, phone" on `RECORD_UPDATED`: field names or labels only, no values, omitted for fields the viewer cannot read | Backend change (write path and projection; no DB schema change, uses `EventMetadataJson`; a full `AuditFieldChanges` table would be a larger backend+DB change and is not proposed here) | Audit projection, written from the `FormRecords` commit path through `AuditRecorder` |
| A9 | Link each "Record edited" row to its version | API change (events carry no `contentRevision` today; the versions list does). A time-matching heuristic would mismatch and is not recommended | Audit and FormRecords |
| A10 | Before/after values in the log | **Not proposed**; they stay in Compare, full readers only | FormRecords |

---

## Part 2 - Form Designer

### 2.1 Where field properties live today (four surfaces)

| Surface | File | What it is |
|---|---|---|
| Add field and Add document collection dialogue | `FE/form-designer/components/AddFieldDialog.tsx` (182 lines) | Creates the stable field identity |
| Quick inspector (right pane): label, type (read-only), help text, placeholder, "Configure field" button | `FE/form-designer/components/DesignerInspector.tsx:300-372` | Applies live to the draft layout |
| Configure Field modal: vertical tabs Validation, Rules, Dropdown, Placement, Security, Search, Advanced; local draft with Apply and Cancel | `FieldConfigModal.tsx:1-87` hosting `FieldProperties` (`DesignerInspector.tsx:413-549`) | Layout-version presentation |
| Edit field (catalogue) dialogue: tabs General, Validation, Rules, Security and encryption, Advanced | `EditFieldDialog.tsx:145-151` | Catalogue name and description, plus a second copy of validation, security and advanced |

The same property is reachable in up to three places: Required and length limits (`EditFieldDialog.tsx:86-122` and `DesignerInspector.tsx:430-461`), and field id, key, revision and lifecycle (`EditFieldDialog.tsx:132-142` and `DesignerInspector.tsx:526-545`). The duplicated surfaces are the dominant usability problem.

### 2.2 Add Field dialogue inventory (`AddFieldDialog.tsx`, in rendered order)

| # | Control | Category | Required at creation | Immutable after creation | Evidence |
|---|---|---|---|---|---|
| 0 | Group note (only for a multiple-entries section) | Advanced | n/a | The field's group membership is permanent (the text says so) | :136; `designer.addField.groupNote` (designer.en.ts:242) |
| 1 | Display name (max 200) | General | Yes | No (renamable through Edit) | :137; server `FormDesignerHandlers.cs:324` |
| 2 | Field key (auto-filled, editable) | Advanced | Yes (auto) | **Yes**: `FIELD_KEY_IMMUTABLE` | :138; `FormDesignerHandlers.cs:489` |
| 3 | Storage type `Select` (String, Integer, Decimal, Date, DateTime, Guid, Boolean, Dropdown single, Dropdown multiple, File), or read-only "File" for documents | General | Yes | **Yes** (data type immutable; dropdown selection mode is part of it) | :139-143 |
| 4 | Description (max 1000) | General | No | No | :144 |
| 5 | Dropdown only: single or multiple sentence | General | n/a | n/a | :147 |
| 6 | Dropdown only: choices source `Select` (own list, or shared list) | General | Yes for dropdowns | A shared list is copied at creation; later syncs are explicit (designer.en.ts:263) | :148-156 |
| 7 | Dropdown only: shared-list `Select` or options `TextArea` (one per line) | General | At least one option | Option keys stable, labels editable later (designer.en.ts:265) | :157-170 |
| 8 | Security: Classification `Select` (Public, Internal, Confidential, Restricted) | Security | Yes (default by type) | Can be strengthened later; weakening only through the governed declassify workflow. String and File default to Confidential | `FieldSecuritySection.tsx:63-87`, `defaultClassification` :28; later workflows `CurrentProtectionSection` :377-546 |
| 9 | Security: encryption badge and optional "encrypt" checkbox (hidden when mandatory or File) | Security | Derived from organization policy (`resolveEncryption`) | Strengthen-only; never downgraded by republishing | :47-61, :72-75 |
| 10 | Security: search-impact paragraph, organization-policy paragraph, "reading policy", not-allowed warning, "strengthen later" paragraph | Security | n/a | n/a | :76-87 |
| - | Validation, appearance, rules | not offered at creation | n/a | n/a | Set later in the inspector and modal |

Measured size: the base dialogue has **4 inputs plus the security fieldset, about 6 controls** (name, key, type, description, classification, and the encryption checkbox when shown). A dropdown adds **3 controls**. Permanent help text is about **5 to 6 paragraphs** at base (dialogue description designer.en.ts:239 or :240, key help :245, classification help, search impact inspector.en.ts:176 or :177, policy line, "strengthen later" :196) and **7 to 8** for a dropdown. The dialogue is likely taller than a 320 px viewport at 200% zoom; this is inferred from the control count and is **Unverified** visually.

Create is enabled only when (:117) the key is valid, the name is non-empty, a dropdown has options or an enabled list, and the security resolution allows it.

### 2.3 Field-key rules and generation

| Aspect | Current behaviour | Evidence |
|---|---|---|
| Pattern | `^[a-z][a-z0-9_]{0,63}$` | Client `AddFieldDialog.tsx:14`; server `FormDesignerHandlers.cs:324` (`KeyPattern`), `CreateFormDefinitionHandler.cs:18-19` |
| Uniqueness | Unique per form; `409 FIELD_KEY_EXISTS` ("re-add the existing field instead of creating a new one") | `FormDesignerHandlers.cs:349`, :387 |
| Immutability | `FIELD_KEY_IMMUTABLE` (422) on any change | :489 |
| Generation | **Already auto-generated** from the display name by `toKey`, with a manual override (`keyTouched`, `effectiveKey`) | `AddFieldDialog.tsx:64-71`, :84, :108, :138 |

Weaknesses of the generator: it lowercases and replaces everything outside `a-z0-9` with `_`, so "Prenom" with an accent (Prénom) becomes `pr_nom`, and a name with no ASCII letters becomes empty and blocks creation. A collision is detected only when the server returns 409.

Proposal (frontend only; server rule and error codes unchanged):

1. Fold diacritics first (NFD, strip combining marks): Prénom gives `prenom`.
2. Fallback when nothing survives: `field`, numbered.
3. Collision handling against the catalogue already loaded on the designer page: suffix `_2`, `_3`. Show a muted "Key: `prenom`" line with an "Edit key" link; the input appears only after the link is used. Keep the 64-character cap and the letter-first rule.
4. For forms with `en` and `fr` display names, derive the key from the source-language name only. The French name is a translation of the label, not the identity (consistent with C-229, which keeps technical identifiers unchanged).
5. Replace the key help paragraph with one line: "Permanent after creation." The relationship dialogue already previews a derived key (`DesignerPage.tsx:1255`, `designer.relationships.keyHelp`); reuse that pattern.

### 2.4 Proposed unified contextual properties panel

Goal: create and maintain a field in one place, with progressive disclosure, replacing the Add dialogue, the duplicated Configure-modal and Edit-dialogue tabs for day-to-day work.

#### 2.4.1 Structure (right-hand panel on desktop, bottom sheet on narrow screens)

| Category | Default state | Contents | Editable after creation |
|---|---|---|---|
| General | Open | Display name, type (chosen at creation, then a read-only chip), description, help text, placeholder, Required | All except type |
| Appearance | Open (one row) | Width 1-4, control, start on new row, read-only, show in form | Yes (draft layout) |
| Validation | Collapsed with summary ("Max 100 characters") | Min and max length or value, date range, file count, size and types | Yes |
| Rules | Collapsed with summary ("1 condition") | Visibility, requiredness, dependent dropdown filter | Yes |
| Security | One status line ("Confidential, encrypted"); detail on demand | Classification, encryption, document security levels, strengthen and declassify workflows (unchanged Authority-backed components) | Strengthen only; weakening only through the existing governed workflows |
| Advanced | Closed | Field key (read-only), field id, revision, lifecycle, concept mapping, search approval | Read-only except lifecycle and concept mapping (existing sections) |

**Create mode** shows only Display name, Type and (dropdowns) choices, a one-line Security summary and "Create field". Description, validation and the rest are available afterwards in the same panel. That takes creation from about 6 controls and 6 paragraphs to 2 to 4 controls and at most one help line. Secure defaults are unchanged and still applied (`defaultClassification`, `resolveEncryption`): free-text and File fields stay Confidential and encrypted unless organization policy allows otherwise, shown as a visible status the person can open, not hidden.

**Immutable versus editable**: immutable properties (type, key, group membership, field id) get a lock icon, a read-only look and one tooltip or `aria-describedby` sentence, instead of a paragraph each. Strengthen-only properties show "can be raised, not lowered here".

**What must stay in a modal**: (1) Authority-backed protection workflows that need a reason, step-up or approval reference (`FieldSecuritySection.tsx:377-546`); (2) publish with change reason and the publish review (`DesignerPage.tsx:1215-1218`); (3) destructive confirmations such as `RemoveSectionDialog`; (4) optionally the Apply/Cancel edit session of `FieldConfigModal`, if the owner wants Cancel semantics for bulk edits. Everything else can be inline.

#### 2.4.2 Frontend versus API

| Item | Class |
|---|---|
| Single panel composed from `QuickFieldProperties`, the `FieldProperties` tabs and `CurrentProtectionSection` | Frontend only |
| Create mode with minimum controls | Frontend only (`AddFieldDefinitionRequest` already carries optional description and options, `AddFieldDialog.tsx:130`) |
| Trimming the duplicate tabs of `EditFieldDialog` (keep catalogue name and description, lifecycle, concept) | Frontend only |
| Summaries and persisted panel state | Frontend only |

No API change is required for the panel; catalogue-name edits keep using the existing endpoint (`catalogChanged`, `EditFieldDialog.tsx:64`).

### 2.5 Sections, documents and the section architecture

#### 2.5.1 Model today

| Aspect | Current implementation | Evidence |
|---|---|---|
| Layout versions | Reader accepts `layoutSchemaVersion` 1, 2, 3; writer uses 3 | `BE/EnterpriseForms.Application/Features/FormDefinitions/Layout/FormLayout.cs:26`, reader check :221-226 |
| Section | `LayoutSection(SectionKey, Title, GridColumns, Elements, Description?, Repeat?, Translations?)`; `gridColumns` must be 4; at most 50 sections and 250 elements each; duplicate `sectionKey` rejected | FormLayout.cs:41, :239-299 |
| Element kinds | `field`, `relatedFormList` (v2), `documentCollection`; unknown kind is `ELEMENT_KIND_UNKNOWN` | FormLayout.cs:99-103, parse switch :482-516 |
| Document element | `kind: documentCollection`, `control: fileUpload`, upload policy `{allowMultiple, maxFiles, maxFileSizeBytes, allowedContentTypes}`, optional `documentSecurity` (permitted, minimum, default levels), plus protection. **One File field per element**; "single document" versus "collection" is the `allowMultiple` flag | FormLayout.cs:120-128, :497-502 |
| Repeating group | A section may carry `Repeat` (stable `groupDefinitionId`, entry bounds) | FormLayout.cs:41, :520-548 |
| Designer vocabulary | Toolbar: "Add Field" menu (New field, New document collection, Place existing), "Add Section", "Add Row", "Add Column"; the C1 rebuild comments call sections "rows" | `DesignerPage.tsx:650-682`; `DesignerInspector.tsx:592-631` |
| Validation | Field placed once, relationship placed once, control matches data type | FormLayout.cs:277-282; `FormDesignerHandlers.cs:1666` |
| Record side | Document collections are **taken out of Details** and shown in the Documents tab; the grid shows a pointer row | RecordPage.tsx:190-203, :231; component `FE/documents/components/DocumentCollection.tsx:63-297` |

Dependencies of Documents: the `DocumentCollection` component (upload manager from `useRuntime().uploads`, the PB-07 queue, `PinCommandDialog`, `UnlockDocumentDialog`, `UploadSecurityDialog`, `DocumentSecurityDialog`, version history) and the Documents backend feature (scan, encryption, Authority integrity). The layout supplies only policy and security levels. It does not own any of that behaviour and must not. A published form stores the element, its upload policy and its `documentSecurity` in the immutable version JSON, so none of those keys may change.

#### 2.5.2 Findings

1. "Add a section" and "Add a field" are separate buttons, but a document collection is created from the **Add Field menu** and shown as a pointer in a grid cell, so nothing in the designer reads as a documents section.
2. A designer learns where documents appear on the record (a separate tab) only by previewing.
3. There is no section type. The reader does not reject unknown section properties (nothing in FormLayout.cs:243-300 does), but it **drops them on re-serialization** because the record has no slot for them. An older server receiving a layout with a new section property would silently strip it. This drives the rollout order in 2.5.4.

#### 2.5.3 Proposed section architecture

| Shared section property | Today | Note |
|---|---|---|
| Key (stable), title, description, translations | Yes (`LayoutSection`) | |
| Position | Array order | Move up and down exist (`DesignerInspector.tsx:611-614`) |
| Visibility | Element-level rules only | Section-level rules are a future option |
| Permissions | None at section level | Field and document share scope and projection apply. A section never carries its own authorization; keep it that way |
| Published configuration | Immutable in the version JSON | |
| Type | Implicit "standard" | Explicit type proposed below |
| Type-specific settings | `repeat` for standard | A `settings` bag per type |

| Type | Purpose | Backed today by | Notes |
|---|---|---|---|
| Standard | Four-column field grid, optionally repeating | `LayoutSection` with `field` elements | Unchanged |
| Documents | Upload area, list, PIN-protected documents, versions for one File field | One `documentCollection` element in the section | Presentation of the existing element |
| Related records | A related-form list | `relatedFormList` element | Can use the same "Add section" gesture |
| Extension point | Future specialised types (a Thoughts section is anticipated by the lead; **not designed here**) | n/a | Unknown types must degrade safely: render as a standard section or hide, never break the form |

Designer UX distinction:

| Gesture | Result |
|---|---|
| **Add section** (one menu: Standard, Documents, Related records) | Creates a titled container. For Documents it creates the File field and the `documentCollection` in one step, with title, description, limits and security levels in the section panel |
| **Add field** (inside a standard section only) | Creates a field. "New document collection" is moved out of the Add Field menu into Add section, so documents are never mistaken for an ordinary field |
| Documents section panel | Title, description, max files, size, types, allow multiple, security levels (existing `DocumentSecuritySection`), and the line "Appears on the record in the Documents tab" |

#### 2.5.4 Migration options

| Option | What changes | Schema bump | Compatibility reader | Backend validator | Verdict |
|---|---|---|---|---|---|
| **A. Presentation only**: a Documents section is a standard section holding exactly one `documentCollection` element, created by one gesture and recognized in the designer by that shape | Frontend only | None | None | None | **Recommended first step.** No risk to published forms. Detection rule: the section's only element is a document collection |
| **B. Additive `sectionType` (default `standard`, omitted when standard so existing layouts serialize byte-for-byte) plus `settings`** | Reader, writer, validator, renderer, designer | **Not required** if treated as additive to v3, following the precedents `optionDependency` (C14b) and `documentSecurity` ("optional, additive; omitted when absent", FormLayout.cs:122-127). An explicit v4 is the alternative if a reviewer prefers a signal | Yes: v1 to v3 read as `standard` | Yes: a `documents` section may contain only `documentCollection` elements (new reason code); `settings` size and keys validated; decide unknown-type behaviour (fail on publish, tolerant on read) | Do after A is accepted. Deploy the backend reader first (older servers strip the property). Add compatibility tests with published v1, v2 and v3 fixtures |
| C. New element or section kind replacing `documentCollection` | Everything | Yes | Yes | Yes | **Not recommended**: no capability gain, high migration risk |

Constraints for every option: do not rename `documentCollection`, `fileUpload`, `documentSecurity` or any upload-policy key; keep one File field per element; keep classification and encryption outside the layout's control (the layout only restates protection); never edit a published version in place.

Answer to the lead's question: **a Documents section can be a presentation of the existing File field plus `documentCollection` control with no schema change (option A).** An explicit type (option B) needs a reader, writer and validator change but, by the repository's own additive precedent, not necessarily a schema version bump.

### 2.6 Usability findings, ranked

| Rank | Finding | Evidence | Severity |
|---|---|---|---|
| 1 | The same field properties are editable in up to three places; it is unclear which is authoritative | 2.1 | High |
| 2 | The Add field dialogue is long, with permanent security prose before the first save | 2.2 | High |
| 3 | Documents are created from the Add Field menu, are not recognisable as a section, and where they appear on the record is learned only by previewing | DesignerPage.tsx:656-669; RecordPage.tsx:190-203 | High |
| 4 | Field key is a required input in the creation flow although it is derived; non-ASCII names give empty or odd keys | AddFieldDialog.tsx:64-71, :138 | Medium |
| 5 | Four "Add" buttons of equal weight (Add Field, Add Section, Add Row, Add Column), all secondary with the same icon, beside undo, redo, preview, save and publish | DesignerPage.tsx:650-704 | Medium |
| 6 | "Section" and "row" both appear; "Add Row" inside a section versus "Add Section" | DesignerPage.tsx:674-682; DesignerInspector.tsx:152-207 | Medium |
| 7 | Publish is `secondary` and disabled until saved; the reason is only a `title` attribute (not a dependable accessible or touch cue) | DesignerPage.tsx:698-704 | Medium |
| 8 | Canvas keyboard support exists (tile `onKeyDown`, a slider role for resize, `aria-label`s; `packages/form-designer/src/DesignerCanvas.tsx:503`, :683-714) but the keyboard model is not surfaced in the UI. Not exercised in a running session: **Unverified** | | Medium |
| 9 | Disabled "Add Row" explains itself only through a `title` tooltip | DesignerPage.tsx:677 | Low to Medium |
| 10 | The Edit dialogue "Rules" tab is a redirect message, an effectively empty tab | EditFieldDialog.tsx:124-128 | Low |
| 11 | The Edit dialogue "Advanced" tab repeats ids and revisions that the inspector also shows | EditFieldDialog.tsx:132-142 | Low |

Strengths to keep: vertical tabs with an error dot (EditFieldDialog.tsx:36-46), Apply and Cancel draft semantics (FieldConfigModal.tsx), undo and redo, the `announce` live region (DesignerPage.tsx:479), immutability messaging, secure creation defaults.

---

## Part 3 - Classification of every proposed change

Size: S (under 1 day), M (1 to 3 days), L (over 3 days). Risk: Low (presentational), Medium (shared composition or many tests), High (contracts, audit integrity or published data).

| ID | Change | Area | Class | Owning feature | Risk | Size |
|---|---|---|---|---|---|---|
| R1 | Compact record header (title, reference chip, status strip) | Record | Visual only | FormRecords | Low | M |
| R2 | Collapsible "Record information" panel; relocate revision, layout, your-access, duplicate status | Record | Visual only | FormRecords | Low | S |
| R3 | One-primary toolbar tiers; Refresh and Parent as utility; Archive and Reopen into `OverflowMenu` | Record | Frontend only (availability still from `allowedTransitions` and `permissions`) | FormRecords | Medium (existing tests reference these buttons, for example `RecordPage.c14.test.tsx`) | M |
| R4 | Owner shown in header or panel | Record | API change (additive `ownerDisplayName` on `RecordProjectionSummaryResponse`, Authority-resolved) | FormRecords with Sharing read model | Medium | M |
| R5 | Counts on Documents tab (and Related only if already known) | Record | Frontend only | FormRecords | Low | S |
| R6 | Combine Activity and Versions under one tab with a switch; keep `?tab=history` | Record | Frontend only | FormRecords, Audit | Low | S |
| A1 | "About this log" disclosure for the trust note | Activity | Visual only | Audit | Low | S |
| A2 | "Include views" toggle, views hidden by default | Activity | Frontend only | Audit | Low | S |
| A3 | Day grouping and document-lifecycle grouping by `FileAttachmentId` | Activity | Frontend only | Audit | Low | M |
| A4 | Readable row wording and relative times | Activity | Frontend only | Audit | Low | S |
| A5 | "Show more" up to 500 | Activity | Frontend only | Audit | Low | S |
| A6 | Cursor pagination and server filters on the record activity endpoint | Activity | API change | Audit | Medium | L |
| A7 | Search in record activity | Activity | API change | Audit | Medium | M |
| A8 | Changed field names on `RECORD_UPDATED` (names only, redacted by read permission, never values) | Activity | Backend change (write path and projection; no DB schema change) | Audit with the FormRecords commit path | High (audit integrity, redaction, Confidential-field tests) | L |
| A9 | Link each edit event to its version | Activity | API change (revision on event) | Audit, FormRecords | Medium | M |
| A10 | Before/after values in the log | Activity | **Not proposed** (stays in Compare) | - | - | - |
| D1 | Field-key generator: fold diacritics, fallback, collision suffix, collapsed override | Designer | Frontend only | FormDesigner | Low | S |
| D2 | Create mode with minimum controls and a Security summary line | Designer | Frontend only | FormDesigner | Medium (secure defaults must stay and be tested) | M |
| D3 | Unified contextual properties panel; trim duplicate tabs of Configure modal and `EditFieldDialog` | Designer | Frontend only | FormDesigner | Medium (large test surface: `inspectorText.fr.test.tsx`, `designerText.fr.test.tsx`, `c16Designer.test.tsx`) | L |
| D4 | Immutable-property treatment (lock icon, one-line explanation) | Designer | Visual only | FormDesigner | Low | S |
| D5 | Move "New document collection" into an "Add section" menu with section types | Designer | Frontend only | FormDesigner | Medium | M |
| D6 | Documents section as a presentation of one `documentCollection` element (option A) | Designer, Record | Frontend only, no schema change | FormDesigner, Documents | Low | M |
| D7 | Explicit `sectionType` and `settings` (option B) | Layout | Backend change (reader, writer, validator) plus renderer and designer; no DB column (layout is JSONB) | FormDefinitions, FormDesigner | High (published-form compatibility, older-server stripping) | L |
| D8 | Toolbar hierarchy: group the Add actions, promote Save and Publish, visible reason for disabled Add Row | Designer | Visual only | FormDesigner | Low | S |
| D9 | Surface the keyboard model (shortcut help) | Designer | Frontend only | FormDesigner | Low | S |
| D10 | Consistent "section" and "row" vocabulary (en and fr-CA catalogue text only; keys unchanged) | Designer | Visual only (copy) | FormDesigner | Low | S |

Suggested order: R1, R2, A1, A2, D1, D4, D8 first (low risk, visible). Then R3, R6, D2, D5, D6. Hold A6 to A9 and D7 for owner decisions because they add contracts.

Cross-cutting requirements for every item: ship `en` and `fr` catalogue text together with identical keys (CLAUDE.md C-229); reuse `packages/ui` components and the `OverflowMenu` and `RowActions` primitives (section 4Z); inspect in the running application at 320, 768 and 1440 px and at 200% and 400% zoom before declaring UI work done; keep axe and keyboard tests green.
