# BL-MSG-01 — Secure Messaging and Real-Time Notifications: investigation and architecture proposal

**Status (2026-12-05), revision 2: proposal only, refined after independent AI review.** Investigation and architecture design; nothing is
implemented, no migration, Authority state, notification behaviour, presence behaviour or Azure resource is changed, and nothing here is approved. Owner
decisions OD-MSG-1…OD-MSG-25 (§24) are reconciled with the owner's refinement direction of 2026-12-05; **items marked "approved in principle" still await formal
authorization**, and the Authority message registry (OD-MSG-6) and the governance access model (OD-MSG-11) are **not approved**.
Revision 2 incorporates three concurrent, fresh-context, read-only AI reviews (cryptography and security; distributed systems; deployment portability and
real-time transport), 47 findings in all (§28). **AI review is not human certification and is not independent human security assurance.** The self-review in
§23 was done by the author in the same session.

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
| Proposed order | **MSG-0 spike first** (lock protocol, peek validation, bus), then MSG-1 … MSG-6 (§21). Attachments (MSG-5) are gated on BL-DOCSEC-01 decisions. Revised estimate 112 / 170 / 270 agent-hours (§21). |

Decisions that drive the rest: OD-MSG-1 (security model, approved in principle), OD-MSG-2 and -3 (history and removal, approved in principle), OD-MSG-4
(real-time transport, SignalR approved in principle if self-hosted works), OD-MSG-6 (Authority leaf registry replacing per-row HMAC, **not approved**), OD-MSG-11
(governance access, **not approved**), OD-MSG-12 (presence thresholds, open), OD-MSG-15 (attachments after BL-DOCSEC-01, approved in principle), and the new
OD-MSG-23 (ciphertext durability), OD-MSG-24 (attribution wording) and OD-MSG-25 (availability coupling).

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

| | **Epoch seed (recommended, needs the amendment)** | **Seed per message (fallback, no amendment)** |
|---|---|---|
| Wrap | one random 256-bit seed per key epoch, wrapped under the organization's `conversation-message` KEK | one seed per message, wrapped |
| Per-message key | `EnvelopeV2KeySchedule` with a new label and context `C_msg` = conversation ‖ message id ‖ **Authority sender id** ‖ kind ‖ target message id ‖ epoch id; fresh random 96-bit nonce | same schedule, one use |
| KMS cost | one wrap per epoch, one unwrap per epoch per request | one wrap per send, one unwrap per message read |
| Fits the E-3 reader rule | No: needs a short-lived cache | Yes |

Rules for the epoch construction:

- **Self-contained envelopes.** Every message envelope carries its full header (commitment, wrapped seed, key reference, epoch id). `conversation_key_epochs` is only a cache of wrapped seeds, never the only copy (A-2: an unsigned side table is the rejected "W2" pattern).
- **Authority-registered epochs.** The Authority records each epoch (id, organization, conversation, KEK reference and version, key commitment) when it is created and enforces that a committed envelope names a registered epoch. Epochs join the E3-D7 inventory and a messaging reseal or rewrap command governs KEK rotation.
- **Epoch boundaries** at 10,000 messages or 90 days, **and at every membership change** (an add or remove ends the epoch). This is defence in depth and groundwork for Authority-gated unwrap; access is still decided by the Authority, not by key possession.
- **Cache:** unwrapped seeds live only in zeroable buffers, keyed by (organization, conversation, epoch), with a **60-second** time limit and a bounded entry count, single-flight on a cold cache, never skipping the per-request Authority decision, cleared on organization switch and shutdown.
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
| It evaluates the organization gate from a **non-locking read** and re-reads the gate revision after taking the conversation lock | the same verify-before-and-after rule as the existing gate; avoids `FOR SHARE` queueing behind a waiting `FOR UPDATE` |
| It takes the **conversation head row** lock only | one counter row per conversation is adequate for the planning rate |
| **Lock order is organization (if at all) → conversation**, never the reverse | membership commands run under the organization lock and then take the conversation lock; the reverse order deadlocks |
| A message commit carries **no `expected_authorization_revision`** | content Prepare is revision-CAS'd and R-37 saw 124 `STALE_AUTHORIZATION_REVISION` per 150 creations |
| Membership is read from the latest desired state under the conversation lock | an old revision can never admit a removed participant |

