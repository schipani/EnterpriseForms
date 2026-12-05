# BL-MSG-01 — Secure Messaging and Real-Time Notifications: investigation and architecture proposal

**Status (2026-12-05): proposal only.** Investigation and architecture design; nothing is implemented, no migration, Authority state,
notification behaviour or Azure resource is changed, and nothing here is approved. Owner decisions OD-MSG-1…OD-MSG-22 (§24) are open.
The self-review in §23 was done by the author in the same session; it is **not** an independent review, and no AI review in this
document is independent human security assurance.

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
| Recommended real-time approach | **ASP.NET Core SignalR hosted in the business API, carrying hints only** (a per-user stream sequence number, never a body, name or title). Durable state is the source of truth; losing the channel loses nothing. SSE is the documented alternative. |
| Integrity against a hostile BusinessDb | **Authority-allocated message sequence and leaf registry** (message id, sequence, ciphertext digest, sender, authoritative time), so the business database cannot forge, delete, reorder, move or roll back messages without detection. No HSM call per message. |
| Proposed order | MSG-1 … MSG-6 (§21). Attachments (MSG-5) are gated on BL-DOCSEC-01 decisions. |

Six decisions drive the rest: OD-MSG-1 (security model), OD-MSG-2 (history visibility for new group participants), OD-MSG-4 (SignalR and the
ADR-PB-007 amendment), OD-MSG-6 (Authority leaf registry replaces per-row HMAC for messages), OD-MSG-11 (governance access to message content),
OD-MSG-15 (attachments after BL-DOCSEC-01).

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

**Recommendation: a participant sees only messages committed after they were added.** `visible_from_sequence = head + 1` at the moment the add command is
Effective, held in the Authority's participant row and returned with every read decision, so the business database cannot widen it.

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
| Duplicate messages | Client-generated `clientMessageId` (UUIDv7) is the idempotency key; the server derives the message id from (conversation, sender, clientMessageId); the Authority replays the same sequence for the same id. |
| Ordering | Authority-allocated, gap-free per-conversation `message_sequence`; display order is sequence order, never client or database clock. |
| Interrupted requests, network failure | The client retries with the same `clientMessageId`; the outcome is read back from the Authority, never guessed (consistent with CONS rules). A request that times out is shown as "Sending…" until confirmed. |
| Offline recipients | Messages are durable; the recipient's next connect, focus or reconnect reads `changes after sequence` (§10.4). |
| Multiple tabs and devices | State is per user, not per connection. Read and mute state sync through the stream sequence. One hub connection per browser through leader-tab election (§10.6). |
| Pagination, large histories | Keyset pages by sequence (default 50, maximum 100), newest first; one Authority range call per page (§9.4); client keeps a bounded window. |

---

## 6. Encryption and classification

### 6.1 Recommended approach

Messages are short, frequent and conversation-scoped. One data key and one KMS round trip per message would be wasteful; the document slice format (chunked
streaming) is the wrong tool. **Reuse Envelope v2 mechanics (header, key commitment, HKDF, AES-256-GCM, authenticated header) with a new payload kind
`ConversationMessage` and a new key purpose `conversation-message`**, using the **seal-batch** idea already adopted for field values (E3-D3):

- One random 256-bit **conversation key seed** per **key epoch**, wrapped by the organization's `conversation-message` purpose KEK
  (`IEncryptionKeyProvider.WrapDataKeyAsync(DataKeyScope(org, conversation-message), seed)`), stored wrapped in `conversation_key_epochs`.
- Per-message key: `HKDF(seed, salt = message_id, info = "DynamicForms/ConversationMessage/v1" ‖ kind ‖ epoch)`; a fresh random 96-bit nonce; AES-256-GCM.
- A page of 50 messages costs **one unwrap**, cached in memory for a short bounded time; a send costs no wrap.
- Epochs rotate at 10,000 messages or 90 days, and on KEK activation by rewrap (the E-3 rotation operations apply unchanged). Rotation is not tied to
  membership because access is decided by the Authority, not by key possession (a removed participant never holds a key; the server does).

This is an extension of Envelope v2 (a new payload kind and purpose), not a parallel scheme. It needs the E-3 owner and the independent cryptographic
review (V2-IND-01) to accept the extension (OD-MSG-5); until then no production claim is made.

### 6.2 Associated data and substitution resistance

