# BL-SEC-UNLOCK-01 — Scoped security unlock invalidation: design proposal

**Status:** proposed backlog item and design, **not implemented** (owner assignment 2026-12-05, decision C-252). Revision 5, after
one security and one scalability review, a targeted re-review and two further checks of the material corrections (§12). This is design authorization only. This document changes no
application code, Authority state, migration, deployment, `CLAUDE.md`, PR #128 or PR #131.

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
- A restored Authority database is detected by a successor probe of the archived audit stream; until a recovery cutover, today's exact
  rule applies. This restore detection is the most delicate part of the design (§12.3).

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
| L-6 | A restored AuthorityDb contains old unlocks and sessions. Today the exact-equality rule ends them only once a later revision is replayed. Unlock revocations, rotations and logouts after the backup are not journaled | Pre-existing (C15-D-06, C15-D-18). The proposal must not weaken this (G-7) and improves it (§8.6) |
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
| `unlock_recovery_cutover_required` | boolean. Set when a restore is detected (§8.6) and by any future replay path. While set, only the exact-equality rule applies, until the recovery cutover command commits |

Both new NOT NULL columns get database defaults (`DEFAULT 0` for the floor, `DEFAULT false` for the flag), so older binaries that
insert organization rows during a rolling deployment keep working (review R-6). The defaults are safe because, while activation is
unset, today's rule applies. The migration backfills existing rows: floor = current revision, tracked = NULL, activation = NULL. No
column is added to `record_access_unlocks`.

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

Three operations end every unlock. Each is an ordinary security command planned and applied through `ApplyPlan`. Each advances
`AuthorizationRevision` to a new `R_f`, sets the floor to `R_f`, declares Organization, revokes all live unlocks explicitly in the same
transaction, and is journaled on the authorization stream, so replay re-applies it.

| Command | Who | Notes |
|---|---|---|
| `ActivateScopedUnlockInvalidation` | Deployment operator workflow, step-up | Persists `scoped_unlock_activation_revision = R_f`. Every unlock issued before it is ended |
| `EndAllUnlocks` | Security administrator or organization owner, step-up | Emergency action |
| `CompleteUnlockRecoveryCutover` | Operator-plane route, step-up and two distinct approvals (§4R item 6) | Allowed only when the database's authorization and audit heads equal the archived heads; clears `unlock_recovery_cutover_required` (§8.6) |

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
      u_C.organization = request.organization
  and u_C.user = U and u_C.session = S and S is live                            -- unchanged
  and u_C.unlock_revoked_on is null and now < u_C.unlock_expires_on             -- unchanged
  and u_C.challenge_policy_version = challenge(C).challenge_policy_version      -- unchanged
  and ( state.scope_tracked_authorization_revision = state.authorization_revision
        and state.scoped_unlock_activation_revision is not null
        and not state.unlock_recovery_cutover_required
        and UnlockRestoreGuard(organization) passes                              -- audit head verified against the archive (§8.6)
        and u_C.R_i >= state.scoped_unlock_floor_revision
        and for every s in Bound(T, U): last_changed(s) <= u_C.R_i )
      or u_C.R_i = state.authorization_revision                                 -- today's rule, always sufficient
Bound(T, U) := { Organization, User(U) }
             ∪ { Record(r), Form(form(r)) : r ∈ chain(T) }                       -- CURRENT chain, target to root
