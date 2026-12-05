# BL-MSG-01 — Secure Messaging and Real-Time Notifications: investigation and architecture proposal

**Status (2026-12-05), revision 3: proposal only, with MSG-0 technical feasibility results, a shared-platform dependency analysis and refined decisions.** Investigation and architecture design only. **Nothing is implemented, no migration, Authority state, notification behaviour, presence behaviour or Azure resource is changed, and full messaging implementation is not authorized.** The MSG-0 experiments (§34, §37) ran only in disposable synthetic containers outside every application branch. The owner's 2026-12-05 direction (OD-MSG-1, -2, -3, -4, -12, -15, -23, -24; investigate -11) is used **only to refine design and feasibility**; it is **not formal approval of the complete architecture**, OD-MSG-6, -14 and -25 and all other unresolved decisions remain open (§24).

Revision 3 adds: MSG-0 findings and measurements (§34), a governance dual-approval design (§32), a ciphertext durability and disaster-recovery design (§33), a shared-platform dependency analysis (§35), an updated cryptographic review (§36), reproduction instructions (§37), a revised decision register (§24), revised work packages and estimates (§21) and an updated threat model (§29). Revision 2 incorporated three concurrent, fresh-context AI reviews (47 findings, §28); revision 3 adds a fourth round of three (cryptography and integrity B2-01…B2-18, distributed-systems experiments, platform analysis). **AI review is not human certification and is not independent human security assurance**; findings needing a human specialist are listed in §36.6. §23 was done by the author in the same session.

Baseline: `main` `6a1eb88a`. Sibling assignments that run in parallel and are **not** modified here: BL-DOCSEC-01 (PR #128,
`BL_DOCSEC_01_DOCUMENT_SECURITY_LEVELS_PROPOSAL.md`) and BL-LANG-02 (`BL_LANG_02_REGIONAL_LANGUAGE_VARIANTS_PROPOSAL.md`).

Owner reference mock (supplied with the assignment): `docs/architecture/images/bl-msg-01-owner-reference-mock.png`. §19 maps it to the
design and lists the wording and accessibility points it raises.

Normative inputs read: CLAUDE.md §4B, §4C, §4D, §4H, §4M–§4R, §4T, §4U, §4W (PB-07), §4X (PB-08, PB-09, PB-10), §4Y (PB-11, PB-13, PB-14),
§4Z; ADR-PB-004, ADR-PB-007 (with Amendment A1), `PHASE_C11_WP0_NOTIFICATIONS_ACCESS_REQUESTS_PROPOSAL.md`, `PHASE_C8_STATUS.md` §16,
`docs/security/E3_ENVELOPE_V2_KEY_HIERARCHY_DESIGN.md`, `trust_authority/spicedb.schema.zed`, the BL-DOCSEC-01 and BL-LANG-02 proposals (read only).

---

## 0. Summary and recommendation

| Question | Finding |
|---|---|
| Does messaging already exist? | **No.** There is no conversation, message, chat, push channel or real-time transport anywhere in the repository, specifications, issues or git history. |
| What did the owner remember? | **Presence** (implemented, C8 §16) and the **notification inbox** (implemented, C11). Neither carries person-to-person content. §1 reconciles the recalled "Away after 5 minutes, Offline after 10" with what is implemented. |
| Reusable | Presence store and rules; C11 notification store, writer, endpoints and badge; Envelope v2 and `IEncryptionKeyProvider`; Authority commands, SpiceDB projection, session validation, journal and fail-closed gates; worker lease pattern; request coordinator; shared UI; retention, legal-hold and offboarding engines. |
| New | A `Messaging` feature; a `conversation` Authority resource with membership commands and a **message leaf registry**; one new Envelope v2 payload kind; a hint-only real-time channel (an amendment to ADR-PB-007 is required); a minimal colleague lookup. |
| Recommended security model | **Application-encrypted, Authority-authorized, Confidential by default.** Not end-to-end encrypted, and never described as such. End-to-end encryption stays with deferred research issue #46 (not authorized). |
| Recommended real-time approach | **Self-hosted ASP.NET Core SignalR in the business API, WebSockets only, carrying hints only** (a per-user stream sequence number, never a body, name or title), with a **PostgreSQL `LISTEN/NOTIFY` hint bus** across replicas and **no mandatory Azure managed service**. Azure SignalR Service and Redis are optional adapters. Durable state is the source of truth; losing the channel loses nothing. SSE is the documented alternative (§10). |
| Integrity against a hostile BusinessDb | **Authority-allocated, gap-free message sequence and a chained leaf registry with externally anchored head checkpoints** (full envelope digest, Authority-derived sender, epoch, authoritative time), so the business database cannot forge, delete, reorder, move or roll back messages without detection. No HSM call per message. **Not approved** (OD-MSG-6); it departs from the per-row HMAC rule and needs conditions and an owner exception (§9.5). |
| Proposed order | **MSG-0 feasibility is done at the database level (§34)**; its closing items (§34.6), the E3 amendment and the OD-MSG-25 decision precede MSG-1; then MSG-1 … MSG-6 (§21), with the shared-platform items of §35 in parallel. Attachments (MSG-5) are gated on BL-DOCSEC-01 decisions. Revised estimate 120 / 183 / 291 agent-hours for the core, 142 / 221 / 355 with the two conditional packages (§21). |
| What MSG-0 showed | The proposed lock protocol **works**: p95 29–36 ms under heavy organization-lock contention, 0 deadlocks, 0 gaps, 0 revocation violations (with a `FOR SHARE` binding read). The **limit is the organization-wide projection gate**, not locking: at 2.4 security commands per second chat is refused 56–80 % of the time (§34.3 item 5, OD-MSG-25). |

Decisions that drive the rest (revision 3; **none is formally approved**, §24): owner direction was given for OD-MSG-1 (application-level encryption), OD-MSG-2 and -3 (history and removal), OD-MSG-4 (self-hosted SignalR preferred, Azure SignalR Service and Redis optional), OD-MSG-12 (Available while active, Away after 5 minutes, Offline after 10 minutes of inactivity, connection represented separately), OD-MSG-15 (attachments dependent on BL-DOCSEC-01), OD-MSG-23 (ciphertext recoverability and coordinated backup) and OD-MSG-24 (no cryptographic non-repudiation claim); OD-MSG-11 (governance access) has a preferred direction to investigate; **OD-MSG-6 (Authority leaf registry replacing per-row HMAC), OD-MSG-14 (cross-organization messaging, the "approved in principle" label of revision 2 is withdrawn) and OD-MSG-25 (availability coupling) remain open**, with all others.

**Largest changes in revision 3:** measured corrections to the lock, restore and bus rules (§34.3); the gate-coupling finding and OD-MSG-25; forward-only KEK rotation, `EPOCH_CLOSED` and chained voids (§36); governance (§32), recovery (§33) and platform (§35) designs; a register with exact wording for all 25 decisions (§24).

**Largest changes in revision 2:** the Authority derives the sender (it was a parameter); a stated lock protocol and a measurement spike for the sequence commit;
no-re-seal idempotency and an abort fence; chained leaves with voiding and anchored checkpoints; an explicit E3 amendment for the epoch construction; a
self-hosted default for real-time with a connect ticket, a non-touching session peek and a PostgreSQL bus; independent presence signals; a governance option
matrix; and an unresolved-risk list (§28.6).

---

## 1. Backlog reconciliation

### 1.1 Search performed