AAD (canonical, length-prefixed, domain-separated): `"DynamicForms/ConversationMessage/v1"` ‖ envelope version ‖ organization ‖ conversation ‖
message id ‖ sender ‖ content kind ‖ epoch id ‖ target message id (for edit and retract). Consequences:

| Attack | Result |
|---|---|
| Move a message to another conversation | AAD mismatch; also not in that conversation's leaf registry |
| Move across organizations | AAD and Authority organization scope mismatch |
| Replace a message with another valid ciphertext | leaf digest mismatch (§9.4) |
| Change sender, kind or time columns | sender and kind are in AAD; time and sequence come from the Authority leaf |
| Replay an old message at a new position | sequence is Authority-allocated; the leaf binds message id to one sequence |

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

A database reader sees the communication graph and rhythm but no content. The user-facing text must say so (§19). Classification floor: Confidential
(CLAUDE.md §4T.3); an organization floor of Restricted is honoured; the Designer has no role here.

### 6.5 Key availability and recovery

KMS unavailable → sending and reading fail closed with a typed error; nothing falls back to plaintext. Backups restore with historical key versions
(E-3 retention rules). Seeds are wrapped, never stored raw; cached unwrapped seeds are bounded in time and count and cleared on organization switch.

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
- Security commands (journalled, revision-fenced, replay-archived, idempotent, A11 pending handling like every other command): `RegisterConversation`,
  `AddConversationParticipant`, `RemoveConversationParticipant`, `SetConversationParticipantRole`, `CloseConversation`.
- `visible_from_sequence` and the participant row live in AuthorityDb; SpiceDB holds only the membership edges.
- **Messages are not security commands.** They do not enter the security journal, the replay archive or the ledger batch per message. They are *content*
  commits, parallel to record content commits (G03 content-integrity revision), which is what keeps per-message cost small.

### 9.2 Registering a conversation

`RegisterConversation(organization, conversationId, kind, participants[], idempotencyKey)`; the Authority verifies each participant is an **enabled
binding of the organization** and the actor is one of them (a direct conversation must name exactly the actor and one other). A hostile BusinessDb
cannot make anyone a participant: it has no way to issue the command.

Because every membership command raises the organization's authorization revision and the projection gate closes the organization while the projection
catches up (CLAUDE.md §4N), **messaging inherits that fail-closed window** (R-3). Command volume is low (conversations are created or changed rarely compared
with messages sent), but the first message in a brand-new conversation waits for the command to be Effective. Measure in staging (PERF) before accepting.

### 9.3 Sending a message (content commit)

1. Client `POST /api/v1/conversations/{id}/messages` with `clientMessageId`, body, optional references. CSRF and session as usual.
2. Handler validates size and shape; derives `messageId`; seals with the current epoch (§6); inserts the row in state `Staged` (immutable ciphertext).
3. Handler calls Authority `CommitConversationMessage(conversation, messageId, sender, ciphertextDigest, kind, targetMessageId?, idempotencyKey)`.
   In **one Authority transaction** the Authority: checks the sender's current membership and role (decision under the projection and revision gates), allocates
   the next `message_sequence`, records the leaf `(messageId, sequence, ciphertextDigest, sender, kind, committedOn)`, advances the conversation content head,
   and returns the sequence and time. Replay with the same idempotency key returns the same sequence.
4. Handler marks the row `Committed` with the returned sequence and time, bumps each recipient's `user_inbox_streams` sequence in the same business
   transaction, and returns **202/201 with the committed message**. **"Sent" means step 3 succeeded** (§11.1).
5. A leased reconciler finalizes any row that is `Staged` while the Authority has its leaf (a crash between 3 and 4), and quarantines a `Staged` row with no
   leaf after its expiry. A leaf whose row is **missing** quarantines that sequence range and is reported; nothing is substituted (G14 rule).

### 9.4 Reading

`GET /api/v1/conversations/{id}/messages?before=…` makes **one** Authority call, `ReadConversationRange(conversation, from, to)`, which returns the caller's
permission decision (membership, role, `visible_from`, closed or frozen state, revisions) **and** the leaves of that range. The business API then:

1. reads the rows for exactly those sequences;
2. requires each sequence present once, with `SHA-256(ciphertext)` equal to the leaf digest and message id, sender, kind equal to the leaf (any gap, extra,
   mismatch or reorder fails closed for that page and raises an integrity incident);