If the MSG-0 benchmark shows that these rules do not reach the budget of §22.4 with record creation running at 2.4 per second, the fallbacks are, in
order: per-conversation commit batching; a lower and honestly stated throughput budget; and, only with owner approval because it weakens revocation latency,
a bounded-window membership epoch (OD-MSG-25). No fallback may skip the Authority decision.

### 9.4 The leaf, the chain and the head checkpoint

A leaf is the domain-separated, length-prefixed canonical encoding (Merkle-v1-style framing, new kind code, published test vectors; Merkle v1 itself is
unchanged) of: organization, conversation, sequence, message id, Authority sender id, kind, target message id, **epoch id**, `SHA-256` of the **full portable
envelope** (header, wrapped seed reference, nonce, ciphertext and tag), authoritative commit time, and **`prev_leaf_hash`** (the chain). (A-7.)

- **Leaf state is append-only:** `Committed → Voided(reason)` where reason is `RowLost`, `Disposed` or `Aborted`. A `Voided` leaf keeps its digest, not its
  metadata. `Disposed` is **mandatory before any physical purge** of the message row, so an authorized disposal is never reported as an integrity incident
  (the `ContentHeadPurgedOn` and `RequireNotPurged` precedent). `RowLost` voiding is an operator workflow with the same dual approval as other data-loss
  remediation; **the business API cannot self-authorize it**, otherwise a hostile database could censor messages (B-4).
- **Head checkpoints (anti-rollback, A-6, B-5):** periodically (default every 60 s or 500 leaves, per organization batch) the Authority writes
  `(conversation id, head sequence, chain hash)` into the existing archived content-checkpoint stream with an external receipt, the same path as record
  heads. Messaging heads join the recovery checkpoint set. After an AuthorityDb restore the Authority **never reuses a sequence**: it skips the sequence
  base per conversation, quarantines conversations whose business sequences exceed the Authority head, and requires a supervised rebuild with
  trust-on-first-use provenance (the C14b catalogue precedent, DR §14).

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
| **ASP.NET Core SignalR hosted in the business API, WebSockets only, hints only** | **Recommended default** (owner preference, approved in principle). First-class in .NET 10, built-in keep-alive and reconnection, no external service. Multi-replica needs a hint bus (§10.5), not a SignalR backplane, because hints are idempotent, per user and sequence based. |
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
| `session.ended` | `{}` (client signs out of the shell state) |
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

### 10.5 Deployment portability architecture

**Hint publisher adapters (selected by configuration; none required):**

| Adapter | Use | Notes |
|---|---|---|
| `InProcess` | Dev, test and a single replica | No bus. SignalR may keep long-polling fallback on a single replica. |
| `PostgresNotify` (**default for more than one replica**) | Small production, Container Apps, Kubernetes, on-premises | `pg_notify('inbox_changed', user‖stream‖seq)` issued in the **same business transaction** that bumps the stream; delivered only after commit; 8,000-byte payload limit, same-transaction duplicates collapse; a full queue (about 8 GB) fails the commit, so it is monitored. Each API replica holds **one dedicated `LISTEN` connection** and forwards to its local `user:{org}:{user}` group. `LISTEN` does not work through a transaction-mode pooler (use a direct session), and notifications are lost while a listener is disconnected; the sweeper and catch-up repair that (**unverified in this repository, to be tested in MSG-0**). |
| `Redis` | Optional where Redis already exists | Standard SignalR Redis backplane; loses messages while Redis is down; the catch-up tolerates it. Adds a PB-10 register row. |
| `AzureSignalRService` | Optional, own amendment | See §10.1. Never the default, never required. |
| `ServerSentEvents` transport | Alternative to the hub | Same bus. |

**The sweeper runs inside the API replicas, not the worker (C-4).** The worker is a separate process with no connections. A sweep that wins a row with
`FOR UPDATE SKIP LOCKED` on replica 1 reaches only replica 1's clients, so a hint is "published" only when it goes through the **bus**. Events raised
outside the API request path (document processing, exports) send `pg_notify` from their transaction; where that is unavailable the worst case is the
5-second sweep latency.

**WebSockets only on multiple replicas (C-8).** Multi-replica deployments set the hub to WebSockets with `skipNegotiation`, so **no session affinity is
needed**. If a corporate proxy blocks the upgrade, the client degrades to the **coordinator's polling lane at 30–60 seconds**, not to SignalR long polling or
SSE (which need affinity and an Authority call per poll).