- GitHub issues (all states, 5 exist): #43 deployment/tenant isolation, #44 licensing analytics, #45 platform billing, **#46 browser-to-service
  application-layer encryption and end-to-end key architecture (deferred research)**, **#47 large-file uploads with Secure/Protected/Sealed modes**
  (now re-scoped as BL-DOCSEC-01, PR #128).
- `docs/`, `CLAUDE.md`, `CLAUDE-DESIGN.MD`, `form_model/`, `security_hardening/`: terms *secure messaging, direct message, instant messaging, chat,
  messaging, real-time, SignalR, WebSocket, EventSource, server-sent, conversation* (excluding error-message and validation-message uses).
- Source (`src/**/*.cs|ts|tsx`): *SignalR, WebSocket, EventSource, ServerSent, conversation*.
- Git history (`git log --all -i --grep=presence|messag|chat`) and remote branches (*msg|messag|chat*).
- `BL-MSG` identifier: unused anywhere.

### 1.2 Result

| Item | Reference | Covers |
|---|---|---|
| Presence | `docs/PHASE_C8_STATUS.md` §16 (2026-10-31); `Application/Features/Identity/Presence/PresenceHandlers.cs`; migration `20261031030700_UserProfilesAndPresence`; `user_presences`; endpoints `POST /api/v1/presence/heartbeat`, `GET /api/v1/presence` | Implemented, informational only. Shown in People, team rosters, the team add-member picker and the record-share recipient picker. |
| Notifications and task inbox | `PHASE_C11_WP0_NOTIFICATIONS_ACCESS_REQUESTS_PROPOSAL.md` §3.2–§3.3, §4; `Domain/Features/Notifications/UserNotification.cs`; `NotificationWriter`; `NotificationEndpoints` (`/api/v1/me/notifications`); shell badge in `AppShellLayout.tsx` | Implemented (C11, PR #91; formal acceptance pending). System events only. |
| Browser-to-service encryption and E2EE | Issue #46 | Deferred research, **not approved**; explicitly "not genuine end-to-end encryption" if the service can decrypt. |
| Sealed files | Issue #47 → `BL_DOCSEC_01_…_PROPOSAL.md` (PR #128) | Document security levels; a pending architectural dependency of MSG-5. |
| "Unread", "real-time", "immediate" | `docs/testing/C19_DEFERRED_VERIFICATION_REGISTER.md` (C19-V-12 "real-time unlock expiry") | Unrelated: a test clock, not a push channel. |
| Direct or group messaging, conversation history, secure document sharing through messages, instant notification | none | **Not specified anywhere.** |

**Conclusion.** No existing identifier covers the requirement. Propose **BL-MSG-01 — Secure Messaging and Real-Time Notifications**, to be reconciled
before Phase C19 (the roadmap row is added in this PR). It does not duplicate presence or the notification inbox; it reuses both.

### 1.3 The recalled presence timings

| Source | Away | Offline |
|---|---|---|
| **Implemented** (`PresenceRules`, C8 §16.3) | no interaction for more than **5 minutes**, heartbeat live | no heartbeat for **150 s** (closed browser, network loss, sign-out). The tab also stops beating after **30 minutes** without interaction, so an idle but open tab becomes Offline about 32 minutes after the last interaction. |
| **Recalled by the owner** | 5 minutes of inactivity | 10 minutes of inactivity, or no active connections |
| **Recommended** (§13.1) | keep 5 minutes | keep 150 s on lost connection; decide OD-MSG-12 on the idle-Offline threshold (32 minutes today versus 10) |

The recalled 5-minute Away rule matches the implementation. The 10-minute Offline rule does not exist; today an idle person stays Away for roughly 27 minutes.

---

## 2. Current implementation assessment

Legend: **Full** implemented; **Part** partially; **Design** designed not implemented; **None** not implemented. Reuse: **R** reuse unchanged, **E** extend, **N** new.

| Capability | State | Evidence | Reuse |
|---|---|---|---|
| Direct or group messaging, conversations, message store | None | no entity, table, route, page | N |
| Real-time transport (SignalR, WebSocket, SSE) | None | no reference in `src`; ADR-PB-007 A1 and C11 SD-6: the badge "never polls"; the coordinator is the only transport (ADR-PB-007 decision 1); `nginx.web.conf` proxies `/api/` without upgrade headers | N (needs ADR amendment, §10.6) |
| C11 notifications | Full | `user_notifications` (kind + identifiers only, no text or actor column); `NotificationWriter`; `/api/v1/me/notifications`; unread cap 99+; focus and navigation refresh | R / E (§12) |
| Task inbox | Full (C11) | PG-009 sections from existing endpoints | R |
| Access-request notifications | Partial | by design there is **no** request-outcome notification (C11 R-10); the requester learns outcomes from PG-065 history | R |
| Notification producers | Full | `CreateShareHandler`, `RevokeShareHandler`, `UpdateShareHandler`, `TransferOwnershipHandler`, `DocumentProcessingService`, `ExportGenerationService`, `ExportDownloadHandlers`, `ImportDryRunService`, `ImportEvidenceReconciler` | R |
| User directory and membership | Partial | `GET /api/v1/organization/members` is **owner and Security Administrator only** (403 otherwise); `GET /api/v1/teams/mine`; no non-privileged colleague lookup | E (new minimal lookup, §5.2) |
| Team membership | Full | Authority `RegisterTeam`, `AddTeamMember`, `RemoveTeamMember`; SpiceDB `team#participant` | R |
| Presence and session tracking | Full | `user_presences`, `PresenceHandlers`, `PresenceIndicator`, `usePresence`; heartbeat on the coordinator `polling` lane | R / E (manual states, §13) |
| Session validation | Full | `BusinessAuthentication.ValidateSessionAsync` → `IBrowserSessionStateAuthority.ValidateSessionAsync` on every request (revoked, idle and absolute expiry, enabled identity); G23 hotfix | R / E (long-lived connections, §10.3) |
| Authority authorization | Full | `PermissionCheckRequest` (`ResourceKind`: FormDefinition, FormRecord, FieldItem, DocumentItem, Team, Organization); `SecurityCommandKind`; revision fencing; journal; projection gate; S1 marker | E (`Conversation` kind and commands, §9) |
| Application encryption | Full (Dev/Test) | Envelope v1; Envelope v2 (`EnvelopeV2PayloadKind`: FieldValueItem, DocumentVersion, SealedKey; purposes field-value, document, idempotency-protection, auditor-reason-note); `IEncryptionKeyProvider` (local, Vault Transit); Managed HSM provider not implemented | E (one payload kind and purpose, §6) |
| Key management | Part | E-3 design accepted and core implementation through M2 recorded (`E3_M2C_IMPLEMENTATION_RECORD.md`, Development/Testing only; re-verify the integrated state at MSG-1); production providers, KEK catalogue and independent cryptographic review not complete (V2-IND-01 open) | R |
| Document sharing, upload and download | Full | upload sessions bound to record and field; Authority-allocated attachment identity under BL-DOCSEC-01 §11.1 | E, gated (§14.2) |
| Record references and navigation | Full | `/app/records/{id}`; `GET /api/v1/me/access`; C11 §4.3 read-time labelling | R |
| Search | Full (V1 bounded; indexed Option C) | ADR-PB-004: Confidential and Restricted values are not searchable | R (no message index, §16) |
| Retention and legal hold | Full (C16) | `LegalHoldScopes` = Organization, Form, Record; two-person purge; "absent policy retains indefinitely" | E (new subject kind, §15) |
| Audit and journal | Full | `AuditEventCatalog`; Authority journal and replay archive; canonical `AuditEvents` projection | E (new actions) |
| Export, import, offboarding, migration | Full (C12, C13, C17) | export scopes, governance exports, offboarding disposition runner | E (§18) |
| Durable background work | Full | worker leases with `FOR UPDATE SKIP LOCKED` (`TeamMembershipReconciliationWorker`, `DocumentProcessingWorker`) | R |
| Localization | Full (C14, C14b) | `packages/i18n`, `INTERFACE_LANGUAGES`; BL-LANG-01 entitlements; BL-LANG-02 in progress | R |
| Deployment shape | Docker Compose; Bicep not in the repository | Azure Container Apps is the target (ADR-PB-005); Azure SignalR Service is **absent** from the PB-10 data-flow register | E (register row, §10.5) |

**Reuse order applied:** presence, notification store and badge, envelope format, key provider, Authority pipeline, worker pattern and coordinator are reused;
only the pieces marked N above are new. No competing notification engine and no second encryption architecture is introduced.

---

## 3. Requirements coverage matrix

| Assignment § | Topic | Covered in | Status |
|---|---|---|---|
| 3, 4 | Backlog, infrastructure | §1, §2 | Done |
| 5 | Direct messaging | §5, §9, §11 | Designed |
| 6 | Groups | §5.3–§5.6 | Designed; decisions OD-MSG-2, -3 |
| 7 | Encryption and classification | §6 | Designed |
| 8 | Application versus end-to-end | §7 | Assessed; recommendation |
| 9 | Optional message security levels | §8 | Assessed; not recommended for V1 |
| 10 | Authority and tenant isolation | §9 | Designed |
| 11 | Real-time notifications | §10 | Designed; OD-MSG-4 |
| 12 | Durable delivery | §11 | Designed |
| 13 | Extend C11 | §12 | Designed |
| 14, 15 | Presence, receipts, typing | §13 | Designed |
| 16, 17 | Attachments, record references | §14 | Designed; attachments gated |
| 18 | Edit, delete, governance | §15 | Designed; OD-MSG-9…11 |
| 19 | Search | §16 | V1 scope defined |
| 20 | Notification privacy | §10.7, §13.4 | Designed |
| 21 | Interface | §19 | Proposed |
| 22 | Localization | §20 | Designed |
| 23 | Abuse prevention | §17 | Limits proposed |
| 24 | Export, retention, recovery | §15, §18 | Designed |
| 25 | Verification | §22 | Proposed |
| 26 | Work packages | §21 | Proposed |
| 27 | Technical review | §23 | Self-review done; fresh review areas listed |

---

## 4. Proposed architecture

### 4.1 Components and trust boundaries

```
 Browser (SPA shell)                      Business API (+Worker)                 Authority (separate trust)
 ───────────────────                      ──────────────────────                 ──────────────────────────
 messaging feature  ──coordinator──►  /api/v1/conversations…  ──authorize+commit──►  conversation registry
 (decrypted view)   ◄──HTTPS reads──  Messaging handlers                           membership edges (SpiceDB)
        ▲                               │  Envelope v2 seal/open ◄─ KMS/Vault      message leaf registry
        │ hint only                     │  BusinessDb: ciphertext, metadata        journal, revision, projection gate
        │ (stream, sequence)            ▼
 hint channel  ◄──────── SignalR hub ◄── hint publisher (after commit + leased sweeper)
```

- **Business monolith.** New feature `Messaging` (Domain, Application, Infrastructure, Api, Contracts), one owner of its tables (ADR-ARCH-001, §4U). It exposes
  ports used by `Notifications` (publish hint) and consumes `Identity` (directory) and `Documents` / `FormRecords` through their public contracts only.
- **Authority.** The only source of conversation membership, sequence, ordering time and integrity evidence. Never folded into the business monolith.
- **Frontend.** Feature `apps/web/src/features/messaging` (pages, components, api, hooks, i18n, tests), shell entry and badge in the app shell. All reads and
  writes go through the request coordinator. The hint channel is the only new transport (§10.6).
- **Hint channel.** Carries no content. Not an authorization path.

### 4.2 Feature ownership (to add to `FEATURE_OWNERSHIP_MATRIX.md` at MSG-1)

| Feature | Owns | Public port |
|---|---|---|
| `Messaging` | `conversations`, `conversation_participants`, `conversation_messages`, `conversation_key_epochs`, `conversation_participant_states`, `user_inbox_streams` (all business-side projections or user state; untrusted) | `IMessagingHintPublisher` (inbound to `Notifications`), `IConversationReferencePort` for record and document references |
| `Notifications` | unchanged `user_notifications`; the hint choke point (§12) | `NotificationWriter` (unchanged signature) |
| `Identity` | presence, directory, new minimal colleague lookup | `IColleagueLookup` |

Page: a new **Messages** page needing the next free `PG-###` number (the catalogue now runs to PG-079; PG-070 is already the operator approvals page). Allocate it in `CLAUDE-DESIGN.MD` §17 and the ownership matrix at MSG-3.

---

## 5. Conversations

### 5.1 One direct conversation per pair

**Recommendation: exactly one direct conversation per unordered pair of users in an organization.**

- Identity: `direct_pair_key = lower(userId) ‖ upper(userId)`, unique per `(tenant_id, direct_pair_key)`. The conversation id is derived deterministically
  from (organization, pair key) so two simultaneous creates resolve to the same id; the loser's Authority command is an idempotent replay.
- Why one: it matches the model people expect, makes "message Sarah" unambiguous, and removes the "which of our three threads?" problem. Topic threads are
  served by groups (§5.3).
- Self-conversation ("notes to yourself") is not offered in V1.
- If either person leaves the organization or is disabled, the conversation becomes **read-only for the other** and nothing is deleted.

### 5.2 Finding a colleague (eligibility and enumeration)

No endpoint today lets an ordinary user find colleagues (the directory is owner and Security Administrator only). Add `GET /api/v1/colleagues?q=` (feature `Identity`):

- Eligible: **enabled** members of the caller's organization (the Authority's enabled identity binding), excluding the caller. Never another organization.
  Cross-organization messaging is disabled and not designed (OD-MSG-14).
- Returns display name, job title, presence; never an email address, issuer or subject identifier.
- Minimum two characters, at most 20 results, cursor-less, per-user rate limit (default 30 per minute), no total count, identical timing and shape for no
  match. This does not make the directory enumerable beyond what an organization member can already see in the share picker, but it is deliberate that
  the lookup is a search, not a listing.
- The business `users` projection is untrusted; the **Authority confirms membership** when a conversation is registered (§9.2), so a hostile database
  cannot make a non-member startable.
- Whether an organization may restrict who can message whom (for example by team) is OD-MSG-13; V1 default is all enabled members.

### 5.3 Group conversations

Private groups with 3 to **50** participants (configurable, ceiling set by PB-09 measurement). Roles: **Admin** and **Member**.

| Action | Rule |
|---|---|
| Create | Any member holding the messaging capability; the creator is the first Admin. Participants are chosen individually from the lookup. |
| Name | Optional, encrypted (§6); only Admins rename; rename is a system message. |
| Add participant | Admins only; the person must be an enabled member. Authority command; the new participant's `visible_from` is set by policy (§5.4). A visible system message tells everyone. |
| Remove participant | Admins only. Immediate and total loss of access for the removed person (§5.5). |
| Leave | Any participant. At least one Admin must remain: the last Admin cannot leave without promoting someone; if they cannot (account removed), the **longest-standing remaining participant is promoted automatically** by an Authority system command. |
| Promote or demote | Admins. There is no "owner" distinct from Admin in V1; ownership transfer is "promote another Admin, then leave". |
| Archive | Per participant (hides from their list). Never deletes (§15). |
| Close | An Admin may close a group (read-only for everyone). History is retained under §15. |

Organization Owners, Security Administrators, Designers and System Administrators receive **no access** to conversations by role. An Organization Owner
cannot add themselves to a group. Governance reading is a separate, controlled path (OD-MSG-11).

### 5.4 Historical visibility (OD-MSG-2)

**Recommendation: a participant sees only messages committed after they were added.** `visible_from_sequence = head + 1`, **fixed inside the Authority transaction that commits the add command** under the conversation lock and written into the
journalled event body (so replay is deterministic), held in the Authority's participant row. The **Authority clamps every read range** to it (§9.5), so neither a
hostile business database nor a compromised API can widen it. The key epoch also ends at every membership change (§6.1).

- Alternative (not recommended for V1): an Admin may tick "share earlier messages" when adding; it then appears as a visible system message to everyone.
  It needs its own decision and a separate consent display, so it is deferred.
- Nothing grants historical access silently: not an add, not a team membership, not an ownership change.

### 5.5 Removed participants and departed people (OD-MSG-3)

**Recommendation: a removed or departed participant loses access to the whole conversation, including messages they previously saw.** There is no
"read-only up to removal" state: it complicates the model, and previously delivered content cannot be recalled in any case (§25).

- Their sent messages remain, attributed by id; the display name policy for people who left follows the directory (a "former colleague" label if the
  person no longer resolves).
- Authority `RemoveConversationParticipant` is revision-fenced; the projection gate applies; the next read fails closed. Disabling a member
  (`DisableIdentityBinding`) removes their access through the same membership check without a per-conversation command.

### 5.6 Team conversations and dissolution

**Recommendation: "start a group with team X" copies the team's current members into an ordinary group (a snapshot).** There is no live link to the team.

- A live team link would silently grant historical access to every future member, which this design forbids.
- A team's membership change or dissolution therefore has no effect on existing groups.
- A live team-backed channel, if wanted later, is a separate feature with its own consent model.

### 5.7 Creation and delivery mechanics

| Concern | Design |
|---|---|
| Concurrent creation | Deterministic id plus unique key; Authority registration is idempotent by that id. |
| Duplicate messages | Client-generated `clientMessageId` (UUIDv7) is the idempotency key; the server derives the message id from (conversation, **Authority sender id**, clientMessageId); a retry reuses the stored ciphertext and never re-seals (§9.3); the Authority replays the same sequence for the same (conversation, message id, envelope digest). |
| Ordering | Authority-allocated, gap-free per-conversation `message_sequence`; display order is sequence order, never client or database clock. |
| Interrupted requests, network failure | The client retries with the same `clientMessageId`; the outcome is read back from the Authority, never guessed (consistent with CONS rules). A request that times out is shown as "Sending…" until confirmed. |
| Offline recipients | Messages are durable; the recipient's next connect, focus or reconnect reads `changes after sequence` (§10.4). |
| Multiple tabs and devices | State is per user, not per connection. Read and mute state sync through the stream sequence. One hub connection per browser through leader-tab election (§10.6). |
| Pagination, large histories | Keyset pages by sequence (default 50, maximum 100), newest first; one Authority range call per page (§9.5); client keeps a bounded window. |

---

## 6. Encryption and classification

### 6.1 Recommended approach (revised after independent review A-1, A-2, A-3, A-9, A-10, A-15)

Messages are short, frequent and conversation-scoped. A data key and a KMS round trip per message would be wasteful, and the document slice format (chunked streaming) is the wrong tool. **Reuse the Envelope v2 mechanics** (canonical header, key commitment, `EnvelopeV2KeySchedule`, AES-256-GCM, authenticated header) with a new payload kind `ConversationMessage` and a new key purpose `conversation-message`. **This is a new construction, not just a new payload kind:** the accepted E-3 design uses single-use seeds (one item per batch, "must never be reused") and forbids caching an unwrapped seed across requests. The review therefore requires an explicit **E-3 amendment** with new decisions and threat rows. Two constructions are on the table (OD-MSG-5):

| | **Epoch seed (recommended, needs the amendment)** | **Seed per message (smaller amendment, no reader-rule exception)** |
|---|---|---|
| Wrap | one random 256-bit seed per key epoch, wrapped under the organization's `conversation-message` KEK | one seed per message, wrapped |
| Per-message key | `EnvelopeV2KeySchedule` with a new label and context `C_msg` = conversation ‖ message id ‖ **Authority sender id** ‖ kind ‖ target message id ‖ epoch id; fresh random 96-bit nonce | same schedule, one use |
| KMS cost | one wrap per epoch, one unwrap per epoch per request | one wrap per send, one unwrap per message read |
| Fits the E-3 reader rule | No: needs a short-lived cache | Yes |
| Exposure if one seed leaks | every message of the epoch, **including later ones**, until the epoch closes (B2-03) | one message |

Rules for the epoch construction:

- **Self-contained envelopes.** Every message envelope carries its full header (commitment, wrapped seed, key reference, epoch id). `conversation_key_epochs` is only a cache of wrapped seeds, never the only copy (A-2: an unsigned side table is the rejected "W2" pattern).
- **Authority-registered epochs.** The Authority records each epoch (id, organization, conversation, KEK reference and version, key commitment) when it is created and enforces that a committed envelope names a registered epoch. Epochs join the E3-D7 inventory and a messaging reseal or rewrap command governs KEK rotation.
- **Epoch boundaries** at a message count and an age limit, **and at every membership change** (an add or remove ends the epoch). The candidates of revision 2 (10,000 messages or 90 days) are **a blast-radius control, not a GCM limit**; revision 3 proposes shorter bounds (candidate 1,000 messages or 24 hours), to be set from the KMS throughput measurement (§34.6 item 6) and OD-MSG-5. Access is still decided by the Authority, not by key possession. An incident command force-closes every epoch of an organization (B2-03).
- **Epoch closure and stale keys (B2-02).** A message staged under an epoch that closes, or under a stale KEK version, can never commit with its stored ciphertext. The Authority returns the typed outcomes `EPOCH_CLOSED` or `STALE_KEY`; handling is `AbortMessage` then a new `clientMessageId` and a new seal, or a bounded grace period for the immediately previous epoch (to be settled in MSG-1). **Epoch creation is an Authority compare-and-set and sealing happens only after the epoch is registered.**
- **KEK rotation is forward-only (B2-01).** The Envelope v2 header includes the KEK reference, so a new KEK version changes the commitment and every derived key; a "rewrap" of history is therefore impossible. New epochs use the new version; history stays under retained versions (K-1). Incident re-encryption is a governed Authority `Reseal` that appends a chained supersession entry.
- **AAD and sizes (B2-04, B2-12).** `AAD_msg = H ‖ C_msg` with a fixed-width `C_msg` and an explicit presence byte for the target, as E3 does, replacing the custom layout below. The invariant to test is **one envelope per (epoch, message id)**; the SP 800-38D per-key limit is irrelevant because every derived key is used once. The commit carries the **ciphertext length** and the Authority checks it equals a padding bucket.
- **Cache memory (B2-18).** "Zeroable" means pinned (`GC.AllocateArray(pinned: true)`) or native memory, because managed arrays can be copied by the garbage collector; crash dumps disabled; testable only in part.
- **Cache:** unwrapped seeds live only in zeroable buffers, keyed by (organization, conversation, epoch), with a **60-second** time limit and a bounded entry count, single-flight on a cold cache, never skipping the per-request Authority decision, cleared on organization switch and shutdown. Every envelope's wrap, key reference, wrap code and commitment are compared byte for byte with the Authority-registered epoch **before** the cached seed is used, and `data_key_identifier` is the epoch id (B2-05).
- **Single-use message keys.** `(conversation, message id)` is unique in both stores; a message id is sealed once. A retry reuses the stored ciphertext and **never re-seals** (§9.3).
- **Padding.** Buckets 512 B, 2 KiB, 8 KiB, 16 KiB inside the plaintext, length-prefixed and verified by the opener, no compression before sealing. A payload larger than the top bucket is refused (the 16 KiB UTF-8 limit applies to the whole sealed payload including references).
- **Vectors and tests.** Known-answer vectors for the schedule, an architecture test that no code path unwraps outside the cache, and the independent review V2-IND-01 before any production claim.

### 6.2 Associated data and substitution resistance

AAD (canonical, length-prefixed, domain-separated): `"DynamicForms/ConversationMessage/v1"` ‖ envelope version ‖ organization ‖ conversation ‖ message id ‖ **Authority sender id** ‖ content kind ‖ epoch id ‖ target message id (edit and retract). Identifiers in AAD and leaves are **Authority user ids**, not business `users` ids. Consequences:

| Attack | Result |
|---|---|
| Move a message to another conversation | AAD mismatch; not in that conversation's leaf registry |
| Move across organizations | AAD and Authority organization scope mismatch |
| Replace a message with another valid ciphertext | leaf envelope digest mismatch (§9.4) |
| Change sender, kind or target columns | AAD and leaf mismatch |
| Replay an old message at a new position | sequence is Authority-allocated; the leaf binds one message id to one sequence |

### 6.3 What is encrypted, and what is not

| Item | Treatment |
|---|---|
| Message body (including any text with record or document references) | Encrypted, Confidential. A single envelope payload: `{ text, refs[], attachments[], replyTo, mentions[] }`, padded to buckets (512 B, 2 KiB, 8 KiB, 16 KiB) inside the plaintext before sealing (the fixed-padding pattern already approved for the auditor note) |
| Message subject | **None.** Chat messages have no subject in V1. |
| Group conversation name | Encrypted (kind `ConversationName`) |
| Drafts | **Not persisted** anywhere (not on the server, not in `localStorage`; in memory only, per CLAUDE.md §4C.8). A draft is lost on reload. |
| Edit history | Every edit is a new sealed leaf; originals are kept (§15) |
| Reactions | Not in V1. If added: encrypted payload kind, same epoch |
| Attachment metadata (name, type, size) | Encrypted inside the message payload; the server-side attachment id is operational metadata |
| Search data | None. No token, hash, n-gram or plaintext shadow (ADR-PB-004) |
| The database never holds plaintext bodies | A schema test asserts there is no text-bearing column (the `UserNotification` precedent) and a log-scan test asserts no body reaches logs |

### 6.4 Metadata visible to the server and database

| Visible | Why |
|---|---|
| Organization, conversation id, participant ids and roles, sender id | routing and authorization |
| Sequence, authoritative commit time, message kind, padded ciphertext size bucket | ordering, display, integrity |
| Delivered, read, mute, archive, hide state; presence | UX state (untrusted, informational) |
| Who talks to whom, when, how often | inherent to server-side routing |
| Padded size bucket, kind, timing | the bucket (512 B, 2 KiB, 8 KiB, 16 KiB) still reveals approximate length |

A database reader sees the communication graph and rhythm but no content. A compromised business API can read the messages of **every organization** its workload identity can unwrap for (E3-D1: isolation from the business runtime is logical only; review A-12). The user-facing text must say so (§19). Classification floor: Confidential
(CLAUDE.md §4T.3); an organization floor of Restricted is honoured; the Designer has no role here.

### 6.5 Key availability and recovery

KMS unavailable → sending and reading fail closed with a typed error; nothing falls back to plaintext. Backups restore with historical key versions
(E-3 retention rules). Seeds are wrapped, never stored raw; cached unwrapped seeds live at most 60 seconds, are bounded in count, held in zeroable buffers, and cleared on organization switch and shutdown (§6.1). The wrapped epoch seeds and the ciphertext each have a single durable copy until OD-MSG-23 is decided.

---

## 7. Application encryption versus end-to-end encryption

| Dimension | Application-encrypted (recommended V1) | Client-side end-to-end |
|---|---|---|
| Server can read content | Yes, through authorized paths and the KMS | No (under its own trust model) |
| Confidentiality against DB, storage, backup theft | Yes | Yes |
| Against a compromised API process or KMS identity | No | Yes, **only if** the delivered JavaScript is trustworthy |
| Compromised or malicious application JavaScript | not applicable | **Defeats it** (issue #46; no browser-based scheme survives the origin serving hostile code) |
| Compromised endpoint (malware, shoulder surfing, copied text) | no help | no help |
| Administrative access, legal hold, retention, offboarding | Possible and governed (§15, §18) | Not possible without the keys; holds can preserve ciphertext that nobody can read |
| Multi-device | Natural | Requires per-device keys, device registration, verification and revocation |
| Group changes | Authority decides; no rekey required | Rekey on every membership change (MLS-class protocol) |
| Forward secrecy | None at the application layer | Possible with a ratchet; high complexity |
| Recovery, lost devices | Server-side | Lost keys are lost history |
| Search | Not offered (§16); no plaintext index | Only on the client |
| Attachments | Existing pipeline (scan, encrypt, authorize) | Cannot be malware-scanned on the server |
| Fit with EnterpriseForms | Same boundary as field values and documents | Contradicts retention, scanning, offboarding and governance |

**Recommendation (OD-MSG-1):** adopt application-level, Authority-authorized encryption. Say "encrypted" with an explanation, never "end-to-end". Do **not**
introduce a client-held-key protocol: the owner has not authorized one, issue #46 is a deferred research gate, and Sealed documents (BL-DOCSEC-01) do not
imply Sealed messages. If the owner later wants E2EE messages, it is a new product decision with its own protocol, device model and independent review.

---

## 8. Optional message security levels

| Concept | Meaning for messages | Value | Cost | Recommendation |
|---|---|---|---|---|
| Secured | Standard application encryption | Baseline | none | **The only level in V1**; no setting to show |
| Protected | An extra challenge before a conversation opens | Medium for a few high-sensitivity chats | A document PIN or passphrase is the wrong mechanism: it is record- and file-scoped, rate-limited per file, and has no recovery meaning for a conversation. A fresh passkey step-up (G27) would be the natural unit. | Not in V1. If wanted later: "Protected conversation" = fresh step-up to open, reusing the existing step-up service, **not** a document PIN. Decide after BL-DOCSEC-01 settles Protected semantics (OD-MSG-16). |
| Sealed | Client-side end-to-end content | High confidentiality, loses scanning, retention and governance | A chat needs a shared secret out of band and group rekeying | **Not recommended.** Out of scope; see §7. |

Ordinary secure messaging depends on none of the BL-DOCSEC-01 work. Only attachments (§14.2) do.

---

## 9. Authority authorization and integrity

Revised after independent review (A-3, A-4, A-5, A-6, A-7, A-8, A-9, A-11, B-1…B-7, B-11; §28). Everything in this section is **design**; the lock
protocol and the leaf and head transaction are unmeasured and must pass the MSG-0 spike (§21) before MSG-1 starts.

### 9.1 Representation

Extend, never replace, the Authority model:

```
definition conversation {
    relation organization: organization
    relation admin: user
    relation member: user
    permission participate = admin + member        // discover, read (within visible range), send
    permission manage_members = admin
}
```

- `ResourceKind.Conversation`; `RequestedAction` additions `SendMessage`, `ReadConversation`, `ManageConversation` (names to settle at MSG-1).
- **Security commands** (journalled, revision-fenced, replay-archived, idempotent, A11 pending handling like every other command): `RegisterConversation`
  (one command that also carries all initial participants, so a 50-person group is **one** command, not 50), `AddConversationParticipant`,
  `RemoveConversationParticipant`, `SetConversationParticipantRole`, `CloseConversation`.
- **Content commands** (not security commands; parallel to record content commits, §9.3): `CommitConversationMessage`, `AbortMessage`,
  `ReadConversationRange`, `VoidConversationLeaf` (operator workflow only), `RegisterConversationEpoch`.
- **The actor is never a parameter.** Every command and read takes its actor from the validated assertion and `ActorResolver.BindAsync`
  (`RequireActor`, never `TryActor`), exactly like every existing Authority command (InternalAuthentication.cs: "never trusts a user id in JSON"). The
  leaf sender is `BoundActor.AuthorityUserId`. Authority user ids, not business `users` ids, appear in leaves and in AAD. (Review A-4, Critical.)
- `visible_from_sequence`, `removed_after_sequence` and the participant row live in AuthorityDb; SpiceDB holds only the membership edges. Both values are
  **fixed inside the Authority transaction that commits the membership change**, under the conversation lock (§9.3), and are written into the journalled
  event body so that replay is deterministic (A-11, B-5).
- Workers (leaf reconciler, hint sweeper support, retention) use their **own Authority credential, issuer and policy**, following the existing Reconciler
  and RetentionWorker pattern. The business API credential cannot finalize, abort, void or quarantine (A-13).

### 9.2 Registering a conversation

`RegisterConversation(organization, conversationId, kind, participants[], idempotencyKey)`; the Authority verifies each participant is an **enabled binding
of the organization** and the actor is one of them (a direct conversation names exactly the actor and one other; its id is the deterministic id of §5.1).
A hostile BusinessDb cannot make anyone a participant: it has no way to issue the command.

Because every membership command raises the organization's authorization revision and the projection gate closes the organization while the projection
catches up (CLAUDE.md §4N), **messaging inherits that fail-closed window**. Review B-7 showed the coupling is wider than conversation commands: the gate
closes on **any** security command in the organization (record registration, shares, team changes, onboarding). §25 R-3 is restated accordingly and the
client rule is in §9.7.

### 9.3 Sending a message (content commit) and the lock protocol

1. Client `POST /api/v1/conversations/{id}/messages` with `clientMessageId`, body, optional references. CSRF and session as usual. The client keeps **one
   send queue per conversation** so that display order (commit order) matches send order for one sender (B-11).
2. Handler validates size and shape; derives `messageId` deterministically from (conversation, Authority sender id, `clientMessageId`); computes a keyed
   **request fingerprint** (keyed HMAC over the canonical body, references, kind and target; the existing record-creation fingerprint pattern); looks for an
   existing row for `messageId`.
   - **Found, same fingerprint:** reuse the **stored ciphertext and envelope digest**. **A retry never re-seals** (a fresh nonce would change the digest and
     reproduce the F-C7-01 defect; B-2, A-9).
   - **Found, different fingerprint:** `409 IdempotencyConflict`.
   - **Not found:** seal once with the current epoch (§6), insert the row in state `Staged` (immutable ciphertext, unique `(conversation, message_id)`).
3. Handler calls Authority `CommitConversationMessage(conversation, messageId, kind, targetMessageId?, envelope header, envelopeDigest, idempotencyKey)` with
   the user's assertion and the **C15 session digest**. In **one Authority transaction** the Authority:
   1. checks the live session (digest) and the actor's current membership and role against the latest desired state, **under the conversation lock**;
   2. checks the **envelope**: kind, purpose, version floor, lengths, **registered epoch**, and `(data-key id, nonce)` uniqueness, so a buggy or compromised
      API cannot commit plaintext, a downgraded envelope or a stale KEK version (A-3);
   3. for `Edit` and `Retract`, runs the state machine of §9.8;
   4. allocates the next `message_sequence` (a counter on the conversation head row, **not** a PostgreSQL sequence), writes the leaf (§9.4), advances the
      head and the chain hash;
   5. returns the sequence and the authoritative time. A replay with the same idempotency identity (conversation, messageId, envelopeDigest) returns the
      same sequence; the same messageId with a different digest returns `409`.
4. Handler marks the row `Committed` with the returned sequence and time, bumps each recipient's `user_inbox_streams` sequence in the same business
   transaction (in `ORDER BY user_id`, B-9), and returns the committed message. **"Sent" means step 3 succeeded** (§11.1).
5. A **leased reconciler running under its own Authority credential** finalizes any row that is `Staged` while the Authority has its leaf (a crash
   between 3 and 4). To expire a `Staged` row with no leaf it must first call **`AbortMessage(conversation, messageId)`**, which records a tombstone if
   and only if no leaf exists (otherwise returns the leaf); a later commit for a tombstoned id returns `Aborted`. A delayed or queued commit therefore
   can never land after the reconciler has given up (B-3). A batch `GetLeavesByMessageIds` serves the reconciler.

**Lock protocol (review B-1, Critical; to be benchmarked in MSG-0).**

| Rule | Reason |
|---|---|
| A message commit takes **no `FOR UPDATE` on the organization row** (`organization_authorization_states`) | the record content commit does, and R-37 measured 0.65–2.6 commits per second serially with organization lock waits up to 895 ms; chat cannot queue behind that |
| It evaluates the organization gate from a **non-locking read** and re-reads the gate revision after taking the conversation lock; **the re-read must stay non-locking** | the same verify-before-and-after rule as the existing gate; `FOR SHARE` queues behind a waiting `FOR UPDATE`, and a locking re-read after the conversation lock inverts the lock order (**measured: 34 + 34 deadlocks in 10 s**, §34) |
| It reads the actor's **identity-binding row and session-digest row `FOR SHARE`** inside the transaction | **measured (C4):** an unlocked read let 109 of 200 messages commit after `DisableIdentityBinding`; `FOR SHARE` gave 0. The rows are per user, so no organization-wide queueing |
| It takes the **conversation head row** lock only | one counter row per conversation is adequate for the planning rate |
| **Lock order is organization (if at all) → conversation**, never the reverse | membership commands run under the organization lock and then take the conversation lock; the reverse order deadlocks |
| A message commit carries **no `expected_authorization_revision`** | content Prepare is revision-CAS'd and R-37 saw 124 `STALE_AUTHORIZATION_REVISION` per 150 creations |
| Membership is read from the latest desired state under the conversation lock | an old revision can never admit a removed participant |

**MSG-0 result (§34).** With these rules the protocol held p95 29–36 ms while record commits held the organization row `FOR UPDATE` 48–96 % of the time, with 0 deadlocks, 0 gaps and 0 revocation
violations (database level, synthetic critical section; the real Authority path adds work inside the lock and must be re-measured at the start of MSG-1). **Lock contention is therefore not the limiting factor.** The
fallbacks of revision 2 (batching, a lower budget, a membership epoch) address lock contention and **do not address the organization gate**, which measured as the real limit (§9.7, §34.3 item 5, OD-MSG-25).
No fallback may skip the Authority decision.

### 9.4 The leaf, the chain and the head checkpoint

A leaf is the domain-separated, length-prefixed canonical encoding (Merkle-v1-style framing, new kind code, published test vectors; Merkle v1 itself is
unchanged) of: organization, conversation, sequence, message id, Authority sender id, kind, target message id, **epoch id**, `SHA-256` of the **full portable
envelope** (header, wrapped seed reference, nonce, ciphertext and tag), authoritative commit time, and **`prev_leaf_hash`** (the chain). (A-7.)

- **Leaf state is append-only and chained (B2-06):** voids, disposals and aborts are **appended, chained entries covered by the checkpoints**, not in-place state changes: `Committed → Voided(reason)` where reason is `RowLost`, `Disposed` or `Aborted`. A `Voided` leaf keeps both its leaf hash and its envelope digest, not its
  metadata. `Disposed` is **mandatory before any physical purge** of the message row, so an authorized disposal is never reported as an integrity incident
  (the `ContentHeadPurgedOn` and `RequireNotPurged` precedent). `RowLost` voiding is an operator workflow with the same dual approval as other data-loss
  remediation; **the business API cannot self-authorize it**, otherwise a hostile database could censor messages (B-4).
- **Head checkpoints (anti-rollback, A-6, B-5):** periodically (default every 60 s or 500 leaves, per organization batch) the Authority writes
  `(conversation id, head sequence, chain hash)` into the existing archived content-checkpoint stream with an external receipt, the same path as record
  heads. Messaging heads join the recovery checkpoint set. **Messaging has its own per-organization checkpoint stream** (own revision, hash chain, archive and ledger forwarding), because joining the records' `content_integrity_revision` per commit would reintroduce the serialization of B-1 (B2-08). **Stated RPO: the messaging rollback window is the checkpoint interval plus the archive lag**; messages are "Sent" before anchoring, whereas security commands become Effective only after archiving, and recovery compares three streams (authorization, content, messaging).
- **Restore (§33, §34.3 item 3).** After an AuthorityDb restore the Authority **never reuses a sequence**: the new base is `max(archived checkpoint head, highest business sequence) + a margin larger than the maximum leaves per checkpoint interval` (measured: a small margin reused sequences), with a sanity cap. It quarantines conversations whose business sequences exceed the Authority head. **There is no trust-on-first-use rebuild (B2-07, correcting revision 2):** rows beyond the last anchor can be recovered only as **"recovered, unattested"**, under dual approval, with a distinct label and **no sender-attribution claim**; otherwise they are voided. Synchronous AuthorityDb high availability reduces how often this arises.
- **What the chain proves (B2-09).** Under SHA-256 collision resistance a sequence that reproduces an anchored chain hash is the original. It proves nothing after the last anchor, nothing about correctness at insertion (a compromised Authority process) and nothing about split views; readers trust the Authority on every read, and verification is O(n) from the previous anchor. A scheduled **independent verifier** checks prefix consistency between anchors; RFC 9162-style signed tree heads with consistency proofs are the evolution (§36.3 option (e)).

### 9.5 Reading

`GET /api/v1/conversations/{id}/messages?before=…` makes **one** Authority call, `ReadConversationRange(conversation, from, to)`. The **Authority clamps the
range**: it refuses anything below the caller's `visible_from` and anything after `removed_after_sequence`, so a compromised API that ignores the clamp
still receives no leaves for earlier messages (A-11). It returns the permission decision (membership, role, closed or frozen state, revisions) **and** the
leaves of the clamped range. The business API then:

1. reads the rows for exactly those sequences;
2. classifies each sequence: **present and matching** (digest, message id, kind, sender equal to the leaf; a `Staged` row whose digest equals a committed
   leaf is valid, because the leaf is authoritative, B-11); **missing row or `Voided` leaf** → a per-message "unavailable" placeholder and an integrity
   event, not a failed page; **digest, sender or kind mismatch, or an extra row** → fail the page closed and raise an integrity incident;
3. opens the envelopes (AAD re-derived from the **Authority-attested** leaf values, never from business columns).

Sequence numbers are gap-free and Authority-allocated, so omission is detectable by contiguity and by the chain, and tail truncation by the head and the
archived checkpoints. Per-message HMAC signing and a Merkle tree are **not** used. This departs from "every protected business row carries RowSignature"
and from CLAUDE.md §4L ("do not remove HMAC yet") and the simplification Decision 5; the review (A-17) accepts the argument only on conditions: external
anchoring (§9.4), full leaf binding with vectors (§9.4), adversarial tests matching the §4L.7 list (replay of an old snapshot, deletion of the last row),
independent review (V2-IND-01) and the **owner's explicit written exception scoped to conversation messages only** (OD-MSG-6, **not approved**).

### 9.6 What a hostile BusinessDb, a compromised API and a compromised Authority can and cannot do

See §29 for the full threat model. For a hostile BusinessDb specifically:

| Attempt | Outcome |
|---|---|
| Add a participant, or make someone appear as a member | No effect: membership is Authority state; the next read denies |
| Read another user's messages | Needs the KMS-wrapped seed and an Authority allow; SQL alone yields ciphertext |
| Move or copy messages between conversations or organizations | AAD and leaf binding fail (§6.2) |
| Substitute, alter or reorder ciphertext | Leaf digest, chain and sequence mismatch; fails closed, incident |
| Delete messages | Placeholder plus incident; **availability loss, not disclosure**; recoverable only from an independent copy (§30, OD-MSG-23) |
| Truncate the tail or restore an old business snapshot | Head and checkpoint mismatch; range quarantined |
| Forge read, delivered, mute, hide or presence state | Possible; informational only, never evidence (§11.3) |
| Revive a removed participant by restoring an old database | The Authority journal revision only moves forward; membership stays removed (G14) |
| Falsify integrity evidence | Evidence lives in AuthorityDb, outside BusinessDb administration |
| Deny service, read metadata | Possible; stated in §6.4 and §25 |

### 9.7 Availability coupling and the client rule (B-7, A-14)

Every send and every page read passes the organization gate. When the gate is closed (any pending security command in the organization, typically 0.2–0.5 s
each in R-37), the Authority answers `AUTHORITY_NOT_READY`. Client rule: the composer shows **"Sending…"**, queues the message in memory, retries with
bounded jittered backoff for up to 30 seconds, and only then shows a retry affordance; it never silently drops text and never persists it. A new direct
conversation waits for its `RegisterConversation` to be Effective before the first send. Group creation is one command. A PERF test measures messaging p95
while records are created at 2.4 per second (§22.1, AC-MSG-34).

**MSG-0 measurement (§34, C11) shows this rule is not enough.** Using the R-37 gate-closure range of 164–513 ms: at 0.5 security commands per second the gate is closed 16 % of the time and the added send
latency p95 is 0.6 s; at 1.0 per second 33 % and 1.9 s; at **2.4 per second 56–80 % closed, p95 25.5 s, 3.5 % of sends exceed the 30 s budget** (model); at 3 per second the gate effectively never opens. A
measured 30 s run at 2.4 per second gave send latency p50 3.9 s and p95 14.4 s. Messaging availability is therefore **coupled to the security-command rate of the whole organization**, which is the open decision
OD-MSG-25 (accept and document in PB-09; shrink R-37's window first; or a security-reviewed per-conversation "projection-current" check for content commits, REASONED and not recommended until reviewed).

### 9.8 Edit and retract state machine (Authority-enforced; A-8)

The Authority, not the business API, decides: the target exists and is in the **same conversation and organization**; the actor is the **target's sender**;
the window is measured with **Authority time** against the organization policy flags (held in the Authority); allowed chains are
`Message → Edit* → Retract` (an edit always names the original message as its target; no edit after a retract; no retract of a retract; system
messages cannot be edited or retracted). A rejected transition returns a typed error and writes no leaf.

### 9.9 Lifecycle events

| Event | Behaviour |
|---|---|
| Organization membership removed, account suspended or deactivated (`DisableIdentityBinding`) | Participation checks fail at once (enabled binding is part of every decision); sessions are revoked by the existing command; the hub closes within the revalidation bound (§10.3) |
| Session revoked | Per-request validation fails; hub connection closed within the revalidation bound (§10.3) |
| Team membership change | No effect on groups (§5.6) |
| Conversation membership change | Authority command; effective at the projection barrier; `visible_from` and the epoch boundary fixed in the same transaction |
| Organization offboarding | §18 |
| Authority unavailable | Send and read fail closed (typed 503-class error); local unsent text is kept in memory; the hint channel may stay up but delivers nothing authoritative |
| Restored database | §9.6, §18.3, §30 |

---

## 10. Real-time notification architecture

Revised after independent review C-1…C-16 (§28). The first version recommended Azure SignalR Service as the production path. That contradicted the owner's
direction (no mandatory Azure-specific managed service; self-hosted and private-cloud deployments must work) and rested on a wrong claim. The revised
default needs **no new infrastructure**.

### 10.1 Options evaluated

| Option | Verdict |
|---|---|
| **ASP.NET Core SignalR hosted in the business API, WebSockets only, hints only** | **Recommended default** (owner preference of 2026-12-05; direction only, not formal approval). First-class in .NET 10, built-in keep-alive and reconnection, no external service. Multi-replica needs a hint bus (§10.5), not a SignalR backplane, because hints are idempotent, per user and sequence based. |
| SignalR with automatic fallback to server-sent events or long polling | **Single replica only.** Those transports need session affinity on more than one replica, and every poll or send passes through cookie validation and so makes an Authority call (C-8). |
| Server-sent events (.NET 10 `TypedResults.ServerSentEvents`) | Credible one-way alternative behind the same interface (C-14). Cookie auth on a GET with no CSRF concern; needs the same cross-replica bus and a lifetime and revalidation loop; one long request per tab (HTTP/1.1 limit about 6 per origin, unverified); cannot carry typing from the client. Choose it if the owner prefers no new framework (OD-MSG-4 option B). |
| PostgreSQL `LISTEN/NOTIFY` as the **bus** between replicas | **Recommended default bus** for more than one replica (§10.5). Not a transport to browsers. |
| Redis backplane | **Optional adapter** where Redis already exists. It drops messages while Redis is down and does not buffer (documented), which the sequence-based catch-up tolerates. |
| Azure SignalR Service | **Optional adapter only, never required.** It redirects clients to the service, so it changes the browser origin, the CSP `connect-src` (today `'self'`), the auth model (a service-issued token instead of the cookie), the PB-10 register (no row today) and prohibits `skipNegotiation`. Needs its own amendment, CSP entry, register row, Canada Central verification (**unverified**) and test matrix before any use. |
| Raw WebSockets | Rejected: rebuilds SignalR. |
| Polling only | Rejected as the primary path (violates "immediate"); retained as the **degraded fallback** (§10.6). |
| Existing real-time infrastructure | None exists. |

### 10.2 Principle

The channel says *"something is new for you"*, never *what*. After a hint the client reads through the normal, authorized API. A lost hint is repaired by the
next reconnect, focus or slow poll. The channel is never an authorization path: receiving a hint grants nothing and a forged hint reveals nothing. The
transport sits behind `IMessagingHintPublisher` so it can change without touching handlers.

### 10.3 Connection security (corrected: C-2, C-3, C-5, C-11)

- **A WebSocket upgrade is a GET.** The existing CSRF header check covers non-safe methods only, browsers cannot add custom headers to a WebSocket or SSE
  request, and CORS does not apply. So the cookie alone is not a sufficient control (verified in `BusinessAuthentication.cs`, MS docs).
- **Connect ticket (recommended).** A CSRF-protected `POST /api/v1/realtime/ticket` returns a **single-use ticket valid for 30 seconds**, bound to the
  session digest and protected with the shared Data Protection key ring; the client presents it in the first connection frame or subprotocol. Tickets are kept
  out of request logs (a token in a query string is logged by default, so the query-string form is not used).
- **Origin:** an **exact allow-list from configuration** (`WebSocketOptions.AllowedOrigins` plus a hub-level check), never derived from `Request.Host`.
  Cookies are `SameSite=Lax`, which does not stop same-site sibling origins, so the allow-list and the ticket are both required.
- The connection identity is the verified session (organization, user, session digest). It joins **exactly one** server-side group `user:{org}:{user}`; the
  client cannot name a group, a user or an organization.
- **Revalidation without keeping idle sessions alive (C-2).** `ValidateSessionAsync` updates `SessionLastSeenOn`; a 60-second revalidation per connection
  would therefore **refresh the idle timeout forever**. The hub uses a new **non-touching Authority "peek" validation** (an Authority change, §26), called per
  replica **batched by session digest** with jitter. It tolerates up to three consecutive failures (the hub is content-free) rather than aborting on a
  single 503. `BusinessAuthentication.ValidateSessionAsync` is private and takes a cookie context, so it is extracted into a port first.
- **Revocation bound (C-5).** SignalR does not revalidate users and a backplane delivers to clients, not to server code, so "close through the backplane"
  was wrong. The **bound is the peek interval** (default 60 s plus jitter) per replica. A `session.ended` message carrying the session digest, sent over the
  hint bus and handled by a local registry of connections by digest on each replica, is a **best-effort optimization** that normally closes the connection
  within a second or two. Content reads are authorized per request and stop immediately; residual exposure after revocation is one peek interval of a
  **content-free** hint.
- **Lifetime and reconnect storms (C-11):** maximum connection age 15 minutes **randomized ±20 %**; a custom `withAutomaticReconnect` with random jitter; on
  shutdown the server asks clients to reconnect after a random 0–30 s. Tested under C19-V-MSG-04.
- Tenant switch rotates the session (PB-08): the old connection is closed and the client discards scoped state.
- Limits: 3 connections per user, 1,000 per instance (configurable), client → server methods disabled except the optional typing hint (rate-limited 1 per 3 s),
  hub message size 4 KiB, no client-callable method that returns data. Hub methods and arguments are excluded from request logging and traces.

### 10.4 Events and catch-up (corrected: B-9, B-10)

| Event | Payload |
|---|---|
| `inbox.changed` | `{ stream: "messages" \| "notifications", sequence: <int64>, streamEpoch: <int> }` |
| `session.ended` | `{}` (client signs out of the shell state); **API-originated only today. An Authority-originated revocation (administrator disable, membership removal, an identity-provider back-channel logout) has no designed path to the API replicas (§35.1 item 3, §34.6 item 5)** |
| `typing` (optional, OD-MSG-8) | `{ conversationId, userId }` only |

Each user has a monotonic `sequence` per stream (`user_inbox_streams`), bumped in the **same business transaction** as the message commit or notification
insert (in `ORDER BY user_id` to avoid deadlocks on overlapping lock sets), so a hint can never precede its data. On any hint the client compares with its
last seen sequence and, if behind, calls `GET /api/v1/me/inbox/changes?stream=&after=`. Rules:

- The cursor advances **only to the sequence returned by `changes`**, never to the hint's value (a lagging read could otherwise lose an update).
- A `stream_epoch` increments on any restore or failover that could move the sequence backward. If the server's sequence is below the client's, or the epoch
  differs, the client treats it as a reset and refetches; "take the maximum" alone would suppress real hints after a restore.
- `changes` is served **from BusinessDb with no Authority call** (it returns conversation ids and head sequences for conversations in the caller's
  participant projection) and authorization happens at the **page read**. A conversation removed in the Authority but not yet in the projection can show a
  head sequence for the projection lag; it discloses no content, and the page read is denied. This keeps read fan-out inside the PB-09 envelope (B-8).
- The client coalesces fetches (at least one second apart). `last_read` is a per-user monotonic value written with `GREATEST` so two devices cannot regress it.
- **Unread** is informational: `COUNT(*) WHERE sequence > last_read AND sender <> me AND kind = 'Message'` over business rows (edit, retract and system
  leaves consume sequences, so arithmetic on heads is wrong), or per-conversation counters maintained in the finalize transaction.
- On connect and reconnect the hub sends the current sequences; duplicate hints are harmless; out-of-order hints are resolved by the rules above.
- **The bump is one set-based statement** for a group send: `SELECT … ORDER BY user_id FOR UPDATE`, then one `UPDATE` (**measured:** 41.7 sends/s against 12.4 for 49 single-row updates, 0 deadlocks in both when ordered, **131 deadlocks when unordered**, §34).
- **Reconnect storms are jittered:** the server asks clients to reconnect after a random delay of up to 5 s (**measured:** p95 260–366 ms without jitter, 5–7 ms with it).

### 10.5 Deployment portability architecture

**Hint publisher adapters (selected by configuration; none required):**

| Adapter | Use | Notes |
|---|---|---|
| `InProcess` | Dev, test and a single replica | No bus. SignalR may keep long-polling fallback on a single replica. |
| `PostgresNotify` (**default for more than one replica**) | Small production, Container Apps, Kubernetes, on-premises | `pg_notify('inbox_changed', user‖stream‖seq)` issued in the **same business transaction** that bumps the stream; delivered only after commit; 8,000-byte payload limit, same-transaction duplicates collapse; a full queue (about 8 GB) fails the commit, so it is monitored. **Measured (§34):** all of these behaviours confirmed; p95 5.8 / 14 / 22 ms at 10 / 100 / 306 notifications per second, 0 loss while connected, loss on disconnect (catch-up repaired 42 of 42 users); the Authority already has a dedicated-connection `LISTEN` template to copy (`AuthorityWorkNotificationListener`, §35.1). Each API replica holds **one dedicated `LISTEN` connection** and forwards to its local `user:{org}:{user}` group. `LISTEN` does not work through a transaction-mode pooler (use a direct session), and notifications are lost while a listener is disconnected; the sweeper and catch-up repair that (**unverified in this repository, to be tested in MSG-0**). |
| `Redis` | Optional where Redis already exists | Standard SignalR Redis backplane; loses messages while Redis is down; the catch-up tolerates it. Adds a PB-10 register row. |
| `AzureSignalRService` | Optional, own amendment | See §10.1. Never the default, never required. |
| `ServerSentEvents` transport | Alternative to the hub | Same bus. |

**The sweeper runs inside the API replicas, not the worker (C-4).** The worker is a separate process with no connections. A sweep that wins a row with
`FOR UPDATE SKIP LOCKED` on replica 1 reaches only replica 1's clients, so a hint is "published" only when it goes through the **bus**. Events raised
outside the API request path (document processing, exports) send `pg_notify` from their transaction; where that is unavailable the worst case is the
5-second sweep latency. **Not measured:** `LISTEN` through a transaction-mode pooler (expected unusable; keep the dedicated direct connection) and a full notification queue (§34.4).

**WebSockets only on multiple replicas (C-8).** Multi-replica deployments set the hub to WebSockets with `skipNegotiation`, so **no session affinity is
needed**. If a corporate proxy blocks the upgrade, the client degrades to the **coordinator's polling lane at 30–60 seconds**, not to SignalR long polling or
SSE (which need affinity and an Authority call per poll).

**Reverse proxy (C-9).** A separate `location /api/v1/realtime` in `nginx.web.conf`: `Upgrade` and `Connection` headers from a `map` at `http` level,
`proxy_http_version 1.1`, `proxy_buffering off`, a long read timeout, and no inherited `add_header Cache-Control no-store`. With more than one `api` replica
use a `resolver` and a variable so nginx re-resolves (**unverified**). CSP: `connect-src 'self'` should cover same-origin `wss`; Safari behaviour is
**unverified**, so test it or add an explicit `wss://` host.

**Azure Container Apps (C-10).** WebSocket and HTTP/2 are supported. Use `minReplicas` ≥ 2 and a CPU or memory scale rule (whether the HTTP rule counts open
sockets is unverified). Scale-in removes surplus replicas after a 300 s stabilization window; SIGTERM then SIGKILL at 30 s, so the hub drains with the
reconnect hint. **Dependency (corrected in revision 3, §35.1):** `BusinessDataProtection.cs` already supports a **shared file-system key ring** (`DataProtection:KeyRingDirectory`) and G23 test 5 proves two replicas decrypt each other's tickets in Docker; revision 2's statement that two replicas cannot decrypt each other's session ticket is **withdrawn**. What is missing is a **production-grade, encrypted-at-rest, provider-neutral** ring (encrypted shared volume, PostgreSQL key store with an externally held wrapping key, or Azure Blob and Key Vault). A multi-replica messaging claim in production depends on it (§35).

**Kubernetes and on-premises:** raise ingress read and send timeouts (60 s default), terminate TLS at the ingress, keep the hub on HTTP/1.1 upstream, and
treat TLS-inspecting proxies as a degrade-to-polling case.

| Environment | Transport and bus | Notes |
|---|---|---|
| Dev or single node | In-process SignalR, long-polling fallback permitted, no bus | nginx upgrade location, Origin allow-list |
| Small production, more than one replica, no Azure | SignalR WebSockets only, `skipNegotiation`, PostgreSQL NOTIFY bus (Redis optional), shared Data Protection ring (encrypted, provider-neutral, §35) | no affinity; fallback is polling |
| Azure Container Apps | as above, `minReplicas` ≥ 2, Blob and Key Vault ring | Azure SignalR Service only as an optional adapter after its own amendment |
| Kubernetes or on-premises | as the small-production row | optional Redis backplane where one exists |

**Residency (PB-10, C-15):** self-hosted SignalR stays inside the existing API and database boundary and needs no new register row beyond a note. Any managed
broker (Azure SignalR Service, Redis as a service) needs its own row and Canadian-region verification.

### 10.6 Amendment to ADR-PB-007 required (OD-MSG-4)

ADR-PB-007 decision 1 makes the coordinator the single transport and A1/SD-6 says the badge never polls. A push channel is a new transport, so a short
**Amendment A2** is required before MSG-2: (1) one hint connection per browser, owned by the app shell, and **where it lives (main thread or the dedicated
worker) stated explicitly**, outside the lane budget, as a reviewed capability under decision 3 (C-12); (2) it carries hints only and every read or write
remains a coordinator operation; (3) it is closed on logout, tenant switch and revocation; (4) when the channel is down, a **slow poll** (60 s, only while the
page is visible, the same rule as presence) replaces it, which supersedes "never polls" only for the Messages and notification badges while degraded (the
presence heartbeat already polls at 60 s and stops after 30 minutes idle); (5) a typed event contract and an architecture test forbid message content in hub
payloads; (6) **leader tab:** Web Locks (Safari 15.4, Chrome 69, Firefox 96) elects the leader and shares the connection by `BroadcastChannel`; because frozen
or discarded background tabs may hold a lock without running script (**unverified**), the leader publishes a **heartbeat on `BroadcastChannel`** (the
repository already uses it in `packages/i18n/src/broadcast.ts`) and followers take over on silence or on `visibilitychange`; on resume the client always
catches up from the stream sequence (C-13).

### 10.7 Notification privacy

In-application toast and badge only. Default text: "New message" plus the sender's display name, rendered **inside the authenticated application after the
authorized fetch**; no body preview by default (a per-user opt-in is OD-MSG-17). Hint payloads, titles and ARIA announcements never include a body,
conversation name, record title or filename. The per-user stream sequence reveals "someone wrote to you" to anyone who can observe the (authenticated,
TLS-protected) channel; that is acceptable and stated. Browser (Web Notifications), email, SMS and mobile push are **not** included; if later approved,
external notifications use the fixed text "You have a new message" without sender or conversation.

### 10.8 Verified, assumed and untested (transport)

- **Verified in the repository:** single-instance in-process nginx and API; the shared key-ring option and its unconfigured production state; per-request
  session validation that touches last-seen; CSRF middleware scope (non-safe methods); CSP `connect-src 'self'`; the Worker is a separate process.
- **Verified from documentation:** sticky-session rules; Redis backplane behaviour; SQL Server backplane is third-party only; Azure SignalR redirect and the
  `skipNegotiation` prohibition; Container Apps limits and lifecycle; PostgreSQL NOTIFY limits; WebSocket Origin guidance; .NET 10 server-sent events.
- **Unverified:** Azure SignalR Service in Canada Central; Container Apps idle WebSocket behaviour and whether the HTTP scale rule counts sockets;
  `LISTEN` through poolers; the JavaScript client's default reconnect schedule; Safari and `wss` under `'self'`; frozen-tab lock behaviour; Traefik, HAProxy
  and corporate proxy settings.
- **Untested:** every behaviour in this section, including revocation timing.

---

## 11. Durable delivery and notification consistency

### 11.1 Meanings

| State | Meaning | Source of truth |
|---|---|---|
| **Accepted** | The server validated the request | transient |
| **Sent** | Authority committed the message (sequence and time allocated); the sender can rely on it | Authority leaf |
| **Persisted** | The ciphertext row is `Committed` in BusinessDb | BusinessDb |
| **Available** | The recipient is a participant and the message is within their visible range | Authority decision at read time |
| **Notified** | A hint was handed to the channel | `user_inbox_streams.published_sequence` (informational) |
| **Delivered** | At least one of the recipient's clients fetched the message through the authorized API and acknowledged it | recipient state (informational) |
| **Read** | The recipient had the conversation open, visible and focused with the message on screen, and the client marked it read | recipient state (informational) |

"Delivered" and "Read" are **claims by the recipient's client**, not proof of receipt or comprehension, and are never used as evidence. "Read" is not
"understood". A failed push never prevents retrieval.

### 11.2 Mechanism

No per-event outbox table is needed. The stream sequence in `user_inbox_streams` **is** the durable record of "something is new for user U". After commit the
handler publishes best-effort through the hint bus (§10.5); a **leased sweeper running inside the API replicas** (`FOR UPDATE SKIP LOCKED`; not the worker,
which has no client connections, C-4) republishes through the **bus** any stream whose `published_sequence < current_sequence` older than 5 seconds.
Consequences: a message that never committed never raises a sequence (no phantom hint); a committed message always eventually produces a hint; duplicates
cannot distort counts because **unread is computed from business rows** (§10.4), never from counting events. The bump order and the cursor rules are in §10.4.

### 11.3 Receipts are untrusted

`delivered_up_to`, `read_up_to`, mute and archive state are business-side user state. A hostile BusinessDb can forge them. They are labelled informational
in the contract and in the UI help and are excluded from any integrity claim.

---

## 12. Extending existing C11 notifications

- Keep `user_notifications`, the inbox, the task inbox, the 99+ cap, and the rule "identifiers and a kind only, no actor". Messages are **not** stored in it.
- Single choke point: `IBusinessScope.InsertNotificationIfAbsentAsync` (used by every `NotificationWriter` producer) also bumps `user_inbox_streams` for stream
  `notifications`. One change covers ShareGranted, ShareScopeChanged, ShareRevoked, OwnershipReceived, Upload*, Export*, Import* with no producer edits.
- The shell badge subscribes to `inbox.changed` for `notifications`; the existing focus and navigation refresh stays as the fallback.
- Three separate things, three separate surfaces and counters:

| Kind | Surface | Counter |
|---|---|---|
| Person-to-person message | Messages workspace | Messages badge (unread messages or conversations, cap 99+) |
| System notification | Notification bell and PG-009 list | Bell badge (unchanged) |
| Actionable task | PG-009 task sections | existing task counts (unchanged) |

- Timing: the stream sequence and hint choke point belong in **MSG-2**; no producer is modified. Access-request outcome notifications remain intentionally
  absent (C11 R-10).

---

## 13. Presence, receipts and preferences

### 13.1 Presence

Reuse `user_presences`, `PresenceRules`, `GET /api/v1/presence` and `PresenceIndicator`. **The existing presence implementation is not changed by this
proposal.** Extend (subject to the decisions below):

- **Manual status** `Busy` and `DoNotDisturb` with an optional expiry, stored in a new small table keyed by user. A manual status overrides the idle and
  activity rules but **never the connection rule** (a person with no connection is Offline). `Offline` cannot be set manually.
- **Multiple devices and tabs:** unchanged (one row per user; latest heartbeat, greatest interaction).
- **Privacy and visibility:** only members of the same organization, only through the colleague-eligibility rule, never in audit logs or histories (C8 §16 rule).
  `Unknown` remains the answer for anything the caller may not see.
- **No invasive tracking:** only "seconds since last interaction" is sent, as today. No keystroke, window or content signal.
- **Do not disturb** suppresses toasts and sounds; unread counts and the Messages list still update. It never blocks delivery.
- **Push of presence changes is not built** (fan-out cost, little value): presence refreshes every 60 s while a presence-bearing page is visible, as implemented.

### 13.1A Presence: activity and connection as independent signals (OD-MSG-12)

**Findings (verified in `PresenceRules`, `presence.tsx`, `PresenceHandlers.cs`, C8 §16):**

- Today one computed state mixes two facts. **Connection** is a heartbeat within the 150-second TTL. **Activity** is interaction within 5 minutes. A missing
  heartbeat forces Offline; otherwise activity decides Available or Away.
- The client beats every minute, sends only "seconds since last interaction", **stops beating after 30 minutes without interaction**
  (`STOP_AFTER_MILLISECONDS`) and wakes with one early beat on interaction after 4 minutes idle. An idle but open tab therefore turns Offline about
  **32 minutes** after the last interaction; the 30-minute stop is a polling-cost rule, not a product rule.
- The owner's desired experience (Available while active, Away after 5 minutes, Offline after 10 minutes of inactivity, a disconnected session detected
  separately) cannot be expressed while the two facts are mixed. The recalled "10 minutes" is not what is implemented (§1.3).

**Recommendation:** keep the two signals independent and derive one display state. Activity and connection status should be **independent inputs**.

| Signal | Definition | Source |
|---|---|---|
| Connection | at least one live client: a heartbeat within 150 s now, or a hub connection within a 30 s grace | heartbeat or hub lifecycle |
| Activity | seconds since last interaction (greatest across devices) | client, as today |
| Manual status | Busy or Do not disturb, with optional expiry | user |

| Connected | Activity | Derived state |
|---|---|---|
| no | any | **Offline** (immediately on loss, within the heartbeat or grace bound) |
| yes | ≤ 5 min | **Available** |
| yes | > 5 min and ≤ `OfflineAfterIdle` | **Away** |
| yes | > `OfflineAfterIdle` | **Offline (idle)** |

`OfflineAfterIdle` is configurable with a default of **10 minutes**, which matches the owner's direction of 2026-12-05 (OD-MSG-12: Available during active use, Away after 5 minutes of inactivity, Offline after 10 minutes; connection status represented independently); the direction is **not formal approval**, and until approved today's behaviour (about 32 minutes) is
kept and nothing changes. Required client change if approved: the client tells the server explicitly when it goes idle past the threshold, so Offline-by-idle
no longer depends on the heartbeat stopping, and it keeps beating while the tab is open. Displaying "Offline" for a connected but idle person is a
presentation choice; the connection fact remains available to the hub for delivery decisions (a connected idle person still receives hints).

### 13.2 Receipts

Sent, Delivered, Read per §11.1. In a direct conversation the sender sees the three states; in a group the sender sees "Seen by N" (count only in V1). Per-user
setting "Send read receipts" (default on); an organization policy may turn receipts off entirely (OD-MSG-7). Symmetric: a person who turns receipts off
does not see others' read state.

### 13.3 Typing indicators

Ephemeral and optional (OD-MSG-8): a rate-limited client hint (`{conversationId}` only, never text) fan-out to current participants with a 6-second life, never
stored. Needs a fresh membership decision per fan-out (an in-memory participant set tied to the authorization revision, failing closed when stale). Recommend
**deferring typing to MSG-4 and shipping it off by default** at organization level.

### 13.4 Notification preferences

Per user: global Messages notifications on or off; do-not-disturb (§13.1); per-conversation **mute** (until a time or until turned on); show sender in toasts
(default on); show body preview (default off, OD-MSG-17); read receipts (default on). Group messages follow the same switches in V1. **Mentions** are a
designed hook (`mentions[]` in the sealed payload, a notification that overrides mute) but are **deferred** until the owner decides (OD-MSG-18). Browser, mobile and
email notifications: future, optional, not designed here.

---

## 14. Attachments and record references

### 14.1 Record references (can ship with MSG-5, no BL-DOCSEC-01 dependency)

- A reference is an element of the **sealed** payload: `{ kind: "recordRef", formRecordId }`. No title, field value, form name or filename is stored outside
  the envelope, and none appears in any hint or notification.
- **Sending:** the sender must currently be able to *discover* the record (Authority check at send); otherwise the send is refused. Sending never grants
  access and never changes a share.
- **Receiving:** the label is resolved only at read time through the existing authorized summary path, using the C11 §4.3 pattern (one `/me/access`
  enumeration per page). A recipient without access sees "An item is no longer available" with no hint that the record exists (the PG-065 concealment rule).
- **Following the link** goes to `/app/records/{id}`; Authority authorization, record challenges (C15), Concealed mode and share limits all apply there.
- **Deleted, archived, restricted or no-longer-accessible record:** the generic unavailable label; the reference is retained in the message history.
- A sender who can manage access may be offered a one-click path to the existing sharing dialogue after sending a reference to a person without access. It
  is a suggestion, never automatic.

### 14.2 Documents (MSG-5, gated by BL-DOCSEC-01)

| Model | Design | Constraint |
|---|---|---|
| **Existing document reference** | `{ kind: "documentRef", fileAttachmentId }` in the sealed payload; same rules as a record reference; per-document Authority read check at open and download; backend-mediated download only | Reusable once record references exist |
| **New conversation attachment** | New resource kind `conversation_attachment` whose parent is the conversation (not a record). Upload through the existing resumable session, scan, quarantine and encryption pipeline; Authority-allocated attachment identity (BL-DOCSEC-01 §11.1); access = conversation read within the participant's visible range; the uploader may retract; retention follows the conversation; versions are immutable | The upload session is bound to a record and field today; it must be generalized to a parent kind. Do not assume record-ownership semantics for a conversation attachment. |

- **Levels:** Secured only in V1. **Protected** attachments wait for BL-DOCSEC-01's decisions on PIN semantics (a conversation attachment has no owner PIN
  authority). **Sealed** attachments are excluded: sealing needs an out-of-band secret per file and prevents server scanning.
- Malware scanning, quarantine, fail-closed behaviour, revocation (removal ends access; no recall), historical versions, retention, legal hold and
  offboarding all follow the document pipeline unchanged. Nothing is bypassed to make attachments easier.
- **Recommendation (OD-MSG-15):** deliver attachments in MSG-5 after BL-DOCSEC-01 reaches an approved design; do not start MSG-5 on an unresolved dependency.

---

## 15. Editing, deletion, retention and governance

| Action | Behaviour |
|---|---|
| **Edit** | Sender only, within an edit window; creates a new `Edit` leaf pointing at the original (append-only). Participants see the latest text with an "edited" marker; the original and every revision stay sealed and retained. Default window 15 minutes (OD-MSG-9). |
| **Delete for me** | Hides the message or conversation from the caller's view (`hidden_before_sequence`, user state). No effect on others, retention or holds. |
| **Retract for everyone** | Sender only, within a window (default 24 hours); creates a `Retract` leaf. Participants see "Message removed". The ciphertext is **kept** under retention and hold; it is simply not shown. Can be disabled by organization policy. |
| **Archive conversation** | Per participant, reversible, no deletion. |
| **Delete conversation** | "Delete" is only hide-for-me. Physical destruction happens only through retention disposition (below). |
| **Retention** | New policy subject `ConversationMessages`, configured by the organization; absent policy means retain indefinitely (the C16 rule). Disposition uses the existing two-person purge workflow and reports honestly (C17 categories). |
| **Legal hold** | Organization-scope holds already block disposition. New scopes `Conversation` and `Person` (custodian) are proposed (OD-MSG-10) so a hold can name a conversation or everything a person sent or received. A hold is observed at execution time, never bypassed by delete or retract. |
| **Administrative access** | None by role. The governance options G0–G4, their trade-offs and the recommendation (G0 plus preservation-only holds in V1) are in §15A; **OD-MSG-11 is not approved.** Never a self-service role. |

No recall of content that was viewed, copied or downloaded is claimed (§25). Every action is audited with new catalogue actions (`CONVERSATION_CREATED`,
`CONVERSATION_PARTICIPANT_ADDED`, `…_REMOVED`, `MESSAGE_SENT`, `MESSAGE_EDITED`, `MESSAGE_RETRACTED`, `MESSAGE_READ_STATE_CHANGED` not audited, record and
document reference and download events). Audit **never records message text**; a message-read audit event records access, not content.

### 15A. Governance access to message content (decision matrix; **none approved**)

Principle for every option: **no standing role and no unrestricted administrator access.** Organization Owners, Security Administrators, System
Administrators, Designers and Security Auditors never read content by role. Any access is an Authority-journalled, scoped, time-limited grant, never a
business-database flag, and every use is audited (who, which conversation and range, justification code, approvers, time, outcome; **never the text**).

| Option | What it is | Security | Privacy | Operations | Audit | Residual risk |
|---|---|---|---|---|---|---|
| **G0 No governance access to content** | Participants only. A legal hold preserves ciphertext; nobody can read it without being a participant | Strongest: no insider or coerced-administrator path | Strongest | Cannot answer an e-discovery order or an internal investigation; a hold may preserve content nobody can disclose | Simple | The organization may be unable to meet a lawful demand; pressure to add a worse back door later |
| **G1 Explicit authorized compliance access** | One named holder of a dedicated permission may open named conversations with a recorded justification | One point of abuse or compromise | Weak: one person can read private conversations | Fast | Full audit, but after the fact only | Insider abuse; one coerced approver |
| **G2 Dual approval** | A requester and a different approver, both holding the permission; neither approves their own request | Good: two people must collude or be compromised | Better: two checks | Slower; needs two available people and a separation-of-duties rule | Both identities recorded | Collusion; approver fatigue |
| **G3 Time-limited investigation access** | Access to named conversations and a stated date range that expires automatically (default 7 days, maximum 30) and can be revoked | Strong when combined with G2: bounded blast radius | Bounded | Expiry and renewal rules | Grant, each read and expiry audited | Copies taken during the window |
| **G4 Legal-hold and regulated-disclosure workflow** | A hold names conversations or custodians; disclosure is a **governance export** produced under a legal basis (case reference), dual-approved, scoped to the hold, signed manifest, delivered through the existing C17 governance export path | Strong: content is never opened interactively, only exported | Bounded to the order | Heaviest to build; matches how real orders work | Complete chain: order reference, approvals, export manifest | The export copy leaves the system and cannot be recalled |

**FIDO2 step-up:** recommended for every content-access path (G1 to G4): fresh passkey step-up for the requester **and** the approver at request, at
approval and at each open or export, using the existing G27 step-up service. A step-up is never a substitute for authorization, and where the provider cannot
attest freshness the operation fails closed (PB-08).

**Participant notice** (after the fact, or none to avoid tipping off an investigation) is an owner and legal decision. Recommendation: the audit record is
visible to Security Auditors; participant notification is configurable per organization, default **notify after the grant expires** unless a legal hold forbids
it.

**Revision 3:** the owner asked that dual-approval, time-limited governance access be investigated as a preferred direction (OD-MSG-11, **not authorized**). The full design (separation of duties, policy, scope, step-up, audit integrity, legal holds versus read authorization, export controls, emergency access, and whether an organization can disable it) is §32; this matrix remains the option summary.

**Recommendation (OD-MSG-11, not approved):** V1 = **G0 plus preservation-only legal holds**. Design the Authority grant so G4, composed of G2 and G3, can be
added in MSG-6 or later **without changing the message format**: Authority command `GrantConversationDisclosure` (named conversations, range, expiry, case
reference, two distinct approvers, step-up), a read decision `ReadForDisclosure` that returns only the granted range and **never widens a participant's own
range**, and a disclosure export that never exposes keys. The only V1 obligation is not to foreclose that path.

---

## 16. Message search

| Capability | V1 | Why |
|---|---|---|
| Conversation list search by participant name | Yes, server-side (directory data, not message content) | Not confidential content |
| Group name search | Yes, **client-side** over the user's own decrypted conversation list | Group names are encrypted; the list is bounded |
| Search within loaded messages | Yes, client-side over the decrypted page window, labelled "loaded messages" | No server index |
| Full-history message content search (server) | **No** | ADR-PB-004: Confidential values are not searchable; no plaintext index, token or n-gram |
| Search after revocation, deletion, under hold | Not applicable in V1 | a client can only search what the Authority has just allowed it to read |

Existing gated search capabilities (Option C indexed search, field search approvals) are **not activated** and are not extended to messages. Any future
message search needs its own ADR amendment, an Authority-owned design and independent review.

---

## 17. Abuse prevention and operational security

| Control | Proposal |
|---|---|
| Format | **Plain text only** in V1: no HTML, no Markdown, no rich text. Rendering uses text nodes only (no `dangerouslySetInnerHTML`; an ESLint rule and a test enforce it). Newlines preserved. |
| Size | ≤ 4,000 Unicode characters and ≤ 16 KiB UTF-8 after normalization; bucket padding (§6.3) |
| Links | Shown as inert text; http/https links become anchors with `rel="noopener noreferrer"` and an "opens outside EnterpriseForms" interstitial for external hosts; no link previews or fetching (no SSRF) |
| Send rate | 30 messages per minute and 300 per hour per user (configurable); stricter first-contact limits for new conversations (10 per hour) |
| Groups | ≤ 50 participants; ≤ 100 groups created per user per day |
| Enumeration | colleague lookup rules (§5.2); identical responses for unknown, disabled and cross-organization ids on every conversation endpoint (concealment-safe 404) |
| Connections | §10.3 limits; connection exhaustion handled by a hard per-instance cap and a metric |
| Mentions | not in V1 (§13.4), so no unauthorized-mention vector yet |
| Attachments | existing upload limits, quotas and scanning, only when MSG-5 ships |
| XSS, injection | text-only rendering; Problem Details with codes only; parameterized EF queries; CSP unchanged |
| Logging | no bodies, names, refs or hub arguments in logs, traces, metrics, exceptions or URLs; an architecture test and a log-scan integration test (the PB-04 non-disclosure pattern) |
| Spam | per-user quotas, a platform kill switch per organization (`messaging.enabled`), and audit of bulk first-contact patterns |

---

## 18. Import, export, retention and recovery

### 18.1 Exports and imports

- **C12 Export Centre:** messages are **not** part of any record export. A person may later export "my conversations" as its own scope (their visible range,
  decrypted for them, signed manifest, audit), MSG-6 optional. No record export silently includes private messages.
- **Governance exports (C17):** a deliberately separate, two-person, legal-basis path (OD-MSG-11); not in V1.
- **C13 imports and C17 migration packages:** conversations are **excluded** from import and migration in V1. A migration of message history would need re-registration
  of participants and Authority sequence allocation and is a separate decision.

### 18.2 Offboarding (C17)

Add a disposition category `ConversationMessages` and `ConversationAttachments`. Offboarding freezes all conversations (read-only), exports nothing by default,
revokes membership with the organization, then disposes under retention and legal-hold evaluation with an honest report (deleted, retained by hold, retained as
evidence). Authority leaf and journal evidence follow the existing immutable-evidence rules.

### 18.3 Backup, recovery and G14

**Revision 3:** the ciphertext durability options, ordering and acknowledgement rules, the inconsistent-restore detection matrix, key recovery and the RPO and RTO statements are in §33; the sequence-base and "recovered, unattested" rules are in §9.4. This subsection is the summary.

BusinessDb, AuthorityDb, blob storage and key versions recover as today. For messaging: a BusinessDb restored behind the Authority leaf registry leaves leaves
without rows, which show "unavailable" per message and raise an integrity incident (§9.5), and conversations whose business head is **ahead** of the Authority head
are quarantined (§9.4). The security-journal revision is monotonic, but that protects **membership**, not message heads: revision 1 claimed it also stopped an
older Authority state being substituted, and review A-6 and B-5 showed it does not. Message heads therefore need chained leaves and archived, externally
receipted checkpoints (§9.4), and after an AuthorityDb restore a sequence is never reused. A restored membership edge for a removed participant is impossible:
the journal replays the removal, with `visible_from` carried in the event body. Add messaging heads and chains to the DR-01…DR-36 inventory **now**, not at
MSG-6, because G14 is a P0 gate (B-13). Ciphertext durability is OD-MSG-23 (§30). This proposal changes no recovery behaviour.

---

## 19. User interface

### 19.1 Reference mock mapping (`images/bl-msg-01-owner-reference-mock.png`)

The owner mock (conversation list left, conversation right, composer below) is adopted as the desktop layout. Points to settle:

| Mock element | Proposal |
|---|---|
| "Messages" header, "2 unread" pill | Keep. The pill is text, not colour only; the accessible name reads "2 unread messages". |
| Icon button top right (new conversation) | Needs a visible tooltip and accessible name "New conversation"; same action as a "New" button on small screens. |
| Conversation rows (initials avatar, name, preview, unread pill) | Keep initials avatars (no image upload in V1). The **preview line** shows "New message" only when the preview opt-in is off (default), not the body. |
| Header "Available" with green dot | Reuse `PresenceIndicator` (colour plus text, never colour only). |
| Green shield-with-tick in the header | **Remove or redefine.** A tick implies the recipient's identity was verified, which does not exist. If kept, it means only "Encrypted" and carries that text. |
| "Encrypted conversation", "Encrypted message" | Wording must be honest: "Encrypted by EnterpriseForms" with a help link explaining application-level encryption, who can read (participants, never database readers), and that it is not end-to-end. Never "end-to-end" or "only you two can read this". |
| Sent bubble colour and "Read" label | Validate bubble foreground/background contrast with the PB-14 token pairs; "Read" follows §11.1 and degrades to "Delivered" or "Sent". |
| Composer "Write a secure message…" | Label "Write a message" (visible label for assistive technology), Enter sends, Shift+Enter newline (a per-user setting for the opposite) |
| Disabled grey Send | Disabled when empty or over the limit; the reason is announced |

### 19.2 Workspace

- **Navigation:** a **Messages** entry with an unread badge; the existing notification bell stays, separate, for system notifications.
- **Conversation list:** search; "New conversation"; direct and group together by last activity (a filter for groups); unread indicators; muted indicator; presence for direct rows.
- **Conversation view:** header (name or participant, presence, encryption note, settings), date separators, sender names in groups, timestamps through the shared
  formatter, delivery or read marks for the sender's last messages, record and document reference cards, system messages (added, removed, renamed), composer.
- **New conversation dialogue:** search colleagues (≥ 2 characters), select one to open a direct conversation or several to start a group, optional name, "Start".
- **Settings drawer:** mute, notification preferences, participants (Admins: add, remove, promote), archive, leave.
- **Empty and error states:** no conversations; "Messaging is unavailable right now" for Authority or KMS outage (nothing partial rendered); a locked or
  quarantined range shows "Some messages could not be verified" with no detail.

### 19.3 Responsive and accessible

| Width | Layout |
|---|---|
| ≥ 1024 px | Two panes as in the mock |
| 640–1023 px | Two panes, narrower list; the settings drawer overlays |
| < 640 px | Single pane: list → conversation with a Back control; composer sticky; no horizontal scroll at 320 px or 400 % zoom |

```
 phone: list                         phone: conversation
 ┌───────────────────────┐           ┌───────────────────────┐
 │ Messages  2 unread  ⊕ │           │ ← Sarah Mitchell  ● ⋮ │
 │ [Search conversations]│           │  🔒 Encrypted by EF ? │
 │ SM Sarah Mitchell   2 │           │      Can you review…  │
 │ DC David Chen         │           │           Yes, I'll…▌ │
 │ MT Marie Tremblay     │           │ [Write a message…] ➤  │
 └───────────────────────┘           └───────────────────────┘
```

- The message list is a labelled region; new messages are announced politely ("New message from Sarah Mitchell", no body), suppressed in do-not-disturb; focus is
  never stolen; reduced motion honoured; keyboard: list navigation with arrows, Enter opens, Esc closes drawers, composer reachable in one Tab from the list.
- Dark mode and spacing through the existing tokens. Reuse `Dialog`, `Badge`, `Button`, `PresenceIndicator`, `Select`, `DataTable` conventions and the shared
  form-control standard (§4Z). New generic primitives (avatar chip, message list, composer textarea) are added to `packages/ui` under the same standard, not
  styled inside the feature. No unrelated page is redesigned.

---

## 20. Localization

- All labels, system messages, errors, ARIA announcements, tooltips and the encryption explanation are `en` and `fr` catalogue entries with identical keys
  (C-229, C-233), written in Canadian English and Canadian French, added to `canadian-spelling.json`, with no assumption about how many interface languages
  exist: lookups use `INTERFACE_LANGUAGES` and the resolver from `packages/i18n`. BL-LANG-02's `en-GB`, `en-US` and `fr-FR` packs then inherit the
  messaging catalogue through its pack and override mechanism with no messaging change.
- System messages ("X was added") are stored as codes and parameters and rendered at read time in the reader's language, never as stored prose.
- Timestamps and numbers use the user's resolved formatting preferences (C8 M3).
- User-authored text is never translated, never sent to a translation service, and keeps its language. Automatic translation is out of scope.
- Dependency: none blocking on BL-LANG-02; MSG-3 must follow whichever pack API is on `main` at that time.

---

## 21. Implementation work packages

Revision 3. Estimates are **agent-hours (best / expected / worst)** and elapsed hours with two or three lanes (about 40 % of agent-hours, the convention in the BL-LANG-02 proposal). They are estimates, not
commitments. Revision 2 totalled 112 / 170 / 270; revision 3 totals **120 / 183 / 291 for the core and 142 / 221 / 355 with the two conditional packages**. The increase comes from the findings of §34 and §36
(a messaging checkpoint stream, chained voids, epoch-closure handling, the binding and session-row locks, the restore rule), the E3 amendment becoming its own package, and the closing items of §34.6. **Shared
platform items (§35) are not included** and are listed separately; the hint bus and the session peek may be built inside MSG-2 or extracted, and are not double counted. No messaging work has been measured
beyond the database-level experiments of §34.

| WP | Scope | Model | Agent-h | Elapsed h |
|---|---|---|---|---|
| **MSG-0** Feasibility (**done at the database level**, §34) | Lock protocol, ordering, idempotency, abort fence, partial failure, `LISTEN/NOTIFY`, gate coupling; this revision's reviews. Actual: about 3 agent-hours in about 30 minutes of elapsed time | Opus High, Sonnet High | done | done |
| **MSG-0b** Closing items | §34.6 items 1–7: real-Authority benchmark (folded into the start of MSG-1), pooler test, 500 per second, queue failure mode, real PITR, revocation path design, KMS throughput | Opus High | 4 / 6 / 10 | 2 / 3 / 5 |
| **E3-A** E3 amendment and independent review | The contents of §36.2 (decisions E3-D15…D18, vectors, TH rows), written by the E3 owner, then review V2-IND-01 | Opus High | 6 / 10 / 16 | 3 / 5 / 8 |
| **MSG-1** Durable encrypted foundation and Authority | `Conversation` resource and commands, SpiceDB definition, `ReadConversationRange`, `CommitConversationMessage` (binding and session rows `FOR SHARE`), `AbortMessage`, `RegisterConversationEpoch` with `EPOCH_CLOSED` and `STALE_KEY`; **chained** leaves, voids and tombstones; **messaging checkpoint stream** and archive; sequence-base rule; Envelope v2 kind and purpose; send with fingerprint and no re-seal; history and direct endpoints; colleague lookup; reconciler under its own credential | Opus High | 28 / 42 / 68 | 11 / 17 / 27 |
| **MSG-2** Real-time and C11 integration | hub, connect ticket, Origin allow-list, non-touching peek validation, leader tab, hint publisher with `InProcess` and `PostgresNotify`, sweeper in the API, set-based bump, catch-up with stream epoch, `InsertNotificationIfAbsentAsync` choke point, nginx, jittered reconnect | Opus High (hub security), Sonnet High (badge) | 14 / 23 / 37 | 6 / 9 / 15 |
| **MSG-3** Direct messaging UI | Messages workspace, composer with queued "Sending…", history, unread, mute, new-conversation dialogue, shell entry and badge, `en`/`fr` | Sonnet High | 14 / 20 / 30 | 6 / 8 / 12 |
| **MSG-4** Groups, presence and preferences | group commands and UI, system messages, the two presence signals (§13.1A) with the owner's thresholds, manual status, receipts, preferences, optional typing | Opus High + Sonnet High | 18 / 28 / 44 | 7 / 11 / 18 |
| **MSG-5** Record references and attachments | record references first; attachments after BL-DOCSEC-01 approval (OD-MSG-15) | Opus High | 14 / 22 / 36 | 6 / 9 / 16 |
| **MSG-6** Retention, legal hold and integration | retention subject, hold scopes, chained voiding and disposal of leaves, offboarding and DR inventory, own-conversation export, audit explorer entries, docs and help, C19 register rows | Sonnet High with an Opus security review | 16 / 26 / 42 | 6 / 10 / 17 |
| **MSG-X** Cross-cutting | the next independent AI review round, DR rehearsal preparation, matrices and boundary reports | Sonnet High | 6 / 6 / 8 | 2 / 3 / 3 |
| **Core total** | | | **120 / 183 / 291** | **48 / 73 / 116** |
| *Conditional* **MSG-G** Governance content access | §32: `GrantConversationDisclosure`, `ReadForDisclosure`, dual approval, step-up, disclosure export (only if OD-MSG-11 is approved; depends on the step-up capability of §35) | Opus High | 14 / 24 / 40 | 6 / 10 / 16 |
| *Conditional* **MSG-A** Ciphertext archive | §33 option B: immutable archive, ordering and acknowledgement, restore tests (only if OD-MSG-23 option B is approved) | Opus High | 8 / 14 / 24 | 3 / 6 / 10 |
| **Total with both** | | | **142 / 221 / 355** | **57 / 88 / 142** |

**Shared platform items proposed in §35 (separate from the totals; owner authorization needed for each):** session peek 5 / 8 / 14; provider-neutral Data Protection ring 6 / 10 / 18; hint bus without the hub 8 / 14 / 24; local
revocation registry 6 / 10 / 18; provider-independence ADR and capability profile 10 / 16 / 28; generic OIDC 28 / 44 / 75 (Entra profile adds 16 / 26 / 45); step-up and gate replacement 24 / 40 / 70; messaging DR inventory
6 / 10 / 18; messaging checkpoint increment 3 / 5 / 9.

**Dependency ordering (revised).** (1) Owner decisions OD-MSG-5, -6, -23, -25 and the MSG-0b items 6 and 7; E3-A in parallel. (2) MSG-1 (needs E3-A and the closing real-Authority benchmark). (3) MSG-2 (needs the
peek, the hint bus contract, Amendment A2 to ADR-PB-007 and, for a multi-replica claim, the production Data Protection ring). (4) MSG-3 and MSG-4 (follow BL-LANG-02's pack API on `main`). (5) MSG-5 (record
references independent; attachments wait for BL-DOCSEC-01). (6) MSG-6, then MSG-G and MSG-A if approved. Production assurance additionally depends on the open EnterpriseForms items that messaging does not close
(production identity assertion validation, Managed HSM, G14 rehearsal) and the self-hosted equivalence decision of §35. Each package ends with the feature ownership and contract matrix and the dependency-boundary
report required by CLAUDE.md §10.

Acceptance criteria are in §22.1 (AC-MSG-01…AC-MSG-40, plus AC-MSG-41…AC-MSG-48 added in revision 3), mapped per package in the proposed PR descriptions.

---

## 22. Targeted verification strategy

Streamlined per C-238: each package runs build, type checking, targeted tests of the changed behaviour, the critical security tests of the changed area and one
focused end-to-end smoke; hosted CI is the integration gate. Full Stage B only on explicit release authorization (C-131). **No mandatory security,
authorization or integrity test is deferred to save time.**

### 22.1 Acceptance criteria (AC-MSG-nn) and where they run

| Id | Criterion | Package | Runs |
|---|---|---|---|
| 01 | One direct conversation per pair; concurrent create resolves to one | MSG-1 | unit + Authority integration |
| 02 | No plaintext column or log line contains a message body; schema and log-scan tests | MSG-1 | targeted (every PR) |
| 03 | Round-trip seal and open; wrong AAD, tampered tag, wrong epoch, wrong organization fail; known-answer vectors | MSG-1 | targeted |
| 04 | Authorized participant reads; non-participant, other-organization, disabled and removed user denied with concealment-safe 404 | MSG-1 | targeted + Stage B class |
| 05 | Hostile BusinessDb: inserted participant, moved message, swapped ciphertext, deleted middle message, truncated tail, restored old snapshot: each detected, none discloses | MSG-1 | targeted (Authority integration) |
| 06 | Send idempotency by `clientMessageId`; replay returns the same sequence; ordering by Authority sequence under concurrent senders | MSG-1 | targeted |
| 07 | Crash between Authority commit and row finalize is reconciled; missing row quarantines the range | MSG-1 | targeted fault injection |
| 08 | Hub requires a valid session; wrong Origin refused; client cannot join groups; payload contains no content (contract test) | MSG-2 | targeted |
| 09 | Session revoked or identity disabled: connection closed within one validation interval; reads denied at once | MSG-2 | targeted |
| 10 | Offline recipient, reconnect, duplicate and out-of-order hints: unread counts exact | MSG-2 | targeted |
| 11 | Notification producers raise `notifications` sequence once; no duplicate rows; badge consistent | MSG-2 | targeted |
| 12 | Hub down: polling fallback works; no message loss | MSG-2 | Playwright smoke |
| 13 | Multiple tabs share one connection; second device syncs read state | MSG-3 | Playwright |
| 14 | Unread, mute, history paging, large conversation window bounded | MSG-3 | targeted |
| 15 | Keyboard, screen-reader announcements, 320/768/1440 px, 200 %/400 % zoom, dark mode, axe | MSG-3 | targeted axe; manual deferred to C19 |
| 16 | `en` and `fr` key parity; no hard-coded language list; Canadian spelling check | MSG-3 | CI |
| 17 | Group add shows only later messages; removal ends all access; last Admin rules; team snapshot | MSG-4 | targeted + Stage B class |
| 18 | Manual presence and do-not-disturb suppress toasts but not counts | MSG-4 | targeted |
| 19 | Receipts and typing carry no text; organization switch-off honoured | MSG-4 | targeted |
| 20 | Record reference: no access grant, concealment, deleted, archived and challenged records | MSG-5 | targeted |
| 21 | Attachment: scan, quarantine, authorized download, revocation, version, offboarding | MSG-5 | targeted |
| 22 | Edit and retract keep originals; legal hold blocks disposition | MSG-6 | targeted |
| 23 | Retention policy and purge, offboarding categories, own-conversation export | MSG-6 | targeted |
| 24 | Authority unavailable and KMS unavailable fail closed; no partial render | MSG-1, MSG-3 | targeted |
| 25 | Rate limits and size limits; plain-text rendering and no HTML | MSG-1, MSG-3 | targeted |
| 26 | Cross-organization messaging impossible by any path | MSG-1 | targeted (mandatory) |
| 27 | Organization Owner, Security Administrator and Designer have no content access | MSG-1 | targeted (mandatory) |
| 28 | Restore: removed participant stays removed; no obsolete grant revived | MSG-6 | DR rehearsal (C19) |
| 29 | Capacity: 500 users, send p95 < 1 s, page p95 < 1 s, hint p95 < 2 s (proposed budgets, unverified) | MSG-2/3 | staging PB-09 |
| 30 | Architecture tests: feature boundaries, one table owner, coordinator-only transport apart from the hint channel | every package | CI |
| 31 | Lock protocol: a message commit takes no organization `FOR UPDATE`; lock order organization → conversation; no deadlock under concurrent membership and send | MSG-0, MSG-1 | targeted concurrency + benchmark |
| 32 | Retry with the same `clientMessageId` reuses the stored ciphertext, never re-seals; different fingerprint returns 409; Authority idempotency identity (conversation, messageId, digest) | MSG-1 | targeted |
| 33 | `AbortMessage` tombstone: a commit delayed past reconciler expiry returns `Aborted`; no leaf with a quarantined row | MSG-1 | targeted fault injection |
| 34 | Messaging p95 under concurrent record creation at 2.4 per second; send during a closed gate shows "Sending…" and succeeds on retry | MSG-0, MSG-3 | benchmark + Playwright |
| 35 | Leaf state `Voided`/`Disposed`: a missing row yields a per-message placeholder, a digest or sender mismatch fails the page; physical purge requires `Disposed` | MSG-1, MSG-6 | targeted |
| 36 | Chain and head checkpoint: restore of AuthorityDb to an earlier point never reuses a sequence and quarantines conversations whose business head is ahead | MSG-1, MSG-6 | DR rehearsal + targeted |
| 37 | Authority derives the sender; no `sender` or `actorId` accepted from the API; the envelope header is validated (kind, purpose, version floor, registered epoch, nonce uniqueness) | MSG-1 | targeted |
| 38 | Authority clamps `ReadConversationRange` to `visible_from` and `removed_after_sequence`; a compromised API that ignores the clamp receives no earlier leaves | MSG-1, MSG-4 | targeted |
| 39 | Non-touching session peek does not extend the idle timeout; revocation closes the connection within the bound on two replicas; connect ticket is single-use, 30 s, session-bound; wrong Origin refused | MSG-2 | targeted, two-replica |
| 40 | Hint bus: `PostgresNotify` delivers across two API replicas; a listener disconnect is repaired by the sweeper and catch-up; stream epoch resets after restore | MSG-2 | targeted, two-replica |

**Added in revision 3 (from §34 and §36):**

| Id | Criterion | Package | Level |
|---|---|---|---|
| AC-MSG-41 | A message cannot commit after `DisableIdentityBinding` or a session revocation commits (race test, 0 violations in at least 200 iterations against the real Authority) | MSG-1 | targeted + stress |
| AC-MSG-42 | The post-lock gate re-read is non-locking; an architecture test rejects a locking read of the organization row from a content commit; 0 deadlocks against membership commands | MSG-1 | targeted |
| AC-MSG-43 | After a simulated AuthorityDb restore the next sequence is above `max(checkpoint, highest business sequence)` and no sequence is reused; an inflated business sequence is capped and quarantined | MSG-1 | targeted |
| AC-MSG-44 | Voids, disposals and aborts are chained entries; deleting or editing one is detected by the independent verifier | MSG-1 | targeted |
| AC-MSG-45 | `EPOCH_CLOSED` and `STALE_KEY` outcomes lead to an abort and a new message id, never to a re-seal under the old key; an unregistered or substituted epoch is refused | MSG-1 | targeted |
| AC-MSG-46 | A group send updates the inbox streams with one ordered set-based statement; 0 deadlocks under 16 concurrent senders | MSG-2 | stress |
| AC-MSG-47 | Messaging availability is measured while organization security commands run at 0.5, 1.0 and 2.4 per second and reported against the §9.7 model (OD-MSG-25) | MSG-1 | PERF |
| AC-MSG-48 | Restore matrix DR-MSG-01…10 (§33.7) passes on a rehearsal: restored-behind stores are detected, nothing is substituted, no revoked participant regains access | MSG-6 | DR rehearsal |

### 22.2 Proposed Stage B classes (run only on release authorization)

`MessagingAuthorizationTests`, `MessagingHostileDatabaseTests`, `MessagingRealtimeRevocationTests`, `MessagingGroupHistoryTests`, `MessagingRetentionTests`.

### 22.3 Proposed rows for the C19 deferred register (not added here, to avoid conflicting with parallel PRs)

| Proposed id | Item |
|---|---|
| C19-V-MSG-01 | Full Stage B classes above on a fresh stack |
| C19-V-MSG-02 | Playwright: two users, two browsers, send, hint, read, reconnect, revoke, in `en` and `fr`; web and narrow viewports |
| C19-V-MSG-03 | PB-14 viewport and zoom, axe on every messaging page; manual NVDA and VoiceOver (live-region announcements, composer, list) |
| C19-V-MSG-04 | PB-09 messaging load: 500 users, burst sends, group of 50, hub reconnect storm, Authority and KMS outage |
| C19-V-MSG-05 | Azure staging: Container Apps WebSocket behaviour with two or more replicas, the PostgreSQL hint bus and shared Data Protection ring (Azure SignalR Service only if the optional adapter is ever approved, with its PB-10 register row) |
| C19-V-MSG-06 | DR rehearsal including leaf-registry-ahead-of-business-database and removed-participant replay |
| C19-V-MSG-07 | Fresh read-only AI security and cryptography review of the envelope extension and Authority commands (§23.3) |

### 22.4 Capacity assumptions (to measure, not promise)

PB-09 sets 500 active users and 50 sustained requests per second platform-wide. Revision 1 counted one Authority call per send and per page; review B-8 showed
that **read fan-out** was missing: 10 sends per second into 50-member groups can cause up to about 490 `changes` calls and up to 490 page reads per second,
and even at an average group size of 5 that is about 40 requests per second. Revised planning assumptions: peak 10 messages per second platform-wide, average
group size 5, maximum 50; `changes` served from BusinessDb with **no Authority call**; client fetches coalesced to at least one second apart; one Authority
call per send and per page read; the organization gate and receipt verification inside every Authority call; one KMS unwrap per active (conversation, epoch)
per replica per 60 seconds with single-flight; a reconnect storm after a deploy. A hot-group bound is a candidate control. **Measured at the database level in MSG-0 (§34):** the hint bus delivered 306 notifications per second with 0 loss (p95 22 ms), which is about six times the 50 per second needed at the planning rate; the `changes` query took 0.35 ms; the proposed commit protocol sustained 29 messages per second at p95 36 ms under organization-lock contention. These are database-level figures on one shared host with a synthetic critical section. They remain inputs to the PB-09 staging benchmark, **not guarantees**, and the real Authority path is not yet measured.

---

## 23. Technical self-review

Author's review, same session; not independent. **Revision 2 note:** the independent review of §28 supersedes this table where they differ (for example F-5 and
F-6 understated the gate coupling and the anchoring needs, and F-4 recommended a service the owner did not want as a dependency). Findings made and corrected while designing revision 1:

| # | Finding | Correction |
|---|---|---|
| F-1 | First idea allocated message sequence in BusinessDb under a row lock | A hostile BusinessDb could forge order and gaps. Moved sequence allocation and the leaf registry to the Authority (§9.3) |
| F-2 | Hint carried a conversation id | Reduced to stream plus sequence; ids are fetched after authorization (§10.4) |
| F-3 | Live team-backed conversations would grant history to future team members | Replaced with a snapshot (§5.6) |
| F-4 | SignalR conflicts with ADR-PB-007 (single transport) and A1 (never polls) | Required amendment A2 and fallback polling rule (§10.6) |
| F-5 | Membership commands close the organization-wide projection gate | Messages are content commits, not security commands; membership churn is low; the first-message wait is a measured risk (R-3) |
| F-6 | A per-message HMAC or Merkle tree was assumed | Not needed: the Authority leaf registry is the anchor, so no HSM call per message; flagged as an explicit departure for owner acceptance (OD-MSG-6) |
| F-7 | "Read" could be mistaken for evidence of reading | Defined as a client claim, informational, forgeable by BusinessDb (§11.3) |
| F-8 | Orphaned group Admin could be repaired by an Organization Owner adding themselves | Prohibited; deterministic auto-promotion of the longest-standing participant (§5.3) |
| F-9 | A UI shield with a tick implies verified identity | Removed or redefined (§19.1) |
| F-10 | Cross-site WebSocket hijack and cookie negotiate | Origin allow-list plus existing CSRF on negotiate (§10.3) |
| F-11 | Typing hints carry ids and need fresh membership per fan-out | Deferred and off by default (§13.3) |
| F-12 | Per-message KMS wrap would cost one HSM call per send | Epoch seeds with HKDF (§6.1) |
| F-13 | Presence "manual status" could be misread as security state | Informational only, same rule as C8 §16 |
| F-14 | Hub arguments can leak into request logging | Excluded from logging and checked by a test (§10.3, §17) |