3. opens the envelopes (AAD re-derived from the **Authority-attested** values, not from business columns).

Sequence numbers are gap-free and Authority-allocated, so omission is detectable by contiguity, and tail truncation by the Authority head. Per-message HMAC
signing, a Merkle tree and chain digests are **not needed**: the trust anchor is the Authority leaf row, which a BusinessDb writer cannot reach (OD-MSG-6;
this departs from "every protected business row carries RowSignature" because a message row confers no authority and its integrity is anchored in AuthorityDb;
it must be accepted explicitly). Merkle v1 and the record leaf kinds are unchanged.

Cost: one Authority round trip per page and per send; **no HSM call per message** (the E3 seed unwrap is per epoch). Capacity assumptions and budgets in §22.4.

### 9.5 What a hostile BusinessDb can and cannot do

| Attempt | Outcome |
|---|---|
| Add a participant, or make someone appear as a member | No effect: membership is Authority state; the next read denies |
| Read another user's messages | Needs the KMS-wrapped seed and an Authority allow; SQL alone yields ciphertext |
| Move or copy messages between conversations or organizations | AAD and leaf binding fail (§6.2) |
| Substitute, alter or reorder ciphertext | Leaf digest and sequence mismatch; fails closed, incident |
| Delete messages or truncate the tail | Gap or head mismatch; range quarantined; **availability loss, not disclosure** |
| Forge read, delivered, mute, hide or presence state | Possible; informational only, never evidence (§11.3) |
| Revive a removed participant by restoring an old database | The Authority journal revision only moves forward; membership stays removed (G14) |
| Falsify integrity evidence | Evidence lives in AuthorityDb, outside BusinessDb administration |
| Deny service, read metadata | Possible; stated in §6.4 and §25 |

### 9.6 Lifecycle events

| Event | Behaviour |
|---|---|
| Organization membership removed, account suspended or deactivated (`DisableIdentityBinding`) | Participation checks fail at once (enabled binding is part of every decision); sessions are revoked by the existing command; the hub closes (§10.3) |
| Session revoked | Per-request validation fails; hub connection closed within the revalidation bound (§10.3) |
| Team membership change | No effect on groups (§5.6) |
| Conversation membership change | Authority command; effective at the projection barrier |
| Organization offboarding | §18 |
| Authority unavailable | Send and read fail closed (typed 503-class error); local unsent text is kept in memory; the hint channel may stay up but delivers nothing authoritative |
| Restored database | §9.5, §18.3 |

---

## 10. Real-time notification architecture

### 10.1 Options evaluated

| Option | Verdict |
|---|---|
| **ASP.NET Core SignalR in the business API** (WebSockets with automatic fallback to SSE or long polling) | **Recommended.** First-class in .NET 10, built-in reconnection and keep-alive, authentication integrates with the existing cookie session, scales out with Azure SignalR Service by configuration. |
| Azure SignalR Service | Production scale-out option for SignalR. Not needed at the PB-09 envelope (500 active users); adds an external service that must be added to the PB-10 register and verified in Canada Central. |
| Server-sent events (.NET 10 built-in) | Simplest one-way push and a valid alternative because only hints go server → client. No built-in groups, reconnect state or scale-out; browser connection limits per origin; needs our own backplane across replicas. Choose it if the owner prefers no new framework (OD-MSG-4 option B). |
| Raw WebSockets | Rejected: rebuilds SignalR. |
| Polling only | Rejected as the primary path (violates "immediate"); retained as the **fallback** (§10.6). |
| Existing real-time infrastructure | None exists. |

### 10.2 Principle

The channel says *"something is new for you"*, never *what*. After a hint the client reads through the normal, authorized API. A lost hint is repaired by the
next reconnect, focus or slow poll. The channel is never an authorization path: receiving a hint grants nothing and a forged hint reveals nothing.

### 10.3 Connection security

- Route `/api/v1/realtime`, authorized by the existing BFF cookie policy; the cross-site WebSocket risk is handled by an exact **Origin allow-list** on upgrade
  and the existing session CSRF check on the SignalR negotiate POST.
- The connection identity is the verified session (organization, user, session digest). It joins **exactly one** server-side group `user:{org}:{user}`; the
  client cannot name a group, a user or an organization.