**Reverse proxy (C-9).** A separate `location /api/v1/realtime` in `nginx.web.conf`: `Upgrade` and `Connection` headers from a `map` at `http` level,
`proxy_http_version 1.1`, `proxy_buffering off`, a long read timeout, and no inherited `add_header Cache-Control no-store`. With more than one `api` replica
use a `resolver` and a variable so nginx re-resolves (**unverified**). CSP: `connect-src 'self'` should cover same-origin `wss`; Safari behaviour is
**unverified**, so test it or add an explicit `wss://` host.

**Azure Container Apps (C-10).** WebSocket and HTTP/2 are supported. Use `minReplicas` ≥ 2 and a CPU or memory scale rule (whether the HTTP rule counts open
sockets is unverified). Scale-in removes surplus replicas after a 300 s stabilization window; SIGTERM then SIGKILL at 30 s, so the hub drains with the
reconnect hint. **Pre-existing blocker:** `BusinessDataProtection.cs` configures only a file-system key ring, and production Blob plus Key Vault is
explicitly not configured, so two replicas cannot decrypt each other's session ticket today. Messaging cannot scale beyond one replica until the shared
ring exists; this is a dependency, not new scope.

**Kubernetes and on-premises:** raise ingress read and send timeouts (60 s default), terminate TLS at the ingress, keep the hub on HTTP/1.1 upstream, and
treat TLS-inspecting proxies as a degrade-to-polling case.

| Environment | Transport and bus | Notes |
|---|---|---|
| Dev or single node | In-process SignalR, long-polling fallback permitted, no bus | nginx upgrade location, Origin allow-list |
| Small production, more than one replica, no Azure | SignalR WebSockets only, `skipNegotiation`, PostgreSQL NOTIFY bus (Redis optional), shared Data Protection ring | no affinity; fallback is polling |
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

`OfflineAfterIdle` is configurable with a default of **10 minutes** *if the owner approves* (OD-MSG-12); otherwise today's behaviour (about 32 minutes) is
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

Revised after independent review. Estimates are **agent-hours (best / expected / worst)** and elapsed hours with two or three lanes (about 40 % of agent-hours,
the convention in the BL-LANG-02 proposal). They are estimates, not commitments, and are calibrated only against recent proposals' own estimates; no messaging
work has been measured. The first version totalled 82 / 130 / 207 agent-hours; the review added a measurement spike, an E3 amendment, the abort fence,
voided leaves, chained leaves with anchoring, a non-touching session peek, the connect ticket, the PostgreSQL bus and a presence rework (§28).