### 23.1 Open weaknesses not fully resolved here

- The epoch seed is cached unwrapped in API memory for a bounded time: a memory-disclosure attacker against the API process reads current conversations
  (the same boundary as field values; not new, but now covers chat).
- Authority load grows with message volume (one leaf row about 100 bytes per message and per edit). Retention of leaf rows for retained messages is a decision
  (OD-MSG-19); disposal of a message must dispose its leaf only through the immutable-evidence rules.
- Application-level encryption protects nothing from a compromised application, and the UI must say so.

### 23.2 Areas not covered by self-review

Cryptographic details of the Envelope v2 extension (HKDF context, padding, key commitment for a seed shared by many messages), the Authority leaf and head
transaction semantics under crash and replay, SpiceDB projection behaviour for conversation edges, and hub revocation timing were reasoned about, not tested.

### 23.3 Fresh independent AI review to schedule (read-only, fresh context; not human assurance)

1. Envelope v2 `ConversationMessage` payload kind, seed reuse and padding (cryptography).
2. Authority commands, leaf registry, head CAS, reconciliation and DR semantics (Authority security).
3. Hub authentication, revocation bound, Origin and CSRF, fan-out targeting (real-time security).
4. Privacy of metadata, notifications and presence.

---

## 24. Decision register (revision 3: all 25 decisions, exact wording, evidence basis)