- **Lifetime and revocation:** maximum connection age 15 minutes (client reconnects with a fresh negotiate); every 60 seconds the server calls
  `ValidateSessionAsync` for the connection and aborts it on failure; sign-out and revocation handlers also close that user's connections (through the
  backplane when there is more than one replica). Worst-case residual exposure after revocation is therefore one validation interval for a **content-free**
  hint; content reads are authorized per request and stop immediately.
- Tenant switch rotates the session (PB-08): the old connection is closed and the client discards scoped state.
- Limits: 3 connections per user, 1,000 per instance (configurable), client → server messages disabled except the optional typing hint (rate-limited
  1 per 3 s), hub message size 4 KiB, no client-callable method that returns data.
- Hub methods and arguments are excluded from request logging and traces.

### 10.4 Events and catch-up

| Event | Payload |
|---|---|
| `inbox.changed` | `{ stream: "messages" \| "notifications", sequence: <int64> }` |
| `session.ended` | `{}` (client signs out of the shell state) |
| `typing` (optional, OD-MSG-8) | `{ conversationId, userId }` only |

Each user has a monotonic `sequence` per stream (`user_inbox_streams`). The sequence is incremented in the **same business transaction** as the message
commit or notification insert, so a hint can never precede its data. On any hint the client compares with its last seen sequence and, if behind, calls
`GET /api/v1/me/inbox/changes?stream=&after=` which returns conversation ids and head sequences **after current Authority authorization** (a conversation the
caller can no longer reach is simply absent). On connect and reconnect the hub sends the current sequences, so missed hints are recovered with no per-event
bookkeeping. Duplicate hints are harmless (same sequence), out-of-order hints are resolved by taking the maximum.

### 10.5 Deployment

- **Dev/Test and single replica:** in-process SignalR, no backplane; `nginx.web.conf` gains an upgrade-aware location for `/api/v1/realtime`
  (`proxy_http_version 1.1`, `Upgrade` and `Connection` headers, long read timeout).
- **Azure Container Apps, more than one replica:** either session affinity plus an **Azure SignalR Service** (Canada Central) as the backplane, or the SSE
  alternative with a small PostgreSQL `LISTEN/NOTIFY` fan-out. Recommended: Azure SignalR Service once the PB-10 register has a new row for it (it would
  carry only opaque ids; "no customer content" must be demonstrated) and Canada Central availability is verified (**unverified today**, OD-MSG-4).
- The hub sits behind `IMessagingHintPublisher`; the transport can change without touching handlers.
- Rate limits: publish coalescing per user (at most one hint per stream per second; a hint carries only the latest sequence, so coalescing loses nothing).

### 10.6 Amendment to ADR-PB-007 required (OD-MSG-4)

ADR-PB-007 decision 1 makes the coordinator the single transport and A1/SD-6 says the badge never polls. A push channel is a new transport, so a short
**Amendment A2** is required before MSG-2: (1) one hint connection per browser, owned by the app shell, opened by a leader tab (Web Locks) and shared with
other tabs by `BroadcastChannel`; (2) it carries hints only and every read or write remains a coordinator operation; (3) it is closed on logout, tenant
switch and revocation; (4) when the channel is down, a **slow poll** (60 s, only while the page is visible, the same rule as presence) replaces it, which
supersedes "never polls" only for the Messages and notification badges while degraded; (5) it needs a typed event contract and an architecture test that
forbids message content in hub payloads.

### 10.7 Notification privacy

