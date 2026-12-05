# BL-SEC-UNLOCK-01 — Scoped security unlock invalidation: design proposal

**Status:** proposed backlog item and design, **not implemented** (owner assignment 2026-12-05, decision C-252). **Revision 6**
(owner decisions of C-252, §15), corrected after two AI reviews (§12.4). Recommendations, for owner decision:
- withdraw the audit-stream restore probe of revisions 3–5 (OD-UNL-14);
- adopt an external recovery generation for controlled recovery (RF-1, a G14 subset, §8.6.4; OD-UNL-16);
- **defer scoped invalidation** because uncontrolled restores cannot be detected adequately (§8.6.5; OD-UNL-17).

The organization-wide rule stays in force (OD-UNL-15). SU-1 and SU-2 are not started (OD-UNL-10). The BL-DOCSEC-01 dependency is
corrected (§10). Reviews: §12. This is design authorization only. This document changes
no application code, Authority state, migration, deployment, `CLAUDE.md`, PR #128 or PR #131.

**Coordinates with:**
- OD-DS-14 and §5.10/§5.12 of BL-DOCSEC-01 (PR #128, C-249/C-251);
- C19 register deferrals C15-D-06, C15-D-08, C15-D-11, C15-D-18;
- `CLAUDE.md` §4C.5, §4H, §4N, §4Q, §4R, §4T.5;
- ADR-PB-009.

**Review kind** (`REVIEW_AND_AUTHORIZATION_WORKFLOW.md`):
- This document is evidence prepared by Claude for an **owner-led review** (kind 1).
- The reviews in §12 were made by separate AI reviewer agents with fresh context. They are **not** an independent third-party security
  assessment (kind 2), which remains an outstanding production-readiness requirement.

**Evidence labels:**
- **[code]**: fact checked by inspection at the cited file and line on `main` `6a1eb88a`. Authority paths are relative to
  `src/authority/AuthorizationAuthority.*`.
- **[design]**: a clause of this proposal.
- **[model]**: a planning calculation, not a measurement.
- **[measured]**: executed evidence.

## Contents

1. Summary
2. Existing architecture and its limitations
3. Guarantees to preserve
4. Options considered and the minimal scope set
5. Proposed architecture: the scope-revision ledger
6. Validity predicate and how the Authority proves an unlock is still valid
7. Event-to-invalidation matrix
8. Indirect dependencies, concurrency, streams, stale evidence, recovery, fail-closed behaviour
9. Scalability assessment
10. C15 compatibility and migration
11. Governance amendments required
12. AI review findings and resolutions
13. Implementation packages, dependencies, models and estimates
14. Tests and benchmarks required
15. Outstanding owner decisions
16. Investigation record

---

## 1. Summary

**The problem.**
- A record-passphrase unlock (C15) is valid today only while the organization's `AuthorizationRevision` is unchanged.
- Every accepted security command in the organization advances that revision. So **any** share, team, role, ownership or expiry change
  anywhere in the organization ends **every** unlock.
- At 500 users, a 15-minute unlock survives about 4 % of the time with light collaboration and practically never with moderate
  collaboration [model, §9].
- Protected-document PIN unlocks (BL-DOCSEC-01) would inherit the same rule.

**The proposal.**
- The unlock keeps its existing issue revision, `R_i`.
- The question asked of it changes. Instead of "has anything changed since issue?", the Authority asks "has anything changed since issue
  **in a scope the released content depends on**?".
- The Authority holds one small **scope-revision ledger**. For each organization, form, record and user, it stores the authorization
  revision at which a security command last touched it.
- Each command's scopes are **derived from every member of its command plan**: edges, share bindings, share metadata, resources,
  bindings, sessions, policies and publications. An architecture test fails the build for any unmapped plan member, resource type or
  command kind.
- Anything that cannot be classified falls back to the organization scope.
- Ending all unlocks (emergency, activation, recovery cutover) is an ordinary journaled security command that advances the revision and
  a strict floor.
- **Recovery (revision 6, recommended).**
  - Every unlock and session would carry the **external recovery generation** it was issued under. The generation is held outside
    AuthorityDb in a signed two-approver chain (reusing G14-R2).
  - A controlled recovery publishes a new generation before the restored Authority starts, so every earlier unlock and session is
    invalid by construction (§8.6.4).
  - This protects today's rule too. The audit-stream restore probe of revisions 3–5 is proposed for withdrawal.
- **Recommended outcome for scoped invalidation: deferral.** No adequate detector of uncontrolled restores exists (§8.6.5).
- **Owner position (C-252):** the organization-wide rule stays until reliable recovery protection is available (OD-UNL-15). SU-1 and
  SU-2 are not started (OD-UNL-10).

| Property | Current rule | Proposed rule |
|---|---|---|
| What ends an unlock | Any security command in the organization | Any command touching the organization, the unlocking user, or a record or form in the **released** record's parent chain; any floor command |
| How validity is proven | `R_i == AuthorizationRevision` | `R_i ≥ floor` and `last_changed(s) ≤ R_i` for every bound scope `s`, read in one Authority snapshot |
| New column on unlocks | — | None |
| Survival of a 15-minute unlock, 500 users, moderate collaboration [model] | ≈ 0 % | **2 %–76 %** depending on organization-wide event rate and workspace breadth (§9.3); central case ≈ 50–65 % |
| Unclassified command, plan member or relation | — | Organization scope (same effect as today) |
| Rollback to the current code | — | Safe: the current predicate is strictly stricter |

**Two findings outside the unlock rule:**
- **Gate closure.** Every command briefly closes the organization access gate, and a stream re-check that meets the closed gate aborts
  the download. At 500 users (moderate), a 2 GB download aborts 19 %–66 % of the time for this reason alone [model, §8.4]. Package SU-3
  (pausing during closure) is therefore **recommended**, not optional.
- **Record security policy changes** do not end unlocks today, a literal gap against §4C.5 (L-4).

## 2. Existing architecture and its limitations

### 2.1 What exists [code]

**One revision per command.**
- `SecurityCommandService.ApplyPlan` advances `AuthorizationRevision` by exactly 1 per committed plan
  (`Application/Features/SecurityCommands/SecurityCommandService.cs:201,413`), under `SELECT … FOR UPDATE` on the organization state
  row (`Infrastructure/Persistence/AuthorityStore.cs:274`).
- Every revision-advancing path uses it:
  - contract kinds (`:110`);
  - `ExpireShare` (`ShareExpiryConvergenceService.cs:111`);
  - registration abandonment;
  - membership provisioning;
  - bootstrap and onboarding;
  - security-administrator provisioning;
  - owner recovery;
  - offboarding (Freeze, RevokeAccess, ReleaseFence).
- Imports advance once per batch of up to 25 records.
- These do **not** advance the revision: catalogue commands, content commits (`ContentIntegrityRevision`), record security policy
  changes and audit appends.
- `ApplyPlan` is a static, synchronous applier over a `CommandPlan` (`SecurityCommandService.cs:191`). The plan carries:
  - edges, and resource registration, revocation and reactivation;
  - share metadata and `ShareMetadataUpdate` (expiry and revision);
  - document bindings added, updated and removed (view, download, replace flags and version boundary; `CommandPlanner.cs:105-110`);
  - protection and search policies, publications and approvals;
  - identity bindings to disable or enable, and sessions to revoke (`CommandPlanner.cs:15-110`).

**Unlocks.**
- `record_access_unlocks` holds user, session, challenge policy version, `unlock_authorization_revision`, issue, expiry and revocation
  (`Domain/Features/RecordChallenges/RecordAccessChallenge.cs:60-80`; migration `20261203220824_AuthorityC15RecordAccessChallenges`).
- A trigger makes the row immutable except for one revocation.
- The runtime role has no DELETE on it (`AuthorityRuntimeGrants.cs:51-53`, G08), so rows accumulate.
- **Issue:** verify runs in phases. Phase 1 takes the organization lock with an open gate (`RecordChallengeService.cs:355-361`). The
  unlock is written in a later phase with `UnlockAuthorizationRevision = state.AuthorizationRevision` (`:439`), and the gate is not
  re-checked there. The unlock event goes to the **audit** stream only (`:444`).
- **Validity:** `RecordChallengeGate.ValidUnlocksAsync` (`RecordChallengeGate.cs:403-430`, condition `:418-421`). It requires the same
  user, the same live session, no revocation, no expiry, the same `ChallengePolicyVersion`, and `R_i == AuthorizationRevision`.
  - Results are keyed by challenged record and reused for every target in a batch (`:204,211`) and by `UnlockTargetAsync` (`:448-460`).
  - Each challenged record of a chain needs its own unlock. An ancestor's unlock covers its descendants (`:88-95`).
- **Where it applies:** after an allowed decision, on:
  - `/check`;
  - projection verification (`Application/Features/Content/ContentService.cs:1372`);
  - history and Prepare;
  - V1 and indexed search (`IndexedSearchService.cs:146,375`);
  - lists and Concealed surfaces;
  - export authorization.

  It never grants anything (G-1).
- **In permission checks,** the gate runs after `verifier.CompleteAsync`, using the state read at the start
  (`Application/Features/Authorization/PermissionCheckService.cs:93-95,123-126`).

**Other mechanisms.**
- **Streams:** document downloads re-check every 1–5 s (default 5) before each slice of at most 64 KB, using a fresh verified read that
  re-applies the unlock gate. The paths are under `src/backend/EnterpriseForms.Application/Features/Documents/`
  (`Documents/DocumentStreamRecheck.cs:17-31,94-122,136`). A failure aborts the stream. Exports never carry challenged records.
- **Challenge changes:** Enable, Rotate and Disable advance `ChallengePolicyVersion` and revoke the record's unlocks
  (`RecordChallengeService.cs:262,276`). Owner "revoke unlocks" and lost-passphrase recovery also revoke them. None of these is on the
  authorization journal (C15-D-06, C15-D-18).
- **Record security policies** have their own `PolicyRevision` and end no unlocks (`RecordSecurityPolicyService.cs:136`).
- **Projection gate:** all protected access refuses while `ProjectionAppliedRevision != AuthorizationRevision`, while the archive
  receipt is awaited, or while stream-head receipt verification fails (`Common/OrganizationGate.cs:34-48`).
- **Multiple instances:** expected. Instances are woken by `pg_notify` (`Common/AuthorityWorkSignal.cs:8-9`). There is no in-memory
  cache of decisions or unlock validity.
- **Recovery:** no recovery epoch exists. Unlock rows are ordinary AuthorityDb rows and are restored with a backup. Platform journal
  replay re-revokes unlocks only for offboarding (`PlatformJournal.cs:393-397`).
- **Permission model** (`Infrastructure/SpiceDb/authority.schema.zed`):
  - Record content flows only through `form_record.owner` (user or `team#participant`), `parent->effective_owner`, and per-item
    `shared_via` shares (`record_share` reader, contributor or manager; user or `team#participant`).
  - Teams contain only users.
  - No organization or form role grants record content.
  - Field and document items carry only `shared_via` edges; the parent record comes from share metadata
    (`CommandPlanner.cs:1136,1141`).
- **Outside SpiceDB,** release decisions also depend on:
  - the share-expiry overlay (`Common/ShareExpiryOverlay.cs`);
  - document bindings and version boundaries;
  - registry lifecycle and archived forms (`PermissionCheckService.cs:83-86`);
  - record security policies.

### 2.2 Limitations

| # | Limitation | Consequence |
|---|---|---|
| L-1 | Every command ends every unlock in the organization | Re-challenge frequency grows with organization activity. At 500 users a 15-minute unlock is rare (§9) |
| L-2 | Long Protected downloads stop when any unrelated command is accepted | A 2-minute download survives 12 % of the time at 500 users, moderate [model] |
| L-3 | Every command closes the access gate briefly (62 ms median with notify, 250 ms polling [measured, C-149/C-150], plus archive-receipt waits). A stream re-check that meets the closed gate aborts the download | Organization-wide, independent of unlocks; addressed by SU-3 (§8.4) |
| L-4 | Record security policy changes end no unlocks | Literal gap against §4C.5 "record policy changes" |
| L-5 | Expired unlock rows are never removed, and the runtime may not delete them (G08) | Unbounded growth (about 250 000 rows a day at the PB-09 envelope [model]) |
| L-6 | A restored AuthorityDb contains old unlocks and sessions. Today the exact-equality rule ends them only once a later revision is replayed. Unlock revocations, rotations and logouts after the backup are not journaled | Pre-existing (C15-D-06, C15-D-18). The proposal must not weaken this (G-7). RF-1 would close it for controlled recovery (§8.6.4); uncontrolled near-head restores remain a residual (OD-UNL-25) |
| L-7 | The BL-DOCSEC-01 document PIN design (§5.10) copies the rule | Same cost for Protected documents |

## 3. Guarantees to preserve

| # | Guarantee | Source |
|---|---|---|
| G-1 | An unlock never grants access; the full Authority decision is evaluated live first | §4C.5, SIM-31 |
| G-2 | An unlock is bound to user, live session, record chain, challenge policy version and a short lifetime | §4C.5, §4T.5 |
| G-3 | An unlock ends on any ownership, sharing (including document permission and expiry), delegation, relationship or team-membership change that can affect the unlocking user's access to the content it releases | §4C.5 |
| G-4 | An unlock ends on logout, session revocation, secret rotation, challenge change and record policy change | §4C.5 |
| G-5 | Commands and releases are ordered by the authorization revision; a stream sees a revocation within one re-check interval | §4N, CONS-23 |
| G-6 | Business-side revisions, ZedTokens or caches are never trusted as validity evidence | §4M, §4N |
| G-7 | Restoring an older backup can never make an ended unlock valid again | §4R |
| G-8 | Any failure to prove validity is a denial | §4K, §4L.5 |
| G-9 | A mandatory challenge cannot be bypassed by ownership transfer, administration or recovery | §4C.5 |

**Interpretation needed.**
- §4C.5 says unlock state "is invalidated on ownership/ACL/team membership changes". §4T.5 says "bind unlock to … accepted authorization
  epoch/revision".
- The current code reads these as **every** change in the organization and the **organization** revision.
- This proposal reads them as:
  - every such change that can affect the unlocking user's access to the released content or its chain;
  - every organization-wide or form-level security change;
  - binding to the accepted revision **of each scope** the content depends on.
- That is an interpretation, not a departure. It needs an owner determination (OD-UNL-1) and the amendment text in §11.

## 4. Options considered and the minimal scope set

| Option | Description | Assessment |
|---|---|---|
| A. Keep the current rule | Organization revision | Correct and simple; unusable at scale (§9). Baseline |
| B. One counter per scope kind (organization, user, session, team, role, record, document, challenge, share) | Unlock stores a vector | More counters than paths need; team and share counters add nothing (below) |
| **C. Scope-revision ledger (proposed)** | Each scope stores the authorization revision of its last change; the unlock keeps its single `R_i` | One table; monotone with the anchored revision; no new unlock column |
| D. Journal scan | Scan journal entries between `R_i` and now at validation | Cost grows with time and activity |
| E. Effective-permission digest | Bind to a digest of the user's permissions | Expensive per re-check; blind to revoke-then-regrant, which §4C.5 treats as a change |
| F. Per-scope projection barriers | Also narrow gate closure | Changes the §4N protocol; theoretical only |

**Minimal scope set, derived from every input of a release decision:**

| Input of the decision | Changes | Scope |
|---|---|---|
| `form_record.owner` (user or team) | Transfer, registration, unlink, abandonment | Record |
| `team.member` of a team on the path | Add or remove member | User (the member) |
| `parent->effective_owner` | Ancestor ownership; any unlink in the chain | Record of each chain member |
| `field_item` and `document_item` `shared_via`, `record_share` recipients | Share create, scope update, revoke, expiry, subtree invalidation | Record (via share metadata) |
| Document bindings: view, download, replace, version boundary | Share scope updates, including flag-only changes | Record |
| Share expiry (`ShareMetadataUpdate`, expiry overlay) | Expiry set, shortened or **extended** | Record |
| Registry lifecycle, archived form | Archive, unarchive, abandonment | Form or Record |
| Protection, search and publication state of a form | Publication, reclassification, approvals, mandatory policy | Form or Organization |
| Record security policy (Required, Concealed) | Policy change (OD-UNL-3) | Explicit revocation sweep (§7.2) |
| Identity binding and sessions | Disable, enable, logout, revocation | User; live session check |
| Challenge | Enable, rotate, disable, revoke, recovery | `ChallengePolicyVersion` and revocation (unchanged) |
| Document PIN and registration (BL-DOCSEC-01) | PIN change, unprotect, reset, level change | Document revisions (as in BL-DOCSEC-01 §5.10) |

**Scopes not needed:**
- **Team:** every effect of a team is an edge on a record (Record) or a member's membership (User). Nested teams or team deactivation,
  if ever added, must be mapped, or they fall back to Organization (architecture test).
- **Role:** organization and form roles grant no content. Role changes advance the user's scope conservatively (OD-UNL-6), and form
  relations advance the form scope.
- **Sharing relationship:** every share and delegation chain lives on one record.
- **Session and challenge:** these already exist.

The **form** scope is kept because folding form events into the organization scope costs survival at scale (OD-UNL-2).

## 5. Proposed architecture: the scope-revision ledger

### 5.1 Data [design]

The tables are in AuthorityDb and follow `CLAUDE.md` naming (descriptive multiword `snake_case`, UUID v7 keys). Only the Authority
runtime role may read or write them, through explicit grants added to `AuthorityRuntimeGrants` and covered by the privilege-inventory
tests (G08, §4Q).

**`authority.security_scope_revisions`**

| Column | Type | Notes |
|---|---|---|
| `security_scope_revision_id` | uuid | PK (UUID v7) |
| `organization_id` | uuid | NOT NULL |
| `security_scope_kind` | text | CHECK in (`Organization`, `Form`, `Record`, `User`) |
| `security_scope_subject_id` | uuid | Organization, form definition, form record or Authority user id |
| `last_changed_authorization_revision` | bigint | NOT NULL, > 0 |
| `last_changed_security_command_id` | uuid | NOT NULL |

- Unique key `(organization_id, security_scope_kind, security_scope_subject_id)`.
- A row is written with `INSERT … ON CONFLICT … DO UPDATE … WHERE excluded.last_changed_authorization_revision >
  security_scope_revisions.last_changed_authorization_revision`, and a trigger rejects any decrease.
- Size: one row per scope ever touched, about 250 bytes including indexes [model]. At the PB-09 envelope that is about 100 600 rows,
  or 25 MB, per organization.

**New columns on `authority.organization_authorization_states`**

| Column | Meaning |
|---|---|
| `scoped_unlock_floor_revision` | bigint NOT NULL. **Strict floor:** an unlock is valid only if `R_i ≥ floor`. It is raised only by a floor command (§5.4), to that command's own new revision, or by the tracking-gap step (§5.2 step 4), to the last untracked revision |
| `scope_tracked_authorization_revision` | bigint, NULL means untracked. Set to `R` by every command that maintained the ledger. If it is not equal to `authorization_revision`, a command committed without maintaining it, and the exact-equality rule applies (§5.5) |
| `scoped_unlock_activation_revision` | bigint, NULL means not active. Persisted by the activation command; validators use the scoped predicate only when it is set |

The new NOT NULL column gets a database default (`DEFAULT 0` for the floor), so older binaries that
insert organization rows during a rolling deployment keep working (review R-6). The defaults are safe because, while activation is
unset, today's rule applies. The migration backfills existing rows: floor = current revision, tracked = NULL, activation = NULL. No
column is added to `record_access_unlocks` by this package; RF-1 adds `issued_recovery_generation` to it independently (§8.6.4).
(Revision 6 removed the column `unlock_recovery_cutover_required`, which belonged to the withdrawn probe.)

### 5.2 Write path [design]

1. **Derivation inside the applier** (review R-3). Eight services build a `CommandPlan` themselves and call `ApplyPlan` without the
   planner:
   - `RecordRegistrationAbandonmentService`, `MembershipProvisioningService`, `OrganizationBootstrapService`,
     `SecurityAdministratorProvisioningService`;
   - `OrganizationOffboardingService`, `OrganizationOnboardingService`, `OwnerRecoveryService`, `ShareExpiryConvergenceService`.

   The scopes are therefore computed in **`ApplyPlan` itself**, from the plan, the command kind and the share metadata, with the pure
   function `UnlockScopeDerivation.Derive(plan, kind, shareMetadataLookup)`. The share metadata is loaded beforehand by the caller (the
   planner already loads it) and carried in the plan as `UnlockScopeContext`.
   - A plan that reaches `ApplyPlan` without that context, or whose derived set is empty while the kind is not declared None, is
     classified **Organization**.
   - Architecture test 4 enumerates every caller of `ApplyPlan`; a new caller fails the build until reviewed.

   The derivation table is in §5.3.
2. **Bound.** If the set contains more than `MaximumScopedSubjects` (proposed 256) subjects, it becomes `{Organization}`.
3. **Apply.** `ApplyPlan`, in the same transaction and under the same organization lock that advances `AuthorizationRevision` to `R`:
   - stages one batched monotone upsert of the scope rows to `R`, through a store port (raw parameterized SQL inside the EF unit of
     work);
   - sets `scope_tracked_authorization_revision = R`, and for floor commands, `scoped_unlock_floor_revision = R`.
4. **Gap detection.** Before its own increment, a command that finds `scope_tracked_authorization_revision ≠ authorization_revision`
   (an untracked command was committed) advances the floor to the current `authorization_revision`. It then emits a metric and a
   security event `UNLOCK_FLOOR_ADVANCED` with reason `TRACKING_GAP`.
5. **Journal.** The authorization-stream body records `unlock_scope_derivation_version` and a SHA-256 digest of the canonical scope
   set, not the list (OD-UNL-4). G14 replay and verification can recompute the set from the body's delta and the share metadata with the
   recorded derivation version, and compare digests.

Lock hold time grows by one multi-row upsert. It is measured under cascade commands (UNL-B1) before activation.

### 5.3 Scope derivation [design]

**Every plan member is mapped.** Architecture test 1 reflects over all public and internal properties of `CommandPlan` and fails if any
is not in this table:

| Plan member | Scope |
|---|---|
| `AddEdges`, `RemoveEdges` on `form_record:X`, unless X is registered in the same plan (record registration note below) | Record(X) |
| … on `record_share:S`, `field_item:F`, `document_item:D` | Record(record of the share or item), from `ShareResourceMetadata` / `ParentResourceEntityId` |
| … on `team:T#member@user:U` | User(U) |
| … on `form_definition:F` | Form(F) |
| … on `organization:O` with a user subject | User(subject) |
| … on `organization:O#projection_cursor` | None (projection bookkeeping; declared) |
| `RegisterResources`, `RevokeResources`, `ReactivateResources` | Record or Form of the resource; record registration: see the note below |
| `ShareMetadata`, `ShareMetadataUpdate` (revision, expiry), `ShareExpiry`, `ShareScopeChange` | Record(share's record) |
| `AddDocumentBindings`, `UpdatedDocumentBindings`, `RemovedDocumentBindings` | Record(share's record) |
| `InvalidatedDescendantShares`, `InvalidationSourceShareId` | Record(each invalidated share's record) |
| `RegisteredImportItems` | None for the newly registered records (registration note) |
| `BindingToDisable`, `BindingToEnable`, `NewBinding`, `SessionsToRevoke` | User(binding's user) |
| `ProtectionPolicy`, `SearchPolicyToAdvance`, `FirstProtectionUpgrade` | Organization, or Form(F) when form-scoped |
| `PublishedVersion`, `NewPublication`, `ResolvedPublications`, `NewApprovals`, `ChangedApprovals`, `NewFieldFormBindings` | Form(F) |
| `NewMembershipRequest`, `ExpiredMembershipRequests`, `CancelledMembershipRequest`, `ApprovedMembershipRequest`, `NewProposal`, `ConsumedProposal`, `InvalidatedPlatformApprovals`, `NormalizedPayloadJson`, `CommandReasonOverride` | None (declared, with justification: they grant nothing or are bookkeeping; an approved membership also has `NewBinding` → User) |
| Any other or new member | Build fails (test 1); at runtime, Organization |

**Declared scopes per command kind.** These are added to the derived set and never replace it:
- every share kind (`CreateShare`, `UpdateShareScope`, `RevokeShare`, `ExpireShare`) declares `Record(target record)`
  **unconditionally**;
- `TransferOwnership`, `UnlinkChildRecord` and `AbandonRecordRegistration` declare Record(target);
- `UpdateMandatoryPolicy`, `BootstrapOrganization`, `InitializeOrganization`, `ProvisionFirstSecurityAdministrator`,
  `RecoverSecurityAdministrator`, `RecoverOrganizationOwners`, and offboarding `Freeze`, `RevokeAccess` and `ReleaseFence` declare
  Organization (review R-8: some of them have empty plans, so derivation alone yields nothing);
- floor commands declare Organization.

**Record registration.** `RegisterRecord` and `RegisterImportedRecords` write **no** ledger row for the new record. Before
registration no content exists, so the registration is not a change in anyone's access to existing content. The new record's parent
edge points from the new record and changes nothing on the parent. Its own owner edge creates access only to the new content. Writing
the row would end every ancestor unlock for viewing a newly added child, a re-challenge that serves no §4C.5 purpose (review P-3).
Later commands on the record write its row normally (OD-UNL-11). The exception applies only to edges whose resource is registered in
the same plan (review R-4).

**Owner condition (OD-UNL-11, conditionally approved at C-252): no direct or indirect authorization dependency may change.** Precisely:
- the registration plan may contain only:
  - (i) the registration of the new record id;
  - (ii) the new record's own owner edge;
  - (iii) its parent edge **from** the new record;
  - (iv) its organization edge `form_record:X#organization@organization:O` (`CommandPlanner.cs:866`, review X-m4);
  - (v) registry rows for the new record;
- any other member (an edge on an existing resource, a share, a document binding, a team edge, a policy, a publication, a lifecycle
  change of an existing resource) is derived normally and advances the scopes it touches, including the parent's;
- architecture test 5 asserts that the plans built by `RegisterRecord` and `RegisterImportedRecords` contain nothing else, and the
  derivation treats any extra member as a normal change (no exception);
- UNL-T3's generators include registrations, and its oracle checks that no existing user's decision on any existing record changed.

Supporting code facts:
- Registration requires an unregistered id (`CommandPlanner.cs:860`) and ownership of the parent (`:885`).
- Registration is the only writer of parent edges; no reparent command exists.
- `ReactivateResources` is used only for field-protection release (`:823`).
- Imports apply the same rules and skip items already registered (`CommandPlanner.RecordImporters.cs:162-178`).

Consequence: an ancestor unlock also covers children registered after it was issued. This is acceptable under G-1 and is stated
explicitly in A-1.

**Enforcement.**
- Architecture test 1: every `CommandPlan` property is mapped.
- Architecture test 2: every `SecurityCommandKind` value and every internal kind constant has a classification entry.
- Architecture test 3: every resource type and relation in `authority.schema.zed` is mapped or explicitly `Organization`/None.
- Runtime: an unknown kind, member or type is classified `Organization`, with a non-sensitive security event
  `UNLOCK_SCOPE_UNCLASSIFIED`.

### 5.4 Floor commands [design]

Two operations end every unlock. Each is an ordinary security command planned and applied through `ApplyPlan`. Each advances
`AuthorizationRevision` to a new `R_f`, sets the floor to `R_f`, declares Organization, revokes all live unlocks explicitly in the same
transaction, and is journaled on the authorization stream, so replay re-applies it.

| Command | Who | Notes |
|---|---|---|
| `ActivateScopedUnlockInvalidation` | Deployment operator workflow, step-up | Persists `scoped_unlock_activation_revision = R_f`. Every unlock issued before it is ended |
| `EndAllUnlocks` | Security administrator or organization owner, step-up | Emergency action |

Recovery is not a floor command any more: RF-1's `CompleteRecoveryGenerationCutover` (§8.6.4) ends every unlock through the recovery
generation, for both rules.

Because the floor equals the command's own revision and every unlock issued before the command has `R_i ≤ R_f − 1`, **every**
existing unlock is ended, including unlocks issued since the previous command (review S-2).

### 5.5 Mixed versions and rolling deployments [design]

- An older Authority instance commits commands without maintaining the ledger. It leaves `scope_tracked_authorization_revision`
  unchanged, so validators see `tracked ≠ authorization_revision` and apply exact equality (`R_i = authorization_revision`), today's
  rule, until a tracking command commits.
- That tracking command first raises the floor to the untracked revision (step 4 of §5.2). Unlocks issued before the untracked command
  are ended; unlocks issued after it stay valid.
- Activation is persisted in organization state, not a per-instance switch. Validators use the scoped predicate only when
  `scoped_unlock_activation_revision` is set **and** they themselves run the scoped code; an older instance keeps the stricter rule.
- **Operations:** each rolling deployment that runs old writers during the window can end unlocks once per organization. A persistent
  stale writer, for example a forgotten replica or a worker on an old image, ends unlocks repeatedly. The `UNLOCK_FLOOR_ADVANCED`
  metric with reason `TRACKING_GAP` gets an alert on any occurrence outside a deployment window.

## 6. Validity predicate and how the Authority proves an unlock is still valid

For a release of target record `T` (or an item of `T`) to user `U` in session `S`, where each challenged record `C ∈ chain(T)` needs an
unlock `u_C`:

```text
valid(u_C, T) :=
      serving(request.organization)                                              -- RF-1 rule 1 (§8.6.4), both rules
  and u_C.organization = request.organization
  and u_C.user = U and u_C.session = S and S is live                            -- unchanged
  and S.issued_recovery_generation = G_ext                                      -- RF-1 rule 2, both rules
  and u_C.unlock_revoked_on is null and now < u_C.unlock_expires_on             -- unchanged
  and u_C.challenge_policy_version = challenge(C).challenge_policy_version      -- unchanged
  and u_C.issued_recovery_generation = G_ext                                    -- RF-1 rule 2, both rules
  and (    u_C.R_i = state.authorization_revision                               -- today's rule: sufficient for this clause only
        or (    state.scope_tracked_authorization_revision = state.authorization_revision
            and state.scoped_unlock_activation_revision is not null
            and u_C.R_i >= state.scoped_unlock_floor_revision
            and for every s in Bound(T, U): last_changed(s) <= u_C.R_i ) )
Bound(T, U) := { Organization, User(U) }
             ∪ { Record(r), Form(form(r)) : r ∈ chain(T) }                       -- CURRENT chain, target to root
```

The exact-equality disjunct governs **only the revision clause** (review X-B2). Every other conjunct (serving condition, user, session,
revocation, expiry, challenge version, recovery generation) is required under both rules. Within the revision clause it keeps
"old-valid implies new-valid" literally, so the predicate is never stricter than today. The floor
commands also revoke unlocks explicitly, so this disjunct cannot keep alive an unlock that a floor command ended. A missing ledger row
reads as 0 (unchanged since the floor). This is safe only against rows that were never written: a deleted or rolled-back row is not
detected (review U-B3), which is one of the reasons for deferral (§8.6.5).

**Per-target keying** (reviews P-2, S-4):
- Validity is computed per **(challenged record, released target)**, not per challenged record.
- `ValidUnlocksAsync` returns a map keyed by that pair.
- `UnlockTargetAsync` chooses the nearest challenge of **the target's** chain that is not valid **for that target**.
- Every batch path uses the pair: `/check`, projection verification, history, Prepare, V1 and indexed search (`IndexedSearchService.cs:
  146,375`), lists, related lists and Concealed surfaces.
- An ancestor unlock can therefore be valid for the ancestor and ended for a descendant whose scope changed. The user can re-verify on
  the descendant's page, which targets the ancestor challenge again.

**Proof of validity.**
- The Authority holds the only copies of the ledger, organization state, unlocks and sessions.
- The predicate reads the ledger rows **after** the state row that supplies `authorization_revision`, the floor, the tracked revision
  and the activation, within the same transaction (review S-6). It uses one of two methods:
  - **Preferred:** a `REPEATABLE READ` snapshot covering the state read, the ledger rows, the unlocks and the session.
  - **Otherwise:** the existing re-read pattern. Re-read the state after the ledger rows; if `authorization_revision` or the tracked
    revision moved, retry once, then deny.
- Every ledger write commits in the same transaction as the revision increment, so an unchanged revision proves that the ledger rows
  belong to that revision. In permission checks, the challenge gate already runs after `verifier.CompleteAsync`, with the state read at
  the start (`PermissionCheckService.cs:93-95,123-126`). The ledger read is placed after that state read.
- The full Authority decision (SpiceDB, overlay, bindings, lifecycle) is made at the same revision with an open gate, so the decision
  and the unlock check refer to one state.

**Issue revision** (review S-9): the phase that writes the unlock re-checks that the gate is open and sets `R_i` from the state row read
under its own lock. An unlock is never written at an unprojected revision.

**Cost per release:**
- One batched, indexed statement per request, covering only chains that hold a candidate unlock.
- It reads at most `2 + 2 × depth` ledger rows per chain, together with the record→form lookup. Today that lookup runs only when form
  policies exist (`RecordChallengeGate.cs:220-222`).
- No SpiceDB or HSM call is added. RF-1 adds no per-release store read: the external generation is re-verified on a lease (§8.6.4).
- This does not worsen the separate per-record chain walk (C15-D-11), and should be built together with its batching.

## 7. Event-to-invalidation matrix

**Legend:**
- **Scopes:** ledger rows advanced.
- **Ends:** unlocks rejected afterwards, for releases whose current chain contains a scope that advanced.
- **Remain:** unlocks still valid. The live decision may still refuse the release.
- `U`: the unlock holder.
- "Chain of R": R and its descendants, from the point of view of releases.

### 7.1 Commands that advance the authorization revision

| Event (kind) | Scopes advanced | Ends | Remain | Notes |
|---|---|---|---|---|
| `CreateShare` on R | Record(R) | Releases of R and its descendants | Releases whose chain excludes R | Declared unconditionally |
| `UpdateShareScope` on R (recipient, role, fields, document flags, version boundary, expiry change or extension, subtree invalidation) | Record(R) | As above | As above | Flag-only and expiry-only changes are covered by the declaration and by the binding/metadata members (review S-1) |
| `RevokeShare` on R (with subtree) | Record(R) | As above | As above | |
| `ExpireShare` (automated) on R | Record(R) | As above | As above | Before convergence the overlay already enforces expiry in the live decision |
| Share expiry time passes, no command yet | None | None by the predicate | Unlocks; the live decision refuses content no longer shared | Unchanged from today |
| `TransferOwnership` of R | Record(R) | Releases of R and descendants | Others | Includes team owners |
| `RegisterRecord`, `RegisterImportedRecords` | None (§5.3) | None | All | OD-UNL-11; a batch is a single revision |
| `AbandonRecordRegistration` | Record(R) | Releases of R and its descendants | Others | Declared |
| `UnlinkChildRecord` (child R) | Record(R) | Releases of R and its subtree | Others | |
| `AddTeamMember` (T, V) | User(V) | All of V's unlocks | Other users' unlocks | Conservative |
| `RemoveTeamMember` (T, V), with delegated-share subtree invalidation | User(V) + Record of each record whose shares the cascade touched | V's unlocks; releases whose chain contains a touched record | Others | Above 256 subjects: Organization |
| `RegisterTeam` | None (declared) | None | All | A new team has no members or edges |
| `GrantSystemRole`, `RevokeSystemRole`, `GrantOrganizationRole`, `RevokeOrganizationRole` (user V) | User(V) | V's unlocks | Others | No content granted; conservative (OD-UNL-6) |
| `ProposeOrganizationOwnerChange` | None (declared) | None | All | Proposal row only |
| `DisableIdentityBinding` (V), with grantor delegation invalidation | User(V) + Record of touched shares | V's unlocks (sessions also revoked); touched records | Others | |
| `EnableIdentityBinding`, `ApproveOrganizationMembership` (V) | User(V) | V's unlocks (none can exist) | Others | |
| Membership request create, cancel and replace | None (declared) | None | All | Rows grant nothing |
| `RegisterFormDefinition` (F) | Form(F) | None in practice | All | |
| `UpdateFormUsers`, `UpdateFieldSearchers`, `UpdateRecordExporters`, `UpdateRecordImporters` (F) | Form(F) | Releases whose chain contains a record of F | Others | Grant no content; conservative (OD-UNL-2) |
| `RegisterPublishedFormVersion`, `Prepare`/`ResolveFormVersionPublication`, `Approve`/`WithdrawFieldSearch`, `ReclassifyField`, `PublishFormSecurityRevision`, `Archive`/`UnarchiveFormDefinition` (F) | Form(F) | As above | Others | Publication can change protection; archive changes lifecycle |
| `UpdateMandatoryPolicy` | Organization | All | None | |
| Bootstrap, initialization, first or recovered security administrator, owner recovery | Organization | All | None | Rare |
| Offboarding Freeze, RevokeAccess, ReleaseFence | Organization | All | None | Offboarding also revokes unlocks explicitly |
| `ActivateScopedUnlockInvalidation`, `EndAllUnlocks` | Organization + floor | All | None | §5.4 |
| `CompleteRecoveryGenerationCutover` (RF-1, per organization, after the deployment-wide adoption) | None (generation) | All unlocks and sessions of the organization, and its other access-conferring rows | None | §8.6.4 |
| Derived set above 256 subjects | Organization | All | None | |
| Unclassified kind, plan member or relation | Organization | All | None | Fail-safe |

### 7.2 Events that do not advance the authorization revision

| Event | Mechanism | Ends | Remain |
|---|---|---|---|
| Challenge Enable, Rotate or Disable on R | `ChallengePolicyVersion` + revocation (unchanged) | Unlocks of R's challenge (and their use for descendants) | Others |
| Owner "revoke unlocks" on R | Revocation (unchanged) | Unlocks of R | Others |
| Lost-passphrase recovery completed | Rotation + revocation (unchanged) | Unlocks of R | Others |
| Logout, sign-in replacement, session expiry, idle timeout | Live session check (unchanged) | Unlocks of the session | Others |
| Recovery through the procedure (RF-1) | New external generation; every session operation refused until the organization's cutover (§8.6.4) | Every unlock and session issued under an earlier generation | None |
| Uncontrolled near-head restore | Not detected (§8.6.5); the organization-wide rule ends restored unlocks at the next command or expiry | As today | As today (residual, OD-UNL-25) |
| Ledger tracking gap (older writer) | Exact equality during the gap; the next tracking command raises the floor to the last untracked revision (§5.5) | During the gap, every unlock with `R_i` ≠ the current revision; afterwards, every unlock issued before the untracked command | Unlocks issued at the current revision; after the gap, those issued after the untracked command |
| Record security policy change, form F or organization (SU-P, OD-UNL-3) | In the same transaction, explicit revocation of **every live unlock of the organization**, reason `RECORD_POLICY_CHANGED`, as Rotate does (`RecordChallengeService.cs:262,276`). Organization-wide, because a form-scoped revocation would miss ancestor unlocks of other forms (review X-m3). No ledger row (review R-7) | All | None |
| Content commit, catalogue change, audit append | None | None | All |
| Document PIN change, unprotect, PIN reset, level change (BL-DOCSEC-01, future) | Document revisions (BL-DOCSEC-01 §5.10) | Unlocks of the document | Others |

## 8. Indirect dependencies, concurrency, streams, stale evidence, recovery, fail-closed behaviour

### 8.1 Indirect dependencies and completeness

| Dependency | How it is covered |
|---|---|
| Team-derived access | Edge on the record → Record; the user's membership → User. A change to another member touches neither and correctly does not affect `U` |
| Delegation chains | All shares of a chain belong to one record. Planner cascades (`RemoveTeamMember`, `DisableIdentityBinding`, `UpdateShareScope`, `RevokeShare`) write their edge and binding changes in the same plan, so the derived Record scopes cover them |
| Parent and child records | The predicate binds every record of the target's current chain. Ancestor ownership or unlink changes end the unlock for every descendant release |
| Ancestor unlock used for a descendant | Per-target keying (§6) |
| Share-expiry overlay, document bindings, version boundary | Share-command declaration and plan members (§5.3) |
| Registry lifecycle, archived forms | Form scope; abandonment → Record |
| Concealed and Required policies | Explicit revocation sweep on change (OD-UNL-3) |
| Future features (nested teams, new relations, new plan members) | Architecture tests 1–3 fail the build until mapped; at runtime, Organization |

**Completeness argument** [design]. Suppose an unlock stays valid while `U`'s access to the released content changed. Then some
command changed an input of the **full Authority decision** for `U` on `T` (§4 table) without advancing a bound scope. Each input is
reached only through:
- a plan member, mapped by test 1;
- a command-kind declaration, checked by test 2;
- a schema relation, mapped by test 3;
- or a non-plan mechanism listed in §7.2.

**This is a design argument, not verified evidence.** The differential test UNL-T3 (§14) checks it experimentally. Its oracle is the
**full Authority decision** (SpiceDB permission, share-expiry overlay, document bindings and version boundary, registry lifecycle, form
archive, record security policy), for every user × record × item × action (read, edit, download, replace). The generators include
flag-only scope updates, expiry extension, cascades, team ownership, chains and unlinks (review S-5).

### 8.2 Concurrency

- Commands serialize on the organization row; ledger rows and the revision commit together.
- **Command against release.** A release at revision `R` against a command committing `R+1`: the release sees either `R` (allowed; the
  next stream re-check sees `R+1`) or `R+1` with the new ledger (refused if a bound scope changed). This is the CONS-23 bound.
- **Command against issue.** `R_i` is read under the lock of the phase that writes the unlock, with an open gate. A command that
  commits later has a higher revision and is detected. A command that committed before is included in `R_i`. That is safe because the
  unlock grants nothing (G-1).
- **Two commands on one scope** are ordered by the organization lock, and the upsert only increases.
- **Multiple instances:** every instance reads the same rows under the same rules; no cache is added. Mixed versions: §5.5.
- **Ordering** uses revisions only; the clock is used for expiry.

### 8.3 In-progress downloads when authorization is revoked

The mechanism is unchanged. The business stream re-checks every 1–5 s before each slice, with a verified read that re-applies the full
decision and the unlock predicate. A revocation in a bound scope ends the stream within one interval. Bytes already sent cannot be
recalled. The proposal **removes** terminations caused by unrelated commands; it does not change the termination path.

### 8.4 Access-gate closure during streams (L-3, package SU-3)

Every command closes the organization gate until projection catches up. The gate also closes while the archive receipt is awaited and
when stream-head receipt verification fails (`OrganizationGate.cs:34-43`). A re-check that meets a closed gate aborts the stream.
Scoped unlocks do not change this.

**Abort probability of a download** from gate closure alone, `1 − (1 − p)^n` with `p = 1 − e^(−λd)` per re-check [model]:

| Users (moderate) | Closure `d` | 2 min at 5 s (n = 24) | 2 min at 1 s (n = 120) | 2 GB at 2 MB/s, 5 s (n = 200) | 2 GB at 2 MB/s, 1 s (n = 1 000) |
|---|---|---|---|---|---|
| 500 | 62 ms (median, notify) | 2.6 % | 12 % | 19 % | 66 % |
| 500 | 250 ms (polling) | 10 % | 41 % | 58 % | 99 % |
| 500 | 1 s (tail with archive wait; assumption) | 34 % | 88 % | 97 % | ~100 % |
| 5 000 | 62 ms | 23 % | 73 % | 88 % | ~100 % |
| 50 000 | 62 ms | 92 % | ~100 % | ~100 % | ~100 % |

Each import batch is one closure, so a 100 000-record import is 4 000 closures. A 2 GB download at 2 MB/s takes about 17 minutes, longer than the default 15-minute unlock, so it also ends at unlock expiry whatever the scope rule; Protected downloads of that size need the 30-minute lifetime or faster links (review R-9).

**SU-3 (recommended, OD-UNL-5).** A stream re-check that meets `AwaitingProjection` or `AwaitingArchive` sends no bytes and retries
until the gate opens, up to a bound taken from the **measured p99** closure including archive waits (UNL-B4; initial proposal 2 s). It
then fails closed. A receipt-verification failure still aborts immediately. No byte is released while the gate is closed, so G-5 and
G-8 hold. This is independent of the unlock design and could be decided separately.

### 8.5 Stale projections, caches and replayed evidence

- The ledger, floor and state are read only by the Authority, in its own transaction. Business-side revisions, ZedTokens and caches are
  never inputs (G-6).
- No cache of unlock validity exists. If one is ever added, its key must include the authorization revision, the floor, the tracked
  revision and the activation.
- Unlocks are server-side rows identified by the live session; a client cannot present or replay unlock evidence. A replayed verify is
  a new attempt under the existing throttle.
- A stale projection is refused by the gate before the predicate runs.

### 8.6 Backup restoration and recovery: external recovery generation (revision 6, C-252)

**Revision 6 replaces the audit-stream restore probe (`UnlockRestoreGuard`) of revisions 3–5.** The owner did not accept the residual
of revision 5 (OD-UNL-13) and asked for a simpler mechanism with an equal or stronger guarantee. The probe is proposed for withdrawal
(OD-UNL-14); the reasons are in §8.6.3 and in its review (§12.4).

#### 8.6.1 Required outcome, and two different problems

**Required outcome (owner, C-252):** no unlock issued before a restoration of Authority state becomes usable again after it.

Two problems have to be kept apart:

| | **Enforcement of a controlled recovery** | **Detection of an unexpected rollback** |
|---|---|---|
| What happens | Operators restore AuthorityDb (or the whole stack) through the recovery procedure | AuthorityDb goes back in time without the procedure: an operator restores a backup outside the runbook, a stale replica is promoted, or a table is restored |
| What is possible | A **guarantee**: the procedure itself makes every earlier unlock and session invalid, whatever the backup contains | Only **best effort**. A rollback can be detected only by comparing with something external that saw a later state. An event that never left AuthorityDb before the failure can never be detected by any mechanism |
| Revision 5 | Not covered as such. The probe only narrowed the scoped rule | The probe, with a residual for unarchived revocations |
| Revision 6 | **External recovery generation** (§8.6.4): structural guarantee | Only the existing authorization-stream gate. No adequate detector of near-head restores is available, so scoped invalidation is deferred (§8.6.5, OD-UNL-17) |

The design therefore moves the guarantee from detection to enforcement.

#### 8.6.2 Facts [code]

- No replay of the authorization stream into AuthorityDb exists. `PlatformJournal.ReplayAsync` (`PlatformJournal.cs:234-326`)
  replays only the platform stream. **Every AuthorityDb restore today is a raw restore.**
- **No recovery epoch exists in code.** A repository search for a recovery epoch, fencing token or recovery coordinator finds nothing.
  G14 (`trust_authority/COORDINATED_DISASTER_RECOVERY.md`) **requires** one:
  - §1 item 3: "No old unlock sessions, refresh/session cookies, download grants or previously cached Allow results survive cutover";
  - §4 "Anti-split-brain": an "independently durable monotonic `recovery_epoch` / fencing token", outside the database;
  - §6 step 2: "invalidate active PIN unlocks"; step 10: the Authority records "a trusted new recovery epoch".
  - `CLAUDE.md` §4R item 5 says the same.
- **What G14 has delivered:** G14-R2 (C-156, Development/Testing), controlled recovery of a **stopped audit stream**:
  - signed recovery records approved by two distinct approvers (ES256 JWS), held **outside AuthorityDb** in two independent stores
    (the archive and the W2-S checkpoint store), with the approvers' public keys pinned in protected deployment configuration;
  - stop generations and archive-instance pinning.

  Recovery epochs (SR-PB-3), quarantine lifting, checkpoint re-establishment, archive succession and authorization-stream replay are
  **not** delivered (`G14_R2_IMPLEMENTATION_RECORD.md`, "Not done").
- Unlock revocations, rotations and recovery completions are recorded only on the audit stream (`RecordChallengeService.cs:276,287,312`);
  session revocation is not journaled, either at logout (`SessionService.cs:134-158`) or at sign-in replacement (`:67`).
- The existing gate refuses protected access when the database's authorization head is **behind** the archived authorization stream
  (`OrganizationGate.cs:40-44`).

#### 8.6.3 Options compared

| Option | Guarantee | Assessment |
|---|---|---|
| **R5. Audit-stream successor probe** (revisions 3–5) | Detection only, and only for revocations already archived | Proposed for withdrawal (OD-UNL-14; confirmed by its review, §12.4). Each of three successive checks found a defect in it (R-1, V-1/V-2, W-1 Blocking), because its verdict depends on archive delivery-state semantics. It cannot see a revocation that was not archived before the failure (inherent). It does not enforce anything after a controlled recovery. It couples unlock validity to archive reads. More checks would add compensating rules, which the owner asked to avoid |
| **E1. Epoch stored in AuthorityDb only** | None | A restore brings the old epoch back with the old unlocks. Rejected, as the owner anticipated |
| **E2. External recovery generation, enforced (recommended)** | **Guarantee for every controlled recovery** | A monotonic generation held outside AuthorityDb, in signed two-approver records in the two G14-R2 stores. Every unlock and session carries the generation it was issued under. The Authority serves protected content only while its database generation equals the verified external generation. A recovery publishes a new generation **before** the restored Authority starts. Every restored unlock then carries an old generation and is invalid **by construction**, even if the backup contains revoked-then-restored rows, and even if a revocation was never archived. This is the G14 §4 epoch, scoped to what unlocks and sessions need |
| **E3. Mandatory recovery cutover only** (sweep, no generation) | Guarantee only if the procedure is followed and the sweep is complete | Subsumed by E2: the cutover is the step that adopts the new generation, and the generation makes a forgotten cutover fail closed |
| **E4. Revoke on every Authority start** | Ends unlocks on restarts and deployments too | Rejected: frequent unrelated re-challenges, and no protection against a stale instance that does not restart |
| **E5. Journal unlock revocations on the authorization stream** (OD-UNL-13 alternative) | Detection of archived revocations through the existing gate | Rejected: more revisions and gate closures (§8.4), and still blind to unarchived events |
| **D1. Database incarnation check** (detection of uncontrolled restores) | Would detect only some restores | **Withdrawn after review** (X-M6): blind to snapshots and logical restores, unreliable timelines, and a two-approver cutover after every HA failover (§8.6.5) |

#### 8.6.4 Recommended architecture: external recovery generation (package RF-1, a G14 subset)

This is the corrected design after the revision 6 reviews (§12.4: X-B1, X-B2, X-M1 to X-M5, X-m2 and X-m9 from the revision 6 review; U-M4 and U-M5 from the probe review).

**External state** (outside AuthorityDb, in the two G14-R2 stores):

1. **Recovery generation records** (`AuthorityRecoveryGeneration`, create-only):
   - contents: generation `n`, the digest of record `n − 1`, deployment identity, reason, recovery operation id, created time;
   - signed by two distinct approvers with the existing G14-R2 verifier and pinned keys;
   - written to both stores. Generation 1 is created at provisioning, or by the RF-1 migration for an existing deployment;
   - the approvals are G14-R2 offline signatures with pinned keys, not session-based approvals, because every session is refused
     until the cutover (review N6);
   - **publication is idempotent** (review N1): the tool reads both stores first; if a valid record of this deployment for that generation
     exists in either, a retry copies its exact signed bytes to the other store. Store keys are namespaced by deployment, so a
     planted foreign record cannot occupy the slot. A second, different record for the same generation is never signed.
2. **Database adoption records** (`AuthorityRecoveryAdoption`, create-only, **at most one per generation**):
   - contents: generation `n`, the target database server identity, and a fresh random **adoption nonce**;
   - written by the adoption step below, in the form of G14-R2's single execution record (SRT-25). Like publication, a retry copies
     the existing record's exact bytes; it never writes a different nonce.

**Computing the external generation `G_ext`** (corrects X-B1):
- `G_ext` is the **highest valid generation found in either store**. One copy is enough to raise it, and nothing lowers it.
- Records are valid only if their signatures verify, they name this deployment's identity, and together they form one **contiguous
  chain** from generation 1, each naming its predecessor's digest.
- Contiguity is evaluated over the **union of both stores**: a record missing from one store but present in the other is not a gap
  (review N7).
- A record naming another deployment is ignored and raises an alert. It does not close the deployment (review N1).
- A gap or a fork (two different records for one generation; idempotent publication prevents it on retry, but not between two
  concurrent operators) fails closed
  (`RECOVERY_GENERATION_INVALID`).
- **Fork resolution** is deterministic. A two-approver record `n + 1` that names one branch's digest selects that branch, so `G_ext`
  stays monotone and no deletion is needed in create-only stores (review N1). The losing record stays in its store and is marked
  superseded in the recovery record, so the one-copy alert for the chosen branch is acknowledged, not repeated.
- Both stores must be readable. If either is unreadable, `G_ext` is unverified.
- A record present in only one store raises an alert and is repaired by copying. It is never ignored.
- An approver key retired from signing keeps verifying historical generation records (X-m2). Retiring it can therefore never lower
  `G_ext`.

**AuthorityDb state:**
- **Deployment row:** `highest_seen_recovery_generation` (monotone, trigger-protected) and `recovery_adoption_nonce`.
- **Per organization** (`organization_authorization_states`): `accepted_recovery_generation`.
- **`issued_recovery_generation`** (NOT NULL) on `record_access_unlocks`, on authenticated sessions, and on BL-DOCSEC-01 document
  unlocks when they exist.
- The migration backfills generation 1 for existing rows and records the initial adoption.

**Rules.**

1. **Serving condition** (corrects X-M2: it covers every operation, not only protected decisions). Every session-authenticated operation
   and every Authority write of an organization is refused unless all of the following hold. The operations covered include releases,
   stream re-checks, verify, search, export, security commands, content commits, session creation and validation, unlock issue and
   approvals. Exceptions: the recovery operator plane, and workers that confer no access and release no content (archive delivery,
   receipt verification, and projection rebuild), which must run so that the heads can reach their archives (review N2). The list
   is closed, and these workers never append organization stream entries before the cutover.
   Operator-plane authentication and the approvals for adoption and cutover are offline G14-R2 signatures; they do not depend on
   sessions bound to a generation.
   - The instance holds a `G_ext` verified within the lease. Proposed lease: re-verify every 30 s, fail closed
     (`RECOVERY_GENERATION_UNVERIFIED`) after 2 minutes without a verified read. The lease is measured on a clock that advances during
     suspension (boot time), and the instance re-verifies before serving after any gap longer than the interval (X-m9). At start the
     instance is closed until the first verified read.
   - **Deployment row:**
     - `highest_seen = G_ext`;
     - `recovery_adoption_nonce` equals the nonce of the adoption record for `G_ext`.

     Otherwise the instance refuses with:
     - `RECOVERY_CUTOVER_REQUIRED` if `highest_seen` is lower;
     - `RECOVERY_GENERATION_ROLLBACK` and a security event if it is higher (an external record was removed);
     - `RECOVERY_DATABASE_NOT_ADOPTED` if the nonce differs (corrects X-M3).
   - **The organization's `accepted_recovery_generation = G_ext`.** Otherwise `RECOVERY_CUTOVER_REQUIRED` for that organization only.
   - Generation, nonce and acceptance are read in the same database snapshot as the unlock and session rows, never from a cache (X-m9).
2. **Validity.** A session or unlock is valid only if `issued_recovery_generation = G_ext`. This applies to today's exact-equality rule
   as well (§6, corrected for X-B2). A restored session therefore cannot act before the cutover; X-M2's scenario (a restored stolen
   session granting itself a share) is refused.
3. **Publish.** The recovery procedure publishes generation `G + 1` (two approvers) **before** any restored Authority instance starts.
   Before that, it fences: route revocation and rotation of the AuthorityDb runtime credentials (G14 §6 step 2). Fencing also excludes
   any instance running a binary older than RF-1, which would not check the generation (X-m9). From that moment every instance and every
   database still at `G` refuses everything.
4. **Adopt** (deployment-wide, once per generation). `AdoptRecoveryGeneration` runs on the recovery operator plane with step-up and two
   distinct approvals (§4R item 6). It:
   - verifies that the connected database server is the one the record will name (review N4);
   - creates the adoption record for `G + 1` with a fresh nonce and that server's identity. Create-only: if a record already exists
     for `G + 1`, a new adoption is refused. A second database therefore cannot also be adopted (split brain, X-M3). A retry is
     accepted only with the same operation id, nonce and target;
   - then, in AuthorityDb, sets `highest_seen = G + 1` and the nonce by compare-and-set on `highest_seen < G + 1`. A retry that
     finds `highest_seen = G + 1` with the same nonce and operation id is treated as already done.

   If the adopted database is lost after adoption, `G + 1` cannot be adopted again: the procedure publishes `G + 2`. The nonce is a
   correlation token, not proof of identity. A copy of the adopted database carries it, so copies are fenced by credentials and
   listed in §8.6.7.

   No organization reopens at this step.
5. **Cut over** (per organization, corrects X-M1). `CompleteRecoveryGenerationCutover` runs on the operator plane, approved as a batch
   for the organizations listed. For each organization it requires:
   - the organization's **authorization, audit and content stream heads each equal their archived heads**. A database behind any
     archive would fork that stream at its next append (the V-2/W-3 lesson), so such an organization stays closed until G14 replay
     exists;
   - the organization is not quarantined.

   In one transaction per organization it:
   - revokes every live access-conferring row of the organization, reason `RECOVERY_GENERATION_CUTOVER`, using the same set as
     `OffboardingRevocation` (`OffboardingAccess.cs:15`: sessions, unlocks, export authorizations, governance grants, import
     authorizations, purge proposals), plus document unlocks once they exist (corrects X-M5). The treatment of a bound offboarding export
     is decided in OD-UNL-23;
   - sets `accepted_recovery_generation = G + 1`;
   - appends one audit entry. This is safe because the audit head equals its archive.

   Organizations that fail a precondition are reported and stay closed. A recovery is therefore **completed per organization**, and one
   lagging or quarantined organization does not block the others.

   **Practical effect until G14 replay exists** (review N3):
   - Audit entries are appended on every unlock success or failure and every challenge change (`RecordChallengeService.cs:378,414,444`),
     so a backup older than the archive heads leaves almost every active organization behind its audit or content archive.
   - Only a restore to the latest point in time, with the archive workers running, reopens active organizations.
   - RF-1 therefore delivers the guarantee, but in practice it reopens few active organizations until replay exists.
   - Importing archived audit entries as evidence only would remove the audit-head blocker. It is left to the G14 workstream, not
     added here.
6. **New organizations.** An organization created after adoption sets `accepted_recovery_generation = G_ext` in its creating
   transaction, under the deployment-row check, so it needs no cutover (review N5).
7. **Caches.** Every cached decision, Pass or projection freshness value is keyed by the generation. In-process caches of fenced
   instances disappear with the instance.
8. **Replay.** Replay (G14) never creates session, unlock or authorization rows. It runs before the cutover.
9. **Scoped invalidation** (if ever activated) applies only inside one generation. Its other preconditions are in §8.6.5.

**Why this meets the owner's outcome for controlled recovery:**
- Every session and unlock that existed before the failure carries an older generation, so it is invalid by construction. That holds
  whatever the backup contains, whether or not any revocation was archived, and even if the cutover sweep missed a row.
- The other access-conferring rows are ended by the cutover sweep, which covers every live row of each kind.
- Nothing can be used before the cutover, because the serving condition refuses every session operation.

**Scenarios.**

| Scenario | Result |
|---|---|
| Full infrastructure restoration through the procedure | Fence, publish `G + 1`, adopt, cut over per organization; all earlier sessions and unlocks invalid; other rows revoked |
| AuthorityDb restored behind any archived stream of an organization | That organization stays closed (`RECOVERY_CUTOVER_REQUIRED`) until G14 replay; others can reopen. **The 4-hour RTO is not met for that organization until replay exists** |
| AuthorityDb restored at the archived heads, unlock revocations lost (archived or not) | All earlier unlocks and sessions invalid (rule 2) |
| Stale instance still connected to an old database | Its database says `G` (or has no adoption nonce for `G_ext`); it refuses everything within the lease. Fencing is the primary control |
| Adoption attempted against two databases | The adoption record is create-only; the second is refused. A database never written by the adoption step refuses everything (nonce). A copy of the adopted database is stopped by fencing only (§8.6.7) |
| Two recovery operators publishing `G + 1`, or a publication retried after a crash | Idempotent publication copies the existing record; a fork that arises anyway fails closed until a two-approver record `G + 2` selects one branch |
| Generation record deleted from one store, or the recovery tool crashes between the two writes | The other copy still raises `G_ext`; an alert fires and the copy is repaired (corrects X-B1) |
| Generation record deleted from both stores | `highest_seen > G_ext`: `RECOVERY_GENERATION_ROLLBACK`, fail closed |
| AuthorityDb and both stores rolled back together | Outside the Level 2 threat model (independent administrative planes). Ledger anchoring of generation records (WP-8) adds detection |
| Store unreadable | Within the lease, operation continues; beyond it, **every organization** is closed. Adoption and cutover are impossible |
| Archival failure at the time of the disaster | Irrelevant to sessions and unlocks (rule 2). The archive workers keep running (rule 1 exception); the organization's cutover waits until its archive matches (rule 5) |
| Key infrastructure restored (Managed HSM, Vault, PKCS#11) | Treated as a recovery: publish a new generation. Document PIN verifiers follow BL-DOCSEC-01 §5.9 |
| Restore of single Authority tables outside the procedure | Not detected (§8.6.7) |
| Private cloud and on-premises | The two stores must be independently administered and create-only (object lock or an equivalent immutable store); approver keys offline or in hardware tokens, public keys pinned. No cloud-specific service is required; ledger anchoring is optional outside Azure |

**Production dependency** (corrects X-M4):
- G14-R2's two stores are today only configuration-separated (R-SR-3).
- The journal-verification store is not composed in production until WP-8 (OD-R2-1).
- Approver keys are synthetic and typically held by one person (R-SR-5).
- Therefore **RF-1 is a Development/Testing control until WP-8**: immutable, independently administered stores, ledger anchoring and
  production approver keys. In production without WP-8 it would either always fail closed or rest on stores that one administrator
  controls.
- RF-1 also adds a **new deployment-wide availability coupling**. Every operation of every organization depends on both stores being
  readable at least once every 2 minutes. Archive outages today close only organizations with pending receipts (OD-UNL-22).

#### 8.6.5 Uncontrolled rollback: detection is not achievable here, so scoped invalidation is deferred

**Already in place:** when a restored database is **behind** the archived authorization stream, the gate stays closed. After RF-1 the
cutover also requires the audit and content heads to equal their archives.

**Not covered:** an uncontrolled restore (no new generation published) whose heads equal the archives but which lost unarchived
revocations, rotations or logouts. Examples are a near-head restore, a promoted asynchronous replica, a storage snapshot and a table
restore.

**D1 (database incarnation check) is withdrawn as a candidate.** The review (X-M6) showed it does not detect what it would need to:
- storage, volume and VM snapshots, and a base backup started without `recovery.signal`, go through crash recovery only, which keeps
  the system identifier and timeline;
- a logical restore into the existing cluster (`pg_restore --clean`, or drop and recreate) keeps both values;
- timeline ids can repeat when restoring in isolation, and `pg_control_checkpoint()` lags after a fast promotion;
- every legitimate HA failover changes the timeline, so each one would need a two-approver cutover with all users signed out. That
  conflicts with the PB-09 availability target.

**The only class of mechanism that could work:**
- an external, **synchronously written** high-water mark of every unlock-ending event (a store write per revocation, rotation, logout
  and policy sweep before acknowledgement);
- anti-rollback for the ledger rows, bound to the anchored journal.

That is the kind of compensating mechanism the owner asked not to add. The probe review reached the same conclusion independently
(U-B2, U-B3).

**Recommendation (OD-UNL-17):**
- **Do not activate scoped invalidation** (option (c)). The organization-wide rule stays (OD-UNL-15).
- SU-1, SU-2, SU-4b and SU-R remain designed but are **deferred**, with no implementation date.
- They become relevant again only if the owner later commissions the synchronous revocation high-water mark as part of G14 durability
  work.
- Under the scoped rule, deleting or rolling back a ledger row would also revive unlocks that a scope change had ended (U-B3). Any
  future activation must therefore also bind ledger rows to the anchored journal.

**The same residual exists today, without scoped invalidation** (pre-existing, recorded for decision OD-UNL-25):

| After an uncontrolled near-head restore, these come back | Bound under today's rule |
|---|---|
| Unlocks revoked after the backup | The next security command in the organization, or expiry (5, 15 or 30 minutes; legacy rows clamped to 60) |
| Sessions revoked after the backup (logout, sign-in replacement; neither is journaled, `SessionService.cs:67,153`) | Session expiry |
| A challenge passphrase rotated or disabled after the backup, with attempt counters and lockouts (U-M4) | Until the owner rotates again: the old passphrase can mint new unlocks |

Even in a **controlled** recovery, rotations committed but not archived before the failure are lost. RF-1 ends every unlock and session,
but it does not bring back a newer passphrase that never reached the archive.

#### 8.6.6 G14 dependency

| Question | Answer |
|---|---|
| Does G14 already provide the guarantee? | **In its normative design, yes** (§1 item 3, §4, §6 steps 2 and 10; `CLAUDE.md` §4R item 5). **In code, no**: only G14-R2 (audit-stream recovery) exists |
| Does G14 need an additional work package? | Yes. RF-1 is a narrow subset of G14 implementation step B ("trusted recovery control plane and fencing epochs"): the generation chain, the adoption record, the serving condition, the generation binding of sessions and unlocks, and the per-organization cutover. It reuses the G14-R2 verifier and stores. It excludes replay, checkpoints, SpiceDB rebuild and key recovery. **Production use also needs WP-8** |
| Can a minimal recovery foundation be delivered independently? | Yes, for Development/Testing: RF-1 fails closed for every case it does not handle. It weakens nothing and is useful without BL-SEC-UNLOCK-01, because it closes the controlled-recovery residual of today's rule. It is proposed to the G14 workstream; this assignment does not modify that workstream |
| Can SU-1 proceed before G14? | Technically yes; it changes no decision. Not authorized (OD-UNL-10), and now deferred with the rest of the scoped rule (§8.6.5) |
| Can SU-2 be implemented inactive before G14? | Technically yes, because activation defaults to off. **Not recommended**: its activation condition cannot be met, and dormant security code drifts |
| Must activation wait? | Activation needs RF-1 in production (with WP-8) **and** an approved mechanism for uncontrolled restores (§8.6.5), which does not exist. Until then: no activation |

#### 8.6.7 Limitations that remain

- **Uncontrolled near-head restores** (including table restores by a privileged identity, snapshots and promoted asynchronous
  replicas) revive revoked unlocks, sessions and rotated passphrases within the bounds of §8.6.5. Defences:
  - G08 privilege isolation;
  - pgAudit on privileged identities;
  - restore rights held only by the recovery identity;
  - the organization-wide rule.
- **Controlled recovery behind any archive** stays closed for that organization until G14 replay exists (RTO not met for it).
- **Unarchived rotations** are lost even in a controlled recovery (§8.6.5).
- **Simultaneous rollback** of AuthorityDb and both independent stores is outside the Level 2 threat model.
- **A stale, unfenced instance** can serve for at most the lease (2 minutes).
- **A copy of the adopted database** carries its nonce; only fencing stops it (review N4).
- **Few active organizations reopen** after a restore older than the archive heads until G14 replay exists (review N3).
- **Store unavailability** beyond the lease closes every organization.
- **Production** depends on WP-8 (§8.6.4).
- **Bytes already transmitted** cannot be recalled.

### 8.7 Fail-closed behaviour

| Condition | Result |
|---|---|
| Authority unavailable | No release; streams stop with `AUTHORITY_UNAVAILABLE` (unchanged) |
| Gate closed (projection, archive, receipt) | No release; with SU-3, streams pause up to the bound and then fail closed |
| Deployment or organization generation ≠ verified external generation | No session operation or write (`RECOVERY_CUTOVER_REQUIRED`) until adoption and the organization's cutover (RF-1) |
| Adoption nonce differs from the adoption record | No session operation or write (`RECOVERY_DATABASE_NOT_ADOPTED`) |
| External generation not verifiable within the lease, or chain invalid | No session operation or write (`RECOVERY_GENERATION_UNVERIFIED`, `RECOVERY_GENERATION_INVALID`) |
| External generation lower than the highest seen | No session operation or write (`RECOVERY_GENERATION_ROLLBACK`), security event |
| Unlock or session from an earlier generation | Invalid |
| Ledger row missing *(scoped rule, deferred)* | Read as 0. Safe only for rows never written; a deleted or rolled-back row is not detected (U-B3, §8.6.5) |
| Revision or tracked revision moves during the read | Retry once, then deny |
| Tracking gap | Exact equality (today's rule) |
| Activation absent | Exact equality |
| Unknown kind, member or relation | Organization scope |
| Scope set above the bound | Organization scope |
| Chain deeper than 16 or indeterminate | Locked (unchanged) |

## 9. Scalability assessment

### 9.1 Model [model]

No production usage data exists. All figures below are planning calculations.

**Arrival assumptions.**
- Security commands follow a Poisson process over an 8-hour day.
- Command rates are **light** 0.2 and **moderate** 1 per user per day, as in BL-DOCSEC-01 §5.12.

**Survival.**
- Survival is e^(−λd), where λ is the rate of ending events for the unlock and d its lifetime.
- Under the scoped rule, λ is the sum of four rates:
  - organization-scope events;
  - form-scope events on the forms of the released chain;
  - record-scope events on every record whose releases the user makes under the unlock (the **workspace**: the target, its chain and
    the descendants browsed);
  - user-scope events.

### 9.2 Comparison at the original central assumptions [model]

**Assumptions:**
- an actively worked record receives 1 (light) or 4 (moderate) record-scope events a day;
- a user receives 0.05 or 0.2 user-scope events a day;
- the workspace has 2 records.

**Variants:**
- **Pessimistic:** organization scope is 2 % and form scope 1 % of **all** commands, all on one form, so both grow with users.
- **Fixed:** about 5 organization-scope events a day per organization; form scope is 1 % of commands spread over max(5, users/100)
  forms.

Survival of a 15-minute unlock / 2-minute download / 30-second download:

| Users | Commands/min (light / moderate) | Current, light | Current, moderate | Scoped pessimistic, light | Scoped pessimistic, moderate | Scoped fixed, light | Scoped fixed, moderate |
|---|---|---|---|---|---|---|---|
| 100 | 0.04 / 0.21 | 54 / 92 / 98 % | 4 / 66 / 90 % | 92 / 99 / 99.7 % | 71 / 95 / 99 % | 80 / 97 / 99 % | 66 / 95 / 99 % |
| 500 | 0.21 / 1.04 | 4 / 66 / 90 % | ~0 / 12 / 59 % | 85 / 98 / 99.5 % | 48 / 91 / 98 % | 80 / 97 / 99 % | 64 / 94 / 98.5 % |
| 1 000 | 0.42 / 2.1 | 0.2 / 44 / 81 % | ~0 / 2 / 35 % | 78 / 97 / 99 % | 30 / 85 / 96 % | 80 / 97 / 99 % | 64 / 94 / 98.5 % |
| 5 000 | 2.1 / 10.4 | ~0 / 2 / 35 % | ~0 / ~0 / 0.5 % | 37 / 88 / 97 % | 0.7 / 52 / 85 % | 80 / 97 / 99 % | 64 / 94 / 98.5 % |
| 10 000 | 4.2 / 20.8 | ~0 / ~0 / 13 % | ~0 | 14 / 77 / 94 % | ~0 / 28 / 73 % | 80 / 97 / 99 % | 64 / 94 / 98.5 % |
| 50 000 | 21 / 104 | ~0 | ~0 | ~0 / 28 / 73 % | ~0 / 0.2 / 21 % | 80 / 97 / 99 % | 64 / 94 / 98.5 % |

These download figures exclude gate-closure aborts (§8.4).

### 9.3 Sensitivity at 500 users, moderate collaboration [model]

Survival of a 15-minute unlock. Here k = workspace records whose record scopes bind; rec = record-scope events per workspace record per
day; org = organization-scope events per day. The form share is the fraction of all commands that hit a form of the workspace.

| k | rec | org 5/day, form 0.5 % | org 20/day, form 2 % | org 50/day, form 0.5 % |
|---|---|---|---|---|
| 1 | 1 | 76 % | 38 % | 19 % |
| 1 | 4 | 69 % | 34 % | 17 % |
| 1 | 8 | 61 % | 30 % | 15 % |
| 3 | 4 | 54 % | 27 % | 13 % |
| 3 | 8 | 37 % | 18 % | 9 % |
| 10 | 1 | 58 % | 28 % | 14 % |
| 10 | 4 | 23 % | 11 % | 6 % |
| 10 | 8 | 6 % | 3 % | 2 % |

**Reading:**
- Survival under the scoped rule depends on two things: how often organization- and form-wide security events occur, and how much
  sharing activity surrounds the records the user is working on. It does **not** depend directly on organization size.
- The organization-scope rate is the dominant lever. Rolling deployments with old writers (§5.5), cascades above 256 subjects,
  offboarding and policy changes all count towards it.
- A broad workspace, for example browsing many children of one unlocked record, multiplies the record-scope rate.
- The honest range at the PB-09 maximum is **2 %–76 %**, with a central case of about 50–65 %. Today it is about 0 % (moderate) or 4 %
  (light). The residual is the cost of §4C.5 itself: legitimate changes to the content the user is releasing.

### 9.4 Costs

| Item | Estimate | Basis |
|---|---|---|
| Ledger writes per command | 0–3 typically; ≤ 256 bounded | §5.3 [design] |
| Added command latency and lock hold | One batched upsert in a transaction that already holds the organization lock; expected below 1 ms, larger for cascades | To measure (UNL-B1); Verify also takes this lock |
| Added release latency | One batched indexed read per request, only for chains with a candidate unlock | To measure (UNL-B2) |
| Ledger size | About 100 600 rows (about 25 MB) per organization at the envelope | [model] |
| Unlock table | About 250 000 rows a day at 25 organizations × 500 users × 20 verifies [model]; bounded only by a purge (SU-4) | L-5 |
| Journal | One derivation version and one 32-byte digest per body (OD-UNL-4) | [design] |
| Argon2id load (64 MiB per verify) | **Falls**: fewer re-challenges | [model] |
| Gate closure | Unchanged (organization-wide projection ordering) | [measured] 62 ms median notify, 250 ms polling (C-149/C-150) |

### 9.5 Envelope

- The approved PB-09 envelope is 500 registered users per organization, so figures above 500 are planning information only.
- The scoped rule makes larger organizations feasible **for unlock survival**, but gate closure (§8.4) still limits them, and they need
  a PB-09 decision with benchmark evidence (OD-UNL-9).
- Above about 1 command per second, the measured gate-closure envelope (C-150 F-150-4) is exceeded regardless of this design.

### 9.6 Multiple instances and private cloud

- All ledger state is in AuthorityDb under the existing organization lock; no instance-local cache or coordination is added for it.
  RF-1 adds one per-instance item: the lease on the verified external generation (§8.6.4), which is not a decision cache.
- Rolling deployments are safe by §5.5, at the operational cost described there.
- Only PostgreSQL features already used by the Authority are needed: tables, unique constraints, `ON CONFLICT`, triggers and row locks.
  No cloud-specific service is introduced, so the design runs in a private cloud or on-premises. RF-1 needs two independently
  administered create-only stores there (§8.6.4).
- Gate-closure timings depend on each deployment's archive and receipt stores and must be measured per deployment (UNL-B4).

## 10. C15 compatibility and migration

**Data and rule compatibility:**
- No unlock data changes. `record_access_unlocks` keeps every column, and `unlock_authorization_revision` becomes `R_i`.
- Old-valid implies new-valid literally, through the exact-equality disjunct. The new rule never ends an unlock that the old rule keeps,
  except through the floor commands, which end all unlocks by design.

**Three-step rollout:**
All three steps are **deferred** (§8.6.5) and not authorized (OD-UNL-10).
1. Migration adds the ledger table and the state columns (backfilled), plus grants and privilege-inventory coverage. No behaviour
   changes.
2. Deploy SU-1: commands maintain the ledger and the tracked revision. Validation still uses exact equality.
3. Only if the owner later commissions an approved uncontrolled-restore mechanism with ledger anti-rollback, RF-1 is in production and
   every instance runs SU-2, run the `ActivateScopedUnlockInvalidation` command. It ends all existing unlocks once (at most
   60 minutes of unlocks); users re-enter their passphrase once.

**Rollback and tests:**
- Returning to the old predicate is always safe because it is stricter. Re-activation is a new activation command.
- **C15 tests:** `RecordChallengeTests.RotationDisableRevocationSessionLossRevisionChangeAndExpiryEndTheUnlock`
  (`tests/authority/AuthorizationAuthority.Tests/RecordChallengeTests.cs:310`) currently asserts that any revision change ends the
  unlock. It is split into "a bound-scope change ends it" and "an unrelated change does not".
- Stage B C15 classes remain valid. They run only with release authorization (C-131).

**Coordination:**
- **BL-DOCSEC-01:** see the correction below.
- **G08:** the ledger and the new columns need explicit runtime grants. The unlock purge needs a separate maintenance privilege
  (OD-UNL-12, approved).

**Coordination with BL-DOCSEC-01 (revision 6 correction, C-252).** Revision 5 said "DS-1 should start after SU-2". That was wrong
and is withdrawn. The C-252 assignment states that a previous owner instruction authorized DS-1 independently. No decision-log entry for that
authorization was found on any branch; recording it is requested in OD-UNL-20 (review X-m5). Analysis against BL-DOCSEC-01 §15.1 (PR #128, read-only):

| BL-DOCSEC-01 component | Package | Depends on SU-1 | Depends on SU-2 | Depends on G14 / RF-1 | Safe against the organization-wide rule |
|---|---|---|---|---|---|
| Intent and registration tables; `RegisterDocumentIntent`, `BindDocumentIntentContent`, `AbandonDocumentIntent`; Authority-allocated ids | DS-1 | No | No | No | Yes (no unlock involved) |
| Commit rules (intent, level, verdict), level in the verified projection | DS-1 | No | No | No | Yes |
| `AuthorizeDocumentContentRelease` on download, stream re-check and export | DS-1 | No | No | No | Yes. For Protected it calls the unlock check, which fails closed until DS-2a; no Protected document can exist before DS-2a |
| Organization document security policy, field settings, effective settings | DS-1 | No | No | No | Yes |
| Two-phase cut-over, legacy-attachment set, journal bodies | DS-1 | No | No | Production recovery only (G14 replay) | Yes |
| PIN rules, verifier, `K_pin`, throttling, owner commands, export withholding | DS-2a | No | No | **Production:** G14 replay for anti-rollback of per-user blocks and of `DocumentProtectionEstablished` (BL-DOCSEC-01 §5.8; review X-m5). Key recovery is BL-DOCSEC-01 §5.9 | Yes |
| **Document unlocks and their validity predicate (§5.10)** | DS-2a | No | No (only adopting the scoped predicate does) | Binding `issued_recovery_generation` once RF-1 exists; until then the runbook revokes all unlocks | **Yes**: §5.10 already binds the organization revision exactly as C15 does |

**Conclusions:**
- **DS-1 is fully independent** of SU-1, SU-2 and RF-1. It needs no split.
- **DS-2a can be built against the organization-wide rule**, with one requirement: document-unlock validity must be implemented through
  the **same validity component** as C15 record unlocks (one predicate, parameterized by the document revisions), and must store the
  issue revision (`R_i`). Then adopting the scoped predicate later (OD-UNL-8) changes one component, and RF-1 adds the generation to
  both unlock kinds at once.
- Only **adopting the scoped predicate for document unlocks** depends on SU-2 and its activation.
- This is a requirement on the BL-DOCSEC-01 workstream, to be carried into PR #128 by its own later revision (A-3). PR #128 is not
  modified here.


## 11. Governance amendments required

These are exact proposed texts. **None is applied** by this proposal, and `CLAUDE.md` is not modified. The owner approved scoped
invalidation **in principle**, subject to final governance wording and security review (OD-UNL-1, C-252). The texts below are that final
wording, for approval. They keep the organization-wide rule as the default and permit scoped invalidation only under stated conditions,
so approving them changes no current behaviour.

### 11.1 Record security policy gap (L-4): no governance change needed

- `CLAUDE.md` §4C.5 **already** requires that unlock state "is invalidated on … record policy changes". The code does not do it
  (`RecordSecurityPolicyService.cs:136` advances its own `PolicyRevision` and ends no unlocks).
- This is a **defect against existing governance**, not a gap in the governance. It is independent of scoped invalidation and exists
  under today's organization-wide rule.
- **Recommendation:** correct it independently, as package **SU-P** (§13), which the owner has approved in substance (OD-UNL-3).
  - In the policy transaction, revoke **every live unlock of the organization**, whatever the scope of the policy change, with reason
    `RECORD_POLICY_CHANGED`, as challenge rotation does.
  - A form-scoped revocation would miss ancestor unlocks of other forms that release descendants of the form (review X-m3), and such
    changes are rare.
  - Record it in the C19 register as a C15 defect until fixed.

### 11.2 A-1: complete replacement text for `CLAUDE.md` §4C.5

Only the third paragraph changes. The first two paragraphs are reproduced unchanged for context.

**Current §4C.5, third paragraph (sentence to be replaced in bold):**

> Authorization algorithm for protected action: verify authenticated user/tenant -> discover/read/edit/download permission -> effective
> field/attachment policy -> active challenge policy -> verify an unexpired, session-bound unlock (or validate secret and create one) ->
> KMS/decryption if needed -> audited release. **Unlock state is **not** a bearer token granting extra ACL rights and is invalidated on
> ownership/ACL/team membership changes, logout, record policy changes, secret rotation and relevant session revocation.** Use very
> short configurable lifetimes with upper bounds; `no-store` on protected responses. A recovered or transferred record retains
> mandatory policy; administrative ownership transfer must NOT bypass challenge or silently disable it. Define a dual-control,
> time-limited, heavily audited break-glass recovery protocol for inaccessible secrets; no general SystemAdministrator shortcut to
> plaintext.

**Proposed §4C.5 (complete section):**

> ### 4C.5 Owner-configured record access challenge (PIN/passphrase)
>
> The form Designer can configure a **minimum** record security rule (`challengePolicy`: `Optional` or `Required`); tenant policy may
> mandate challenge regardless of form design. The record Owner or eligible owning-team member may enable a challenge even where
> optional, rotate its secret, and select among permitted unlock lifetimes, but **cannot disable or weaken a mandatory challenge**.
> Owners/team owners must pass the challenge themselves for protected data; membership and Owner role do not bypass it. Owner may share
> the challenge secret through an out-of-band trusted mechanism; do not implement insecure in-app plaintext disclosure. A short
> numerical PIN may be offered only with strong rate limits and security warning; prefer a strong passphrase or organization MFA
> step-up for high-sensitivity forms.
>
> *(second paragraph, `RecordAccessChallenges` / `RecordAccessUnlocks` / Argon2id / rate limiting: unchanged)*
>
> Authorization algorithm for protected action: verify authenticated user/tenant -> discover/read/edit/download permission -> effective
> field/attachment policy -> active challenge policy -> verify an unexpired, session-bound unlock (or validate secret and create one) ->
> KMS/decryption if needed -> audited release. Unlock state is **not** a bearer token granting extra ACL rights. It is invalidated on
> logout, secret rotation, challenge change, relevant session revocation and record security policy change; on every recovery of
> Authority state performed through the recovery procedure of Section 4R (an unlock or session issued under an earlier recovery
> epoch is never valid, Section 4R item 5); and, **by default, on every accepted security command of the organization (every
> advance of its authorization revision), each of which invalidates every unlock of the organization.** An organization may instead
> be switched, by a journaled and step-up-authorized activation command, to **scoped invalidation**. Under scoped invalidation, every
> unlock of the organization is still invalidated on any organization-level security change; [every unlock of a record of the form,
> or every unlock of the organization — wording depends on OD-UNL-2] on any form-level security change; and the unlocks of a user on
> [any role or identity-binding change of that user — wording depends on OD-UNL-6]. Any other security command invalidates only the
> unlocks for which the unlocking user's access to the released content, or to a record in that content's parent chain, can be
> affected by the command. Scoped invalidation
> may be activated only while all of the following hold: (a) every security command derives the scopes it affects from every part of
> its plan, and any unclassified command, plan member or relation invalidates every unlock of the organization; (b) that derivation
> has passed the differential test against the full Authority decision; (c) the recovery epoch of Section 4R item 5 is in force
> in production; and (d) an approved mechanism detects and refuses the use of Authority state restored outside the recovery
> procedure, including restores at or near the latest archived state, replica promotions, storage snapshots and single-table
> restores, and protects the scope revisions against rollback. [No such mechanism is approved; until one is, condition (d) is unmet
> and scoped invalidation cannot be activated — OD-UNL-17.] Ending all unlocks is a journaled, revision-advancing command. Under
> scoped invalidation, an unlock of a record also covers related child records registered under it after the unlock was issued, only
> when that registration changes no other direct or indirect authorization relationship. Use very short configurable
> lifetimes with upper bounds; `no-store` on protected responses. A recovered or transferred record retains mandatory policy;
> administrative ownership transfer must NOT bypass challenge or silently disable it. Define a dual-control, time-limited, heavily
> audited break-glass recovery protocol for inaccessible secrets; no general SystemAdministrator shortcut to plaintext.
>
> *(fourth paragraph, "Discovery modes": unchanged)*

**What changes, in plain terms:**
- The organization-wide rule is written down explicitly as the default, in the form the code already implements: every accepted
  security command ends every unlock (review X-M7: naming only some command kinds would have weakened it).
- Record security policy changes are named precisely ("record security policy change").
- Recovery through the procedure is added as an explicit invalidation trigger, tied to §4R item 5.
- Scoped invalidation is permitted only under conditions (a)–(d). Condition (d) states what would be required and records that it is
  currently unmet.
- The child-record exception applies only under scoped invalidation, and carries the owner's condition of OD-UNL-11.

### 11.3 A-2: complete replacement text for `CLAUDE.md` §4T item 5

**Current:**

> 5. **Step-up assurance.** For Restricted/high-impact operations require fresh per-user FIDO2/phishing-resistant provider-verified
> authentication as permitted by tenant policy. `amr=mfa` alone is insufficient. Preserve Owner PIN/passphrase as optional
> **additional** challenge, never a substitute for authorization or mandatory passkey assurance; don't silently remove existing
> mandatory form protections. Bind unlock to actor, session, scope, record and accepted authorization epoch/revision, with immediate
> revocation.

**Proposed:**

> 5. **Step-up assurance.** For Restricted/high-impact operations require fresh per-user FIDO2/phishing-resistant provider-verified
> authentication as permitted by tenant policy. `amr=mfa` alone is insufficient. Preserve Owner PIN/passphrase as optional
> **additional** challenge, never a substitute for authorization or mandatory passkey assurance; don't silently remove existing
> mandatory form protections. Bind unlock to actor, session, scope, record, the recovery epoch of Section 4R item 5, and the
> accepted authorization revision: the organization's revision, or, where scoped invalidation is in force under Section 4C.5, the
> accepted revision of each security scope the released content depends on; with immediate revocation.

### 11.4 Optional consistency edit to `CLAUDE.md` §4R item 5

Not required. Item 5 already requires an independent monotonic recovery epoch and says "After recovery invalidate old sessions, record
PIN unlocks, …". A-1 and A-2 therefore use the term **recovery epoch**; RF-1's recovery generation is its implementation (review N8).
For BL-DOCSEC-01, item 5 could read "record and document PIN unlocks"; that can be done with the BL-DOCSEC-01 amendments instead.

### 11.5 Other records (unchanged in substance from revision 5)

- **A-3 BL-DOCSEC-01** (PR #128, by a later revision, not in this assignment): §5.10 keeps the organization revision binding and
  replaces `unlock_recovery_epoch` with `issued_recovery_generation` from RF-1; OD-DS-14 points to this item. §5.12's statement that
  DS-1 depends on this item is not made there; it was made here in revision 5 and is corrected (§10).
- **A-4 Recovery runbook** (`trust_authority/DISASTER_RECOVERY_OPERATOR_RUNBOOK.md`):
  - "fence old instances and rotate the AuthorityDb runtime credentials";
  - "publish recovery generation `G+1` before starting any restored Authority instance";
  - "run `AdoptRecoveryGeneration` once, then `CompleteRecoveryGenerationCutover` for each organization whose authorization, audit
    and content heads equal their archives; the others stay closed until replay";
  - "every user signs in again";
  - keep "revoke all unlocks" until RF-1 exists.
- **A-5 C19 register:**
  - C15-D-08 becomes "design proposed, BL-SEC-UNLOCK-01 (C-252); scoped invalidation deferred; RF-1 proposed";
  - add the L-4 record-policy defect (until SU-P);
  - add L-5 unlock-row growth (until the SU-4a purge);
  - add the pre-existing uncontrolled-restore residual (OD-UNL-25).
- **A-6 Test registers:** UNL-T1 to UNL-T12 and RF-T1 to RF-T15 to the security acceptance register; UNL-B1 to UNL-B8 to the PB-09
  benchmark matrix.
- **A-7 Decision log:** C-252 (revision 5 and this revision 6), and a later decision for the owner's determinations in §15.

## 12. AI review findings and resolutions

**Reviews performed:**
- Two AI reviewer agents, each with fresh context and with access to the code: security (S-1 to S-10) and scalability and operations
  (P-1 to P-14). Then one targeted AI re-review of revision 2 (R-1 onwards, below).
- **Not** an independent third-party assessment.
- Reports are in the investigation scratchpad. Their substance is recorded here.

| Id | Severity | Finding | Resolution in revision 2 |
|---|---|---|---|
| S-1 | Blocking | Edge-only derivation missed flag-only document binding changes and share expiry extension (revoke-then-regrant without an edge) | Derivation from every `CommandPlan` member; unconditional Record declaration for every share kind; architecture test over plan members (§5.3); UNL-T3 generators |
| S-2 | Blocking | `floor := current revision` left unlocks issued at that revision alive (emergency, activation, recovery) | Floor commands are revision-advancing, journaled, set the floor to their own revision and revoke explicitly (§5.4) |
| P-1 | Blocking | Scoped rule lost the implicit post-restore protection of exact equality | Replay sets a gate-closing cutover flag and never maintains the tracked revision; cutover is a floor command; runbook step kept (§8.6) |
| S-3 | Material | Floor and ledger not journaled; restore brings back an old floor | Floor commands journaled; ledger is derivable (digest in body); raw-restore dependency on runbook stated (§8.6) |
| S-4, P-2 | Material | Validity keyed per challenged record; per-target evaluation would wrongly release or block re-unlock | Keyed per (challenge, target) on every path; `UnlockTargetAsync` per target (§6); UNL-T4 |
| S-5 | Material | Completeness and differential test covered SpiceDB only | Oracle is the full Authority decision; inputs table (§4); generators extended (§8.1) |
| S-7 | Material | §4T.5 not amended; A-1 inconsistent with OD-UNL-6; document and expiry changes not named | A-2 added; A-1 bracketed on OD-UNL-6; names added (§11) |
| P-3 | Material | Registration of a child ended the parent's unlock for it; matrix said "none" | Registration writes no ledger row, with safety argument (§5.3, OD-UNL-11); workspace breadth modelled (§9.3) |
| P-4 | Material | Central result rested on unexamined assumptions | Sensitivity table; survival stated as a range (§1, §9.3) |
| P-5 | Material | Gate-closure abort understated (median only, archive waits, 1 s interval, 2 GB) | Extended table; SU-3 recommended with a p99-sized bound (§8.4) |
| P-6 | Material | Release cost more than one read (form lookup, batch walks) | One batched statement for chains with candidate unlocks; coordination with C15-D-11 (§6) |
| P-7 | Material | Write path harder than stated (static applier, share metadata lookup, monotone upsert, lock hold) | Planner computes scopes; store-port upsert SQL; lock hold measured (§5.2, UNL-B1) |
| P-8 | Material | Rolling deployments and stale writers; activation per instance | Persisted activation; floor-advance metric and alert; deployment events counted in the organization rate (§5.5, §9.3) |
| P-9 | Material | Purge not permitted by G08 grants; ledger grants missing | Separate maintenance privilege (OD-UNL-12); grants and inventory tests (§5.1, §10) |
| P-11 | Material | Benchmarks only replayed the model's assumptions | UNL-B extended to batch paths, 2 GB streams, mixed load, lock hold, deployments, Azure staging, production counters (§14) |
| P-12 | Material | Estimates optimistic | Revised (§13) |
| S-6 | Minor | Ledger read must follow the state read used by the gate | Specified (§6) |
| S-8 | Minor | Items have no `parent_record` edges; `projection_cursor` unmapped | Item mapping via share metadata; cursor declared None (§5.3) |
| S-9 | Minor | `R_i` could be an unprojected revision | Issue phase re-checks the gate (§6) |
| S-10 | Minor | Column default cannot be the current revision | Backfill and explicit initialization; NULL tracked = gap (§5.1) |
| P-10 | Minor | Scope list in the journal costly and partly redundant | Derivation version + digest (§5.2, OD-UNL-4) |
| P-13 | Minor | Row size; closure timings not portable | 250 bytes; per-deployment measurement (§9.4, §9.6) |
| P-14 | Minor | Summary omitted the pessimistic case | Range in §1 |

### 12.1 Targeted re-review of revision 2

The re-review confirmed these as resolved:
- S-1, S-2, S-4/P-2, S-5, S-7;
- P-3 to P-6, P-8, P-9, P-11.

It reported P-1, S-3, P-7 and P-12 as partly resolved, and raised:

| Id | Severity | Finding | Resolution in revision 3 |
|---|---|---|---|
| R-1 | Blocking | No authorization-stream replay exists, so every AuthorityDb restore is raw. A restore at the archived head would let revoked unlocks survive unrelated commands until expiry, which is weaker than today | `UnlockRestoreGuard`: audit-stream successor detection disables the scoped rule (today's rule applies) and sets the cutover flag (mechanism corrected in revisions 4 and 5); residual for unarchived revocations stated (OD-UNL-13, OD-UNL-14); UNL-T7 asserts "no more permissive than today" (§8.6) |
| R-2 | Material | Cutover behind the archive would fork the journal; organization selection and operator route undefined | Equal-heads precondition; per-organization selection; operator route with step-up and two approvals (§5.4, §8.6) |
| R-3 | Material | Eight services call `ApplyPlan` without the planner | Derivation inside `ApplyPlan`; context-less plan becomes Organization; architecture test 4; declarations for those kinds (§5.2, §5.3) |
| R-7 | Material | Making record-policy changes revision-advancing conflicts with the service design | Explicit revocation sweep in the policy transaction, as Rotate does (§7.2, OD-UNL-3) |
| R-4 | Minor | Registration exception contradicted the edge rule | Exception limited to resources registered in the same plan; A-1 states children covered (§5.3, §11) |
| R-5 | Minor | Floor-setting and gap texts inconsistent | Texts corrected (§5.1, §7.2) |
| R-6 | Minor | New NOT NULL columns without defaults break older binaries | Default 0 (§5.1; the boolean column of revision 5 was removed in revision 6) |
| R-8 | Minor | Declarations missing for empty plans; abandonment scope; plan members missing from the table | Added (§5.3, §7.1) |
| R-9 | Minor | A 2 GB download outlives a 15-minute unlock | Stated (§8.4) |
| P-12 residual | — | Estimates still about 10–20 % optimistic | Raised (§13) |

### 12.2 Second check of the material corrections

The second AI check confirmed that R-1, R-2, R-3 and R-7 are resolved and found no new Blocking finding. It raised:

| Id | Severity | Finding | Resolution in revision 4 |
|---|---|---|---|
| V-1 | Material | The guard required a Verified audit head, so ordinary archive lag after every audit append would switch the scoped rule off; cost and outage behaviour unspecified | Pass = no successor evidence (`NotDelivered` passes); classification of results; evaluated only when exact equality fails; 5-second Pass cache; `Unavailable` = today's rule plus a metric (§8.6, §6) |
| V-2 | Material | After a restore the database's audit stream forks (`ArchiveMismatch`), so the flag was never set and the equal-heads cutover became impossible | `ArchiveMismatch` counts as a detected restore; forked audit stream needs G14/D+ audit recovery before cutover; selection by the journal verifier; UNL-T7 (e) (§8.6) |
| V-3 | Minor | Session revocation is not journaled, so a restore whose only later event was a logout is undetectable | SU-2 journals revocation of unlock-holding sessions on the audit stream; residual updated; UNL-T7 (g) |

### 12.3 Third check (W-1 to W-4)

A third AI check of the revision 4 corrections found:

| Id | Severity | Finding | Resolution in revision 5 |
|---|---|---|---|
| W-1 | Blocking | `VerifyStreamHeadAsync` returns `NotDelivered` for a Pending head before probing successors, so a restored database with a Pending audit head passed the guard; an outage also appeared as `NotDelivered` | Dedicated successor probe that ignores delivery state (§8.6 item 1); UNL-T7 (h) |
| W-2 | Material | Many receipt codes unclassified | Only a complete clean probe passes; every other code is today's rule; stop-marker non-restore case stated |
| W-3 | Material | Forked appends are Pending (not `ArchiveMismatch`) and lead to organization quarantine on delivery | Text and UNL-T7 (e) corrected |
| W-4 | Minor | Pass cache across an in-place restore | Bound stated (5 s, equal to `CurrentStateMaxAge`); only probe Passes cached |

**Superseded by revision 6.** The revision 5 probe was re-reviewed (§12.4, `U-` findings). The review concluded that it cannot give
the owner's guarantee, and its withdrawal is proposed (OD-UNL-14).

### 12.4 Revision 6 reviews (C-252)

Two fresh, read-only AI reviewer agents checked the claims against the code. They are **not** an independent third-party assessment.
- **Probe review** (findings prefixed `U-`): the revision 5 `UnlockRestoreGuard` at `02199e97`, with §5.1, §5.4, §6, §7.2 and §12.3.
  Verdict: **the probe cannot provide the owner's guarantee, even with reasonable fixes**. Blocking 3, Material 5, Minor 3.
- **Revision 6 review** (findings prefixed `X-`): RF-1, D1, the G14 table, the governance texts, the DS-1 analysis, §13 and §15.
  Verdict: enforcement is the right direction for controlled recovery, once the defects are fixed; uncontrolled rollback cannot be
  covered adequately, so **deferral** of scoped invalidation is recommended. Blocking 2, Material 7, Minor 9.

**Probe review:**

| Id | Severity | Finding | Resolution |
|---|---|---|---|
| U-B1 | Blocking | On "restore suspected" or any indeterminate result the design fell back to exact equality, which accepts restored unlocks issued at the current revision (also true of today's code) | Probe withdrawn (OD-UNL-14). RF-1's generation invalidates them in a controlled recovery (§8.6.4 rule 2); the uncontrolled case is the pre-existing residual of OD-UNL-25 |
| U-B2 | Blocking | Revocations not yet archived are undetectable, and the audit stream can lag without bound because it is not in the gate | Accepted as inherent to any probe; one reason for deferral (§8.6.5) |
| U-B3 | Blocking | Single-table restores (ledger, unlocks, sessions, challenges) do not move the audit head; a deleted or rolled-back ledger row would revive unlocks a scope change had ended | Listed as a limitation (§8.6.7); any future activation must bind ledger rows to the anchored journal (§8.6.5); §8.7 corrected |
| U-M1 | Material | After a restore, a forked audit append meets the W2-S commitment and stops the stream; it is never quarantined, so W-3 and UNL-T7 (e) were wrong | Moot with the probe withdrawn. RF-1's cutover requires the audit head to equal its archive, so no fork arises (§8.6.4 rule 5) |
| U-M2 | Material | Snapshot race could report a restore in normal operation | Moot (probe withdrawn) |
| U-M3 | Material | Store preconditions (immutability, independence, never restored together) unstated, especially for private cloud | Stated for RF-1 (§8.6.4 private cloud row; production dependency on WP-8) |
| U-M4 | Material | A restore brings back a rotated-out passphrase hash and resets attempt counters and lockouts | Recorded in §8.6.5 for uncontrolled restores and for unarchived rotations in controlled recovery; decision OD-UNL-25 |
| U-M5 | Material | Session revocation is an unlock-resurrection path; sign-in replacement (`SessionService.cs:67`) is also unjournaled | RF-1 binds sessions to the generation and its serving condition covers session validation (§8.6.4 rules 1–2); §8.6.2 and §8.6.5 cite both paths |
| U-m1 to U-m3 | Minor | Pass-cache tolerance misstated (1 s by default); stop-marker resolution ignored; delivery state trusted | Moot (probe withdrawn) |

**Revision 6 review:**

| Id | Severity | Finding | Resolution |
|---|---|---|---|
| X-B1 | Blocking | "Highest valid record in both stores" let one store administrator, or a crash between the two writes, lower `G_ext` and revive sessions | `G_ext` is the highest valid generation in **either** store, in a contiguous signed chain; both stores must be readable; a missing copy is alerted and repaired (§8.6.4) |
| X-B2 | Blocking | Predicate precedence: the exact-revision disjunct bypassed user, session, expiry, challenge and generation checks | Predicate rewritten; the disjunct governs the revision clause only (§6) |
| X-M1 | Material | Deployment-wide cutover deadlocked on any lagging or quarantined organization, and ignored audit and content stream forks | Deployment-wide adoption plus **per-organization** cutover requiring all three stream heads to equal their archives; lagging organizations stay closed and the RTO impact is stated (§8.6.4 rules 4–5) |
| X-M2 | Material | The serving condition covered only protected decisions, so a restored session could make changes that survive the cutover | Serving condition covers every session-authenticated operation and every Authority write, except the recovery operator plane; sessions must carry `G_ext` (§8.6.4 rules 1–2) |
| X-M3 | Material | Two databases could both be cut over (split brain) | Create-only adoption record with a fresh nonce, one per generation; serving requires the nonce (§8.6.4 rule 4) |
| X-M4 | Material | RF-1's production dependency understated (configuration-separated stores, WP-8, synthetic keys); new availability coupling not stated | RF-1 is Development/Testing until WP-8; deployment-wide coupling stated; OD-UNL-22 |
| X-M5 | Material | Cutover revoked too little for G14 §1 item 3 | Sweep uses the `OffboardingRevocation` set plus document unlocks; caches keyed by generation; OD-UNL-23 |
| X-M6 | Material | D1's claims about PostgreSQL partly wrong (snapshots, logical restores, timelines; HA failover cost) | D1 withdrawn; OD-UNL-17 recommendation changed to (c) do not activate; scoped invalidation deferred (§8.6.5) |
| X-M7 | Material | A-1 narrowed the default rule to some command kinds | Default restated as "every accepted security command (every advance of the authorization revision)" (§11.2) |
| X-m1 | Minor | A-1: form-level clause contradicted OD-UNL-2; child sentence and recovery clause too broad; condition (d) not literally achievable | All bracketed or restated; condition (d) states the mechanism required (§11.2) |
| X-m2 | Minor | Approver key retirement could lower `G_ext`; extreme generation DoS | Retired keys keep verifying historical records; contiguity rule (§8.6.4) |
| X-m3 | Minor | SU-P scoped to one form misses ancestor unlocks of other forms | SU-P revokes every unlock of the organization (§11.1, §13) |
| X-m4 | Minor | Registration plan also adds an organization edge (`CommandPlanner.cs:866`) | Added to the OD-UNL-11 condition (§5.3) |
| X-m5 | Minor | DS-2a has a production G14 dependency (BL-DOCSEC-01 §5.8); DS-1 authorization stated outside the decision table | §10 table corrected; confirmation moved to OD-UNL-20 |
| X-m6 | Minor | "6 / 10 / 16 h elapsed" does not follow from two lanes | Recomputed (§13) |
| X-m7 | Minor | Missing decisions; over-claims in the header and §1 | OD-UNL-22 to OD-UNL-26 added; header and §1 restated as recommendations |
| X-m8 | Minor | Stale texts (§12.3, §16, R-6), wrong citation (`:444`), no migration for existing deployments | Corrected; migration backfills generation 1 (§8.6.4) |
| X-m9 | Minor | Lease clock across suspension; snapshot read; older binaries | Boot-time clock and re-verification after a gap; same-snapshot reads; fencing excludes pre-RF-1 binaries (§8.6.4) |

**Targeted re-review of the corrections:** a third fresh AI agent re-checked the Blocking and Material corrections.
- **Result:** X-B1, X-B2, X-M1, X-M2, X-M4, X-M5 and X-M7 resolved; U-M4 and U-M5 resolved, or recorded as residuals; X-M3 partly
  resolved.
- **New findings:** 3 Material and 8 Minor (N1–N11):
  - N1: a publication fork after a crash and retry;
  - N2: the serving condition blocked the archive workers;
  - N3: few organizations reopen until G14 replay;
  - N4: the nonce is not proof of identity;
  - N5 to N11: new organizations, offline approvals, contiguity over the union of stores, A-1 terms, §10 deferral, §15 wording,
    editorial.

  All were corrected (references "review N1" to "review N8" in the text; RF-T13 to RF-T15).
- **A fourth narrow AI check of the N1–N8 corrections:** N1–N4 resolved, N5–N8 present, **no new Blocking or Material defect**, and 6
  Minor wording points, all applied:
  - foreign records in slots;
  - adoption retry after the database write;
  - concurrent forks;
  - a closed list of exempt workers;
  - session-independent operator approvals;
  - tests.
- **Conclusion of the reviews:**
  - RF-1, as corrected, gives the owner's guarantee for **controlled** recovery: every earlier session and unlock is invalid by
    construction.
  - It is a Development/Testing control until WP-8, and it reopens few active organizations until G14 replay exists.
  - **Uncontrolled** restores cannot be covered adequately without the compensating mechanism of §8.6.5. Scoped invalidation is
    therefore recommended for **deferral**.

These are AI reviews, not an independent security assessment.


## 13. Implementation packages, dependencies, models and estimates

Estimates are lane-hours for an AI implementation agent, including tests, plus elapsed hours with at most two concurrent lanes (owner
rule). They exclude owner review, hosted CI waits and Stage B release authorization (C-131). **None of these packages is authorized by
this document**; the status column records the owner's C-252 decisions.

| Package | Content | Depends on | Owner status (C-252) | Model / effort | Best / expected / worst (h) |
|---|---|---|---|---|---|
| **SU-P** Record security policy revocation (L-4) | In the record-security-policy transaction, revoke **every live unlock of the organization**, whatever the policy's scope, reason `RECORD_POLICY_CHANGED` (X-m3); audit entry; tests (UNL-T10); C19 register entry. Corrects a defect against existing §4C.5 | — | OD-UNL-3 approved revocation of affected unlocks; revoking every unlock of the organization is a design choice (X-m3), put to the owner with the implementation authorization (OD-UNL-19) | Opus, Medium | 1 / 2 / 3.5 |
| **SU-3** Stream pause during gate closure | As revision 5 (§8.4) | — | **Approved as an independent package, to run in a separate session** (OD-UNL-5) | Sonnet, High | 2 / 3 / 5 |
| **SU-4a** Unlock purge | Narrow Authority maintenance role permitted only to delete unlock rows expired for more than 24 h; batched purge job; privilege-inventory tests (G08, UNL-T11) | — | Role approved (OD-UNL-12); implementation authorization needed (OD-UNL-21) | Sonnet, High (Opus review of the grant) | 1.5 / 2.5 / 4 |
| **RF-1** Recovery generation foundation (G14 subset) | Generation chain and adoption records on the G14-R2 verifier; `G_ext` computation (either store, contiguous chain); lease on a boot-time clock; deployment row and per-organization acceptance; `issued_recovery_generation` on sessions and unlocks with migration; serving condition on every session operation and write; `AdoptRecoveryGeneration` and per-organization `CompleteRecoveryGenerationCutover` (three-head precondition, offboarding-set sweep); runbook text; tests RF-T1 to RF-T15 | G14-R2 (delivered); **WP-8 for production** | **Proposed; needs G14 workstream scheduling and owner authorization** (OD-UNL-16, OD-UNL-22) | Opus, High | 7 / 12 / 20 |
| **SU-1** Ledger write path | As revision 5, without the record-policy sweep | — | **Not authorized** (OD-UNL-10); **deferred** (§8.6.5) | Opus, High | 6 / 10 / 16 |
| **SU-2** Scoped predicate and floor commands | As revision 5, without the probe; predicate as corrected in §6 | SU-1, RF-1 in production, an approved uncontrolled-restore mechanism | **Not authorized; deferred** | Opus, High | 8 / 13 / 22 |
| **SU-4b** Benchmarks and counters | UNL-B1 to UNL-B8; production counters | SU-2 | Deferred | Sonnet, Medium | 2 / 3 / 5 |
| **SU-R** AI review and re-review | Focused security review of SU-1/SU-2 | SU-2 | Deferred | Opus, High | 2 / 3 / 5 |

**Totals.**
- **Independent now** (if authorized): SU-P, SU-3, SU-4a and RF-1, **11.5 / 19.5 / 32.5 lane-hours**. In two lanes, RF-1 (7 / 12 / 20)
  runs in one lane while SU-P, SU-3 and SU-4a run in the other (4.5 / 7.5 / 12.5). Elapsed: about **7 / 12 / 20 h**.
- **Deferred scoped track:** SU-1, SU-2, SU-4b and SU-R, **18 / 29 / 48 lane-hours**, about 16 / 26 / 43 h elapsed on the
  sequential path SU-1 → SU-2 → SU-R, with SU-4b running in the second lane beside SU-R. It also needs a prerequisite that is not designed or estimated here: the synchronous
  revocation high-water mark and ledger anti-rollback (§8.6.5).
- **Everything designed:** **29.5 / 48.5 / 80.5 lane-hours**.
- WP-8, needed for RF-1 in production, belongs to the G14 workstream and is not estimated here.

**Recommended sequence.**
1. **SU-P**: the smallest package, and it closes a defect against existing governance.
2. **SU-3**: approved; separate session.
3. **SU-4a**: the role is approved; it bounds table growth.
4. **RF-1**, scheduled with the G14 workstream (Development/Testing until WP-8). It closes the controlled-recovery residual of today's
   rule.
5. Scoped invalidation stays **deferred** (OD-UNL-17 (c)). It is resumed only by a later owner decision commissioning the mechanism of
   §8.6.5.

BL-DOCSEC-01 does not wait for any of these (§10).

**Models.**
- Opus High wherever a security decision is made (RF-1, SU-1, SU-2, SU-R).
- Opus Medium for SU-P: small, but it is a revocation path.
- Sonnet High for SU-3 and SU-4a, under a precise specification.
- Sonnet Medium for the benchmark harnesses.

About 5.5 of the 19.5 expected independent hours (SU-3, SU-4a) suit Sonnet, and 8.5 of all 48.5.

## 14. Tests and benchmarks required

**Tests (all must pass before activation):**

| Id | Test |
|---|---|
| UNL-T1 | Architecture: every `CommandPlan` property mapped (test 1); every command kind classified (test 2); every schema type and relation mapped (test 3); every `ApplyPlan` caller listed (test 4) |
| UNL-T2 | Unit: derivation for every plan member; flag-only binding change and expiry extension advance Record; > 256 subjects becomes Organization; unknown becomes Organization |
| UNL-T3 | Differential property test on the integration stack with real PostgreSQL and SpiceDB. Random sequences of commands: shares with flag-only and expiry changes, cascades, team ownership and membership, chains, unlink, policies, publications. Oracle: the **full Authority decision** for every user × record × item × action before and after each command. For every changed decision or chain, a bound scope advanced. Any counter-example fails |
| UNL-T4 | Per-target: an ancestor unlock ends for a descendant after a share on the descendant and stays valid for the ancestor; re-verify on the descendant succeeds; covered on `/check`, projection, history, V1 and indexed search, lists and Concealed surfaces |
| UNL-T5 | Concurrency: a command committing during a release; during issue (`R_i` and gate rule); two commands on one scope; retry on a moved revision |
| UNL-T6 | Mixed version: an untracked command forces exact equality; the next tracked command raises the floor; the alert fires |
| UNL-T7 | Recovery with RF-1 (replaces the revision 5 probe tests): (a) raw AuthorityDb restore at the archived heads with unlocks and sessions revoked after the backup, through the procedure: every restored unlock and session invalid; (b) the same with the revocation never archived: still invalid; (c) restore behind any archived stream of an organization: that organization stays closed and its cutover is refused; (d) scoped and exact rules both refuse earlier-generation unlocks; (e) uncontrolled near-head restore: behaviour equals today's rule (residual OD-UNL-25) and `ActivateScopedUnlockInvalidation` is refused |
| UNL-T8 | Floor commands: `EndAllUnlocks` ends an unlock issued at the current revision; activation ends all |
| RF-T1 | Serving condition: a generation mismatch (deployment or organization) refuses every session-authenticated path and write: `/check`, projection, history, Prepare, search, lists, Concealed, export, stream re-check, verify, security commands, content commits, session creation, unlock issue, approvals; the operator plane still works |
| RF-T2 | Adoption: two approvals and step-up; create-only record with nonce; a second adoption for the same generation, against another database, is refused; a database without the nonce refuses everything; retry with the same operation id succeeds |
| RF-T3 | Per-organization cutover: three-head precondition; a lagging or quarantined organization stays closed while others reopen; the sweep revokes sessions, unlocks, export and import authorizations, governance grants, purge proposals and document unlocks; no audit-stream fork after reopening |
| RF-T4 | `G_ext`: a generation record deleted from one store, or a crash between the two writes, still raises `G_ext`, alerts and repairs; records deleted from both give `RECOVERY_GENERATION_ROLLBACK`; a gap, fork or broken chain gives `RECOVERY_GENERATION_INVALID`; one store unreadable means unverified |
| RF-T5 | A restored session issues a security command before the cutover: refused, and nothing persists |
| RF-T6 | Stale instance on an old database, and a suspended instance resumed after the lease: both fail closed before serving |
| RF-T7 | Store outage: operation continues within the lease and closes every organization after it; adoption and cutover impossible |
| RF-T8 | Signatures: one approval, a duplicated approver, an unpinned key or a forged statement are ignored; a retired approver key still verifies historical generation records |
| RF-T9 | Replay never creates session, unlock or authorization rows |
| RF-T10 | Migration: existing rows get generation 1 and the initial adoption; no user is signed out by the migration |
| RF-T11 | Caches keyed by generation: no cached decision survives a generation change |
| RF-T12 | Fencing: a pre-RF-1 binary cannot connect after credential rotation |
| RF-T13 | Publication and adoption retried after a crash between the two store writes: the existing record is copied, no fork arises; a planted record of another deployment is ignored with an alert; a fork caused by two concurrent operators, resolved by a two-approver `n + 1` record, leaves `G_ext` monotone and every earlier session and unlock invalid; an adoption retried after the database write succeeds (review N1) |
| RF-T14 | A database ahead of its archive at recovery: the archive workers run under the serving condition, the heads reach equality, and the cutover then succeeds (review N2) |
| RF-T15 | An organization created after adoption serves without a cutover; adoption against a server other than the record's target is refused (reviews N4, N5) |
| UNL-T9 | Streams: an unrelated command does not stop a download; a bound-scope command stops it within one interval; (SU-3) gate closure pauses with no bytes sent and then fails closed at the bound |
| UNL-T10 | Record security policy change (form or organization level) revokes every unlock of the organization in the same transaction (SU-P, OD-UNL-3) |
| UNL-T11 | Privileges: runtime grants on the ledger; purge only by the maintenance role; inventory tests updated (G08) |
| UNL-T12 | Regression: all existing C15 Authority tests; the focused Stage B C15 classes, with release authorization (C-131) |

**Benchmarks** (PB-09; staging-representative data; every §9 figure stays **[model]** until these run):

| Id | Benchmark |
|---|---|
| UNL-B1 | Command latency p50/p95/p99 and organization-lock hold time, with and without the ledger, for share, team-cascade, import-batch, offboarding-revoke and verify contention |
| UNL-B2 | Release and stream re-check latency with the predicate at chain depth 1, 4 and 16; batch paths (indexed search, lists, history) at page sizes used by the UI |
| UNL-B3 | Unlock survival with a **recorded** command mix from Development/Test and pilot usage, at 100 and 500 simulated users and informationally above, compared with §9 |
| UNL-B4 | Gate closure distribution (p50/p95/p99) including archive-receipt waits, at 0.1, 1 and 2 commands per second; stream abort rate with and without SU-3, including 2 GB downloads at 1 s and 5 s intervals |
| UNL-B5 | Ledger and unlock table growth over a simulated month; purge throughput and lock impact |
| UNL-B6 | Mixed load at 50 requests per second (PB-09) with concurrent commands, verifies and streams |
| UNL-B7 | Floor-advance frequency across rolling deployments and restarts |
| UNL-B8 | Azure staging with the real archive and ledger receipt stores (B4 and B6 repeated) |

**Production counters** (for later PB-09 evidence): unlocks ended by scope kind; floor advances by reason; stream aborts by cause.

## 15. Outstanding owner decisions (complete list)

**Decided at C-252** (recorded, not inferred further):

| Id | Owner decision |
|---|---|
| OD-UNL-1 | Scoped invalidation approved **in principle**, subject to final governance wording (§11) and security review |
| OD-UNL-3 | Approved: record security policy changes revoke affected unlocks (now package SU-P) |
| OD-UNL-5 | SU-3 approved as an independent package, executed in a separate session |
| OD-UNL-10 | **Do not start SU-1 or SU-2** |
| OD-UNL-11 | **Conditionally** approved: adding a child record does not invalidate its parent's unlocks, provided no direct or indirect authorization dependency changes (condition defined in §5.3) |
| OD-UNL-12 | A narrowly scoped maintenance role for purging expired unlocks is approved |
| OD-UNL-13 | The revision 5 recovery residual is **not accepted**. (Document's response, not an owner decision: RF-1 for controlled recovery, OD-UNL-16; uncontrolled restores, OD-UNL-17 and OD-UNL-25) |
| OD-UNL-15 | Approved: keep the organization-wide rule until reliable recovery protection is available |

**Still open.** Each is decided separately; nothing below is assumed approved. Decisions marked *(scoped)* matter only if scoped
invalidation is resumed; they are listed so the set is complete.

| Id | Decision | Options | Advantages / disadvantages | Recommendation |
|---|---|---|---|---|
| OD-UNL-1 (final) | Approve the final wording A-1 and A-2 (§11.2, §11.3) | (a) approve; (b) approve with edits; (c) keep current text | (a) states the organization-wide default explicitly, names record security policy changes and recovery, and conditions scoped invalidation; it changes no behaviour that SU-P and RF-1 would not deliver anyway. (c) leaves §4C.5 ambiguous | (a), after the targeted re-review (§12.4) |
| OD-UNL-2 *(scoped)* | Scope for form-level events | (a) Form scope; (b) Organization scope | (a) keeps unlocks of other forms alive, at the cost of one more ledger key; (b) simpler, and ends all unlocks on any form security change | (a) |
| OD-UNL-4 *(scoped)* | Journal body records the scope derivation version and a digest of the scope set | (a) version + digest; (b) full list; (c) nothing | (a) lets replay verify derivation cheaply; (b) larger bodies; (c) replay cannot check | (a) |
| OD-UNL-6 *(scoped)* | Role and identity-binding changes of a user | (a) end that user's unlocks; (b) end none | (a) is conservative and future-proof; (b) gives marginally better survival | (a) |
| OD-UNL-7 *(scoped)* | Bound above which a command's scope set collapses to Organization | (a) 256; (b) lower; (c) higher | Bounds lock hold time and digest work | (a), revisited after UNL-B1 |
| OD-UNL-8 | Document PIN unlocks (BL-DOCSEC-01) use the same validity component as record unlocks | (a) yes, one shared component; (b) separate rule | (a) one predicate and one test set, and RF-1's generation reaches both at once; (b) duplication | (a), with the organization-wide rule (§10) |
| OD-UNL-9 *(scoped)* | Organizations above 500 users stay outside the PB-09 envelope pending a capacity decision | (a) confirm; (b) open a PB-09 revision now | Gate closure (§8.4) limits large organizations regardless | (a) |
| OD-UNL-14 | Audit-stream restore probe | (a) withdraw; (b) keep as an additional signal | Both reviews found it cannot give the guarantee (§12.4); (b) adds complexity with no guarantee | **(a) withdraw** |
| OD-UNL-16 | Adopt RF-1 (as corrected in §8.6.4) as the recovery mechanism for sessions and unlocks, as a G14 subset | (a) RF-1 now, independently of scoped invalidation; (b) wait for the whole of G14; (c) do nothing | (a) closes the controlled-recovery residual of today's rule, at about 12 h, but until G14 replay exists it reopens few active organizations after a restore older than the archive heads (§8.6.4, review N3); (b) delays it by an unknown time; (c) leaves it | **(a)**, scheduled with the G14 workstream |
| OD-UNL-17 | Uncontrolled restores of AuthorityDb, as a condition for activating scoped invalidation | (a) commission a synchronous external high-water mark of unlock-ending events plus ledger anti-rollback (G14 durability; not designed or estimated); (b) rely on operational controls only; (c) do not activate scoped invalidation | (a) is the only workable detector, but it is the compensating mechanism the owner asked to avoid, with a store write per revocation; (b) reopens the residual the owner rejected; (c) keeps today's scalability limit (§9) | **(c)**. D1 is withdrawn (X-M6) |
| OD-UNL-18 | Lease for re-verifying the external generation | (a) 30 s re-verification, fail closed after 2 min, boot-time clock; (b) shorter; (c) longer | Fencing is the primary control; the lease is the backstop. Shorter means more reads and more outage sensitivity | (a), revisited after measurement |
| OD-UNL-19 | Authorize SU-P (organization-wide revocation on any record security policy change) | (a) authorize now; (b) bundle later | (a) closes a defect against existing §4C.5 in about 2 h; (b) leaves it open | (a) |
| OD-UNL-20 | BL-DOCSEC-01 coordination (§10) | (a) confirm: DS-1 is independent and its earlier authorization is recorded in the decision log; DS-2a uses the shared component with the organization-wide rule; DS-2a's production anti-rollback depends on G14 replay (BL-DOCSEC-01 §5.8); (b) hold DS-2a | The C-252 assignment states that DS-1 was authorized, but no decision-log entry was found; (a) records it. (b) delays Protected documents for no security gain | (a) |
| OD-UNL-21 | Authorize SU-4a (purge) | (a) with SU-3's session; (b) later | Unlock rows grow by about 250 000 a day at the PB-09 envelope | (a) |
| OD-UNL-22 (new) | RF-1's production position | (a) accept RF-1 as Development/Testing until WP-8 and accept the deployment-wide store availability coupling; (b) require WP-8 before RF-1 starts; (c) do not adopt | (a) lets the control and its tests exist now while production waits for independent stores; (b) delays everything to WP-8; (c) see OD-UNL-16 | (a), with WP-8 scheduled in the G14 workstream |
| OD-UNL-23 (new) | Cutover revocation set | (a) the `OffboardingRevocation` set plus document unlocks, keeping an offboarding case's bound export (as offboarding itself does); (b) the same, also revoking that export; (c) sessions and unlocks only | (a) meets G14 §1 item 3 and is consistent with offboarding; (b) forces a new offboarding export after recovery; (c) leaves restored authorizations live (X-M5) | (a) |
| OD-UNL-24 (new) | Product consequence of a controlled recovery | (a) accept: every user of a reopened organization signs in again and re-enters passphrases; in-progress exports and imports need re-authorization; (b) seek a narrower rule | (a) is what G14 §1 item 3 requires; (b) would need trustworthy evidence of which rows were revoked, which is the problem RF-1 avoids. Until G14 replay exists, organizations behind their archives stay closed (RTO not met for them) | (a) |
| OD-UNL-25 (new) | Pre-existing residual under today's rule: an uncontrolled near-head restore revives revoked unlocks (until the next command or expiry), revoked sessions (until expiry) and rotated passphrases; unarchived rotations are lost even in a controlled recovery | (a) accept as a documented residual under operational controls (restore rights only with the recovery identity, pgAudit, G08), tracked in the C19 register and G14; (b) commission the synchronous high-water mark (OD-UNL-17 (a)); (c) move challenge Enable, Rotate, Disable, recovery completion and owner "revoke unlocks" onto the authorization stream, so the gate holds them until archived | (a) no new mechanism; residual remains. (b) closes the most, at the highest cost. (c) uses the existing gate for rare events and closes the passphrase case, but each such event then ends every unlock of the organization and closes the gate briefly; logouts stay uncovered | **(a) now**, with (c) offered to the G14 workstream as the cheapest closure of the passphrase case |
| OD-UNL-26 (new) | Granularity of the recovery generation | (a) one deployment-wide generation chain with per-organization cutover; (b) a generation per organization | (a) one external chain, matching a deployment recovery, and lagging organizations do not block others; (b) more records and approvals, and finer recovery granularity than G14 defines | (a) |

## 16. Investigation record

**Revision 6 (C-252 owner decisions), 2026-12-05.** Estimates given before starting: best 42 min, expected 1 h 12 min, worst
2 h 12 min. Investigation: G14 normative design (`trust_authority/COORDINATED_DISASTER_RECOVERY.md`), G14-R1/R2 records, a repository
search for recovery epochs (none), BL-DOCSEC-01 §5.10 and §15 (PR #128, read-only). Two parallel AI reviews (probe; revision 6), then
a targeted re-review of the corrections (§12.4). Actual time: started 08:13 EST (13:13 UTC), proposal, four AI reviews and corrections completed at about 08:50 EST, roughly **37 minutes**, within the expected estimate.

**Estimates given before starting:** best 2.5 h, expected 4–5 h, worst 8–10 h.

**Actual:** started 2026-12-05 12:29 UTC; proposal, reviews and governance entries completed at about 13:05 UTC, roughly **40 minutes**
of wall-clock time. Commit, push and draft PR followed.

**Isolation:** branch `docs/bl-sec-unlock-01-scoped-unlock-invalidation`, separate worktree, based on `main` `6a1eb88a`. No other
worktree, branch, PR (#128, #131) or running stack was touched.

**Method:**
1. Read-only code survey of the Authority: revision advance, command kinds, permission schema, sessions, streams, recovery, unlock
   storage, multiple instances, projection gate, existing per-scope versions.
2. Reuse of the BL-DOCSEC-01 §5.10/§5.12 analysis.
3. Design and model. Scripts are in the session scratchpad (`model.py`, `sens.py`); all figures are **[model]**.
4. Two parallel AI reviews (security, scalability), a targeted re-review and two narrower checks, with at most two agents at a time
   (owner rule).

**Review totals:** revisions 1–5: 5 Blocking, 21 Material and 15 Minor findings over five passes. Revision 6: 5 Blocking, 12
Material and 12 Minor findings in two reviews (§12.4). All are addressed in the text or recorded as limitations and decisions.

**Not done (out of scope of design authorization):**
- no code, migration, Authority state, deployment or test execution;
- no `CLAUDE.md` change;
- no change to PR #128 or #131;
- no C19 work;
- no benchmark run.