**How to read this register.** *Exact wording* is the text of the decision as first put to the owner (revision 1 §24; OD-MSG-23 to -25 as added in revision 2) and is not paraphrased. *Owner direction* is the 2026-12-05
direction for the MSG-0 assignment, **used only for design refinement and feasibility analysis; it is not formal approval of the complete architecture**. *Evidence* separates **M** (supported by a measurement in
§34), **A** (architectural reasoning or AI review only) and **S** (a repository or standard fact). Status values: **Direction given** (the owner stated a preferred direction; formal authorization outstanding),
**Open**, **Not approved**. **No decision is formally approved.** Correction: revision 2 labelled OD-MSG-14 "approved in principle"; that was an over-reading of the strict-tenant-isolation requirement and is
**withdrawn**. OD-MSG-14, -6 and -25 are open, as the owner stated.

Every entry gives: plain-language explanation, options, recommended option, security implications, dependencies, evidence, remaining risks, status.

### OD-MSG-1 Security model
- **Exact wording:** "Security model: **application-encrypted, Authority-authorized (no end-to-end)**; wording in the UI never says end-to-end". **Owner direction:** application-level encryption, not end-to-end encryption.
- **Plain language:** the server can decrypt messages for authorized people; nobody should be told it is end-to-end encrypted.
- **Options:** A application-encrypted (recommended); B client-side end-to-end (research issue #46, not authorized).
- **Recommended:** A, because retention, legal hold, governance and recovery need server-side access.
- **Security implications:** a compromised API or KMS identity can read (R-1); the database alone cannot.
- **Dependencies:** independent cryptographic review (V2-IND-01); E3 amendment (OD-MSG-5).
- **Evidence:** A (reasoning, two AI reviews); S (E3 TH rows).
- **Remaining risks:** R-1, R-8; human specialist review (§36.6).
- **Status:** Direction given.

### OD-MSG-2 History for new group participants
- **Exact wording:** "New group participants see only messages after they are added (**yes**) or may be granted history by an Admin". **Owner direction:** new participants cannot access messages sent before their membership began.
- **Plain language:** joining a group never reveals earlier messages.
- **Options:** A only later messages (recommended); B an Admin may grant history.
- **Recommended:** A. **Security implications:** the Authority fixes `visible_from` in the add transaction and clamps every read (§9.5); the epoch ends at each membership change.
- **Dependencies:** MSG-1, MSG-4. **Evidence:** A; the clamping rule was found necessary by review A-11; concurrency of add versus send is covered by experiment C4 (§34).
- **Remaining risks:** copies already sent to a participant are not recalled. **Status:** Direction given.

### OD-MSG-3 Removed or departed participants
- **Exact wording:** "Removed or departed participants lose all access including prior messages (**yes**)". **Owner direction:** removed participants lose all subsequent server-side access, including access to earlier messages; previously copied or downloaded content cannot be retroactively revoked.
- **Plain language:** after removal the server refuses every read; what the person already saw or saved cannot be taken back.
- **Options:** A all server-side access ends (recommended, and now the stated direction); B keep earlier messages readable.
- **Security implications:** `removed_after_sequence` and the membership removal are Authority state; epoch ends at removal; limits stated in R-5.
- **Dependencies:** OD-MSG-2. **Evidence:** A; M for the remove-versus-send race (C4). **Remaining risks:** R-5. **Status:** Direction given (revision 2's interpretation question is resolved by the owner's wording).

### OD-MSG-4 Real-time transport and Amendment A2
- **Exact wording:** "Real-time: **SignalR in the business API, hint-only**; production scale-out: **Azure SignalR Service in Canada Central after PB-10 verification**, or SSE as the alternative; approve ADR-PB-007 Amendment A2". **Owner direction:** self-hosted SignalR is preferred; Azure SignalR Service and Redis must remain optional. (The Azure-first part of the wording is superseded by revision 2 §10.)
- **Plain language:** push a content-free "something is new" signal over self-hosted SignalR; the data is always fetched through the normal authorized API.
- **Options:** A self-hosted SignalR with a PostgreSQL `LISTEN/NOTIFY` bus (recommended); B server-sent events; C Azure SignalR Service or Redis as optional adapters.
- **Security implications:** connect ticket, Origin allow-list, non-touching peek, revocation bound of one peek interval (§10.3).
- **Dependencies:** Amendment A2; shared Data Protection ring (capability 1); peek (capability 4); hint bus (capability 6).
- **Evidence:** M for the `LISTEN/NOTIFY` behaviour and latency (§34, C9, C10); S for the Authority's existing listener; A for the hub security design.
- **Remaining risks:** `LISTEN` through poolers, the real reverse proxy and corporate proxies are untested; Azure SignalR in Canada Central unverified. **Status:** Direction given.

### OD-MSG-5 Envelope construction
- **Exact wording:** "Extend Envelope v2 with `ConversationMessage` and purpose `conversation-message`; independent review before any production claim".
- **Plain language:** reuse the existing encryption format for chat; the question is whether one key covers many messages (cheap) or each message has its own key (safer, more key-service calls).
- **Options:** A epoch seed with per-message HKDF (needs the E3 amendment of §36.2); D per-message seed (smaller amendment, no reader-rule exception).
- **Recommended:** **choose after the MSG-0 key-service measurement**; reviewers see (D) as strong because it removes forward exposure (B2-03) and epoch races (B2-02); (A) is cheaper. Not decided here.
- **Security implications:** B2-01…B2-05, B2-10, B2-12; forward exposure of a multi-use seed up to the epoch bound.
- **Dependencies:** E3 amendment; V2-IND-01; KMS/Vault throughput (not measured; needs the real provider).
- **Evidence:** A only. **No measurement of key-service throughput exists** (blocker: it needs the real Vault/HSM provider, which this isolated experiment does not use).
- **Remaining risks:** human specialist cryptographic review required (§36.6). **Status:** Open.

### OD-MSG-6 Message integrity anchor
- **Exact wording:** "Message integrity anchored by the **Authority leaf registry instead of per-row HMAC or Merkle** for messages".
- **Plain language:** instead of signing every message row, the Authority keeps the authoritative list of messages and the business database must match it.
- **Options:** (a) per-row HMAC plus manifest; (b) Authority chained leaf registry with anchored checkpoints; (c) (b) plus per-message HMAC; (d) per-message seed plus (b); (e) (b) with RFC 9162-style tree heads (§36.3).
- **Recommended:** none adopted. Reviewers consider (b) acceptable in principle only with nine conditions, and (a) structurally incompatible with chat throughput.
- **Security implications:** departs from CLAUDE.md §4L ("do not remove HMAC yet") and Decision 5; a compromised AuthorityDb can censor or roll back within the checkpoint window (B2-06, B2-08).
- **Dependencies:** owner's written exception (A-17); MSG-0; V2-IND-01; human cryptographic review.
- **Evidence:** A; M for gap-free sequence, chain and detection behaviour (C3, C7, C8).
- **Remaining risks:** R-13. **Status:** **Not approved.** The A-17 exception is not granted.

### OD-MSG-7 Read receipts
- **Exact wording:** "Read receipts: per-user setting default on, organization may disable (**yes**); groups show a count only".
- **Plain language:** people can see "read" markers unless they or the organization switch them off.
- **Options:** A as worded; B off. **Recommended:** A. **Security:** receipts are client claims, forgeable by a hostile BusinessDb, never evidence. **Dependencies:** MSG-4. **Evidence:** A. **Remaining risks:** R-4. **Status:** Open.

### OD-MSG-8 Typing indicators
- **Exact wording:** "Typing indicators: **defer; off by default** when added".
- **Plain language:** the "is typing" signal is not built now. **Options:** A defer; B build. **Recommended:** A. **Security:** needs a fresh membership check per fan-out; never through PostgreSQL. **Dependencies:** OD-MSG-4. **Evidence:** A. **Remaining risks:** none while deferred. **Status:** Open.

### OD-MSG-9 Edit and retract windows
- **Exact wording:** "Edit window **15 minutes**; retract window **24 hours**; organization may disable retract".
- **Plain language:** how long a sender can fix or withdraw a message. **Options:** the stated values or others. **Recommended:** as worded. **Security:** measured with Authority time; Authority state machine (§9.8). **Dependencies:** MSG-1. **Evidence:** A. **Remaining risks:** retract hides, it does not erase. **Status:** Open.

### OD-MSG-10 Legal-hold scopes
- **Exact wording:** "Add legal-hold scopes `Conversation` and `Person` (**yes**)".
- **Plain language:** a hold can name one conversation or everything a person sent or received. **Options:** A add them; B organization scope only. **Recommended:** A. **Security:** a hold preserves and confers **no right to read** (§32.1). **Dependencies:** C16/C17. **Evidence:** A. **Remaining risks:** custodian scope breadth. **Status:** Open.

### OD-MSG-11 Governance access to content
- **Exact wording:** "Governance access to message content: **none in V1**; later only a two-person, legal-basis governance export". **Owner direction:** investigate dual-approval, time-limited access with mandatory justification, comprehensive audit and future FIDO2 step-up; **not authorization to implement**.
- **Plain language:** whether, and how, anyone other than participants can ever read messages.
- **Options:** G0 none; G1 single compliance officer; G2 dual approval; G3 time-limited; G4 legal-hold disclosure (§15A, §32).
- **Recommended:** G0 plus preservation-only holds in V1, with the Authority hook so the §32 design (dual approval, time-limited, FIDO2 step-up) can follow without changing the message format.
- **Security implications:** §32. **Dependencies:** OD-MSG-10, production step-up (capability 9), FIDO2 floor. **Evidence:** A. **Remaining risks:** collusion, copies leaving the system, legal wording needs counsel. **Status:** Not approved (design investigated).

### OD-MSG-12 Presence thresholds
- **Exact wording:** "Idle-Offline threshold: **keep today's behaviour (about 32 minutes)** or change to 10 minutes as recalled; Away stays 5 minutes". **Owner direction:** Available during active use, Away after five minutes of inactivity, Offline after ten minutes of inactivity; connection status represented independently.
- **Plain language:** how quickly an idle person is shown as away or offline. **Options:** A today's behaviour; B the owner's 5/10 minutes with connection as a separate signal (§13.1A). **Recommended:** B, with `OfflineAfterIdle` configurable (default 10 minutes). **Security:** presence is informational. **Dependencies:** MSG-4; the existing presence implementation is unchanged. **Evidence:** S (verified constants); A. **Remaining risks:** none significant. **Status:** Direction given.

### OD-MSG-13 Who may message whom
- **Exact wording:** "Who may message whom: **all enabled members**, or restrict by team, later".
- **Plain language:** whether any colleague can start a conversation with any other. **Recommended:** all enabled members first. **Security:** minimal rate-limited lookup (§5.2). **Dependencies:** none. **Evidence:** A. **Remaining risks:** harassment and spam (§17). **Status:** Open.

### OD-MSG-14 Cross-organization messaging
- **Exact wording:** "Cross-organization messaging: **disabled; not designed** (separate owner authorization)".
- **Plain language:** messages never cross organizations; no design exists for them. **Options:** A disabled and undesigned (recommended); B designed later under a separate authorization.
- **Recommended:** A. **Security:** any cross-tenant path would be a new authorization model; every path is currently designed to be impossible (AC-MSG-26). **Dependencies:** a future owner decision. **Evidence:** A. **Remaining risks:** none while disabled. **Status:** **Open** (the owner confirmed it remains open; revision 2's "approved in principle" is withdrawn).

### OD-MSG-15 Attachments
- **Exact wording:** "Attachments: **after BL-DOCSEC-01 approval**, Secured only first; Protected later; Sealed excluded". **Owner direction:** attachments remain dependent on BL-DOCSEC-01.
- **Plain language:** files in chat wait for the document-security design. **Recommended:** as worded. **Security:** reuses scanning, quarantine and encryption; Sealed excluded. **Dependencies:** BL-DOCSEC-01 (PR #128). **Evidence:** A. **Remaining risks:** that design's open decisions. **Status:** Direction given.

### OD-MSG-16 "Protected conversation" (step-up to open)
- **Exact wording:** "\"Protected conversation\" (step-up to open): **not in V1**". **Recommended:** not in V1. **Plain language:** no extra prompt to open a conversation. **Security:** step-up compatibility stays available. **Dependencies:** capability 9. **Evidence:** A. **Status:** Open.

### OD-MSG-17 Body preview in notifications
- **Exact wording:** "Body preview in notifications: **off by default**; per-user opt-in". **Plain language:** notifications show who wrote, not what. **Recommended:** as worded. **Security:** previews can disclose content on a shared screen. **Evidence:** A. **Status:** Open.

### OD-MSG-18 Mentions
- **Exact wording:** "Mentions: **defer**". **Recommended:** defer. **Security:** a mention that overrides mute is a notification path. **Evidence:** A. **Status:** Open.

### OD-MSG-19 Retention of Authority leaf rows after disposal
- **Exact wording:** "Retention of Authority leaf rows after a message's disposition (follow immutable-evidence rules)".
- **Plain language:** what the Authority keeps after a message is lawfully deleted. **Options:** A keep digest and chain, drop metadata (`Disposed`, chained); B keep all; C purge. **Recommended:** A, **with the chaining required by B2-06**. **Security:** disposal is not crypto-erasure (B2-13). **Dependencies:** OD-MSG-6. **Evidence:** A. **Remaining risks:** unbounded leaf growth (partitioning). **Status:** Open.

### OD-MSG-20 Limits
- **Exact wording:** "Group size ceiling **50**; message ceiling 4,000 characters". **Recommended:** as worded. **Security:** bounds fan-out and padding (16 KiB overall). **Evidence:** M for notification fan-out at 50 members (C9g, C10); A. **Status:** Open.

### OD-MSG-21 Browser, email, SMS and mobile notifications
- **Exact wording:** "Browser, email, SMS and mobile notifications: **not in scope**; generic text only if added". **Recommended:** as worded. **Security:** any external channel leaks metadata. **Evidence:** A. **Status:** Open.

### OD-MSG-22 Approval and order of work
- **Exact wording:** "Approval to start MSG-1, and the order MSG-1 → MSG-2 → MSG-3 before C19, with MSG-4…MSG-6 as the owner decides".
- **Plain language:** when and in what order to build. **Recommended:** MSG-0 (this assignment's findings, plus the MSG-0 closing items of §34.6) first; then MSG-1 to MSG-3; the platform capabilities of §35 start in parallel. **Security:** none directly. **Dependencies:** all above. **Evidence:** A. **Status:** Open; **no implementation is authorized.**

### OD-MSG-23 Ciphertext durability
- **Exact wording (revision 2):** "Ciphertext durability: A require zone-redundant or synchronous BusinessDB HA and state the messaging RPO; B add an append-only ciphertext archive and replay catalogue (MSG-6); C accept and document". **Owner direction:** encrypted message ciphertext must have a documented recoverability and coordinated backup strategy.
- **Plain language:** if the message database loses recent data, can the messages be recovered? **Recommended:** A for development and pilots, **B as the documented strategy and a release condition before real production customers** (§33). **Security:** archive holds ciphertext only, written by a separate identity, immutable. **Dependencies:** G14, PB-09, PB-10, capability 8. **Evidence:** A; S (PB-10: geo-backup up to about one hour); M for the detection of a business tail loss against the Authority head (C8). **Remaining risks:** archive lag is unmeasured. **Status:** Direction given.

### OD-MSG-24 Sender attribution wording and production identity
- **Exact wording (revision 2):** "Sender attribution wording and production identity: A state \"attributes to the authenticated session, not proof against API compromise\" and require production Entra assertion validation before any production claim; B add per-session non-extractable signing later". **Owner direction:** authenticated sender attribution must not be represented as cryptographic non-repudiation.
- **Plain language:** the product says which account sent a message, and never claims proof of authorship. **Recommended:** A with the wording of §36.4; B optional later. **Security:** a compromised API can speak as any live session. **Dependencies:** capabilities 2, 3 and 9. **Evidence:** S (code); A. **Remaining risks:** R-8. **Status:** Direction given.

### OD-MSG-25 Availability coupling
- **Exact wording (revision 2):** "Availability coupling: A client queues \"Sending…\" and retries (§9.7); B plus a bounded-window membership epoch for reads".
- **Plain language:** chat can be briefly unavailable whenever the organization has a pending security change; do we accept that, or loosen revocation speed to keep chat up? **Recommended:** A. B weakens revocation latency and needs explicit approval. **Security:** B trades revocation speed for availability. **Dependencies:** MSG-0 measurement. **Evidence:** M (the gate-closure model of C11 and the message commit behaviour, §34); the real Authority gate was **not** measured. **Remaining risks:** R-3. **Status:** **Open.**

---

---

## 25. Remaining risks and limitations

- **R-1** Application encryption is not end-to-end: the API process, KMS identity and a compromised application can read messages, **in every organization** the
  business workload identity can unwrap for (A-12). Per-organization identities and a reader and writer split are optional hardening.
- **R-2** The database sees who talks to whom, when and roughly how much (size bucket, kind, timing).
- **R-3 (restated)** Messaging availability is coupled to the organization-wide projection gate, which closes on **any** security command, not only
  conversation commands (B-7). Measured values from R-37: 0.2–0.5 s Effective wait per command and many `AUTHORITY_NOT_READY` refusals at 2.4 creations per
  second. Mitigated by queueing in the client and by one-command group creation. **MSG-0 measured it (§34, C11): at 2.4 commands per second the gate is closed 56–80 % of the time and about 3.5 % of sends exceed 30 s; the client retry rule cannot absorb this. This is the largest open availability risk (OD-MSG-25).**
- **R-4** Delivered and Read are client claims and can be forged by a hostile BusinessDb.
- **R-5** Viewed, copied, screenshotted or downloaded content cannot be recalled, and a removed participant keeps anything they already saw; retract only hides
  content from the product.
- **R-6** Hint channel residual exposure after revocation is up to one peek interval (default 60 s plus jitter), content-free.
- **R-7** Azure SignalR Service in Canada Central, Container Apps idle WebSocket behaviour, `LISTEN` through poolers and proxy behaviour are unverified; the
  PostgreSQL bus, polling fallback and optional adapters exist to avoid blocking.
- **R-8** Production key providers (Azure Managed HSM), production Entra assertion validation, independent cryptographic review and G14 recovery remain open for
  all of EnterpriseForms; messaging adds no claim and **must not start MSG-1 against the HS256 test identity as if it were production assurance** (A-5).
- **R-9** No server-side message search; people may find that limiting.
- **R-10** Capacity targets are proposals until measured under PB-09; read fan-out was missing from the first model (§22.4).
- **R-11** The page number, the Authority action names and the hub contract are provisional.
- **R-12 (new)** Single durable copy of message ciphertext in BusinessDB until OD-MSG-23 is decided (B-6).
- **R-13 (new)** Authority sees only a digest and header, not content, and does not hold content keys; but a compromised Authority can roll back leaves and
  heads between external checkpoints (bounded by the checkpoint interval, A-6).
- **R-14 (revised)** A multi-replica **production** deployment depends on a production-grade, encrypted-at-rest, provider-neutral Data Protection key ring. A shared file-system ring already works (G23 test 5); the earlier claim that two replicas cannot decrypt each other's tickets is withdrawn (§35.1).
- **R-16 (new)** Forward exposure of a multi-use epoch seed (B2-03): a leaked seed decrypts every later message of its epoch. Bounded by shorter epochs and a force-close command; mitigated by pinned or native memory; remains until the per-message-seed fallback is chosen.
- **R-17 (new)** Messaging checkpoint window (B2-08): AuthorityDb rollback or censorship within the checkpoint interval plus archive lag is undetected until the next anchor. Stated as the messaging RPO.
- **R-18 (new)** Messaging sender attribution is to an authenticated **session** under the test identity today, not to a person's intent and not cryptographic non-repudiation (OD-MSG-24, B2-14).
- **R-19 (new)** Measurements are database-level, on one shared host, with a synthetic critical section; real latency and throughput will be worse (§34.5).
- **R-15 (new)** The independent review is AI review by fresh-context subagents; it is not human certification, and no finding is closed by it alone.

---

## 26. Dependencies on the other active assignments and on shared platform work

| Assignment | Dependency | Effect |
|---|---|---|
| **BL-DOCSEC-01** (PR #128, proposal, decisions open) | Attachments (MSG-5): Authority-allocated attachment identity, level semantics, PIN verifier, Sealed exclusion, upload parent-kind generalization, scanning rules | MSG-5 attachments cannot start before approval. Record references and MSG-1…4 are independent. This proposal changes nothing in that PR and treats its open decisions as unresolved. |
| **BL-LANG-02** (regional variants) | Catalogue packs and the interface-language resolver | No blocker. Messaging follows the pack API on `main`, hard-codes no language count, and keeps keys and parameters identical in `en` and `fr`. Re-check the resolver at MSG-3. |
| **Shared platform: Data Protection ring** | A production-grade, encrypted, provider-neutral ring (a shared file ring already works in Docker) | Required for any multi-replica **production** messaging claim (§35) |
| **Shared platform: Authority non-touching session peek** | New Authority validate that does not update last-seen | Required by MSG-2 (C-2) |
| **Shared platform: production Entra assertion validation** | Replaces the HS256 test identity | Required before any production assurance claim (A-5) |
| **E3 envelope design** | Amendment for the epoch construction, TH rows, vectors | MSG-0 deliverable; independent review V2-IND-01 |
| **G14 / DR** | Add messaging heads and chains to DR-01…DR-36 and the checkpoint set now, not at MSG-6 | B-13 |
| Shared manifests | `spec-files.json`, `SHA256SUMS.txt`, `canadian-spelling.json`, the decision log and the roadmap are edited by all three PRs | Expect trivial rebase conflicts; regenerate the manifest with `scripts/generate-spec-manifest.py` after the other PRs merge. |

---

## 28. Independent review findings and dispositions (assignment 2)

Three **fresh-context, read-only AI reviewers** examined revision 1 of this document (head `1a5f1468`) concurrently, none having seen the others' work:
**Agent A** cryptography and security; **Agent B** distributed systems and reliability; **Agent C** deployment portability and real-time transport. Each
distinguished *verified* (checked in the repository, a specification or documentation) from *reasoned* (the reviewer's analysis) and *unverified*. I
spot-checked the highest-impact claims in code: the organization `SELECT … FOR UPDATE` in `ContentService` (lines 101, 386, 1021, 1086) and
`AuthorityStore.cs:274`; "never trusts a user id in JSON" in `InternalAuthentication.cs`; the file-system Data Protection ring in
`BusinessDataProtection.cs`; and the presence constants in `presence.tsx` and `PresenceHandlers.cs`. **This is AI review. It is not human certification and is
not independent human security assurance;** nothing here is closed by it alone.

Totals: **47 findings: 2 Critical, 18 High, 20 Medium, 5 Low, 2 Info.** Disposition legend: **Corrected** = the design in this revision changes (section given);
**Owner** = needs an owner decision (OD); **MSG-0** = needs the measurement spike before it can be accepted; **Limit** = documented limit, no design change;
**Defer** = deferred with reason.

### 28.1 Critical

| Id | Finding | Basis | Disposition |
|---|---|---|---|
| A-4 | `sender` was a parameter supplied by the API; the Authority never trusts a user id from the business API | verified | **Corrected** §9.1, §9.3: the actor comes from the validated assertion and `ActorResolver`; `RequireActor`; Authority user ids in leaves and AAD |
| B-1 | The sequence and leaf commit was modelled on record content commits that serialize on the organization-wide `FOR UPDATE` lock (R-37: 0.65–2.6 commits per second) | verified | **Corrected** §9.3 lock protocol (no organization `FOR UPDATE`, order organization → conversation, no revision CAS); **MSG-0** benchmark is a precondition; fallbacks listed; OD-MSG-25 |

### 28.2 High

| Id | Finding | Basis | Disposition |
|---|---|---|---|
| A-1 | Seed reuse and cross-request caching contradict the accepted E3 single-use rule | verified | **Corrected** §6.1 (explicit amendment, 60 s cache, vectors); **Owner** OD-MSG-5; fallback is seed per message |
| A-2 | `conversation_key_epochs` is the rejected unsigned side table (W2) | verified | **Corrected** §6.1: self-contained envelopes, Authority-registered epochs, E3-D7 census |
| A-3 | The Authority never saw an envelope, so it could not enforce encryption | verified | **Corrected** §9.3: header validated in the commit (kind, purpose, version floor, registered epoch, nonce uniqueness) |
| A-5 | Attribution is only as strong as a bearer assertion held by the API (up to about 12 h); production Entra validation is not implemented | verified | **Corrected** §9.3 (session digest checked live in the commit), **Owner** OD-MSG-24 (wording, no production claim on the HS256 test identity), R-8 |
| A-6 | The leaf registry had no external anchor; an AuthorityDb rollback is undetected | verified (text) / reasoned (impact) | **Corrected** §9.4: chained leaves, archived head checkpoints, never reuse a sequence, quarantine on restore |
| A-8 | Edit and retract semantics were unspecified for the Authority | reasoned | **Corrected** §9.8: Authority state machine and Authority time |
| B-2 | A retry with the same `clientMessageId` re-seals with a new nonce and repeats the F-C7-01 defect | verified | **Corrected** §9.3: request fingerprint, reuse of stored ciphertext, never re-seal, 409 on mismatch |
| B-3 | No Authority-side abort or expiry fence for an uncommitted message | verified | **Corrected** §9.3: `AbortMessage` tombstone and `GetLeavesByMessageIds` |
| B-4 | "Gap-free" holds only for leaves; no void leaf kind or repair exit; one missing row blinded a whole page | verified | **Corrected** §9.4, §9.5: `Voided` and `Disposed` leaves, per-message placeholders, operator voiding with dual approval |
| B-5 | The leaf registry and head have no anti-rollback anchor; replay of `visible_from` was non-deterministic | verified | **Corrected** §9.1, §9.4: archived checkpoints; `visible_from` journalled in the event body |
| B-6 | Message ciphertext has a single durable copy in BusinessDB | verified | **Owner** OD-MSG-23; stated in R-12; archive planned in MSG-6 |
| B-7 | Messaging availability is coupled to every security command in the organization | verified | **Corrected** §9.7 (queued "Sending…", one-command groups); **MSG-0** PERF test; **Owner** OD-MSG-25; R-3 restated |
| C-1 | Azure SignalR Service was the recommended production path, contrary to the owner direction; "scales by configuration" was wrong; "affinity plus the service" was incoherent | verified | **Corrected** §10.1, §10.5: self-hosted default, Azure and Redis as optional adapters; **Owner** OD-MSG-4 reworded |
| C-2 | Revalidating the session from the hub would keep idle sessions alive | verified | **Corrected** §10.3: new non-touching Authority peek; dependency §26; the "no Authority changes" claim for MSG-2 withdrawn |
| C-3 | The WebSocket upgrade authentication model was under-specified (CSRF header cannot protect a GET upgrade) | verified | **Corrected** §10.3: connect ticket, exact Origin allow-list, no query-string token |
| C-4 | The sweeper cannot publish if it runs in the worker | verified | **Corrected** §10.5, §11.2: sweeper in the API replicas; bus delivery; worker events via `pg_notify` |
| C-5 | Push abort across replicas does not exist in SignalR; revocation originates in the Authority | verified | **Corrected** §10.3: the bound is the peek interval; `session.ended` over the bus is best effort |
| C-6 | No multi-replica design that avoids new infrastructure | verified (facts) | **Corrected** §10.5: `PostgresNotify` bus default; optional Redis and Azure adapters; caveats listed as unverified |

### 28.3 Medium

| Id | Finding | Basis | Disposition |
|---|---|---|---|
| A-7 | Leaf and AAD binding incomplete (organization, conversation, epoch, target, full envelope) | verified (text) | **Corrected** §9.4, §6.2 |
| A-9 | Replay and idempotency key is client-controlled and also the HKDF salt | reasoned | **Corrected** §6.1 (single-use keys, unique id in both stores), §9.3 |
| A-10 | KDF diverges from the existing `EnvelopeV2KeySchedule` | verified | **Corrected** §6.1: reuse the schedule with a new label and context; vectors |
| A-11 | Visible-range clamping and add/remove timing left to the API | reasoned | **Corrected** §9.1, §9.5: Authority clamps; values fixed under the conversation lock; epoch boundary at membership change |
| A-12 | The business workload identity unwraps every organization's keys | verified | **Limit** R-1; optional hardening noted |
| A-13 | Workers need their own Authority credentials | reasoned | **Corrected** §9.1 |
| A-14 | Messaging inherits the organization-wide fail-closed gate | reasoned | **Corrected** merged into B-7 handling (§9.7) |
| A-17 | The departure from RowSignature is not yet justified | verified | **Owner** OD-MSG-6 **not approved**; conditions listed in §9.5 |
| B-8 | The capacity model ignored read fan-out | reasoned | **Corrected** §10.4, §22.4: `changes` without an Authority call, coalescing; **MSG-0** measure |
| B-9 | Hot per-user stream rows; unread arithmetic wrong | reasoned | **Corrected** §10.4: ordered bumps; unread from business rows |
| B-10 | Hint, cursor and restore edge cases | reasoned | **Corrected** §10.4: cursor rule, `stream_epoch`, `GREATEST` |
| B-11 | Reader semantics for a finalize-pending message; ordering is commit order | reasoned | **Corrected** §9.3, §9.5: `Staged` with matching leaf is valid; per-conversation send queue |
| B-12 | Seed cache herd, KMS throughput and leaf growth | reasoned / assumption | **Corrected** §6.1 (single-flight), §9.4 (partition and `Disposed`); KMS limits **MSG-0** |
| C-7 | Typing across replicas | assumption | **Defer** typing (OD-MSG-8); never through PostgreSQL |
| C-8 | Sticky sessions versus WebSockets only | verified | **Corrected** §10.5: WebSockets only on several replicas; polling lane fallback |
| C-9 | The nginx location was under-specified | verified | **Corrected** §10.5 |
| C-10 | Azure Container Apps specifics; Data Protection ring missing | verified | **Corrected** §10.5; dependency §26; R-14 |
| C-11 | Reconnect storms | assumption | **Corrected** §10.3: jitter and randomized lifetime; test C19-V-MSG-04 |
| C-12 | ADR-PB-007 compatibility | verified | **Corrected** §10.6: hub placement, lane budget, "never polls" carve-out |
| C-13 | Leader tab and frozen tabs | verified / unverified | **Corrected** §10.6: heartbeat and takeover |

### 28.4 Low and Info

| Id | Severity | Finding | Disposition |
|---|---|---|---|
| A-15 | Low | Padding and size overflow | **Corrected** §6.1 (overflow refusal, length-prefixed pad, no compression); metadata leak in §6.4 |
| A-16 | Low | Receipt, notification and stream-sequence leakage | **Corrected** §10.7; receipts kept out of audit evidence |
| B-13 | Low | Restore with removed participants; DR inventory should include messaging now | **Corrected** §26 (add to DR-01…DR-36 now) |
| C-14 | Low | SSE as the alternative | **Corrected** §10.1 |
| C-15 | Low | PB-10 register has no real-time row | **Corrected** §10.5 (self-hosted needs a note only) |
| A-18 | Info | Strengths: AAD binds organization and conversation; per-message keys with random 96-bit nonce are sound; the database-only attacker table is mostly correct | Retained |
| C-16 | Info | Corporate proxies and Kubernetes timeouts | **Corrected** §10.5 (degrade to polling) |

### 28.5 Reviewer verdicts (summarized)

- **Cryptography:** the model is sound against a database-only attacker; it was not yet sound against a compromised API or an AuthorityDb rollback. The
  epoch construction is **not acceptable to the E3 owner until amended** and independently reviewed. Sender authenticity is "attribution to an authenticated
  session", never non-repudiation.
- **Distributed systems:** transaction boundaries are mostly sound (staged row first). The lock protocol is a **no-go until benchmarked** (B-1). DR was **not
  adequate** as written (B-4, B-5, B-6).
- **Transport:** **do not approve OD-MSG-4 as written** (original wording); the revised default is self-hosted.

### 28.6 Unresolved critical and high findings after revision 2 (superseded by §28.7)

None is closed by design text alone. Still open: **B-1** (needs the MSG-0 benchmark; the design may need the fallbacks), **A-1, A-2, A-3** (E3 amendment plus
V2-IND-01), **A-4** (design corrected; implementation changes the Authority contract and must be tested), **A-5** (production Entra assertion validation is not
implemented), **A-6 and B-5** (anchoring and restore design needs verification), **B-6** (OD-MSG-23), **B-7** (unmeasured), **A-8** (needs adversarial tests),
**C-2** (needs the Authority peek change), and **C-10** (pre-existing Data Protection ring blocker). **A-17** requires an owner exception that is not granted.

---

### 28.7 Revision 3 findings and unresolved critical and high findings

**New in revision 3** (all AI-generated; none is human certification): 18 cryptographic and integrity findings **B2-01…B2-18** (§36.1; 4 High: B2-01, B2-02, B2-03, B2-07), the Agent A experimental findings (§34.3: binding
lock, non-locking gate re-read, sequence-base rule, set-based bump, gate coupling), and the Agent C platform corrections (§35.1: the Data Protection ring is narrower than stated, the Authority already has a `LISTEN`
template, Authority-originated revocation has no path to the API, Entra is hard-wired only in the specifications).

**Unresolved after revision 3 (none is closed by design text alone):**

| Id | Severity | Open item | Needs |
|---|---|---|---|
| Gate coupling (OD-MSG-25) | **High** | Messaging availability falls as the organization's security-command rate rises (§34.3 item 5) | Owner decision; possibly a security review of a per-conversation check |
| B2-01, B2-02, B2-03, B2-10 | **High** | E3 amendment contents specified (§36.2) but not made; rewrap contradiction in E3 itself | E3 owner, then V2-IND-01 (human specialist review) |
| B2-07 | **High** | Recovery wording corrected here; implementation and dual-approval workflow do not exist | MSG-1, MSG-6, DR rehearsal |
| A-17 / OD-MSG-6 | **High** | Per-row HMAC exception **not granted**; chained registry unreviewed by a human specialist | Owner decision plus specialist review |
| A-5, OD-MSG-24 | **High** | Production identity assertion validation does not exist; attribution is to a session | Shared platform capability 2 |
| B-6, OD-MSG-23 | **High** | Single durable copy of ciphertext until option B is approved | Owner decision |
| C-2, capability 5 | **High** | No design for an Authority-originated revocation reaching API replicas; the peek needs an Authority change | MSG-0b item 5, MSG-2 |
| B-1 (real path) | **High** | Lock benchmark is database-level only | MSG-0b item 1 |
| B-13 (G14) | **High** | Messaging inventory and recovery rehearsal not done | §33.7, MSG-6 |
| OD-MSG-11 | Medium | Governance access design drafted (§32) and unapproved | Owner decision, legal review |

---

## 29. Revised threat model

Replaces the table in revision 1. Assumes the Level 2 baseline of CLAUDE.md §4K–§4N. "Reads content" means plaintext message bodies.

| Attacker | Confidentiality | Integrity and forgery | Availability | Controls and residual |
|---|---|---|---|---|
| Hostile BusinessDb administrator (read, write, restore) | Ciphertext, the communication graph, sequences, times and size bucket | Cannot forge, move, reorder, substitute or delete **undetected** (chained leaf, AAD, checkpoints); can forge receipts, read state, mute and presence | Deleting or truncating is detected and is a denial of service | §9.6; recovery needs an independent copy (OD-MSG-23) |
| Compromised business API process | Reads whatever it can unwrap, **in every organization** | Can speak as any user whose assertion is live (up to about 12 h) unless the live session digest is checked at commit; cannot widen a read range (Authority clamps) or commit plaintext (header validated) | Can flood leaves and quarantine ranges | A-4, A-5, A-11, A-12; R-1 |
| Compromised Authority database or process | None directly (no content keys) | Can alter membership and roll back leaves and heads **between external checkpoints**; can forge a sender | Quarantine of everything | Checkpoint interval bounds the window; independent administration (G08); R-13 |
| Compromised KMS or key identity | Decrypts the affected scope **given** database read | Cannot forge without the Authority | Fail-closed outage | E3 TH-05; rotation and recovery |
| KMS identity and database read together | Total for the affected organizations | n/a | n/a | Stated limit |
| Removed participant | Anything already viewed or copied; nothing new | None | None | R-5; server denies all reads from removal |
| Malicious participant | Can copy, screenshot or forward anything they can read | Can send abusive content; rate limits and retract only hide | Can flood | R-5; §17 abuse prevention |
| Cross-site or same-site attacker against the hub | None (hints carry no content) | Cannot open a connection without a valid ticket and an allowed Origin | Connection exhaustion | §10.3 limits |
| Network observer | TLS protects content and hints; observes timing and size | None | None | TLS and HSTS |
| Insider with governance or administrative role | **None by role** (no standing access) | Cannot read, edit or void without an Authority grant | None | §15A; OD-MSG-11 **not approved** |
| Restore or failover | n/a | Cannot revive a removed participant; sequences are never reused (base rule of §34.3); business ahead of Authority is quarantined; rows beyond the last anchor are "recovered, unattested" only under dual approval | Possible data loss without an independent copy | §9.4, §33 |
| Holder of a leaked epoch seed (cache, crash dump, swap) | **Every message of that epoch, including later ones**, until the epoch closes (B2-03); under seed-per-message, one message | None | None | Shorter epoch bounds, force-close command, pinned or native memory; R-16 |
| AuthorityDb data-only compromise or rollback within the checkpoint window | None | Can censor or hide a message through unchained state, or roll back leaves and heads **between anchors** (B2-06, B2-08); can forge sender attribution | Quarantine | Chained voids and tombstones, a messaging checkpoint stream, an independent verifier; stated RPO = interval + archive lag; R-17 |
| Governance content access path (a requester, an approver, a coerced administrator, the export path) | Only what a dual-approved, time-limited, step-up-verified grant covers; **an export copy leaves the system** | Cannot alter or void content | None | §32; OD-MSG-11 **unapproved**; disclosure is separate from a legal hold |
| Ciphertext archive or backup holder (if OD-MSG-23 option B) | Ciphertext only; useless without the retained KEK versions and Authority state | A hostile archive cannot add or alter a leaf-pinned message | Deletion of the archive is detected by the checkpoints | §33; disposal is **not** crypto-erasure (B2-13) |

---

## 30. Failure and recovery scenarios

All behaviours are **design intent, untested**. "Quarantine" never substitutes an older value and never silently repairs.

| # | Scenario | Behaviour | Recovery |
|---|---|---|---|
| 1 | API crashes after the `Staged` row, before the Authority commit | Sender sees no confirmation; the client retries with the same `clientMessageId` | The retry reuses the stored ciphertext; the reconciler calls `AbortMessage` only if no retry arrives before expiry |
| 2 | Authority commits, the response is lost | The retry returns the same sequence (idempotency identity) | None needed |
| 3 | Authority commits, the business finalize never happens | Readers accept a `Staged` row whose digest equals the leaf | The reconciler under its own credential finalizes it |
| 4 | A commit is delayed past reconciler expiry | `AbortMessage` has written a tombstone; the late commit returns `Aborted`; the sender is told | The client may resend as a new message |
| 5 | Authority unavailable | Send and read fail closed with a typed error; composer shows "Sending…" then a retry affordance | Automatic retry; nothing persisted client-side |
| 6 | Organization gate closed (pending security command) | `AUTHORITY_NOT_READY`; queue and bounded retry (§9.7) | Resolves when the projection catches up |
| 7 | KMS unavailable | Seal and open fail closed; no plaintext fallback | Resume when KMS returns; cached seeds expire after 60 s |
| 8 | Business row missing for a committed leaf | Placeholder "unavailable" and an incident; the rest of the page renders | Restore from an independent copy if one exists, else operator `Voided(RowLost)` under dual approval |
| 9 | Row altered, swapped, moved or extra row | Page fails closed; integrity incident | Investigate; no auto repair |
| 10 | BusinessDb point-in-time restore or failover loses a tail | Authority head is ahead; affected conversations quarantined; stream epoch increments | Rebuild from an independent ciphertext copy (OD-MSG-23) or void with approval; clients refetch |
| 11 | AuthorityDb restore to an earlier point | Sequences are never reused; conversations whose business head is ahead are quarantined; membership state comes from the journal replay | Supervised recovery; rows beyond the last anchor are **"recovered, unattested"** under dual approval only, with no sender-attribution claim (B2-07); compare with archived checkpoints; the new sequence base follows §34.3 item 3 |
| 12 | SpiceDB rebuild | Membership edges replayed from the journal; `visible_from` from the event body | Projection gate reopens when verified |
| 13 | Hint bus down or a `LISTEN` connection lost | No immediate hints; the sweeper and slow poll deliver within seconds to a minute | Reconnect and catch-up from the stream sequence |
| 14 | Hub or proxy blocks WebSockets | Degrades to the coordinator polling lane (30–60 s) | None |
| 15 | Rolling deploy or reconnect storm | Jittered reconnect; server asks clients to reconnect after a random delay | None |
| 16 | Session revoked, account suspended, membership removed | Content reads denied at once; connection closed within one peek interval, sooner with the bus message | None |
| 17 | Legal hold, retention or offboarding | Hold blocks disposition; disposal requires `Disposed` leaves and the two-person workflow; offboarding follows C17 categories | See §15, §18 |
| 18 | Clock skew | Edit and retract windows use Authority time only | None |
| 19 | Duplicate reconciler or sweeper workers | Idempotent: leases, tombstones and unique ids | None |
| 20 | Redis or Azure adapter failure (if adopted) | Falls back to catch-up and polling; no message loss | Restore the adapter |
| 21 | A binding is disabled while a message is committing | The message reads the binding row `FOR SHARE`; the disable waits or the message is refused; **0 violations in 200 races (measured)** | None |
| 22 | The epoch closes (membership change, bounds, incident) while a message is staged | `EPOCH_CLOSED`; `AbortMessage`, then a new message id and a new seal | The client resends |
| 23 | The ciphertext archive is behind or unavailable (if option B) | The commit is acknowledged per §33.3; a restore detects missing ciphertext and quarantines | §33.4 |

---

---

## 32. Governance access to message content: dual-approval, time-limited design (investigation; OD-MSG-11 not approved)

The owner asked for an investigation of **dual-approval, time-limited governance access** with mandatory justification, comprehensive audit and future FIDO2
step-up. This is a **preferred direction for design, not authorization to implement**, and not approval of OD-MSG-11. Nothing here is built. It refines the
option set G0–G4 of §15A; it does not replace the recommendation that **V1 ships with no governance read path (G0) and preservation-only holds**, with the
Authority hook kept open so this design can be added without changing the message format.

### 32.1 Three different things that must never be confused

| Concept | What it does | What it does **not** do | Who decides |
|---|---|---|---|
| **Legal hold** | Preserves: blocks disposition (retention purge, offboarding deletion, voiding as `Disposed`) of named conversations or a custodian's messages | **Confers no right to read.** A held conversation stays unreadable to everyone who was not a participant. It does not freeze participants' ordinary use | Legal-hold authority under C16/C17, observed at execution time |
| **Governance read grant** | A time-limited, scoped Authority grant letting named approved persons **view** named conversation ranges in a restricted viewer | Does not export; does not widen anyone's participant range; does not grant access to attachments, other conversations, keys or the ability to send | Dual approval (this section) |
| **Disclosure export (G4)** | Produces a signed governance export package of a granted scope for a regulated disclosure | Never exposes keys; the copy that leaves the system cannot be recalled | Dual approval plus a case reference and a legal basis |

A hold may be a **precondition** that an organization's policy requires before a read grant or export is allowed ("no read without an active hold or case
reference"); the reverse is never true: a hold alone grants nothing.

### 32.2 Roles, separation of duties and self-approval

- **No role grants content access.** Organization Owner, Security Administrator, System Administrator, Designer, Security Auditor and Platform Operator hold **none**
  of the permissions below by virtue of their role. Permissions are assigned explicitly and individually.
- Proposed permission keys (names provisional, to be settled with the owner before any id is created): `messaging.governance.request`,
  `messaging.governance.approve`, `messaging.governance.view` (open a granted range), `messaging.governance.audit.view`. The approver set is configured per
  organization; it is **not** the set of requesters.
- **Separation rules enforced by the Authority, not by the business database or the UI:**
  1. requester ≠ approver, compared by **Authority user id**, so a person cannot approve their own request even from another session;
  2. neither the requester nor any approver may be a **participant** in a conversation named in the request, or a **subject** of the stated case where the case
     system identifies one (conflict-of-interest rule);
  3. approvers may not be the requester's delegate or have been granted the requester permission in the same case;
  4. the default is **two persons** (one requester, one approver). An organization may require **three** (two distinct approvers) for conversations of a stated
     sensitivity or for exports;
  5. a grant is approved by **named approvers' fresh step-up** (§32.6); a stale or unverifiable step-up fails closed.
- Limit: the Authority cannot detect one human holding two accounts or two colluding humans. These are inherent limits (identity proofing and collusion), stated in
  §25 and visible in the audit trail.

### 32.3 Organization policy

An Authority-held, journalled, monotonic organization policy (same pattern as the FIDO2 floor, CLAUDE.md §4J) with at least:

| Setting | Values | Default |
|---|---|---|
| `GovernanceContentAccess` | `Disabled`, `DualApproval`, `DualApprovalWithExport` | **`Disabled`** |
| Maximum grant duration | 1–30 days | 7 days (maximum 30) |
| Approvers required | 1 or 2 distinct | 1 (two-person rule) |
| Requires hold or case reference | yes / no | yes |
| Requires FIDO2 organization floor | yes | **yes** (cannot be switched off) |
| Participant notice | `Immediate`, `AfterExpiry`, `Never`, `PerHold` | `AfterExpiry` unless a hold forbids it |
| Emergency grant | `Off`, `On` | `Off` |
| Scope ceiling | conversations per grant, message range | 5 conversations, named range only |

**Can an organization disable governance content access entirely?** Yes, and **that is the default**. Enabling is a dual-approved Authority command (Organization
Owner plus Security Administrator); disabling is a single-person, immediate action (asymmetric, because disabling is the safe direction). An organization that
wants a guarantee that no administrator can ever turn it on may choose **permanent disablement**, an irreversible one-way policy state like the FIDO2 floor
(whether to offer it is an owner decision under OD-MSG-11). Disabling revokes all active grants at once.

### 32.4 Request content, justification and scope

A request carries, all validated server-side and **stored encrypted as Confidential** in the Authority evidence (the case reference can itself be sensitive):

- a **reason code** from a controlled list (legal order, regulatory inquiry, internal investigation, security incident, other with narrative);
- a **case or investigation reference** (mandatory; free text validated for length and format, never used as authorization);
- a narrative of at least a minimum length;
- **scope:** named conversation ids and a message range (sequence or date range inside the Authority's own bounds); no wildcard; "everything a person sent or received" is
  available **only** as a hold-backed custodian scope (§32.7), never a plain read grant;
- requested duration (capped by policy), and whether edit history is in scope (default: latest text plus an "edited" marker; originals only if named).

Attachments are **excluded** from governance read in V1 (they depend on BL-DOCSEC-01; Sealed attachments stay excluded).

### 32.5 Grant lifecycle and the read path

`RequestConversationDisclosure → ApproveConversationDisclosure (requires distinct approver) → [Active] → Expire | Revoke`. Each transition is an Authority **security
command** (journalled, revision-fenced, replay-archived, externally anchored, idempotent), not a business-database flag, and the grant carries an absolute
expiry computed with **Authority time**. Revocation is available to the approver, to any holder of the organization's Security Administrator authority, and
to the policy switch. A grant cannot be extended; a new request and approval are required.

Reading uses `ReadForDisclosure(grant, conversation, range)`, which (a) re-checks the grant, expiry, step-up freshness and policy on **every call**, (b) returns only
the granted range, (c) **never widens or substitutes a participant's own visible range**, (d) is served to a restricted viewer that disables export, copy
shortcuts and printing where the browser permits (a deterrent, not a control; a screenshot cannot be prevented), and (e) emits a durable access event **before**
any plaintext is returned: if the audit intake is unavailable the read is **denied** (fail closed). Keys are never exposed to the viewer or the export.

### 32.6 FIDO2 step-up

Fresh step-up (G27, PB-08: a verified phishing-resistant or FIDO2 authentication per tenant policy; a generic MFA claim is insufficient) is required for:
the requester at request, **each approver at approval**, and the viewer **at each opening session** (freshness window, default 15 minutes, never longer than the organization's
step-up policy) and at export. Where the identity provider cannot attest freshness, the operation **fails closed**. Step-up never substitutes for the dual
approval or for authorization. This design requires an enforced FIDO2 organization floor and therefore depends on the shared platform capabilities in §35
(production identity assertion validation and provider-independent step-up evidence).

### 32.7 Legal holds and disclosure export

- Hold scopes proposed in OD-MSG-10: `Organization` (exists), `Conversation`, `Person` (custodian). A hold blocks disposition of ciphertext, leaves and the
  archive copy (§33), and prevents `Disposed` voiding. It does not suspend participants' normal use; edits and retractions already preserve originals.
- Hold creation and release are themselves dual-approved commands with a case reference.
- A **disclosure export** is a governance export (the C17/C12 pattern): produced by the worker from a granted scope, assembled from `ReadForDisclosure` output only,
  carrying a signed manifest (scope, grant id, approvers, time, content digest), encrypted for transfer, short-lived and single-use retrieval, stored only in an
  approved Canadian location (PB-10), and watermarked with the grant id. The export copy leaves the system and **cannot be recalled** (stated).

### 32.8 Audit integrity

Grant commands are security-journal events and are anchored like any other security revision. Each viewer open and each export is a sensitive-read event through the
independent durable intake (§4T.1 of the repository standard) with: grant id, requester, approvers, viewer, conversation, range, count of messages released, time,
outcome and step-up evidence reference, **never text**. Security Auditors can read the trail; the participants' notice follows the organization policy; a
failed or denied attempt is audited too. The audit does not become a content store.

### 32.9 Emergency access

Default **off**. If an organization enables it: the same two persons and the same step-up are still required (there is no single-person emergency bypass); the
duration is capped at 24 hours; Security Administrators are notified at once; a **post-hoc review by a third person** (Security Auditor) is mandatory within 72 hours
or the grant is flagged; and it cannot bypass the Authority gate or the audit-intake rule. If the Authority or the KMS is unavailable there is **no** emergency
content access (fail closed); recovery follows §33.

### 32.10 What remains open (all under OD-MSG-11)

Whether to offer permanent disablement; the approver set and whether three-person approval is default for exports; the participant-notice default; whether
`Person` (custodian) scope may exist before a hold workflow ships; whether emergency access is offered at all; and the legal wording about the limits of
disclosure for Canadian jurisdictions (requires **counsel**, not AI design). Estimate if approved: a separate work package (§36).

---

---

## 33. Ciphertext durability and coordinated disaster recovery design (OD-MSG-23)

Owner direction: encrypted message ciphertext must have a **documented recoverability and coordinated backup strategy**; replication alone is not a backup; disaster
recovery must not weaken confidentiality or integrity. This section is design only. It builds on `COORDINATED_DISASTER_RECOVERY.md` (G14), PB-09, PB-10 and the leaf and
checkpoint design of §9.4. Nothing here is tested, and no recovery claim is made.

### 33.1 Failure domains and what protects each

| Domain | Holds | Failure it suffers | Protection (proposed) |
|---|---|---|---|
| BusinessDb primary | message ciphertext rows (`Staged`, `Committed`), participant projection, inbox streams, receipts | disk loss, bad deploy, operator error, malicious delete | zone-redundant or synchronous HA **and** continuous WAL archiving for point-in-time recovery **and** an independent immutable copy (below) |
| BusinessDb replica | a live copy | replicates deletes and corruption instantly | **not a backup**; availability only |
| BusinessDb backups and PITR | historical state | tail loss between the last archived WAL and failure; restore to the wrong point | tested restores; retention covers the organization's retention policy |
| **Message ciphertext archive** (proposed) | the sealed envelope of every committed message, append-only | deletion or corruption of the archive | separately administered, versioned, **immutable (WORM or object lock)**, Canadian location, different credentials from BusinessDb |
| AuthorityDb | membership, sequences, chained leaves, epoch registrations, grants | restore behind, corruption | its own PITR plus the replayable security-journal archive; heads and chains in externally receipted checkpoints |
| Checkpoint and receipt store | head, chain hash, epoch registrations, archive receipts | tamper, loss | immutable store separate from both databases (Confidential Ledger in Azure; an object-lock bucket or transparency-log service in private cloud) |
| Key material (KMS, HSM, Vault) | KEK versions that wrap epoch seeds | key loss, wrong version after restore | historical versions retained; Security Domain quorum for HSM; self-hosted Vault with sealed, offline-quorum backups; tested restore with **old key versions** |
| SpiceDB | membership edges | restore behind | deterministic rebuild from the journal (existing G14 design) |

### 33.2 Why the ciphertext archive

The first design acknowledged "Sent" (the Authority committed the leaf) while the only copy of the ciphertext was in BusinessDb. A tail loss in BusinessDb is then **detected**
(the Authority head is ahead; §9.4) but **cannot be repaired**, because a digest cannot reconstruct a message (the same reason G14 requires immutable committed bytes for records).
Options:

| Option | Recoverability | RPO for messages | Cost and complexity | Verdict |
|---|---|---|---|---|
| **A** HA plus PITR only | repairs most failures; cannot recover a tail lost by an asynchronous failover or a lost WAL segment; geo-backup alone can be up to about one hour (PB-10 note) | seconds (synchronous HA) to minutes or an hour (asynchronous / geo); **cannot by itself prove the 15-minute business RPO** | low | acceptable as the V1 baseline **only** with an explicit, stated RPO |
| **B** A plus append-only ciphertext archive | repairs any BusinessDb loss: replay the archive, verify each envelope digest against the Authority leaf, rebuild the row | archive lag (target a few seconds; **to be measured**) | moderate: a worker, an immutable store, receipts in checkpoints, a replay tool | **recommended** before onboarding real customers |
| **C** Accept loss and void | detection only; lost messages become `Voided(RowLost)` placeholders | unbounded tail | none | **not recommended** except as a documented residual risk for pilot use |

**Recommendation (OD-MSG-23):** A for V1 development and pilots, with the stated residual risk; B as the documented strategy and a **release condition before real production
customers**. The archive stores only the portable envelope (ciphertext, header, wrapped seed); it holds **no keys and no plaintext**, is written by a worker identity that
cannot read BusinessDb content, and is read only by a recovery identity. Its receipts are folded into the head checkpoints (§9.4), so a missing or altered archive object is itself
detectable. It must never become a second source of truth for authorization.

### 33.3 Ordering, acknowledgement and consistency

1. Staged row durable in BusinessDb (synchronous commit).
2. Authority commit of the leaf (sequence, chain, epoch). **"Sent" stays defined as this step** (§11.1).
3. Finalize in BusinessDb **and** enqueue archive write (the outbox in the same transaction; no second write path that can be skipped).
4. Worker writes the envelope to the archive and records the receipt; the next checkpoint includes the archive position.

Consequence: a window exists between 2 and 4 in which a BusinessDb loss loses the only copy. The window is the **archive lag**, which is the messaging RPO under option B. If the
owner wants zero loss for a message the sender was told was "Sent", the alternative is to make the archive write part of the acknowledgement (higher latency, a new availability
dependency); this is an owner trade-off under OD-MSG-23 and is not recommended by default.

### 33.4 Detecting inconsistent restores (fail closed)

For each conversation the recovery verification compares four values: the Authority head and chain hash, the last externally anchored checkpoint, the BusinessDb head, and the archive position.

| Restore case | Detection | Result |
|---|---|---|
| BusinessDb restored behind the Authority | business head < Authority head | affected conversations **quarantined**; rebuild from the archive and verify each envelope against its leaf; else `Voided(RowLost)` under dual approval |
| AuthorityDb restored behind the business | business head > Authority head; chain or checkpoint mismatch | quarantined; the sequence base skips ahead so **no sequence is reused**; supervised recovery ("recovered, unattested" under dual approval, no trust-on-first-use adoption) |
| Both restored to different points | head or chain mismatch against the anchored checkpoint | quarantined; recovery epoch gate stays closed |
| Keys restored to an older version | open fails (wrong key version / AAD) | fail closed; recover the key version; never fall back |
| Archive object missing or altered | receipt mismatch in a checkpoint | incident; restore from the archive's own versioning; not silently skipped |
| Membership state restored | journal replay; `visible_from` carried in the event body | removed participants stay removed |

A restored environment stays behind the **recovery epoch gate** until verification passes; old sessions, hub connections, unlocks and cached decisions are invalidated; a rolled-back
BusinessDb can never make the Authority accept an older state. Quarantine never substitutes an older value.

### 33.5 Keys and confidentiality

- Epoch envelopes are self-contained (wrapped seed in the header), so ciphertext, wrapped key and KEK **version reference** always travel together; the KEK versions needed by retained messages
  and archives must be retained for the retention period and tested in restore drills (E3 retention rules).
- Backups and the archive contain ciphertext only; recovery tooling verifies digests and chains and **cannot decrypt**. The recovery identity has no KMS unwrap right.
- Recovery must not weaken policy: restores never revive a removed participant, never lower an encryption floor or FIDO2 policy, and never reuse a sequence.

### 33.6 Objectives

| Objective | Source | Messaging position |
|---|---|---|
| RTO 4 hours | PB-09 | achievable only if the replay tooling is rehearsed; **unmeasured** |
| Business RPO ≤ 15 minutes | PB-09 | **not provable under option A** alone (geo-backup up to about one hour); plausible under option B if archive lag is measured in seconds; must be proven in staging |
| Authority revocations never roll back | PB-09 and CLAUDE.md | unchanged |
| Detection of inconsistency | G14 | §33.4 |

### 33.7 Recovery testing (proposed MSG rows for DR-01…DR-36)

MSG-DR-01 BusinessDb restored behind the head; MSG-DR-02 AuthorityDb restored behind; MSG-DR-03 both at different points; MSG-DR-04 historic KEK version restore; MSG-DR-05 archive replay rebuilds a
conversation with identical digests; MSG-DR-06 altered or missing archive object detected; MSG-DR-07 removed participant after restore; MSG-DR-08 no sequence reuse; MSG-DR-09 measured archive lag and
message RPO; MSG-DR-10 measured RTO for a 100,000-message organization. Each must run in staging with real services before any recovery claim (G14 stays open).

---

---

## 34. MSG-0 feasibility findings (assignment 3)

**Scope and honesty.** Agent A (fresh-context, isolated, disposable experiments) tested the **shape** of the proposed protocol at the PostgreSQL level: lock protocol, ordering, idempotency, abort fence, partial
failure, `LISTEN/NOTIFY` and organization-gate coupling. It used synthetic tables in two throw-away `postgres:18.0` containers (one standing in for AuthorityDb, one for BusinessDb). It is **not** the real
Authority: there is no HTTP hop, EF Core, actor binding, C15 session digest, SpiceDB projection, HSM, ledger, KMS, envelope validation or archive. Those add work *inside* the conversation lock, so real per-conversation
throughput will be **lower** and hold times **longer** than measured here. No production code, existing database, infrastructure or Authority state was touched. Labels: **MEASURED** (observed in these runs),
**MODEL** (simulation), **REASONED** (argument, not measured). Raw outputs, scripts, acceptance criteria and a results narrative are in
`docs/architecture/experiments/bl-msg-01-msg0/` (§37).

### 34.1 Acceptance criteria and verdicts

Criteria were written before the runs (`CRITERIA.md`). Eleven experiments:

| Id | Question | Verdict | One line |
|---|---|---|---|
| C1 | Does the lock protocol hold its latency while record commits hold the org row `FOR UPDATE`? | **PASS** (proposed); naive **FAIL**; org `FOR SHARE` **FAIL** | Proposed protocol p95 29–36 ms at 10/s and 36 ms at 29/s with the org lock held 48–96 % of the time |
| C2 | Is lock order org → conversation deadlock-free, and is the reverse a hazard? | **PASS** | 0 deadlocks in the fixed order; reversed order 141 deadlocks in 10 s; a *locking* verify-after re-read also deadlocks |
| C3 | Is the per-conversation counter gap-free and duplicate-free under concurrency? | **PASS** | 0 duplicates, 0 gaps, chain valid for N = 1, 4, 16, 64 (640 submissions each); about 50–62 commits/s on one conversation |
| C4 | Can a message commit after a removal or a binding disable? | **PASS for removal; FAIL as specified for binding disable** | Removal 0/200 violations; unlocked binding read 109/200 violations; `FOR SHARE` on the binding row 0/200 |
| C5 | Is idempotency exact, with conflicts on a different digest? | **PASS** | Same identity returns the same sequence; different digest conflicts; 32 concurrent retries produce 1 leaf and 31 replays |
| C6 | Does `AbortMessage` race safely with a late commit? | **PASS** | 300 races: 136 leaf, 164 tombstone, 0 both, 0 neither, 0 inconsistent returns |
| C7 | Do abandoned or killed allocations leave gaps? | **PASS** | 10 killed and 10 rolled-back allocations produced 0 gaps; reader classification correct on a synthetic set |
| C8 | Do cross-store partial failures converge, and are restores detected? | **PASS with a correction** | All injected cases converge; a restore behind the head is detected; "checkpoint + small margin" **reused sequences** (§34.2 item 3) |
| C9 | Does `LISTEN/NOTIFY` behave as §10.5 claims, at what latency and loss? | **PASS** (500/s **INCONCLUSIVE**) | After-commit, ordering, 8,000-byte limit and duplicate collapse confirmed; 0 loss while connected; p95 5.8 / 14 / 22 ms at 10 / 100 / 306 per second |
| C10 | Do surviving listeners survive a replica kill, and does a reconnect storm hurt? | **PASS** (pooler **NOT PERFORMED**) | Listeners on other replicas unaffected; 500-client storm p95 260–366 ms with no jitter and 5–7 ms with 5 s jitter |
| C11 | Does the organization-wide gate limit messaging availability? | **FAIL** at 2.4 commands/s (and 3) | Gate closed 56–80 % of the time at 2.4/s; about 3.5 % of sends exceed 30 s (model); measured p95 14 s |

### 34.2 Measurements that matter

**Environment.** Windows 11, Docker Desktop (WSL2), 16 CPUs and 15.2 GiB reported, about 30 unrelated containers running concurrently (not touched), so timings are **indicative only**. Each container
`--cpus 2 --memory 2g`, `shared_buffers=256MB`, `deadlock_timeout=200ms`. Client: Python 3.14, psycopg 3.3.9, threads. Observed client round trip 2–3 ms per statement through the Docker Desktop port forward.

**C1 lock protocol (MEASURED).** Background "record commits" at 2.4 per second, each locking the organization row `FOR UPDATE` and holding it 200 or 400 ms; message commits Poisson, 20 conversations, 30 s
measured. Database time = BEGIN to COMMIT return.

| Variant | Hold ms | Messages committed (30 s) | p50 / p95 / p99 / max ms | Record lock-wait p95 ms | Errors |
|---|---|---|---|---|---|
| Proposed (no org lock, non-locking gate read) | 200 | 311 and 307 | 20 / 29.5–31.6 / 33–44 / 37–88 | 268–295 | 0 |
| Proposed | 400 | 294 and 277 | 20–21 / 31–36 / 44–47 / 51–66 | about 2,055 | 0 |
| Proposed, 30 messages/s offered | 400 | 869 of 870 offered | 22 / 36 / 84 / 110 | 2,044 | 0 |
| Naive (message takes the org row `FOR UPDATE`) | 200 / 400 | 278 / 300 | p95 **778 ms / 3,062 ms** | 674 / 2,769 | 0 |
| Org row `FOR SHARE` | 200 / 400 | 313 / 281 | p95 **434 ms / 2,467 ms** | 424 / 2,196 | 0 |

At 400 ms the synthetic record load alone saturates (utilization about 0.96), reproducing the R-37 shape; message latency stays unchanged. The `FOR SHARE` variant confirms the queueing hazard the proposal
predicts. The naive variant also starves record commits (record lock-wait p95 2.8 s).

**C4 revocation races (MEASURED, 200 iterations each, 3 ms injected delay between check and leaf insert).** Removal (org lock then conversation lock, `removed_after_sequence` = head): 768 leaves before the
cut-off, 1,222 refusals after, **0 violations**. Binding disable with the message reading the binding row `FOR SHARE`: **0 violations**. Binding disable with an unlocked read: **109 violations** (leaf commit
timestamp later than the disable's). The injected delay widens the window, so the number shows the *possibility*, not a production rate.

**C8 partial failure (MEASURED with `docker kill`/`start`).** Killing BusinessDb after the Authority commit: finalize from the leaf, converged. Killing AuthorityDb before commit, or during an in-flight commit
(outcome unknown to the API): `AbortMessage` wrote a tombstone, the row expired, a late retry returned `Aborted`, chain valid. BusinessDb restored behind the Authority head (7–10 lost): detected by
contiguity against the head; the rows are unrecoverable from BusinessDb. AuthorityDb restored behind (leaves 6–11 lost, archived checkpoint at 8): detected by business rows beyond the head **and** by a checkpoint
above the head. **Sequence reuse after restore:** with no skip, 3 sequences were reused; with "checkpoint + 2", 1 was reused; with `max(checkpoint, highest business sequence) + 10⁶`, 0.

**C9, C10 hint bus (MEASURED on the BusinessDb stand-in, three listener connections as three replicas).** A notification is not delivered before commit, never delivered when rolled back, and arrives in order
(200 sequential). A 7,999-byte payload is accepted and 8,000 bytes is rejected; five identical notifications in one transaction collapse to one. Latency from commit call to listener receive: 4.7 / 5.8 / 8.0 /
9.5 ms (p50 / p95 / p99 / max) at 10 per second; 4.8 / 14 / 39 / 78 at 100; 14.3 / 22.2 / 28.8 / 63–121 at **306 per second achieved** (six client sender threads saturated; the 500/s target was not reached).
A listener disconnected for 100 notifications received **none** after reconnecting (loss proven); stream-sequence catch-up repaired 42 of 42 users. A listening session left with an open transaction pinned the
queue: 10,000 notifications of about 930 bytes used about 0.12 % of the 8 GB queue and released when the session ended (the queue was not filled). After a `pg_terminate_backend` on one replica's listener, the
other two replicas received all notifications; the killed replica surfaced `OperationalError` (it must reconnect and catch up). A 500-client reconnect storm over 60 connections: p95 260–366 ms with no jitter
and 5–7 ms with 5 s of uniform jitter. The `changes` query ran in 0.35 ms server time. **Group fan-out bump:** 49 single-row updates in `ORDER BY user_id`: 12.4 sends/s, 0 deadlocks, p50 397 ms; the same in
random order: 131 deadlocks; one set-based statement (`SELECT … ORDER BY user_id FOR UPDATE`, then `UPDATE`): 41.7 sends/s, 0 deadlocks, p50 122 ms (a deliberately saturating worst case).

**C11 organization-gate coupling (MODEL plus MEASURED).** Model: one hour simulated, 10 sends per second, gate closure D uniform on 164–513 ms (the R-37 range), full-jitter backoff (base 100 ms, cap 2 s), give
up at 30 s:

| Commands/s | Gate closed (serialized) | Closed if closures overlap | Sends over 30 s | Added latency p50 / p95 / p99 |
|---|---|---|---|---|
| 0.5 | 16 % | 16 % | 0 | 0 / 0.6 s / 1.7 s |
| 1.0 | 33 % | 29 % | 0 | 0 / 1.9 s / 3.7 s |
| 2.4 | 80 % | 56 % | **3.45 %** | 2.9 s / 25.5 s / 30.9 s |
| 3.0 | 99 % (unstable queue) | 64 % | **92.7 %** | 30.5 s / 31.5 s / 31.8 s |

Measured against the stand-in for 30 s at 2.4 commands per second: 280 sends, send latency including retries p50 3.9 s, p95 14.4 s, p99 21.8 s, max 29.5 s; closed fraction about 0.89.

### 34.3 Findings that change the design

1. **The binding (account-revocation) check must lock.** §9.3 said an enabled binding is part of every decision but not how it is read. An unlocked read lets a message commit after `DisableIdentityBinding`.
   Rule: read the binding row **`FOR SHARE`** inside the message transaction (REASONED: `FOR KEY SHARE` would not conflict with the update of a non-key column). Per-user, so it does not reintroduce
   organization-wide queueing. The same applies to any per-actor revocation state the commit reads (the session-digest row). Applied in §9.3.
2. **The post-lock gate re-read must stay non-locking.** Making it `FOR SHARE` or `FOR UPDATE` on the organization row inverts the lock order and deadlocks against membership commands. Applied in §9.3.
3. **The sequence base after an AuthorityDb restore is `max(archived checkpoint head, highest business sequence) + a margin larger than the maximum leaves per checkpoint interval`** (a fixed large margin such as
   10⁶ is simplest), with a sanity cap and quarantine if a hostile BusinessDb inflates sequences. A business value can only *raise* the base, so a hostile BusinessDb can at worst waste sequence space. Applied in §9.4 and §33.
4. **Fan-out bump is one set-based statement** in `ORDER BY user_id` (3.4 times the throughput of row-by-row, with the same zero deadlocks); random order deadlocks (B-9 is necessary, not cosmetic). Applied in §10.4.
5. **The organization gate, not the lock protocol, limits messaging availability.** The proposal's fallbacks (batching, a lower budget, a membership epoch) address lock contention, which measured fine; they do not
   address gate closure. At the R-37 rate of 2.4 commands per second messaging in the organization is refused 56–80 % of the time and about 3.5 % of sends exceed the client's 30 s budget; at 3 per second the
   gate effectively never opens. The client retry rule of §9.7 cannot absorb this. **Decision needed (OD-MSG-25):** (a) accept degraded messaging while security commands are frequent, documented in PB-09;
   (b) shrink R-37's gate window first; or (c) let a **content** commit depend on a per-conversation "projection-current" check instead of the organization-wide gate, on the argument that a command that does not
   change a conversation's membership cannot change who may read or send in it (REASONED; needs security review and is **not** recommended without it). Messaging must not be built assuming (c).
6. **`LISTEN/NOTIFY` suits a hint bus at PB-09 scale.** 10 sends per second to groups averaging 5 is about 50 hints per second, well inside the measured 306 per second with 0 loss. Loss on disconnect is real; the
   stream-sequence catch-up is mandatory, not optional.
7. **Reconnect storms need jitter.** A 5 s jitter reduced p95 from 260–366 ms to 5–7 ms. Applied in §10.3.

### 34.4 What was not tested, with a reproducible plan

| Not tested | Why | Plan |
|---|---|---|
| The real Authority path (HTTP, actor binding, C15 digest, SpiceDB, EF Core) | MSG-1 code does not exist | Run the C1 driver against the real `CommitConversationMessage` in the sectest stack at the start of MSG-1, measuring time inside the conversation lock |
| Transaction-mode pooler with `LISTEN` | No pgbouncer image present; none pulled | PgBouncer in `pool_mode=transaction` in front of the BusinessDb stand-in; expect `LISTEN` unusable through it (documented) and verify a direct session beside it |
| 500 notifications per second | Client-bound at 306 per second (six sender threads) | Repeat with 16 or more sender threads or several processes |
| A full 8 GB notification queue | Deliberately not filled | Throw-away container with a small `max_notify_queue_pages`; stall a listener; record the commit failure mode |
| Real point-in-time recovery | C8 used logical table snapshots | `pg_basebackup` plus WAL replay to a chosen time on both stand-ins |
| Latency on separate hosts or Azure Flexible Server | Single Windows host | Repeat on the staging environment |
| Hub CPU and fan-out, nginx, Container Apps | Out of database scope | MSG-2 benchmark |
| KMS throughput and the cost of an unwrap per (conversation, epoch) | No KMS in scope | Measure against Vault Transit locally and the real KMS in staging; it also sets the epoch bounds (§36.1 B2-03) |
| The Authority-to-API revocation path | Not designed (§35.1 item 3) | MSG-2 design item |

### 34.5 Limitations and biases

Single host shared with other containers; C1 overlapped with C9 and the storm re-run overlapped with C2–C7; the emulated critical section is short (about six round trips), so real hold times are longer; the record
hold time is a `pg_sleep`, so its effect is only through the organization row lock (which is the point); the C11 model assumes Poisson commands and uniform closure (the serialized and overlapping columns bracket
reality); C4's injected delay widens races; `deadlock_timeout` was 200 ms (default 1 s), so deadlocked transactions resolve faster than in production.
**Harness defects found and corrected by the agent** (raw outputs kept): the first C4 run was vacuous (senders connected after the cut-off); the first C6 run never raced (abort always won); the first C10 storm
included connection set-up and did not sort the jitter; the first five C1 runs did not record the exact offered count (every offered message still committed). Only corrected runs are used.

### 34.6 MSG-0 closing items (still open; none blocks the owner's decisions, all must close before the stated point)

| # | Item | Needed before |
|---|---|---|
| 1 | Real-Authority lock and latency benchmark with the real critical section | MSG-1 acceptance (start of MSG-1) |
| 2 | PgBouncer transaction-mode test for `LISTEN`; decide the dedicated-connection rule | MSG-2 |
| 3 | True 500 per second notification run and the 8 GB queue failure mode | MSG-2 acceptance |
| 4 | Real PITR rehearsal of both stores with the §33 matrix (DR-MSG-01…10) | MSG-6 and any production claim |
| 5 | Authority-to-API revocation path design and test | MSG-2 |
| 6 | KMS unwrap throughput, which fixes the epoch bounds and OD-MSG-5 | MSG-1 design freeze |
| 7 | OD-MSG-25 decision (gate coupling) and, if option (c), a security review of the per-conversation check | MSG-1 design freeze |
| 8 | E3 amendment and independent cryptographic review V2-IND-01 (§36) | MSG-1 |

---

## 35. Shared platform capabilities and dependency ordering

Agent C (fresh-context, read-only) investigated nine capabilities that messaging needs and that other modules would reuse. Basis: **V** verified in the repository or specifications, **R**
reasoned, **U** unverified. Effort figures are **estimates** in agent-hours (best / expected / worst), calibrated against §21 and the C14 proposal; the repository has no measured figures
for these items. Every candidate item below is **proposed and needs owner authorization**; **no backlog identifier, issue or PR was created**, and existing identifiers are used only to show overlap.

### 35.1 Headline corrections to revision 2

1. **The key-ring gap is narrower than §10.5 and R-14 said (V).** `BusinessDataProtection.cs` already supports a shared file-system ring through `DataProtection:KeyRingDirectory`, and
   `compose.security-test.yaml` runs `api` and `api-secondary` on one ring; G23 test 5 (`ParallelApiInstancesObserveTheSameRevocation`) proves two replicas can decrypt each other's tickets in
   Docker. The gap is a **production-grade, encrypted-at-rest, provider-neutral** ring, not "two replicas cannot decrypt each other's session tickets today" (that sentence is withdrawn).
2. **LISTEN/NOTIFY already exists in the Authority (V).** `AuthorityWorkNotificationListener.cs` and `AuthorityWorkSignal.cs` (C-150 R56-B) use one dedicated unpooled connection, an empty payload,
   a wake-up on every reconnect and a durable scan as the fallback. That is the template for the hint bus. The business API and worker have nothing like it (no LISTEN, `pg_notify`, Redis or SignalR).
3. **Authority-originated revocation cannot reach API replicas through a BusinessDb NOTIFY (R).** The Authority must not write to BusinessDb. Revocations that start in the Authority (administrator
   disable, membership removal, an identity provider back-channel logout) need an explicit Authority-to-API path, or the peek interval is the only bound. §10.3 covered only API-originated
   `session.ended`. This is an MSG-0 design item (§34).
4. **Entra is not hard-wired in code, but it is in the specifications (V).** The business API refuses any non-test provider at startup (`BusinessAuthentication.cs:386-388` rejects `EntraId` as not
   operable in Stage B) and the Authority refuses any provider other than the HS256 test provider (`InternalAuthentication.cs:399-401`). Neither has an OIDC handler, and no
   `IIdentityProvider` or `IIdentityProviderAuthenticationPolicyAdapter` exists in code. Entra is hard-wired in PB-08 (`acrs`, Conditional Access, authentication context), ADR-PB-008 decisions 1, 5
   and 6, and roadmap items PRD-1 to PRD-3. CLAUDE.md §4J already allows other OIDC providers through an adapter that **reports unsupported and blocks enforcement**, so provider independence
   is consistent with the governing instructions. The Azure-specific parts are ADR-PB-005 and ADR-PB-010 (Managed HSM, Confidential Ledger, Blob) and §4P ("production fails startup unless Managed
   HSM"); self-hosted production needs an **owner-approved ADR amendment that defines equivalent assurance**. No weakening of a Level 2 control is proposed.

### 35.2 Capability register

| # | Capability | Exists (V) | Missing | Applicable decisions | Messaging prerequisite | Existing items it overlaps | Effort (est.) |
|---|---|---|---|---|---|---|---|
| 1 | **Shared Data Protection key ring** | Optional file-system ring (`KeyRingDirectory`), proven for two replicas in Docker. No encryption at rest; production Blob and Key Vault "not configured". The ticket holds the raw assertion, CSRF claim and session secret; cursors and antiforgery also use the ring | Provider switch behind `AddBusinessDataProtection`: encrypted shared volume, **PostgreSQL EF Core key store with X.509 protection (the wrapping key must live outside BusinessDb, or a hostile DBA could read assertions from tickets)**, Azure Blob and Key Vault, Vault Transit `IXmlEncryptor`; rotation and `RevokeAllKeys` runbook | ADR-PB-005, PB-08, G23 | **Hard** for any multi-replica messaging claim (MSG-2) | PRD-1, PRD-2, SB-4, G23, PB-11 | 6 / 10 / 18 (Azure adapter not estimable without a subscription) |
| 2 | **Production identity assertion validation** | HS256 test assertion in both services; the API forwards the raw assertion; the 4J policy tables and workflow (PG-047) are not built | Authorization-code with PKCE BFF; state, nonce, discovery, JWKS rotation; Authority-side validation against per-organization `(issuer, subject)` bindings; back-channel logout; the choice between carrying an IdP ID token and an Authority-issued session assertion (the ticket now carries an assertion up to about 12 h old, A-5) | ADR-PB-008, PB-08, §4J, §4X | **Not** for MSG-0…MSG-6 build; **hard** for any production assurance claim | PRD-1, SB-2, SB-5, PP-03, PG-003, PG-047, G09, G22, G23, G26, SD-5; Dependabot PR #54 | generic OIDC 28 / 44 / 75; Entra profile with a real tenant adds 16 / 26 / 45 |
| 3 | **Provider-independent identity architecture** | Only the spec boundary `IIdentityProvider` and the adapter in §4J (no code). ADR-PB-008 marks "arbitrary OIDC providers" out of scope for V1 | ADR amendment: Entra **and** any standards-based OIDC provider that passes a capability conformance profile; PB-08 re-expressed as a capability profile with an Entra mapping and a generic mapping (`acr`, `max_age`, `auth_time`); per-organization issuer bindings replacing the single `Identity:UserAssertion` configuration; PB-10 rows | ADR-PB-008, §4J | No (enabling decision for Azure, private cloud and self-hosted) | ADR-PB-008, PRD-1, PRD-2, PP-03; issue #43 (deployment models, deferred) | 10 / 16 / 28 |
| 4 | **Non-touching session validation (peek)** | `SessionService.ValidateAsync` enforces idle expiry (line 119) and writes `SessionLastSeenOn` at most every 60 s (lines 124-126); no peek | `PeekAsync` that enforces revoked, absolute and idle expiry and **never writes**; internal endpoint, contract and batch-by-digest form; extract the private `ValidateSessionAsync` into a port; adversarial test that a peek never extends the idle window; rate limit | G23, PB-08, §4L.5 | **Hard** for MSG-2 | G23, PRD-1 | 5 / 8 / 14 |
| 5 | **Immediate session and connection revocation** | Pull only: every cookie request validates; logout revokes at the Authority; no push, no registry, no back-channel logout | Per-replica connection registry by session digest; `session.ended` on the bus (best effort); an Authority-to-API path; optional OIDC back-channel logout and shared-signals intake | G23, PB-08 deprovisioning | Soft (the peek is the bound) | PRD-1, G23 | local registry 6 / 10 / 18; Authority-to-API 6 / 10 / 16; back-channel logout 6 / 10 / 18 |
| 6 | **Multi-instance event distribution (hint bus)** | The Authority listener (template). Polling is the norm in the business UI (`refetchInterval` on import, export and upload pages). No SignalR, SSE or Redis | A generic `IInboxHintBus` (rename of `IMessagingHintPublisher`) with `InProcess` and `PostgresNotify` adapters, one dedicated `LISTEN` connection per replica, a sweeper in the API, `stream_epoch`; optional Redis and Azure adapters; ADR-PB-007 Amendment A2; proxy and CSP changes (open PR #131 touches CSP, so coordinate) | ADR-PB-007, A1/SD-6, PB-09 | **Hard** for multi-replica MSG-2 | C-150 R56-B, C11, PB-09; PR #130, PR #131 | bus without the hub 8 / 14 / 24; each optional adapter 4 / 6 / 10 |
| 7 | **Coordinated disaster recovery (G14)** | `COORDINATED_DISASTER_RECOVERY.md` and the runbook and test plan (DR-01…DR-36) are normative, not deployed or tested; only a Dev/Test CLI (`JournalRecoveryCommand`) exists | Recovery control plane, epochs and fencing, two-human approval (PP-04), object-catalogue recovery, HSM and security-domain ceremony (PP-05, PRD-5); messaging heads, chains, epochs, `stream_epoch` and the ciphertext archive in the inventory | G14, PB-09, PB-10 | Soft for MSG-0…5 (inventory); **hard** for any production claim | G14, PRD-5, PP-04, PP-05, PP-10, SB-8, UF-10 | messaging inventory and tests 6 / 10 / 18; full G14 not estimated in the repository (my rough figure 120 / 200 / 340) |
| 8 | **External integrity checkpoint infrastructure** | `ISecurityEventArchive` (create-only, idempotent, receipt digest) over Azurite as a WORM test double; `IJournalReceiptVerifier`; `ContentCheckpointReceipts` (content released only when its checkpoint binds the head and carries a trusted receipt) | Production immutable archive (PP-01) and monotonic anchor (PP-02); a provider-neutral anchor port; self-hosted equivalents (object-lock storage, an RFC 3161 timestamp authority, or a transparency-log style service) needing an owner-approved equivalence definition and independent review. Messaging reuses the stream with a new event kind | ADR-PB-005, -010, -012, §4P | Soft (Azurite double for development); hard for production | PP-01, PP-02, SB-9, PRD-3, PRD-6, G11, G24 | messaging increment 3 / 5 / 9; Azure ledger adapter 14 / 24 / 40; self-hosted adapter 16 / 28 / 48 |
| 9 | **FIDO2 and WebAuthn step-up** | `HumanCommandStepUpGate` refuses every human command with `PB08_STEP_UP_NOT_AVAILABLE` unless a synthetic Dev/Testing marker is set; operator evidence refuses `EntraTransactionStepUp`; the policy status is always "not enforced" | A real step-up path, freshness and authentication-class verification, the 4J lifecycle (`NotConfigured → Preparing → ReadyForEnforcement → Enforced`, dual approval, monotonic enforcement, reconciliation), scoped step-up grants | PB-08, §4J, G27 | Not for MSG-0…5; **MSG-6 governance in production** depends on it | G27, PRD-1, SB-5, PG-047, G26, SD-5 | OIDC step-up plus gate replacement 24 / 40 / 70; 4J workflow and page 30 / 50 / 85; native WebAuthn relying party 40 / 70 / 120 (only if route B is approved) |

### 35.3 Step-up: two routes, and what standards-based evidence can prove

- **Route A, identity-provider delegated (default under PB-08).** The BFF re-initiates authentication with `acr_values` and `max_age` (OpenID Connect Core); RFC 9470 formalizes the challenge
  (`insufficient_user_authentication`). The server verifies `acr` (mapped to an **administrator-verified** policy binding), `auth_time` and freshness. This needs the provider capability profile of item 3.
- **Route B, native WebAuthn relying party (optional).** §4J says not to run a parallel relying party for Entra-managed identities. For a standards-based provider that cannot attest FIDO2, a relying
  party storing public credentials in AuthorityDb is a candidate and can bind a challenge to a transaction digest, which OIDC alone cannot. It needs an ADR and independent review.
- **Reliability of claims (R, partly U):** the meaning of an `acr` value is provider-defined and not portable; `amr` has no FIDO2-specific value and PB-08 already forbids relying on `amr` or "mfa"
  alone; `auth_time` with `max_age` gives freshness; neither OIDC nor RFC 9470 binds a step-up to a **specific transaction**, which PB-08 asks to approximate with operation class, session and a
  short validity window. FIDO2-only proof therefore depends on provider policy introspection or on route B. Where a provider cannot supply it, §4J enforcement stays blocked, which is the
  specified fail-closed behaviour.
- **Providers (mostly U):** Entra supplies the evidence by design (authentication strengths, authentication context, claims challenge) with mechanisms that are not portable. Keycloak, Authentik, Okta/Auth0
  and ADFS were not verified against official documentation by the reviewer; none may be claimed as compliant until a conformance profile is run.
- **Adapter capability declaration (R):** discovery and key set; PKCE and PAR; claims returned (`acr`, `amr`, `auth_time`, stable `sub` and `iss`); whether `acr` values are policy-bound and
  administrator-readable; whether FIDO2-only can be proven; a per-user enrolment readiness query; policy drift detection; back-channel logout and shared-signals support; token lifetimes; tenant or realm format.

### 35.4 Recommended backlog placement (all proposed; owner authorization needed)

| Proposed item | Scope | Placement |
|---|---|---|
| Session peek | capability 4 | small platform item; a prerequisite for messaging |
| Provider-neutral Data Protection ring | capability 1 | small platform item; messaging prerequisite for multi-replica |
| OIDC provider capability profile and ADR-PB-008 amendment | capabilities 2 and 3 design; re-frame PRD-1 as generic OIDC core plus an Entra profile | design item **before** PRD-1 implementation so it is not built Entra-first and reworked |
| Inbox hint bus | capability 6 | scoped inside MSG-2 unless the owner wants module-wide push first |
| Self-hosted trust-service equivalence profile | capabilities 7 and 8 and ADR-PB-005, -010, -012, §4P | owner decision plus independent review; no weakening |
| Messaging DR inventory and checkpoint kind | capabilities 7 and 8 | inside MSG-1 (checkpoint kind) and MSG-6 or earlier (inventory) |

### 35.5 Dependency ordering

1. **Start independently, in parallel:** peek (4); key-ring adapters (1); provider-independence ADR amendment and capability profile (3); hint-bus contract and PostgreSQL adapter (6). MSG-0
   prototypes 4 and 6 and answers the Authority-to-API revocation question (5).
2. **MSG-1** needs none of the nine to build; it needs MSG-0, the owner decisions and the E3 amendment (§36).
3. **MSG-2** needs 1, 4 and 6 (hard for a multi-replica claim) and Amendment A2; the local registry from 5 is best effort.
4. **MSG-3, MSG-4, MSG-5** have no platform prerequisite from this list (MSG-5 attachments still wait for BL-DOCSEC-01).
5. **Before any production assurance claim:** 2, with 3 settled first, then the Entra profile; 7 and 8 with the self-hosted equivalence decision.
6. **Before production governance step-up (MSG-6):** 9, which depends on 2 and 3. Until then messaging reuses the synthetic Dev/Test gate like existing commands.
7. **Revocation push (5)** after 4 and 6; the Authority-to-API path and identity-provider signals follow the identity work.

### 35.6 Risks and unknowns

The Authority-to-API revocation path is not designed; self-hosted production versus the Azure-specific ADRs needs an owner-approved equivalence definition; provider claims are mostly unverified; the
session ticket carries an assertion up to about 12 h old, so the ring's confidentiality matters; `LISTEN` through poolers and the real proxy is untested for BusinessDb; effort figures exclude work that
needs a real Azure subscription or identity-provider tenant.

---

---

## 36. Updated cryptographic and integrity review (assignment 3)

Agent B (fresh-context, read-only AI review; **not human certification**) reviewed the epoch-seed construction, the per-message-seed fallback, the Authority registry, chained leaves, checkpoints,
the per-row HMAC question, sender attribution and coordinated recovery. It granted no exception and approved no decision: **the A-17 owner exception is not granted and OD-MSG-6 is not approved.**
Basis: **V** verified in the repository or a standard; **R** reasoned; **U** unverified. No custom primitive is recommended anywhere.

### 36.1 New findings

| Id | Severity | Basis | Finding | Disposition in this revision |
|---|---|---|---|---|
| B2-01 | High | V | A **"rewrap" of message history is impossible under the current Envelope v2.** H0 includes the KEK reference (`EnvelopeV2Header.cs:62-66`), and the commitment and every derived key are expanded over H0 (`:253-257`), so a new KEK version changes the commitment and the keys and forces re-encryption. E3 §5.4 (line 586) claims a document Rewrap keeps the seed and commitment unchanged, which contradicts the code (a **pre-existing E3 inconsistency** that also affects documents). The §9.4 leaf binds the digest of the full envelope, so any rewrap or reseal also breaks an append-only leaf. §6.1's "messaging reseal or rewrap command" is undefined | Message KEK rotation is **forward-only**: new epochs use the new version and history stays under retained versions (K-1). Incident re-encryption is a governed Authority `Reseal` that appends a chained supersession entry and keeps the original leaf. **Report the H0 contradiction to the E3 owner** |
| B2-02 | High | R | **"Never re-seal" conflicts with epoch closure and KEK activation.** A staged message sealed under an epoch that closes (membership change, 10,000 cap) or under a stale KEK version can never commit with its stored ciphertext (E3 TH-09 refuses stale-version seals). Concurrent replicas opening epochs race | Typed outcomes `EPOCH_CLOSED` and `STALE_KEY`; recommended handling is `AbortMessage` then a **new** `clientMessageId` (new message id) and the client resends; alternative is a bounded grace period for the immediately previous epoch. **Epoch creation is an Authority CAS and sealing happens only after the epoch is registered** |
| B2-03 | High | R | **Forward exposure of a multi-use seed.** A seed taken from the cache, a crash dump or swap decrypts every message of that epoch, including later ones, up to 10,000 messages or 90 days. Under the per-message fallback a leak exposes one message. This is the real cost of the epoch design and §6.1 did not state it | Add a threat row that quantifies it; **shorten the bounds** (candidate 1,000 messages or 24 hours, to be set from the MSG-0 KMS measurement); add an incident command that force-closes every epoch of an organization; pinned or native memory, crash dumps disabled |
| B2-04 | Medium | V | **Two AAD layouts.** §6.2 used a custom domain-prefixed AAD; E3 uses `AAD = H ‖ C` (E3 §3.6). The optional target id also breaks E3 §3.2 "no optional fields" | Specify `AAD_msg = H ‖ C_msg` with a fixed-width `C_msg` and an explicit presence byte for the target; vectors for both cases |
| B2-05 | Medium | R | **Cache keying.** Each envelope's wrap, reference, wrap code and commitment must be checked byte for byte against the Authority-registered epoch **before** the cached seed is used (E3 reader step 2); `data_key_identifier = epoch id` so TH-16 applies | In the amendment reader rule plus an architecture test |
| B2-06 | Medium | R | **Leaf state and tombstones are not chained.** `Committed → Voided` mutates state; `AbortMessage` tombstones carry no sequence. A data-only compromise of AuthorityDb could censor a message by marking it Voided, or delete a tombstone, without breaking `prev_leaf_hash` or the checkpoints. "Keeps its digest" is ambiguous (envelope digest or leaf hash) | Voids, disposals and aborts are **appended, chained entries covered by the checkpoints**; keep both the leaf hash and the envelope digest |
| B2-07 | High | R | **The "trust-on-first-use" rebuild (§9.4, §30 #11) adopts content the Authority never attested**: after an AuthorityDb restore, rows beyond the last anchor (and rows a hostile BusinessDb added) would be accepted. This contradicts G14 ("never auto-resolve") | Recovery only as **"recovered, unattested"** under dual approval, with a distinct label and no sender-attribution claim; otherwise void. Reduce frequency with synchronous AuthorityDb HA. **§9.4 and §30 are corrected accordingly** |
| B2-08 | Medium | V/R | **The anchor RPO is unstated, and the relation to the content stream is undefined.** Records advance a per-organization `content_integrity_revision` on every commit; messaging cannot join per commit without reintroducing B-1 serialization. Messages are "Sent" before anchoring, whereas security commands become Effective only once archived | A **separate per-organization messaging checkpoint stream** (own revision, hash chain, archive and ledger forwarding), or batched events in the content stream; state **"messaging rollback window = checkpoint interval + archive lag"** as the explicit RPO; recovery compares three streams |
| B2-09 | Medium | R | **The chain proves less than the text implies.** Under SHA-256 collision resistance a sequence reproducing an anchored chain hash is the original; it proves nothing after the last anchor, nothing about correctness at insertion (a compromised Authority process) and nothing about split views; readers trust the Authority per read. Verification is O(n) from the previous anchor. A message log is a true append-only log, so RFC 9162-style signed tree heads with consistency proofs are a standard fit | A scheduled **independent verifier** checking prefix consistency between consecutive anchors; option (e) below as the evolution of the checkpoint form |
| B2-10 | Medium | V | "Seed per message (no amendment)" is mislabelled: it still needs a new `payload_kind` (codes 1–3 exist, 4 reserved), a new purpose token, a context block, a label, a catalogue purpose and census categories | Relabel **"smaller amendment, no reader-rule exception"** (§6.1 table) |
| B2-11 | Medium | R | `ConversationName` ciphertext sits outside the leaf registry; a hostile DB can replay an older valid group name | Commit name changes as system leaves or an Authority-held digest |
| B2-12 | Low | V/R | The nonce-collision check is the wrong invariant: each derived message key is used once, so the per-key bound of SP 800-38D §8.3 is irrelevant; the `(data-key id, nonce)` check is defence in depth. The meaningful invariant is **one envelope per (epoch, message id)**. The 10,000 cap is a blast-radius control, not a GCM limit. The Authority cannot check the padding bucket from a digest | State this in §6.1; send the **ciphertext length** in the commit and let the Authority check it equals a bucket |
| B2-13 | Medium | R | **Disposal is not crypto-erasure.** Disposed messages stay decryptable in backups while the organization KEK is retained; the only destroy is organization-wide | C17 reports and §15 must say so |
| B2-14 | Medium | V | **Attribution is to a session, not to a person's intent.** The API forwards the user's bearer HS256 assertion unchanged (`AuthorityHttpClient.cs:242`), validated for lifetime only with no proof of possession; the session digest is the hash of a secret the API itself sees (`InternalAuthentication.cs:74-75, 216-218`) | OD-MSG-24 wording (§36.4) |
| B2-15 | Low | R | §15A disclosure needs four precisions | Applied in §32 and §15A below |
| B2-16 | Low | V | §18.3 understated the recovery impact | §33 and the DR-MSG rows (§33.7, §36.5) |
| B2-17 | Info | R | Key commitment and "invisible salamanders" are moot (the server is the only decrypter and the leaf digest pins the ciphertext); the E3 seed commitment still gives wrong-seed detection | none |
| B2-18 | Info | R | "Zeroable buffers" needs a .NET specification; managed arrays can be copied by the GC | pinned (`GC.AllocateArray(pinned:true)`) or native memory; only partly testable |

**Prior findings.** Adequately closed at design level (tests still needed): A-4, A-8, A-11, A-13, A-10 (label to be specified), A-2 (subject to B2-05), A-3 (subject to B2-12), A-7 (subject to B2-04), A-15, and A-12 as an
accepted limit. **Reopened or partly closed:** A-9 and B-2 (B2-02), B-3 and B-4 (B2-06), B-13 (B2-16). **Still open:** A-1 (the amendment is named but its contents were not specified; §36.2), A-5 and OD-MSG-24,
A-6 and B-5 (B2-06…09), B-6 (OD-MSG-23), B-1 (benchmark), A-17 (owner decision). Findings B-7 to B-12 and C-* were outside this reviewer's scope.

### 36.2 Contents of the proposed E3 amendment (for the E3 owner; not made here)

- **New decisions:** E3-D15 multi-use conversation epoch seed (scope, bounds, data-key id = epoch id, registration before use); E3-D16 forward-only KEK rotation for messages with an Authority-governed `Reseal`
  supersession entry; E3-D17 Authority epoch registry (content, CAS, journalling, and the W1 argument that the wrapped seed is in every envelope); E3-D18 cross-request cache exception (60 s, bounded,
  single-flight, byte-equality check, pinned or native memory, cleared on organization switch and shutdown, never skipping the Authority decision).
- **§3.3:** `payload_kind` 5 `ConversationMessage` (and `ConversationName`, as a kind or as a content kind in C_msg); purpose token `conversation-message`; the kind-to-purpose rule.
- **§3.6:** exact C_msg encoding: conversation (16) ‖ message id (16) ‖ Authority sender id (16) ‖ u8 content kind ‖ u8 target presence ‖ target (16) ‖ the epoch-id equality rule; `AAD_msg = H ‖ C_msg`; the padded
  plaintext format (u32 length, zero fill, the four buckets, strict zero check).
- **§3.7:** the label `…/EnvelopeV2/ConversationMessage`; resolve the `DynamicForms/` versus `EnterpriseForms/` prefix choice (`EnvelopeV2Format.cs:87-99`).
- **§3.8 and §3.10:** storage and portable form for message rows; state that there is **no RowHmac**, cross-referenced to OD-MSG-6.
- **§3.9:** one seal per (epoch, message id); never re-seal; `EPOCH_CLOSED` and `STALE_KEY` handling; the reader rule 7 exception (D18).
- **§5.1, §5.3, §5.4:** the catalogue purpose; correct the Rewrap/H0 contradiction (affects documents too). **§5.5:** K-1 covers message history and backups; disposal is not crypto-erasure.
- **§6 and §7:** recovery rows (epoch registration lost, conversation ahead of the Authority, force-close of epochs on seed compromise); amend TH-14 (single use per message key) and TH-16; new threat rows for forward
  exposure of a multi-use seed, cache memory exposure, the epoch-boundary and stale-key re-seal race, unregistered or substituted epoch, cross-sender, cross-kind and cross-target substitution, KEK rotation versus
  append-only leaves, and length and padding leakage. **E3-D7 census:** epochs and message envelopes per (family, version, envelope version), counted from bytes verified against leaf digests.
- **Required vectors:** key derivation (seed to PRK to commitment to message key) for Message, Edit (target present), Retract, System and ConversationName; target absent versus present; exact AAD bytes and the
  portable envelope; padding edges (0, 1, 507/508, 511, 512, 2047, 16 KiB refusal); negative vectors (wrong conversation, sender, epoch, kind, target or commitment); leaf, chain and checkpoint encodings (genesis
  `prev_leaf_hash`, Voided, Disposed and Abort entries, the checkpoint record); cross-language reproduction (.NET plus one independent implementation).

### 36.3 Decision matrix for the integrity anchor (OD-MSG-6 / A-17); **no exception granted**

Attacker classes: **DB** hostile BusinessDb; **API** compromised business API; **ADB** compromised AuthorityDb (data only); **AP** compromised Authority process.

| Option | Security by attacker class | Performance | Complexity | Failure recovery | Operational cost | Fit with §4L and Decision 5 | Reviewer view |
|---|---|---|---|---|---|---|---|
| (a) Per-row HMAC plus Merkle manifest per conversation, as for records | DB strong; API no gain; ADB strong with an anchor per commit; AP none | one HSM sign per message plus row verifies; manifest grows O(n) per append; per-commit organization revision reintroduces B-1 serialization | reuses existing code but a poor fit for append-only streams | existing G14 path | high (HSM, lock contention) | full | not recommended: the throughput conflict is structural (R) |
| (b) Authority chained leaf registry plus anchored checkpoints (proposed) | DB equivalent to (a) because the Authority holds ciphertext digests; API no gain; ADB rollback or censorship within the checkpoint window and through unchained state (B2-06); AP none | no HSM per message; one Authority write per message; leaf about 150–250 B (U) | medium, new | needs B2-06, 07, 08 fixed | low to medium | departs from "keep HMAC"; ciphertext-digest leaves avoid Decision 5's low-entropy leakage concern (V) | acceptable in principle **with the conditions below** |
| (c) Hybrid: (b) plus a per-message HMAC from the Authority signer | adds protection against ADB forging new content (needs the HSM key); old signed rows can still be replayed; API and AP no gain | plus one HSM sign per message, plus verifies per read, no batch verify (U) | high | as (b) | high | closest to §4L | fallback only if the owner refuses the exception |
| (d) Per-message seed plus (b) registry | integrity as (b); confidentiality better: no forward exposure (B2-03), no epoch races (B2-02) | one wrap per send, one unwrap per message read (50 per page); KMS throughput U | lower cryptographic complexity | as (b) | KMS cost and throttling risk | fits the E3 reader rule | a strong alternative; **choose after the MSG-0 KMS measurement** |
| (e) (b) plus RFC 9162-style tree heads per conversation as checkpoints | as (b), plus O(log n) consistency and inclusion proofs useful for disclosure exports and split-view audits | small Authority CPU | medium to high | better verifiable recovery | medium | a standard construction for append-only logs, not a custom primitive | recommended **evolution** of the checkpoint form, not required for V1 |

**Conditions the owner would have to accept for (b) or (e)** (listed, not granted): (1) scope is limited to conversation message rows and RowSignature stays on every other table; (2) leaves bind identifiers and
ciphertext digests only, never plaintext; (3) voids, disposals and aborts are chained (B2-06); (4) a separate anchored messaging stream with a stated rollback window, accepted as residual risk against a
compromised AuthorityDb (B2-08); (5) no trust-on-first-use adoption without dual approval and an "unattested" label (B2-07); (6) published leaf, chain and checkpoint vectors; (7) the §4L.7 adversarial tests
(snapshot replay, deletion of the last row, extra row, cross-conversation, reorder, truncation, AuthorityDb rollback); (8) V2-IND-01 plus the human review in §36.6; (9) a written statement that this is not a precedent
for removing HMAC elsewhere.

### 36.4 Sender attribution wording (OD-MSG-24)

**Proved:** the Authority recorded that the business API presented a valid, unexpired assertion and a session digest that was live at commit, bound to the Authority user id. **Not proved:** that the person wrote or approved
the text; anything against a compromised API (it can speak as any live session) or a compromised Authority (it can forge the sender); **non-repudiation of any kind.**
Use "Sent by [name]". Documentation wording: *"EnterpriseForms records which signed-in account sent each message. This is not a digital signature and does not prove authorship; a compromised server could misattribute
messages."* **Never use** "verified sender", "signed", "non-repudiable" or "end-to-end". Optional later mechanisms, with no custom primitives and no claim of legal non-repudiation: a non-extractable WebCrypto key per
session registered through a WebAuthn ceremony (protects only against an API-only compromise if the JavaScript is delivered independently, and hostile script can still use the key); a per-message WebAuthn assertion
(impractical for chat, and transaction-authorization extensions are not broadly supported, U).

### 36.5 Additional recovery rows (DR-MSG)

AuthorityDb restored behind the last messaging anchor; epoch registration lost while its envelopes are present; a tombstone lost after restore followed by a late commit; the KEK version for a historical epoch
missing; a messaging checkpoint receipt missing while its archive body is present; BusinessDb and AuthorityDb restored to different points with conversations ahead or behind. These join §33.7.

### 36.6 Findings that require specialist human cryptographic review (AI review cannot close them)

1. The security argument for the **epoch multi-use seed and the HKDF context**: a new construction departing from the accepted single-use rule; it needs a proof-level argument and accountable sign-off.
2. The **A-17 equivalence of the registry to HMAC plus Merkle**: a departure from a mandatory Level 2 control; judging residual risk against a compromised AuthorityDb is a governance and cryptography judgement.
3. **Checkpoint and anchor soundness** (B2-06…09): split views, rollback windows, the choice of an RFC 9162 profile.
4. The **B2-01 Rewrap/H0 contradiction**, which affects the existing E3 document design, not only messaging.
5. Any later **per-session or WebAuthn signing scheme** (protocol design).

Closable by tests: known-answer vectors; byte equality of envelopes against the epoch; never-re-seal and the `EPOCH_CLOSED` path; AAD substitution negatives; chain and checkpoint negatives; the cache architecture
test; the Authority bucket-length check; the DR-MSG restore drills; and KMS throughput (to choose between (b) and (d)).

**Honest limits.** About 30 minutes of AI review, read-only; it did not read the full consistency or signing-authority specifications, the full field-envelope code or the Authority content-commit code; it ran no
code and computed no vectors; KMS and HSM throughput and leaf sizes are unverified.

---

---

## 37. Reproducing the MSG-0 experiments

Location: `docs/architecture/experiments/bl-msg-01-msg0/` (`CRITERIA.md`, `README.md`, `RESULTS.md`, the Python drivers and `results/`, 124 KB of raw JSON and logs). The code is **documentation evidence, not
product code**: it is not built by any project, not referenced by any test and not part of any release. Everything uses synthetic data in two throw-away containers; nothing connects to an existing database,
the Authority, SpiceDB or any shared infrastructure.

```text
cd docs/architecture/experiments/bl-msg-01-msg0
python -m venv venv && ./venv/Scripts/pip install "psycopg[binary]"       # Windows layout; use bin/ on Linux
export MSG0_PG_PASSWORD=$(python -c "import secrets;print(secrets.token_hex(8))")   # synthetic, per run
docker network create msg0-net
docker run -d --name msg0-authdb --network msg0-net --cpus 2 --memory 2g -e POSTGRES_PASSWORD=$MSG0_PG_PASSWORD -e POSTGRES_DB=msg0 \
  -p 127.0.0.1::5432 postgres:18.0 -c max_connections=700 -c shared_buffers=256MB -c track_commit_timestamp=on -c deadlock_timeout=200ms
docker run -d --name msg0-busdb --network msg0-net --cpus 2 --memory 2g -e POSTGRES_PASSWORD=$MSG0_PG_PASSWORD -e POSTGRES_DB=msg0 \
  -p 127.0.0.1::5432 postgres:18.0 -c max_connections=700 -c shared_buffers=256MB -c deadlock_timeout=200ms
./run_c1.sh ; ./venv/Scripts/python c9_c10_notify.py ; ./venv/Scripts/python c2_c7_correctness.py
./venv/Scripts/python c4_c6_rerun.py ; ./venv/Scripts/python c8_partial_failure.py ; ./venv/Scripts/python c11_gate_coupling.py
docker rm -f -v msg0-authdb msg0-busdb && docker network rm msg0-net     # cleanup
```

The password is generated per run and never stored; the containers publish only on `127.0.0.1`. `README.md` in that folder is authoritative for run order and expected durations (the C1 matrix takes about six
minutes). Expect timings to differ with the host; the verdicts (zero violations, zero deadlocks, zero gaps) are the reproducible part. The experiments must not be pointed at any container whose name starts with
`enterpriseforms-`.

---

## 38. Execution record

| Item | Value |
|---|---|
| Assignment 1 (proposal) | single session, no subagents; opening estimate 75 min / 2 h / 3.5 h; actual about 11 minutes of wall-clock for the first draft (the estimate was too high; recalibrated) |
| Assignment 2 (revision 2) | opening estimate best 25 min, expected 45 min, worst 90 min; three concurrent independent read-only subagents (cryptography and security; distributed systems; deployment portability and real-time transport); actual about 13 minutes of wall-clock |
| Assignment 3 (this revision 3) | opening estimate **best 30 min, expected 60 min, worst 120 min** (larger because experiments were involved); three concurrent independent subagents: Agent A distributed-systems experiments (disposable synthetic containers; about 27 minutes), Agent B cryptography and integrity review (read-only; about 5 minutes), Agent C shared-platform analysis (read-only; about 4 minutes); actual elapsed about 38 minutes of wall-clock (11:35Z to about 12:13Z, including validation and commit). **Recalibration:** the experiments, not the reviews, set the elapsed time; reviews again finished far below estimate. For a similar assignment (experiments plus three reviews plus a large document revision) a fair estimate is best 40 min, expected 60 min, worst 100 min |
| Method | Agent A ran only in two throw-away `postgres:18.0` containers it created and removed; no existing container, database, Authority state, SpiceDB, infrastructure or application branch was touched; its harness defects are disclosed in §34.5; the author synthesized and spot-verified, and no code outside `docs/architecture/experiments/bl-msg-01-msg0/` was added |
| Worktree | `C:/t/messaging-wp0`, branch `docs/bl-msg-01-secure-messaging`; the primary working directory stayed on `main`; sibling PRs #128, BL-LANG-02 and #131 were not modified |
| Validation | `scripts/validate-specifications.py`, `scripts/ci/check_canadian_spelling.py`, manifest regeneration (results in the PR description) |
| Not done, by instruction | implementation of any messaging code, any merge, deployment, migration or Authority change, C19, creation of backlog identifiers or issues |