In-application toast and badge only. Default text: "New message" plus the sender's display name, rendered **inside the authenticated application after the
authorized fetch**; no body preview by default (a per-user opt-in is OD-MSG-17). Hint payloads, titles and ARIA announcements never include a body,
conversation name, record title or filename. Browser (Web Notifications), email, SMS and mobile push are **not** included; if later approved, external
notifications use the fixed text "You have a new message" without sender or conversation.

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
handler publishes best-effort; a **leased sweeper** (the existing worker pattern, `FOR UPDATE SKIP LOCKED`) republishes any stream whose
`published_sequence < current_sequence` older than 5 seconds. Consequences: a message that never committed never raises a sequence (no phantom hint); a
committed message always eventually produces a hint; duplicates cannot distort counts because **unread is computed from sequences**
(`head_sequence − last_read_sequence`, excluding the caller's own messages), never from counting events.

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

Reuse `user_presences`, `PresenceRules`, `GET /api/v1/presence` and `PresenceIndicator`. Extend:

- **Manual status** `Busy` and `DoNotDisturb` with an optional expiry, stored in a new small table keyed by user; the effective state is the manual state while
  unexpired, else the computed state. `Offline` cannot be set manually.
- **Connection versus availability:** a hub connection says a browser is connected; interaction age says the person is active. Computed presence stays based on
  heartbeat (existing) and interaction age; the hub may replace the polling heartbeat later. Browser background throttling is already tolerated because Away is
  interaction-based and Offline needs 150 s of silence.
- **Multiple devices and tabs:** unchanged (one row per user; latest heartbeat, greatest interaction).
- **Privacy and visibility:** only members of the same organization, only through the colleague-eligibility rule, never in audit logs or histories (C8 §16 rule).
  `Unknown` remains the answer for anything the caller may not see.
- **No invasive tracking:** only "seconds since last interaction" is sent, as today. No keystroke, window or content signal.
- **Do not disturb** suppresses toasts and sounds; unread counts and the Messages list still update. It never blocks delivery.
- **Push of presence changes is not built** (fan-out cost, little value): presence refreshes every 60 s while a presence-bearing page is visible, as implemented.
- Idle-Offline threshold: OD-MSG-12.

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
| **Administrative access** | None by role. A governed path is a decision: (a) none in V1 (recommended); (b) later, a **governance export** of named conversations under a legal basis, two-person approval, step-up and full audit, reusing C17 governance exports (OD-MSG-11). Never a self-service role. |

No recall of content that was viewed, copied or downloaded is claimed (§25). Every action is audited with new catalogue actions (`CONVERSATION_CREATED`,
`CONVERSATION_PARTICIPANT_ADDED`, `…_REMOVED`, `MESSAGE_SENT`, `MESSAGE_EDITED`, `MESSAGE_RETRACTED`, `MESSAGE_READ_STATE_CHANGED` not audited, record and
document reference and download events). Audit **never records message text**; a message-read audit event records access, not content.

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
without rows, which **quarantines the affected ranges** and shows "unavailable"; an older Authority state cannot be substituted because the journal revision is
monotonic. A restored membership edge for a removed participant is impossible: the journal replays the removal. Add messaging to the DR-01…DR-36 inventory
(MSG items) at MSG-6; this proposal changes no recovery behaviour.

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

Estimates are **agent-hours (best / expected / worst)** and elapsed hours with two or three lanes (about 40 % of agent-hours, the convention in the BL-LANG-02
proposal). They are estimates, not commitments, and are calibrated only against the recent proposals' own estimates; no messaging work has been measured.

| WP | Scope | Reuse | Extend | New | Authority changes | DB | Model | Agent-h | Elapsed h |
|---|---|---|---|---|---|---|---|---|---|
| **MSG-1** Durable encrypted foundation and Authority | `Conversation` resource, commands, SpiceDB definition, `ReadConversationRange` and `CommitConversationMessage`; Envelope v2 payload kind and purpose; send, history and direct-conversation endpoints; colleague lookup; audit actions; leaf reconciler | Authority pipeline, `IEncryptionKeyProvider`, worker leases, session auth | Envelope v2, `IBusinessStore`, audit catalogue | `Messaging` feature | **Yes**: new kind, commands, leaf registry, tables in AuthorityDb | conversations, participants, messages, key epochs, participant states, inbox streams (+ Authority tables) | **Opus High** | 18 / 28 / 45 | 8 / 12 / 20 |
| **MSG-2** Real-time and C11 integration | hub, origin and session rules, leader-tab connection, hint publisher and sweeper, catch-up endpoint, `InsertNotificationIfAbsentAsync` choke point, nginx, ADR-PB-007 Amendment A2 | session validation, `NotificationWriter`, worker | shell badge | hub, hint contract | none | `user_inbox_streams` only | **Opus High** (hub security) with Sonnet High for the badge | 10 / 16 / 26 | 5 / 7 / 12 |
| **MSG-3** Direct messaging UI | Messages workspace, conversation list, composer, history, unread, mute, new-conversation dialogue, shell entry and badge, `en`/`fr` | shared UI, coordinator, presence | `packages/ui` primitives | feature pages | none | none | **Sonnet High** | 12 / 18 / 28 | 5 / 8 / 12 |
| **MSG-4** Groups, presence and preferences | group commands and UI, system messages, manual presence, receipts, preferences, optional typing | Authority commands, presence | presence, preferences | group admin | **Yes**: add, remove, role, close; auto-promote | participant roles, presence override | **Opus High** (Authority) + Sonnet High (UI) | 16 / 26 / 40 | 7 / 11 / 18 |
| **MSG-5** Record references and attachments | record references first; then conversation attachments after BL-DOCSEC-01 approval | upload pipeline, scanner, record summary path | upload sessions parent kind | `conversation_attachment` | **Yes**: resource and attachment identity | attachment parent columns | **Opus High** | 14 / 22 / 36 | 6 / 9 / 16 |
| **MSG-6** Governance and final integration | retention subject, hold scopes, offboarding and DR inventory, own-conversation export, audit explorer entries, docs and help, C19 register rows | C16, C17, C12 | disposition categories | export scope | small (hold scope) | retention tables | **Sonnet High** with an Opus security review | 12 / 20 / 32 | 5 / 8 / 14 |
| **Total** | | | | | | | | **82 / 130 / 207** | **36 / 55 / 92** |

Dependencies: MSG-1 needs OD-MSG-1, -2, -3, -5, -6; MSG-2 needs OD-MSG-4 and the A2 amendment; MSG-5 (attachments) needs BL-DOCSEC-01 approved; MSG-3
and MSG-4 follow whatever language-pack API BL-LANG-02 leaves on `main`. Each package ends with the feature ownership and contract matrix and the
dependency-boundary report required by CLAUDE.md §10.

Acceptance criteria are in §22.1 (AC-MSG-01…AC-MSG-30), mapped per package in the proposed PR descriptions.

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

### 22.2 Proposed Stage B classes (run only on release authorization)

`MessagingAuthorizationTests`, `MessagingHostileDatabaseTests`, `MessagingRealtimeRevocationTests`, `MessagingGroupHistoryTests`, `MessagingRetentionTests`.

### 22.3 Proposed rows for the C19 deferred register (not added here, to avoid conflicting with parallel PRs)

| Proposed id | Item |
|---|---|
| C19-V-MSG-01 | Full Stage B classes above on a fresh stack |
| C19-V-MSG-02 | Playwright: two users, two browsers, send, hint, read, reconnect, revoke, in `en` and `fr`; web and narrow viewports |
| C19-V-MSG-03 | PB-14 viewport and zoom, axe on every messaging page; manual NVDA and VoiceOver (live-region announcements, composer, list) |
| C19-V-MSG-04 | PB-09 messaging load: 500 users, burst sends, group of 50, hub reconnect storm, Authority and KMS outage |
| C19-V-MSG-05 | Azure staging: Container Apps WebSocket behaviour, Azure SignalR Service in Canada Central (or the SSE alternative), PB-10 register entry |
| C19-V-MSG-06 | DR rehearsal including leaf-registry-ahead-of-business-database and removed-participant replay |
| C19-V-MSG-07 | Fresh read-only AI security and cryptography review of the envelope extension and Authority commands (§23.3) |

### 22.4 Capacity assumptions (to measure, not promise)

PB-09 sets 500 active users and 50 sustained requests per second platform-wide. Planning assumption: peak 10 messages per second, groups of at most 50 (so up
to 50 hints per send), one Authority call per send and per page, one unwrap per epoch per page window. These are inputs to a staging benchmark, **not**
guarantees.

---

## 23. Technical self-review

Author's review, same session; not independent. Findings made and corrected while designing:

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

## 24. Outstanding owner decisions

Recommendations in bold; none is assumed.

| Id | Decision |
|---|---|
| OD-MSG-1 | Security model: **application-encrypted, Authority-authorized (no end-to-end)**; wording in the UI never says end-to-end |
| OD-MSG-2 | New group participants see only messages after they are added (**yes**) or may be granted history by an Admin |
| OD-MSG-3 | Removed or departed participants lose all access including prior messages (**yes**) |
| OD-MSG-4 | Real-time: **SignalR in the business API, hint-only**; production scale-out: **Azure SignalR Service in Canada Central after PB-10 verification**, or SSE as the alternative; approve ADR-PB-007 Amendment A2 |
| OD-MSG-5 | Extend Envelope v2 with `ConversationMessage` and purpose `conversation-message`; independent review before any production claim |
| OD-MSG-6 | Message integrity anchored by the **Authority leaf registry instead of per-row HMAC or Merkle** for messages |
| OD-MSG-7 | Read receipts: per-user setting default on, organization may disable (**yes**); groups show a count only |
| OD-MSG-8 | Typing indicators: **defer; off by default** when added |
| OD-MSG-9 | Edit window **15 minutes**; retract window **24 hours**; organization may disable retract |
| OD-MSG-10 | Add legal-hold scopes `Conversation` and `Person` (**yes**) |
| OD-MSG-11 | Governance access to message content: **none in V1**; later only a two-person, legal-basis governance export |
| OD-MSG-12 | Idle-Offline threshold: **keep today's behaviour (about 32 minutes)** or change to 10 minutes as recalled; Away stays 5 minutes |
| OD-MSG-13 | Who may message whom: **all enabled members**, or restrict by team, later |
| OD-MSG-14 | Cross-organization messaging: **disabled; not designed** (separate owner authorization) |
| OD-MSG-15 | Attachments: **after BL-DOCSEC-01 approval**, Secured only first; Protected later; Sealed excluded |
| OD-MSG-16 | "Protected conversation" (step-up to open): **not in V1** |
| OD-MSG-17 | Body preview in notifications: **off by default**; per-user opt-in |
| OD-MSG-18 | Mentions: **defer** |
| OD-MSG-19 | Retention of Authority leaf rows after a message's disposition (follow immutable-evidence rules) |
| OD-MSG-20 | Group size ceiling **50**; message ceiling 4,000 characters |
| OD-MSG-21 | Browser, email, SMS and mobile notifications: **not in scope**; generic text only if added |
| OD-MSG-22 | Approval to start MSG-1, and the order MSG-1 → MSG-2 → MSG-3 before C19, with MSG-4…MSG-6 as the owner decides |

---

## 25. Remaining risks and limitations

- **R-1** Application encryption is not end-to-end: the API process, KMS identity and a compromised application can read messages.
- **R-2** The database sees who talks to whom, when and roughly how much.
- **R-3** Conversation membership commands share the organization-wide projection gate, so messaging can briefly fail closed while a membership change settles. Unmeasured.
- **R-4** Delivered and Read are client claims and can be forged by a hostile BusinessDb.
- **R-5** Viewed, copied, screenshotted or downloaded content cannot be recalled; retract only hides it from the product.
- **R-6** Hint channel residual exposure after revocation is up to one validation interval, content-free.
- **R-7** Azure SignalR Service in Canada Central and Container Apps WebSocket behaviour are unverified; the SSE and polling paths exist to avoid blocking.
- **R-8** Production key providers (Azure Managed HSM), independent cryptographic review and G14 recovery remain open for all of EnterpriseForms; messaging adds no claim.
- **R-9** No server-side message search; people may find that limiting.
- **R-10** Capacity targets are proposals until measured under PB-09.
- **R-11** The page number, the Authority action names and the hub contract are provisional.

---

## 26. Dependencies on the other active assignments

| Assignment | Dependency | Effect |
|---|---|---|
| **BL-DOCSEC-01** (PR #128, proposal, decisions open) | Attachments (MSG-5): Authority-allocated attachment identity, level semantics, PIN verifier, Sealed exclusion, upload parent-kind generalization, scanning rules | MSG-5 attachments cannot start before approval. Record references and MSG-1…4 are independent. This proposal changes nothing in that PR and treats its open decisions as unresolved. |
| **BL-LANG-02** (regional variants) | Catalogue packs and the interface-language resolver | No blocker. Messaging follows the pack API on `main` and hard-codes no language count. Re-check the resolver at MSG-3. |
| Shared manifests | `spec-files.json`, `SHA256SUMS.txt`, `canadian-spelling.json`, the decision log and the roadmap are edited by all three PRs | Expect trivial rebase conflicts; regenerate the manifest with `scripts/generate-spec-manifest.py` after the other PRs merge. |

---

## 27. Execution record

| Item | Value |
|---|---|
| Opening estimate | best 75 min, expected 2 h, worst 3.5 h of wall-clock |
| Actual elapsed | recorded in the PR description at hand-over |
| Method | single session, no subagents (the other two assignments were running); investigation and the first design pass were done in the same session |
| Worktree | `C:/t/messaging-wp0`, branch `docs/bl-msg-01-secure-messaging` from `origin/main` `6a1eb88a` |