| WP | Scope | Reuse | Extend | New | Authority changes | DB | Model | Agent-h | Elapsed h |
|---|---|---|---|---|---|---|---|---|---|
| **MSG-0** Spike and amendments (**precondition**) | Benchmark the lock protocol (§9.3) against record creation at 2.4 per second; prototype the leaf, chain and head and the non-touching session peek; test `LISTEN/NOTIFY` bus on two API replicas through the real proxy; E3 amendment (epoch construction, TH rows, vectors); ADR-PB-007 Amendment A2; written exception to §4L scoped to messages | R-37 harness, Stage B stack | E3 design, ADR-PB-007 | spike code (discarded or promoted) | prototype only | none committed | **Opus High** | 8 / 12 / 20 | 3 / 5 / 8 |
| **MSG-1** Durable encrypted foundation and Authority | `Conversation` resource, commands, SpiceDB definition, `ReadConversationRange`, `CommitConversationMessage`, `AbortMessage`, `RegisterConversationEpoch`; chained leaf registry and head checkpoints; Envelope v2 payload kind and purpose; send with fingerprint and no re-seal; history and direct-conversation endpoints; colleague lookup; audit actions; reconciler under its own credential | Authority pipeline, `IEncryptionKeyProvider`, worker leases, session auth | Envelope v2, `IBusinessStore`, audit catalogue, checkpoint stream | `Messaging` feature | **Yes**: new kind, commands, leaf registry, epochs, tables in AuthorityDb | conversations, participants, messages, key epochs, participant states, inbox streams (+ Authority tables) | **Opus High** | 24 / 36 / 58 | 10 / 14 / 23 |
| **MSG-2** Real-time and C11 integration | hub, ticket, Origin allow-list, non-touching peek validation (Authority), leader-tab connection, hint publisher with `InProcess` and `PostgresNotify` adapters, sweeper in the API, catch-up endpoint with stream epoch, `InsertNotificationIfAbsentAsync` choke point, nginx, shared Data Protection ring (dependency) | session validation, `NotificationWriter` | shell badge | hub, hint contract | **Yes, small**: peek validate | `user_inbox_streams` only | **Opus High** (hub security) with Sonnet High for the badge | 12 / 20 / 32 | 5 / 8 / 13 |
| **MSG-3** Direct messaging UI | Messages workspace, conversation list, composer with queued "Sending…", history, unread, mute, new-conversation dialogue, shell entry and badge, `en`/`fr` | shared UI, coordinator, presence | `packages/ui` primitives | feature pages | none | none | **Sonnet High** | 14 / 20 / 30 | 6 / 8 / 12 |
| **MSG-4** Groups, presence and preferences | group commands and UI, system messages, presence signals (§13.1A) and manual status, receipts, preferences, optional typing | Authority commands, presence | presence, preferences | group admin | **Yes**: add, remove, role, close; auto-promote; `visible_from` in event body | participant roles, presence override | **Opus High** (Authority) + Sonnet High (UI) | 18 / 28 / 44 | 7 / 11 / 18 |
| **MSG-5** Record references and attachments | record references first; then conversation attachments after BL-DOCSEC-01 approval | upload pipeline, scanner, record summary path | upload sessions parent kind | `conversation_attachment` | **Yes**: resource and attachment identity | attachment parent columns | **Opus High** | 14 / 22 / 36 | 6 / 9 / 16 |
| **MSG-6** Governance and final integration | retention subject, hold scopes, voiding and disposal of leaves, ciphertext archive option (OD-MSG-23), offboarding and DR inventory, own-conversation export, audit explorer entries, `GrantConversationDisclosure` hook, docs and help, C19 register rows | C16, C17, C12 | disposition categories | export scope | small (hold scope, voiding, disclosure hook) | retention tables | **Sonnet High** with an Opus security review | 16 / 26 / 42 | 6 / 10 / 17 |
| **MSG-X** Cross-cutting | second independent AI review round, DR rehearsal preparation, C19 register rows, matrix and boundary reports | | | | | | **Sonnet High** | 6 / 6 / 8 | 2 / 3 / 3 |
| **Total** | | | | | | | | **112 / 170 / 270** | **45 / 68 / 108** |

Dependencies: **MSG-0 must pass before MSG-1 starts**; MSG-1 needs OD-MSG-1, -2, -3, -5, -6 and -23; MSG-2 needs OD-MSG-4, Amendment A2, the Authority peek
change and the shared Data Protection ring for any multi-replica claim; MSG-5 (attachments) needs BL-DOCSEC-01 approved; MSG-3 and MSG-4 follow whatever
language-pack API BL-LANG-02 leaves on `main`. Production assurance additionally depends on the open EnterpriseForms items (production Entra assertion
validation, Managed HSM, G14 rehearsal), which messaging does not close. Each package ends with the feature ownership and contract matrix and the
dependency-boundary report required by CLAUDE.md §10.

Acceptance criteria are in §22.1 (AC-MSG-01…AC-MSG-40), mapped per package in the proposed PR descriptions.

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
per replica per 60 seconds with single-flight; a reconnect storm after a deploy. A hot-group bound is a candidate control. These are inputs to the MSG-0
spike and the PB-09 staging benchmark, **not guarantees**.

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

## 24. Decision register (reconciled with the owner's architectural direction and the independent review)

Status legend: **Approved in principle** = the owner's 2026-12-05 refinement direction covers it, but this is a refinement-only assignment, so **formal
authorization is still outstanding** and nothing may be implemented on it. **Open** = no owner direction yet. **Not approved** = the owner explicitly did not
approve it. No decision below has been silently resolved.