```

The exact-equality disjunct keeps "old-valid implies new-valid" literally, so the predicate is never stricter than today. The floor
commands also revoke unlocks explicitly, so this disjunct cannot keep alive an unlock that a floor command ended. A missing ledger row
reads as 0 (unchanged since the floor).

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
- No SpiceDB or HSM call is added. The restore guard (§8.6) adds archive receipt reads only when exact equality fails, with a 5-second Pass cache.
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
| `ActivateScopedUnlockInvalidation`, `EndAllUnlocks`, `CompleteUnlockRecoveryCutover` | Organization + floor | All | None | §5.4 |
| Derived set above 256 subjects | Organization | All | None | |
| Unclassified kind, plan member or relation | Organization | All | None | Fail-safe |

### 7.2 Events that do not advance the authorization revision

| Event | Mechanism | Ends | Remain |
|---|---|---|---|
| Challenge Enable, Rotate or Disable on R | `ChallengePolicyVersion` + revocation (unchanged) | Unlocks of R's challenge (and their use for descendants) | Others |
| Owner "revoke unlocks" on R | Revocation (unchanged) | Unlocks of R | Others |
| Lost-passphrase recovery completed | Rotation + revocation (unchanged) | Unlocks of R | Others |
| Logout, sign-in replacement, session expiry, idle timeout | Live session check (unchanged) | Unlocks of the session | Others |
| Restore detected (`UnlockRestoreGuard`: audit head behind the archive) or a future replay path | Exact equality only; `unlock_recovery_cutover_required` set; cutover command when heads equal the archive (§8.6) | Every unlock with `R_i` ≠ current revision; at cutover, all | Unlocks issued at the current revision, until cutover |
| Ledger tracking gap (older writer) | Exact equality during the gap; the next tracking command raises the floor to the last untracked revision (§5.5) | During the gap, every unlock with `R_i` ≠ the current revision; afterwards, every unlock issued before the untracked command | Unlocks issued at the current revision; after the gap, those issued after the untracked command |
| Record security policy change, form F or organization (new, OD-UNL-3) | In the same transaction, explicit revocation of every live unlock of a challenged record of form F (or of the organization), reason `RECORD_POLICY_CHANGED`, as Rotate does (`RecordChallengeService.cs:262,276`). No ledger row: a row at the unchanged revision would not end unlocks issued at that revision (review R-7) | Unlocks of records of F, or all | Others |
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

### 8.6 Backup restoration and recovery (reviews P-1, S-2, S-3, R-1, R-2)

**Facts [code].**
- No replay of the authorization stream into AuthorityDb exists. `PlatformJournal.ReplayAsync` (`PlatformJournal.cs:234-326`) replays
  only the platform stream and touches organization state only for offboarding. D+ recovery writes archive objects, not AuthorityDb
  state. There is no G14 replay yet. **Every AuthorityDb restore is therefore a raw restore.**
- A restored AuthorityDb contains old unlocks, old sessions, an old floor and old ledger rows.
- Unlock revocations, rotations, owner "revoke unlocks" and recovery completions are recorded only on the **audit** stream
  (`RecordChallengeService.cs:287,312,444`), so a restore taken before them brings the unlocks back.
- When the backup is **behind** the archived authorization stream, the existing successor-evidence check keeps the gate closed
  (`OrganizationGate.cs:40-44`).
- When the backup is **at** the archived authorization head, the gate opens. Today, restored unlocks then end at the next command of
  any kind. Under a scoped rule without further measures they would survive unrelated commands until they expire (≤ 60 minutes). That
  would be weaker than today (review R-1), so the design adds restore detection.

**Design.**
1. **Restore detection for unlocks (`UnlockRestoreGuard`).** The scoped disjunct of §6 is used only while a dedicated
   **successor probe** of the organization's audit stream finds nothing. The existing `VerifyStreamHeadAsync` cannot be reused as is: it
   returns `NotDelivered` for any head that is not yet Anchored **before** reading any store (`TrustedJournalReceipts.cs:116-118`), so it
   never probes for successors of a Pending head (review W-1). Given the database's audit head `H`, the probe ignores delivery state and
   checks, against the archive and the W2-S checkpoint store:
   - no archived object and no W2-S commitment at `H + 1`;
   - no stop marker above the newest Anchored entry;
   - for every Pending revision between the newest Anchored entry and `H`, the archived object is either absent or byte-equal to the row.

   It never probes at newest-Anchored + 1, because the normal gap between archive append and the Anchored update
   (`ArchiveProcessor.cs:239-240`) would trigger it falsely. Classification (reviews V-1, W-2):
   - **Pass:** the probe ran completely and found nothing. Only this result enables the scoped disjunct.
   - **Restore suspected:** a successor, a stop marker, or a Pending row whose archived bytes differ. The validator applies exact
     equality only, and the next command or the background journal verifier sets `unlock_recovery_cutover_required`. A stop marker can
     also arise without a restore (a D+ refusal); the flag then stays set until recovery, which is safe.
   - **Anything else:** any store failure, any receipt code other than these, or an incomplete probe. This includes `ArchiveAbsent`,
     `RowDigest`, `NotComposed`, `InstanceUnpinned`, `InstanceMismatch`, `Commitment*`, `EvidenceWithdrawn`, `ContradictionLimit` and
     `Unavailable`. The validator applies exact equality only (today's rule) and sets no flag; a metric records the code.
   - **Cost.** The probe runs only when the exact-equality check fails and a scoped candidate unlock exists.
     - A Pass is cached for at most 5 s, keyed by organization and audit head (revision and digest). Only probe Passes are cached.
     - The cache is **not** assumed to be cleared by a restart: an in-place restore to an earlier head with identical bytes can reuse a
       Pass for up to 5 s. This equals the gate's existing `CurrentStateMaxAge` tolerance (review W-4).
     - Each probe costs a few archive and checkpoint reads (about nine, per review V-1); UNL-B2 measures it.
   - **Scope of effect.** The probe narrows **unlocks only**. It does not add the audit stream to the access gate, so C7 OD-8 and
     availability are unchanged.
   - **Coverage.**
     - Unlock issue and revocation, challenge changes and recovery completion are audit-stream entries
       (`RecordChallengeService.cs:287,291,312,444`).
     - Session revocation is not journaled today (`SessionService.cs:134-158`). SU-2 adds an audit-stream entry whenever a session
       holding at least one live unlock is revoked, so that a restore whose only later event was such a logout is also detectable
       (review V-3).
2. **While the cutover flag is set**, the scoped disjunct is disabled and the exact-equality rule applies. The flag is also set by any
   future G14 replay path before it applies anything. Replay paths never update `scope_tracked_authorization_revision` (§5.5).
3. **Cutover** is the floor command `CompleteUnlockRecoveryCutover` (§5.4). It revokes every live unlock, sets the floor to its own
   revision and clears the flag. It is allowed only when the database's authorization and audit stream heads **equal** the archived
   heads (review R-2). Otherwise:
   - if the authorization head is behind the archive, the gate is already closed and writing a revision would fork the journal; the
     organization stays closed until G14 recovery;
   - if the restored database has appended new audit entries at revisions the archive already holds, they are Pending. The probe
     reports a byte mismatch, so the scoped rule is off. When the archive processor later tries to deliver them, the existing
     `ArchiveConflictException` **quarantines the organization** (`ArchiveProcessor.cs:249-253`), closing the gate. The audit stream
     then needs G14/D+ recovery before cutover (reviews V-2, W-3).
   - The cutover runs through an operator-plane route with step-up and two distinct approvals (§4R item 6). Organizations are selected by
     the journal verifier comparing each stream with the archive, not by the per-request guard.
4. **Runbook** (A-4): "revoke all unlocks" stays mandatory, and the cutover is added.

**Residual, stated honestly.** An unlock revocation (or, with SU-2, an unlock-holding session revocation) committed in AuthorityDb but
**not yet archived** when the failure occurred is lost from both the database and the archive, so no check can see it. Today such an unlock ends at the next command. Under this design it
survives until its expiry, unless a bound scope changes or the runbook's mandatory "revoke all unlocks" step is performed. The window is
bounded by the audit archive lag (normally seconds) and by the unlock lifetime. If the owner does not accept this residual, the
alternative is to journal unlock revocations on the authorization stream (OD-UNL-13).

A restored session that was revoked after the backup is live again under today's rule as well. That is a pre-existing session-recovery
issue (G14), not an unlock issue. A restored SpiceDB or BusinessDb holds no unlock state; the gate refuses until projection is rebuilt.

### 8.7 Fail-closed behaviour

| Condition | Result |
|---|---|
| Authority unavailable | No release; streams stop with `AUTHORITY_UNAVAILABLE` (unchanged) |
| Gate closed (projection, archive, receipt) | No release; with SU-3, streams pause up to the bound and then fail closed |
| Restore detected or cutover required | Exact equality only (today's rule) |
| Audit archive unreachable (`Unavailable`) | Exact equality only; no flag; metric |
| Ledger row missing | Read as 0; safe because of the floor |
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

- All state is in AuthorityDb under the existing organization lock; no instance-local cache or coordination is added.
- Rolling deployments are safe by §5.5, at the operational cost described there.
- Only PostgreSQL features already used by the Authority are needed: tables, unique constraints, `ON CONFLICT`, triggers and row locks.
  No cloud-specific service is introduced, so the design runs in a private cloud or on-premises.
- Gate-closure timings depend on each deployment's archive and receipt stores and must be measured per deployment (UNL-B4).

## 10. C15 compatibility and migration

**Data and rule compatibility:**
- No unlock data changes. `record_access_unlocks` keeps every column, and `unlock_authorization_revision` becomes `R_i`.
- Old-valid implies new-valid literally, through the exact-equality disjunct. The new rule never ends an unlock that the old rule keeps,
  except through the floor commands, which end all unlocks by design.

**Three-step rollout:**
1. Migration adds the ledger table and the state columns (backfilled), plus grants and privilege-inventory coverage. No behaviour
   changes.
2. Deploy SU-1: commands maintain the ledger and the tracked revision. Validation still uses exact equality.
3. Once every instance runs SU-2, run the `ActivateScopedUnlockInvalidation` command. It ends all existing unlocks once (at most
   60 minutes of unlocks); users re-enter their passphrase once.

**Rollback and tests:**
- Returning to the old predicate is always safe because it is stricter. Re-activation is a new activation command.
- **C15 tests:** `RecordChallengeTests.RotationDisableRevocationSessionLossRevisionChangeAndExpiryEndTheUnlock`
  (`tests/authority/AuthorizationAuthority.Tests/RecordChallengeTests.cs:310`) currently asserts that any revision change ends the
  unlock. It is split into "a bound-scope change ends it" and "an unrelated change does not".
- Stage B C15 classes remain valid. They run only with release authorization (C-131).

**Coordination:**
- **BL-DOCSEC-01:** document PIN unlocks adopt the same predicate, adding the document revisions of BL-DOCSEC-01 §5.10, with the bound
  set taken from the document's parent record chain. DS-1 should start after SU-2. PR #128 is not modified by this proposal (A-3).
- **G08:** the ledger and the new columns need explicit runtime grants. The unlock purge needs a separate maintenance privilege
  (OD-UNL-12).

## 11. Governance amendments required

These are exact proposed texts. **None is applied** by this proposal.

**A-1 `CLAUDE.md` §4C.5.** Replace "Unlock state is **not** a bearer token granting extra ACL rights and is invalidated on
ownership/ACL/team membership changes, logout, record policy changes, secret rotation and relevant session revocation." with:

> Unlock state is **not** a bearer token granting extra ACL rights. It is invalidated on every ownership, sharing (including document
> permission, version-boundary and expiry changes), delegation, related-record relationship or team-membership change that can affect
> the unlocking user's access to the content it releases or to any record in that content's parent chain; on [any role or
> identity-binding change of the unlocking user — wording depends on OD-UNL-6]; on form-level and organization-level security or record
> policy changes; and on logout, secret rotation, challenge change and relevant session revocation. Scoped invalidation must be
> provably complete: every security command derives and declares the scopes it affects from every part of its plan, any unclassified
> command, plan member or relation invalidates every unlock of the organization, ending all unlocks is a journaled revision-advancing
> command, and a detected restore or recovery cutover invalidates every unlock. An unlock of a record also covers related child records
> registered under it after the unlock was issued.

**A-2 `CLAUDE.md` §4T.5.** Replace "Bind unlock to actor, session, scope, record and accepted authorization epoch/revision, with
immediate revocation" with:

> Bind unlock to actor, session, scope, record and the accepted authorization revision of each security scope the released content
> depends on (§4C.5), with immediate revocation.

**A-3 BL-DOCSEC-01, in PR #128, by a later revision (not in this assignment):**
- §5.10: the "Organization authorization state" binding row is replaced by the §6 predicate with the document revisions.
- §5.12 and the OD-DS-14 follow-up point to this item.

**A-4 Recovery runbook** (`trust_authority/DISASTER_RECOVERY_OPERATOR_RUNBOOK.md`): keep "revoke all unlocks" and add "run
`CompleteUnlockRecoveryCutover`; protected access stays closed until it commits".

**A-5 C19 register:**
- C15-D-08 becomes "design proposed, BL-SEC-UNLOCK-01 (C-252)".
- If SU-2 or SU-4 is not adopted, add deferrals for L-4 (record policy changes do not end unlocks) and L-5 (unlock rows never purged).

**A-6 Test registers:** add UNL-T1 to UNL-T12 to the security acceptance register, and UNL-B1 to UNL-B8 to the PB-09 benchmark matrix.

**A-7 Decision log:** C-252 (this proposal), and a later decision for the owner's determinations in §15.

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
| R-6 | Minor | New NOT NULL columns without defaults break older binaries | Defaults 0 and false (§5.1) |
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

**Not re-reviewed:** the revision 5 probe specification (W-1 to W-4). §8.6 is the most delicate part of this design. Its successive
checks each found a defect in restore detection, while the other sections converged. **Recommendation:** before SU-2, a focused AI
re-review of §8.6 only, and a prototype of the probe against the integration stack's archive (part of SU-2, UNL-T7). As a fallback, if
the probe cannot be made reliable, the owner may choose OD-UNL-15: no scoped rule until G14 provides a recovery epoch. That would keep
today's rule, and its scalability limits, in every organization.

## 13. Implementation packages, dependencies, models and estimates

Estimates are lane-hours for an AI implementation agent, including tests, plus elapsed hours with at most two concurrent lanes (owner
rule). They exclude owner review, hosted CI waits and Stage B release authorization (C-131). They were revised upwards after review
P-12.

| Package | Content | Depends on | Model / effort | Best / expected / worst (h) |
|---|---|---|---|---|
| **SU-1** Ledger write path | Migration (table, state columns, backfill, grants, privilege-inventory coverage); `UnlockScopeDerivation` over every plan member; command-kind declarations; bound; monotone upsert through a store port; tracked revision and gap floor; journal derivation version and digest; record-policy revocation sweep (OD-UNL-3); derivation inside `ApplyPlan` for all eight direct callers; architecture tests 1–4; old predicate unchanged | — | Opus, High | 7 / 11.5 / 18 |
| **SU-2** Scoped predicate and floor commands | Per-(challenge, target) predicate on every path (`/check`, projection, history, Prepare, V1 and indexed search, lists, Concealed); snapshot proof; issue-phase gate re-check; `ActivateScopedUnlockInvalidation`, `EndAllUnlocks`, `CompleteUnlockRecoveryCutover` (operator route, two approvals, equal-heads precondition); `UnlockRestoreGuard` successor probe over the audit stream (prototype first; OD-UNL-15 decision point); cutover flag; runbook text; C15 test split; UNL-T3 differential test with full-decision oracle; concurrency, mixed-version and recovery tests | SU-1 | Opus, High | 9.5 / 16 / 27 |
| **SU-3** Stream pause during gate closure (recommended) | Business stream re-check pauses without bytes on `AwaitingProjection`/`AwaitingArchive` up to a p99-sized bound, then fails closed; tests | — (independent) | Sonnet, High | 2 / 3 / 5 |
| **SU-4** Purge and benchmarks | Separate maintenance role and batched purge of unlocks expired over 24 h (OD-UNL-12); UNL-B1 to UNL-B8 on the integration stack; production counters "unlock ended by scope kind" and "floor advanced by reason" | SU-2 (benchmarks); purge independent | Sonnet, Medium | 3 / 5 / 8 |
| **SU-R** AI review and re-review | Focused security review of the SU-1/SU-2 diff; targeted re-review | SU-2 | Opus, High | 2 / 3 / 5 |
| **Total** | | | | **23.5 / 38.5 / 63 lane-hours; about 16 / 25 / 40 h elapsed** |

**Order:** SU-1 → SU-2 → SU-R in lane A; SU-3, then the purge half of SU-4, in lane B; the benchmarks of SU-4 after SU-2. BL-DOCSEC-01
DS-1 should start after SU-2, or include its document revisions in the predicate from the start. Azure staging benchmarks (UNL-B8)
depend on the staging environment (PB-10/PB-12), not on these packages.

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
| UNL-T7 | Recovery: (a) raw AuthorityDb restore at the archived authorization head with unlocks revoked or rotated after the backup (audit stream ahead in the archive): `UnlockRestoreGuard` detects it and the scoped rule is **no more permissive than today**; (b) restore behind the authorization archive: gate closed, cutover refused; (c) cutover with equal heads ends all unlocks; (d) a revocation not yet archived at failure: residual behaviour as documented (§8.6); (e) audit stream forked after a restore: probe mismatch turns the scoped rule off; on delivery the organization is quarantined; cutover refused until audit-stream recovery; (h) restored database whose audit head was Pending at backup while the archive already holds it and later revocations: probe detects it (W-1); (f) audit archive unavailable: exact equality, no flag; (g) restore whose only later event was a logout of an unlock-holding session: detected |
| UNL-T8 | Floor commands: `EndAllUnlocks` ends an unlock issued at the current revision; activation ends all; cutover clears the flag |
| UNL-T9 | Streams: an unrelated command does not stop a download; a bound-scope command stops it within one interval; (SU-3) gate closure pauses with no bytes sent and then fails closed at the bound |
| UNL-T10 | Record security policy change revokes affected unlocks in the same transaction (OD-UNL-3) |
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

## 15. Outstanding owner decisions

| Id | Decision | Recommendation |
|---|---|---|
| OD-UNL-1 | Adopt the scoped interpretation of §4C.5 and §4T.5 and the amendment texts A-1 and A-2 | Yes |
| OD-UNL-2 | Form-level events: Form scope (as proposed) or Organization scope | Form scope |
| OD-UNL-3 | Record security policy changes end affected unlocks (closes L-4), by an explicit revocation sweep in the policy transaction (no contract change) | Yes |
| OD-UNL-4 | Journal body records a scope derivation version and digest | Yes |
| OD-UNL-5 | Adopt SU-3 (stream pause during gate closure) | Yes; separately decidable and also valuable without this item |
| OD-UNL-6 | Role and identity-binding changes end the affected user's unlocks (conservative) or none | Affected user |
| OD-UNL-7 | Bound for collapsing to the Organization scope | 256 |
| OD-UNL-8 | BL-DOCSEC-01 document PIN unlocks adopt this predicate (coordinate with OD-DS-14) | Yes |
| OD-UNL-9 | Organizations above 500 users remain outside the PB-09 envelope pending a separate capacity decision | Confirm |
| OD-UNL-10 | Authorize SU-1 to SU-4 for Development/Test implementation | Owner's decision |
| OD-UNL-11 | Record registration (interactive and import) does not end ancestor unlocks (§5.3) | Yes |
| OD-UNL-12 | Create a narrow Authority maintenance role permitted to delete unlock rows expired over 24 h (G08 change) | Yes |
| OD-UNL-13 | Accept the §8.6 residual (an unarchived unlock revocation lost at failure survives to expiry), or additionally journal unlock revocations on the authorization stream (more revisions and gate closures) | Accept the residual; the runbook's mandatory "revoke all unlocks" covers it |
| OD-UNL-14 | Use the audit-stream successor probe for unlock restore detection only (not for the access gate, preserving C7 OD-8) | Yes |
| OD-UNL-15 | If the §8.6 probe cannot be made reliable in SU-2, defer activation until G14 provides a recovery epoch (SU-1 and SU-3 still deliverable) | Decide after the SU-2 probe prototype |

## 16. Investigation record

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

**Review totals:** 5 Blocking, 21 Material and 15 Minor findings over five passes. All are addressed in the text. The last correction
(the §8.6 restore probe, revision 5) is not yet re-reviewed (§12.3).

**Not done (out of scope of design authorization):**
- no code, migration, Authority state, deployment or test execution;
- no `CLAUDE.md` change;
- no change to PR #128 or #131;
- no C19 work;
- no benchmark run.