| Id | Decision in plain language | Options | Recommended and why | Security implications | Depends on | Status |
|---|---|---|---|---|---|---|
| OD-MSG-1 | Security model | A application-encrypted, Authority-authorized (**not** end-to-end); B client-side end-to-end (research issue #46) | **A.** Meets the Authority and recovery model; B breaks server-side retention, holds, governance and recovery and is not authorized | Server and a compromised API or KMS identity can read; the UI and docs never say end-to-end | independent review V2-IND-01 | **Approved in principle** (subject to independent review); formal authorization outstanding |
| OD-MSG-2 | History for new group participants | A only messages after they are added; B an Admin may grant history | **A.** Simple, matches the owner direction | Authority clamps reads to `visible_from`; epoch boundary at each add | §9.5 | **Approved in principle**; formal authorization outstanding |
| OD-MSG-3 | Removed or departed participants | A lose all server-side access from removal, including earlier messages; B keep earlier messages | **A.** The owner wrote "lose future server-side access"; the safest reading is that every server read is denied from the removal on. **The owner should confirm this reading.** | Stops new reads at once; content already displayed or copied cannot be recalled (stated in §25 R-5) | OD-MSG-2 | **Approved in principle with an interpretation to confirm**; formal authorization outstanding |
| OD-MSG-4 | Real-time transport and amendment | A self-hosted SignalR hints only, PostgreSQL NOTIFY bus, WebSockets only on several replicas; B server-sent events; C Azure SignalR Service as an adapter | **A as the default, B and C as optional adapters behind `IMessagingHintPublisher`.** Honours "no mandatory Azure dependency" and private-cloud operation | New hub and ticket and Origin controls; Authority peek change; revocation bound of one peek interval | Amendment A2, shared Data Protection ring, MSG-0 spike | **Approved in principle** (SignalR preferred if self-hosted works); A2 and formal authorization outstanding |
| OD-MSG-5 | Envelope construction | A epoch seed with HKDF per message (needs an E3 amendment); B one seed per message (no amendment, more KMS calls) | **A, with B as the stated fallback.** A is cheap; B fits the existing reader rule | New construction needs independent cryptographic review (V2-IND-01) | E3 amendment, vectors | **Open** |
| OD-MSG-6 | Message integrity anchor | A Authority chained leaf registry with head checkpoints instead of per-row HMAC or Merkle; B per-row HMAC plus manifest as for records | **A, with conditions** (§9.5): external anchoring, vectors, adversarial tests, independent review and the owner's **written exception to §4L scoped to messages** | Departs from "do not remove HMAC yet"; stronger anchor than a business-side HMAC but unproven | MSG-0, V2-IND-01 | **Not approved** |
| OD-MSG-7 | Read receipts | A per-user setting default on, organization may disable, groups show a count; B off | **A** | Receipts are client claims and forgeable by BusinessDb; never evidence | none | **Open** |
| OD-MSG-8 | Typing indicators | A defer, off by default; B build now | **A.** Cost and a fresh membership check per fan-out | Needs replica-local fan-out; never through PostgreSQL | OD-MSG-4 | **Open** |
| OD-MSG-9 | Edit and retract windows | 15 minutes and 24 hours, organization may disable retract, or other values | **15 min / 24 h**, enforced with Authority time | Authority state machine (§9.8) | MSG-1 | **Open** |
| OD-MSG-10 | Legal-hold scopes | A add `Conversation` and `Person`; B organization scope only | **A.** Holds must be able to name a conversation or custodian | Hold observed at execution, never bypassed by delete or retract | C16/C17 | **Open** |
| OD-MSG-11 | Governance access to content | G0 none; G1 compliance officer; G2 dual approval; G3 time-limited; G4 legal-hold disclosure (§15A) | **G0 plus preservation-only holds in V1, with the Authority hook so G4 can follow.** No standing administrator access | Any later path is Authority-journalled, scoped, dual-approved, FIDO2 step-up, audited | OD-MSG-10, G27 | **Not approved** (governance access model not approved) |
| OD-MSG-12 | Presence thresholds | A keep today (Offline about 32 min idle); B Available when active, Away after 5 min, Offline after 10 min idle, connection tracked separately (§13.1A) | **B with `OfflineAfterIdle` configurable, if the owner approves.** The owner's desired UX is noted; B needs the two-signal rework | Presence is informational; no tracking beyond seconds since interaction | MSG-4 | **Open** (desired UX noted; explicit decision outstanding) |
| OD-MSG-13 | Who may message whom | A all enabled members; B restrict by team | **A** first; B later as a policy | Colleague lookup is minimal and rate-limited | §5.2 | **Open** |
| OD-MSG-14 | Cross-organization messaging | A disabled, not designed; B designed later | **A.** Strict tenant isolation | Any cross-tenant path is a separate authorization | owner | **Approved in principle** (strict tenant isolation); no cross-organization design authorized |
| OD-MSG-15 | Attachments | A after BL-DOCSEC-01 approval, Secured only first; B build independently | **A.** Sealed attachments excluded | Reuses scanning, encryption, quarantine; per-document authority | BL-DOCSEC-01 | **Approved in principle**; formal authorization and BL-DOCSEC-01 outstanding |
| OD-MSG-16 | "Protected conversation" (step-up to open) | A not in V1; B build | **A** | Step-up compatibility stays available (G27) | OD-MSG-11 | **Open** |
| OD-MSG-17 | Body preview in notifications | A off by default, per-user opt-in; B on | **A** | Previews can disclose content on a shared screen | none | **Open** |
| OD-MSG-18 | Mentions | A defer; B build | **A** | A mention that overrides mute is a notification path | none | **Open** |
| OD-MSG-19 | Retention of Authority leaf rows after disposal | A keep digest, drop metadata (`Disposed`); B keep all; C purge | **A.** Bounded growth, no integrity incident | Immutable-evidence rules; partitioning | §9.4 | **Open** |
| OD-MSG-20 | Limits | group ceiling 50; message 4,000 characters | **50 and 4,000** | Bounds fan-out and padding | none | **Open** |
| OD-MSG-21 | Browser, email, SMS, mobile notifications | A out of scope; B later with fixed generic text | **A** | Any external channel leaks metadata | none | **Open** |
| OD-MSG-22 | Approval and order of work | MSG-0 first, then MSG-1 → MSG-2 → MSG-3 before C19, MSG-4…MSG-6 as decided | **MSG-0 must pass first.** | none | all above | **Open: no implementation authorized** |
| **OD-MSG-23** (new) | Ciphertext durability | A require zone-redundant or synchronous BusinessDb HA and state the messaging RPO; B add an append-only ciphertext archive and replay catalogue (MSG-6); C accept and document | **A for V1, B planned.** "Sent" is acknowledged before any independent copy exists, so PITR or asynchronous failover can permanently lose a conversation tail (B-6) | Loss is detected (placeholder, incident), not disclosed; repair needs a copy | DR (G14), PB-09 | **Open** |
| **OD-MSG-24** (new) | Sender attribution wording and production identity | A state "attributes to the authenticated session, not proof against API compromise" and require production Entra assertion validation before any production claim; B add per-session non-extractable signing later | **A, B optional later.** A compromised API can speak as any user with a live assertion (A-5) | Production Entra validation is not implemented (test HS256 only) | EnterpriseForms identity work | **Open** |
| **OD-MSG-25** (new) | Availability coupling | A client queues "Sending…" and retries (§9.7); B plus a bounded-window membership epoch for reads | **A.** B weakens revocation latency and needs explicit owner approval | B trades revocation speed for availability | MSG-0 benchmark | **Open** |

Owner direction items that are **not** decisions in the register above but are carried as design constraints (approved in principle): new participants cannot
read earlier messages (OD-MSG-2); removed participants lose future server-side access, with the limits on copied content documented (OD-MSG-3); SignalR is
preferred provided self-hosted and private-cloud deployments work (OD-MSG-4); attachments depend on BL-DOCSEC-01 and Sealed attachments are excluded
(OD-MSG-15). **Not approved and therefore not designed as decided:** the Authority message registry (OD-MSG-6) and the governance access model (OD-MSG-11).

---

## 25. Remaining risks and limitations

- **R-1** Application encryption is not end-to-end: the API process, KMS identity and a compromised application can read messages, **in every organization** the
  business workload identity can unwrap for (A-12). Per-organization identities and a reader and writer split are optional hardening.
- **R-2** The database sees who talks to whom, when and roughly how much (size bucket, kind, timing).
- **R-3 (restated)** Messaging availability is coupled to the organization-wide projection gate, which closes on **any** security command, not only
  conversation commands (B-7). Measured values from R-37: 0.2–0.5 s Effective wait per command and many `AUTHORITY_NOT_READY` refusals at 2.4 creations per
  second. Mitigated by queueing in the client and by one-command group creation; **unmeasured for messaging** until MSG-0.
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
- **R-14 (new)** The multi-replica deployment depends on the shared Data Protection key ring, which is not configured for production today (C-10).
- **R-15 (new)** The independent review is AI review by fresh-context subagents; it is not human certification, and no finding is closed by it alone.

---

## 26. Dependencies on the other active assignments and on shared platform work

| Assignment | Dependency | Effect |
|---|---|---|
| **BL-DOCSEC-01** (PR #128, proposal, decisions open) | Attachments (MSG-5): Authority-allocated attachment identity, level semantics, PIN verifier, Sealed exclusion, upload parent-kind generalization, scanning rules | MSG-5 attachments cannot start before approval. Record references and MSG-1…4 are independent. This proposal changes nothing in that PR and treats its open decisions as unresolved. |
| **BL-LANG-02** (regional variants) | Catalogue packs and the interface-language resolver | No blocker. Messaging follows the pack API on `main`, hard-codes no language count, and keeps keys and parameters identical in `en` and `fr`. Re-check the resolver at MSG-3. |
| **Shared platform: Data Protection ring** | Production Blob and Key Vault key ring | Required for any multi-replica messaging claim (C-10) |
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

### 28.6 Unresolved critical and high findings after this revision

None is closed by design text alone. Still open: **B-1** (needs the MSG-0 benchmark; the design may need the fallbacks), **A-1, A-2, A-3** (E3 amendment plus
V2-IND-01), **A-4** (design corrected; implementation changes the Authority contract and must be tested), **A-5** (production Entra assertion validation is not
implemented), **A-6 and B-5** (anchoring and restore design needs verification), **B-6** (OD-MSG-23), **B-7** (unmeasured), **A-8** (needs adversarial tests),
**C-2** (needs the Authority peek change), and **C-10** (pre-existing Data Protection ring blocker). **A-17** requires an owner exception that is not granted.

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
| Restore or failover | n/a | Cannot revive a removed participant; sequences are never reused; business ahead of Authority is quarantined | Possible data loss without an independent copy | §9.4, §30 |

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
| 11 | AuthorityDb restore to an earlier point | Sequences are never reused; conversations whose business head is ahead are quarantined; membership state comes from the journal replay | Supervised rebuild with trust-on-first-use provenance; compare with archived checkpoints |
| 12 | SpiceDB rebuild | Membership edges replayed from the journal; `visible_from` from the event body | Projection gate reopens when verified |
| 13 | Hint bus down or a `LISTEN` connection lost | No immediate hints; the sweeper and slow poll deliver within seconds to a minute | Reconnect and catch-up from the stream sequence |
| 14 | Hub or proxy blocks WebSockets | Degrades to the coordinator polling lane (30–60 s) | None |
| 15 | Rolling deploy or reconnect storm | Jittered reconnect; server asks clients to reconnect after a random delay | None |
| 16 | Session revoked, account suspended, membership removed | Content reads denied at once; connection closed within one peek interval, sooner with the bus message | None |
| 17 | Legal hold, retention or offboarding | Hold blocks disposition; disposal requires `Disposed` leaves and the two-person workflow; offboarding follows C17 categories | See §15, §18 |
| 18 | Clock skew | Edit and retract windows use Authority time only | None |
| 19 | Duplicate reconciler or sweeper workers | Idempotent: leases, tombstones and unique ids | None |
| 20 | Redis or Azure adapter failure (if adopted) | Falls back to catch-up and polling; no message loss | Restore the adapter |

---

## 31. Execution record

| Item | Value |
|---|---|
| Assignment 1 (proposal) | single session, no subagents; opening estimate 75 min / 2 h / 3.5 h; actual about 11 minutes of wall-clock for the first draft (the estimate was too high; recalibrated) |
| Assignment 2 (this revision) | opening estimate **best 25 min, expected 45 min, worst 90 min** (recalibrated from assignment 1); three concurrent independent read-only subagents (A cryptography and security, B distributed systems and reliability, C deployment portability and real-time transport); actual elapsed about 13 minutes of wall-clock (11:15:54Z to 11:28Z) for the subagent reviews, spot checks, revision, validation and manifest regeneration; the estimate was again too high |
| Method | the author synthesized and spot-verified in code; no code, migration, Authority state or Azure resource was created or changed; the existing presence implementation is untouched |
| Worktree | `C:/t/messaging-wp0`, branch `docs/bl-msg-01-secure-messaging` from `origin/main` `6a1eb88a`; the primary working directory stayed on `main`; sibling PRs #128 and BL-LANG-02 were not modified |
| Validation | `scripts/validate-specifications.py`, `scripts/ci/check_canadian_spelling.py`, manifest regeneration (results in the PR description) |
