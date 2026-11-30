# Phase C13 focused Stage B — coverage matrix (prepared, not run)

- **Status:** test-only preparation. Written against `0df3aa88` (`deaf68d5`), then aligned on `c13/import-center` with the four product
  corrections of the owner's decisions of 2026-11-29 (`c70a2595` CheckImportPermission, `ab6feadf` PG-076 form-list copy, `7bb87eb1`
  `GET /api/v1/teams/mine`, `d93e13e5` duplicate-ledger evidence; see §4), and in a second pass with the duplicate-ledger review
  corrections `4cb8b9ab` (M1–M3 and minors; see §4a). Nothing here has been executed: Stage B runs only under an explicit
  release-testing authorization (C-131) on a fresh isolated security-test stack. The classes were built with 0 warnings; no Docker,
  Stage B or Playwright run was made in this step. A passing run is evidence for Development/Test only, not production, owner acceptance
  or independent review.
- **Not yet aligned:** the late outcome reconciliation correction (`outcome_evidence_read_on`, the renamed queue index
  `ix_import_jobs_evidence_reconciliation`, `ck_import_jobs_outcome_evidence`, the one-time evidence-direction count correction of a
  terminal job, and MAC clearing additionally requiring `outcome_evidence_read_on`) was uncommitted work in progress when this pass was
  committed; the exact-list assertions of `C13ImportMigrationTests` and the upgrade comparison follow `4cb8b9ab` and will fail against it
  until aligned (see §4b).
- **Group:** `imports` in `stage-b-groups.json` (14 classes, 93 test cases including theory rows; `C13ImportDuplicateLedgerReviewTests`
  added in the second pass).
- **Harness:** `Harness/C13ImportHarness.cs` (import steps including chunk upload and source completion separately, both API instances,
  Authority oracle reads including the raw CheckImportPermission route, `teams/mine`, prohibited-write snapshots now including
  `import_duplicate_mac_keys`, ledger-evidence reads, the DBA ledger deletion and MAC-key tampering (one byte flipped), crash injection
  (INSERT or UPDATE holds), a superuser table-lock hold, and since the second pass releasable holds — a superuser session holding an
  advisory lock (the organization's import lock or a test gate lock) and a SECURITY DEFINER gate trigger that parks an UPDATE until that
  lock is released, ended selectively by marker — plus Worker stop/start, incident, attempt, lease and row readers, and source keys with a
  chosen prefix), `Harness/C13StoredZip.cs` (consistent rebuilds of stored ZIP archives for tamper cases).

## 1. Identifier corrections (checked against the migrations, configurations, model snapshots, grant lists and compose files)

| Prepared assumption | Actual | Where |
|---|---|---|
| `security_commands.command_status_name` | `command_state_name` (`SecurityCommandConfiguration`, check `ck_security_command_state`) | ExecutionRecovery, HostileDatabase |
| "30 items = exactly 2 RegisterImportedRecords commands" | pacing (§3.14) shrinks batches after the 25-item burst; asserted as ≥ 2 commands, none > 25 items (`jsonb_array_length(command_payload_json->'items')`), 30 items in total, one revision each | ExecutionRecovery |
| `import_authorizations.authorization_revoked_on` | correct (exists; schema `authority`, reached through the observer's search path) | — |
| forged-owner test mapped two columns to `given_name` | the mapping validator refuses one field mapped twice (`IMPORT_MAPPING_INVALID` at PUT mapping), so the test never reached the owner check; the owner column is now mapped to `external_reference` | Authorization |
| formula CSV with an unquoted `=HYPERLINK("…")` | a bare quote refuses the whole CSV (§3.11); the field is now RFC 4180-quoted | HostileInput |
| re-publication via `PublishAsync` without a new draft | a new draft is saved first (`RepublishAccusedAsync`) as the other Stage B classes do | DryRun, ExecutionRecovery, ArchiveAndDocument |
| runtime roles | `business_api_runtime` / `authority_runtime` from `infrastructure/docker/.env` (`env.example` on hosted runners) | Migration |
| Authority migration history | `authority.ef_migrations_history` (business: `public."__EFMigrationsHistory"`); read column-agnostically | Migration, Upgrade |
| staging container | `upload-staging` (`Storage:StagingContainerName` default), keys under `imports/` | ArchiveAndDocument, AuthorityContract, CrashRecovery |
| second API instance | compose `api-secondary` on `127.0.0.1:5181` | ConcurrencyAndPacing |
| two-rows-with-one-key ledger | `uq_import_duplicate_keys_mac` admits one RecordKey entry per MAC: one entry, not two | AuditAndDuplicate |
| key references | `prefix:organization:purpose-token:version` (`KeyScopeEncoding`); purposes `import-staging`, `import-duplicate-mac`, `document` | ArchiveAndDocument, DryRun |
| last business migration `20261129200000_BusinessC13ImportJobs` | `20261130004939_BusinessC13ImportLedgerEvidence` (d93e13e5) is last; the upgrade from `f97e15f5` adds two business migrations, one Authority migration | Migration, Upgrade |
| `import_jobs` / `import_job_rows` columns of `0df3aa88` | plus `import_jobs.ledger_reconciled_on` (timestamptz), `import_job_rows.source_key_mac_hex` (character(64)) and `duplicate_mac_key_version` (integer); checks `ck_import_jobs_ledger_reconciled`, `ck_import_job_rows_ledger_mac`; runtime column UPDATE grants on the three; guard functions replaced (`IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE`, `IMPORT_JOB_TIMESTAMP_IMMUTABLE` for the marker) | Migration, Upgrade |
| the first MAC key is created at the first commit | it is created at approval (version 1) when the organization has none; a dry run never creates one, and without a key it computes no keyed source digest (the approval does) | DryRun, ArchiveAndDocument (the vacuous MAC-key purpose assertion after a dry run is now `0` key rows) |
| a ledger entry needs the MAC key | entries are written from the MACs stored at approval; no MAC key, source or seed after approval | CrashRecovery, LedgerEvidence |
| a missing or rewritten stored MAC | 423 `INTEGRITY_VERIFICATION_FAILED` to the caller; the job Failed with `last_error_code` `IMPORT_DIGEST_MISMATCH` and an `ImportExecution` incident | HostileDatabase, LedgerEvidence |
| `import_jobs` columns, constraints and indexes of `d93e13e5` (second pass) | `4cb8b9ab` adds `approved_keyed_item_count` (integer, nullable; set and frozen with a duplicate-detecting approval, NULL otherwise), `ledger_reconciliation_attempt_count` (integer, NOT NULL, default 0) and `ledger_reconciliation_attempted_on` (timestamptz); check `ck_import_jobs_ledger_attempts`; partial indexes `ix_import_jobs_ledger_reconciliation` (attempted_on, terminal_on, id; unreconciled terminal duplicate-detecting approved jobs) and `ix_import_job_rows_ledger_mac` (MAC, item form; MAC not null); UPDATE grants on the three columns; guard codes `IMPORT_JOB_LEDGER_ATTEMPTS_FORWARD_ONLY` (new) and the MAC clearing exception of `IMPORT_JOB_ROW_LEDGER_MAC_IMMUTABLE`. The EF foreign-key indexes keep their `IX_…` names and the primary keys `PK_…` (the exact lists now assert them) | Migration, Upgrade |
| an unwrappable MAC key at approval or in a step is a 500 (recorded, not asserted) | `IMPORT_DUPLICATE_MAC_KEY_TAMPERED`: 423 `INTEGRITY_VERIFICATION_FAILED`, the job Failed, a ConfirmedIntegrityMismatch incident (`ImportExecution`, or `ImportDryRun` for a dry run); the approval fails before the Authority is asked. Repeats without a record share one active incident per code (`service:` + code), so occurrences are counted rather than incident rows | DryRun, LedgerEvidence |
| two open duplicate-detecting imports of one key both commit it | at most once: the later commit of a key that another open or unreconciled import holds on a row not in Invalid/Excluded/DataError is the per-item `IMPORT_DUPLICATE_IN_ACTIVE_IMPORT` (pre-registration and under the lock). `Rows(n, …)` keys are positional (K1, K2, …), so classes that keep such jobs open side by side use `KeyedRows(n, prefix, keyPrefix)`; none of the earlier classes did (each earlier pair of keyed jobs is sequential, the first terminal and reconciled) | DuplicateLedgerReview, DryRun |
| an integrity failure is recorded only by execution and dry run | the sweeper also records ConfirmedIntegrityMismatch (`ImportSweeper`) when a terminal job's stored evidence is not whole; a cleared MAC now also leaves the stop unreconciled | DuplicateLedgerReview, HostileDatabase |
| Authority error body | `{ error_code, correlation_id, retryable, detail }` (snake_case) | AuthorityContract |
| `GET /api/v1/teams/mine` | array of `{ teamId, teamName }`, `Cache-Control: no-store`, bearer API (no browser session) | Authorization |

## 2. Acceptance criteria → Stage B tests

| AC | Stage B tests (class.method) | Remaining gap |
|---|---|---|
| 01 no-write dry run | DryRun.TheDryRunWritesNothingProhibited… (before/after snapshot: 21 business tables, 8 Authority tables, revision, non-import notifications and audits; staging only under `imports/`; repeated dry run) | search-index writes are proxied (no content head, no record, no security command); SpiceDB is proxied by `authority_relationship_edges` |
| 02 malformed / oversized / spoofing | HostileInput.MalformedOrSpoofed… (8 rows), InvalidUtf8AndUnsupportedFormats…, EverySection311Limit… (items, JSON depth, values per record, CSV columns, CSV line, 100 MiB source) | JSON token limit (5 M), archive entry count (10,000), documents per record (100), 2 GiB archive, scanner 600M limit: not exercised (cost); unit-tested |
| 03 unknown fields, classification claims, policy | Authorization.FieldRestrictionsUnknownKeysAndSourceClaims… | — |
| 04 cross-tenant ids, foreign archive | Authorization.CrossTenantTeamsAndFormsConferNothing, AnotherOrganizationsJobIsOneNotFound; ArchiveAndDocument.AnotherOrganizationsOrAnotherUsersArchiveIsRefused | — |
| 05 forged owner/role columns; owner choice | Authorization.ForgedOwnerColumnsAreRefusedOrIgnored… (refused mapping, ignored column, foreign team refused, own team owns roots), TheOwnerPickerListsOnlyTheImportersActiveTeams… (`teams/mine`; foreign, left and other-organization teams still refused by the Authority) | team deactivation (an inactive team) is contract-tested only (no deactivation route in the harness) |
| 06 crash/replay without duplicates | CrashRecovery.ACrashInTheMiddleOfABatch… (2 rows), ACrashBetweenARecordCommitAndItsLedgerEntry… (3 rows); LedgerEvidence.ALostLedgerEntry… (5 rows); AuthorityContract.TheRegistrationCommand…ReplaysADifferentCompositionIdempotently; ExecutionRecovery.AnAuthorityOutage… | a crash *during* the Authority's batch command itself (between its journal and response) is not injectable from the business side |
| 07 tree, parent before child | Authorization.EveryChildFormNeedsTheImportPermissionAndATreeImportsParentsBeforeChildren (commit order, separate registration commands, links); unrelated relationship key is a row error | cycles and double parents cannot be expressed in nested JSON; for archives they are reader unit tests |
| 08 scanning, bombs, traversal, limits | HostileInput.AnInfectedSourceIsRejectedByTheRealScanner; ArchiveAndDocument.AnUnchangedRebuild… (traversal, deflate, nested), DocumentLimitsOfTheTargetVersion… | **EICAR inside a signed archive**: the stack signs only what its own export produced and the upload path rejects EICAR before export; forging a signed archive would need the Authority's export key |
| 09 documents in order, encryption, resume | ArchiveAndDocument.ASameOrganizationRoundTrip…, DocumentsResumeFromAuthorityEvidence…, ALargeDocumentIsTransferredInBoundedChunks…, StagingIsCiphertext… | repeating groups: the Stage B Accused workspace has none; a rejected version stopping its chain needs a malware version (see 08) |
| 10 duplicates, explicit choice; ledger evidence whatever ends the job | AuditAndDuplicate.DuplicatesNeedAnExplicitChoice… (within source, re-upload, Exclude; one stored MAC for two rows of one key); DryRun.ADuplicateDetectingDryRunWritesNoLedgerOrMacKey… (no ledger/MAC key from the dry run; MACs of approved keyed rows only, 64 lowercase hex, version 1, no source-key text, keyed source digest, no entry before a commit; entries later equal the stored MACs), ATamperedMacKeyFailsTheApprovalAStepAndADryRunClosed… (423, Failed `IMPORT_DUPLICATE_MAC_KEY_TAMPERED`, one incident with rising occurrences, nothing bound/registered/created, no new key version); CrashRecovery.ACrashBetweenARecordCommitAndItsLedgerEntry… (resume, cancel, expiry; MACs of uncommitted rows cleared after the expiry's erasure); LedgerEvidence.ALostLedgerEntry… (resume, cancel, expiry, cancel and expiry with a tampered MAC key and no step; MACs cleared after the expiry's erasure), AJobThatStopsWhileTheAuthorityIsDown… (marker unset, erasure not waiting, failed attempts counted, sweeper reconciles once later, then clears the uncommitted rows' MACs); DuplicateLedgerReview (M1 refusals during a keyed commit never IMPORT_BUSY; M2 at-most-once with a crashed open import and the sweeper's open-job staging; M3 sweep isolation, attempt counting, one incident, a busy lock); HostileDatabase.AClearedOrRewrittenStoredLedgerMac… (a cleared MAC leaves the stop unreconciled); Migration guards (set-once MAC, set-once marker, marker on a terminal job with a higher revision, forward-only attempts, frozen keyed-item count, MAC clearing only on a not-committed row of a terminal, erased, reconciled job) | **MAC key rotation**: the product has no rotation operation (§16.2 m7); detection across retained versions is contract-tested only. **Key-provider outage (503 `ENCRYPTION_UNAVAILABLE`) at approval and during cleanup**: not reachable on this stack (local keyring; dev-mode in-memory Vault serving only the Authority cannot be stopped without destroying the stack); a tampered key is the integrity failure, not the outage. **Two open imports racing for one key at the pre-registration check** (both may yield, the claim is at most once): not forced; the sequential M2 case is asserted |
| 11 cancellation report from evidence | ExecutionRecovery.CancellationAtAnItemBoundary…; CrashRecovery (cancel after orphan registrations, cancel after a lost ledger entry); LedgerEvidence (cancel); AuthorityContract (cancel of an unregistered job) | — |
| 12 stale / revoked / other-job approval | DryRun.AChangedMapping…, ARepublishedFormOrARevokedPermission…, AChangedSource…, AnApprovalIsBoundOnce…; HostileDatabase.ARePointedAuthorizationId…; AuthorityContract.AnApprovalReplayWithOtherInputs… | the Authority's 24 h expiry itself is not waited for; the sweeper expiry is driven by the business `expires_on` |
| 13 permission at creation/source completion/dry run/approval/step; self-grant | Authorization.WithoutTheImportPermission…, RecordCreationWithoutTheImportPermissionIsRefusedAtEveryImportStep (5 rows), GrantsNeedASecurityAdministratorWithStepUp…, EveryChildFormNeedsTheImportPermission…; DryRun.ARepublishedFormOrARevokedPermission…; AuthorityContract.TheReadOnlyImportPermissionCheck… | indirect self-grant (via a team) is Authority unit-tested only; CheckImportPermission's 50-form limit and an inactive form are Authority unit-tested only |
| 14 G10 stops | ExecutionRecovery.RevocationTeamRemovalSignOutAndRepublication…, AnAuthorityOutage…; DuplicateLedgerReview.ARefusalDuringAKeyedCommit… (republication after the item's CheckImport → Stale `IMPORT_FORM_VERSION_CHANGED`; a cancellation from another session after it → Cancelled, the step `IMPORT_AUTHORIZATION_REVOKED`, nothing committed) | organization switch does not exist (MO-2); the cancellation row is the first direct exercise of the Authority's first-content guard after revocation (a record content commit after CheckImport) |
| 15 archive authenticity and integrity | ArchiveAndDocument.AnUnchangedRebuild… (substituted statement, forged manifest, altered signature, missing/extra/duplicate/reordered entries, tampered document bytes), AnotherOrganizations… | an unknown signing key would need a second key pair (not configured on the stack) |
| 16 hostile BusinessDb | HostileDatabase (11 bound-input rewrites; re-pointed authorization; forged outcomes; forged completion; forged duplicate choice; expanded item set; row index; target version; layout; requester; a cleared or rewritten stored ledger MAC); LedgerEvidence (deleted ledger entries are rewritten from stored MACs); DryRun (a tampered MAC key); DuplicateLedgerReview (a removed stored MAC makes a terminal job unreconcilable: counted, one sweeper incident, never blocking the sweep) | by code reading (not asserted): a DBA rewrite (not a removal) of the stored MAC of an *already committed* row is not detected by the cleanup paths, which do not read the source (`LedgerEvidenceIntact` counts MACs; it cannot check their values); the guard prevents it for every writer that does not disable triggers |
| 17 lease, concurrent jobs, open-job limit | ConcurrencyAndPacing.TwoTabsOnTwoApiInstancesShareOneLease…, PacingHoldsAcrossConcurrentJobs…; ExecutionRecovery.IndependentJobs…; DuplicateLedgerReview (the organization's import lock held by another session: a keyed commit waits and a refusal ends the job with its own code; the sweeper continues past a busy lock) | — |
| 18 audit and reports without values | AuditAndDuplicate.EveryLifecycleEventIsAudited…, TheExecutionReportIsAuthoritativePerRow…; HostileInput.FormulaPayloads…; ArchiveAndDocument round trip (no file name) | `IMPORT_RETRIED` needs a stale-revision refusal of a batch, which the stack does not produce on demand |
| 19 PG-076 axe/keyboard | — (Playwright `e2e/c13-pages.spec.ts`, not part of this .NET group) | run with the Playwright step |
| 20 importer-only reports, ciphertext at rest | AuditAndDuplicate.TheExecutionReportIsAuthoritativePerRow… (no-store, attachment, 404 for others, sign-out, revocation); ArchiveAndDocument.StagingIsCiphertext… | "no import content in logs" is not scanned here |
| 21 deactivated options | DryRun.ADeactivatedOptionIsARowErrorAtTheDryRunAndAPerItemDataErrorAtExecution | §4G organization policies do not exist (OPT-4G1, C14) |
| 22 orphan registrations | CrashRecovery.ACrashInTheMiddleOfABatch… (Authority-side visibility, rebind, same ids) | business-side visibility of orphans in record lists and search (`RecordsWithoutContent`) is not asserted |
| 23 rewrite of mapping/preset/exclusion/owner/parent/form after approval | HostileDatabase.ARewriteAfterApproval… (mapping, column index, preset, zone, owner, …), AnExpandedItemSet… (target version) | a parent rewrite needs a JSON tree job plus a rewrite of the source itself (parts digest), covered by the parts-digest rewrite |

## 3. WP-0 §12 items and the owner's additions → classes

| Item | Class |
|---|---|
| Real Authority contract fidelity: original two-identifier evidence shape raw on the internal endpoint (records whether the real JSON binding refuses or ignores the extra member, asserts it never selects another authorization), corrected shape, revoke shape, check from another session, then registration, execution, cancellation, sweeper cleanup, final counts from Authority tables | `C13ImportAuthorityContractTests` |
| Real PostgreSQL migration verification (history, tables, columns, constraints, indexes, triggers, functions, runtime grants, guard triggers as runtime and attacker, Authority write-once evidence) | `C13ImportMigrationTests` |
| Upgrade from the integrated pre-C13 schema (`f97e15f5`): images built from a temporary worktree migrate scratch databases, the branch images upgrade them | `C13ImportUpgradeTests` (schema only, no pre-C13 rows seeded) |
| Dry-run integrity, binding, stale version, changed source, approval replay, revocation after dry run, explicit Do not import | `C13ImportDryRunTests` |
| Authorization (permissions, self-grant, step-up, cross-tenant, child forms, owners, field restrictions, options) | `C13ImportAuthorizationTests`, `C13ImportDryRunTests` |
| Execution and recovery (atomicity, parent before child, batching and revisions, G10, outage, independent jobs, partial completion, deterministic ids) | `C13ImportExecutionRecoveryTests`, `C13ImportAuthorizationTests` |
| Crashes: mid-batch orphans (resume after rebind; cancel), record commit vs ledger entry (resume; cancel; sweeper expiry with erasure; all three now write the entry from the stored MAC) | `C13ImportCrashRecoveryTests` |
| Duplicate-ledger evidence whatever ends the job (item 4): stored MACs at approval, lost entries rewritten by a step, cancellation and expiry (also with a tampered MAC key), the Authority down when the job stops (marker unset, erasure unaffected, the sweeper reconciles once later), guards, a cleared or rewritten stored MAC | `C13ImportLedgerEvidenceTests`, `C13ImportDryRunTests`, `C13ImportCrashRecoveryTests`, `C13ImportHostileDatabaseTests`, `C13ImportMigrationTests` |
| Duplicate-ledger review corrections `4cb8b9ab` (M1 no IMPORT_BUSY on a refusal during a keyed commit; M2 at-most-once with an open import and the sweeper's open-job staging; M3 sweep isolation, attempt counting, one incident) | `C13ImportDuplicateLedgerReviewTests` |
| Two tabs (one session) on two API instances, second sign-in, open-job limit on both instances, pacing 5·t + 25 across concurrent jobs from Authority commit instants, another organization not blocked | `C13ImportConcurrencyAndPacingTests` |
| Hostile input | `C13ImportHostileInputTests`, `C13ImportArchiveAndDocumentTests` |
| Hostile DB modification and false-incident prevention (every legitimate-flow test asserts zero `Import*` incidents) | `C13ImportHostileDatabaseTests` and all classes |
| Archive and documents (ES256 with the pinned key, tamper before rows, same organization and requester, real scanner, ciphertext, key purposes, ordered versions, bounded chunks with API memory observed, expired upload session, resume from evidence without re-traversal, DOC-MO1 missing staged objects) | `C13ImportArchiveAndDocumentTests` |
| Audit and reports | `C13ImportAuditAndDuplicateTests`, `C13ImportCrashRecoveryTests` (expiry, erase), `C13ImportAuthorityContractTests` (erase) |
| Regression classes named by §12 (`DocumentTests`, `DocumentEncryptionAuditTests`, `C10DownloadRecheckTests`, a record-creation class, `C10ShareLifecycleTests`, `ParentChildTests`, `C11NotificationTests`, `FieldSearchExecutionTests`, `C12ExportArtifactTests`) | existing classes in other groups; run them in the same release run |

## 4. The owner's decisions of 2026-11-29 (deviation items 1–4) → Stage B

The former "product correction pending" rows of `C13ImportCrashRecoveryTests` (cancel, expiry) now assert the integrated behaviour of
`d93e13e5`; no row expects a failure.

| Item | Product change | Stage B tests | Remaining gap |
|---|---|---|---|
| 1 CheckImportPermission (read-only Authority route) | `c70a2595` (verification tests only) | AuthorityContract.TheReadOnlyImportPermissionCheckBindsThePrincipalAnswersEveryRefusalAlikeAndRecordsNothing: Allowed for import_records + create_record at the current revision; an absent form, another organization's form and a form with record creation but no import permission (Address) get one indistinguishable 403 `IMPORT_PERMISSION_REQUIRED` (status, code, retryability, detail) in every request position; a person without the permission likewise; `ACTOR_NOT_BOUND` for a principal naming an organization it is not bound to (both directions); no Business/Authority write and no revision change on success or refusal (prohibited-write snapshot); a dry run that passed the check leaves no authorization and the approval re-evaluates the permission | inactive form, foreign-issuer and disabled-binding principals, the 50-form limit: Authority unit tests only |
| 2 PG-076 lists forms you can create records in; import enforced at every step | `ab6feadf` (copy; contract test) | Authorization.RecordCreationWithoutTheImportPermissionIsRefusedAtEveryImportStep (job creation, source completion, dry run, approval, execution step): 403 `IMPORT_PERMISSION_REQUIRED`, no record, no registration command, no authorization (the step row: Failed, nothing registered), then a record is created to prove record creation was held throughout | the PG-076 copy itself is a Vitest/Playwright concern (`e2e/c13-pages.spec.ts`), not this .NET group |
| 3 eligible owner teams only | `7bb87eb1` (`GET /api/v1/teams/mine`) | Authorization.TheOwnerPickerListsOnlyTheImportersActiveTeamsAndTheAuthorityStillValidatesTheOwner: exactly the caller's active teams (own and shared; not another member's team, not a team the caller left, not another organization's team), `teamId`/`teamName` only, name order, `no-store`; empty for a person in no team; the Reader and another organization's Clerk see their own; approval with a foreign or left team is still `IMPORT_OWNER_NOT_AVAILABLE` (another organization's team refused), a listed team is bound | a deactivated team (no deactivation route in the harness): contract-tested only |
| 4 duplicate-ledger evidence whatever ends the job | `d93e13e5` (migration `BusinessC13ImportLedgerEvidence`) | see AC-C13-10 above: the implementer's list 1 (DryRun), 2 (Migration guards), 3 (LedgerEvidence cancel rows; CrashRecovery cancel), 4 (LedgerEvidence and CrashRecovery expiry rows: Failed `IMPORT_EXPIRED`, revoked `EXPIRED`, entry present after erasure, blobs gone, second import flagged), 5 (LedgerEvidence `*-mac-key-unusable` rows), 6 (LedgerEvidence.AJobThatStopsWhileTheAuthorityIsDown…), 7 (HostileDatabase.AClearedOrRewrittenStoredLedgerMac…) | 5 uses an unwrappable key, not a key-provider outage (see §5); 6 drives the stop by a rewritten staged-part digest (`IMPORT_PARTS_TAMPERED`, an integrity stop unrelated to the stored MACs) because a cancellation or an expiry with the Authority down is refused or retried, never ends the job; the decryption call-site change is an architecture test (`DecryptionCallSiteTests`), not Stage B |

Other C13 classes re-checked against the four commits: the dry run still writes no ledger and now provably no MAC key (snapshot includes
`import_duplicate_mac_keys`); approvals with duplicate detection create the first key version (AuditAndDuplicate, HostileDatabase,
Migration and CrashRecovery now assert the stored MACs where they approve such jobs); the DOC-MO1 approval refusal happens before any key
is created (ArchiveAndDocument); no other class approved duplicate detection under an unusable key, and none depended on the per-commit
key unwrap.

## 4a. Duplicate-ledger review corrections (`4cb8b9ab`) → Stage B (second pass)

| Correction | Stage B tests | Remaining gap |
|---|---|---|
| M1 a refusal of the create path during a keyed commit is handled after the guard scope (and the organization's import lock) is released | DuplicateLedgerReview.ARefusalDuringAKeyedCommitEndsTheJobWithItsOwnErrorNeverImportBusy: a SECURITY DEFINER gate trigger parks the step at the reset of its registration attempt number (after the batch registration, before the item's CheckImport); a superuser session takes the organization's import lock; the gate opens and the item passes CheckImport and waits for the lock in its guarded commit; then (row `republish`) the form is published again → after the lock is released the step answers 409 `IMPORT_FORM_VERSION_CHANGED` well under 20 s (asserted < 12 s), job Stale, never `IMPORT_BUSY`, `ledger_reconciled_on` set; (row `cancel`) a cancellation from a second session revokes at the Authority and waits behind the step → Cancelled, the step `IMPORT_AUTHORIZATION_REVOKED`, nothing committed, reconciled | the harness's 20 s window must hold the publication (asserted < 16 s; a slow publish is a harness failure, reported as such) |
| M2 (a) another open (or unreconciled) import's stored MAC is a per-item `IMPORT_DUPLICATE_IN_ACTIVE_IMPORT` | DuplicateLedgerReview.AKeyCommittedByACrashedImportIsNotImportedAgain…: job A commits K1 at the Authority and the API is killed while its row update to Committed is held (UPDATE hold; the Worker stopped so its sweeper cannot stage first); job B (K1, K2; dry run Validated: no ledger entry) → K1 row DataError `IMPORT_DUPLICATE_IN_ACTIVE_IMPORT`, never registered, K2 committed, one record for K1; the same MAC on both rows; the bpchar comparison matches (character(64)[] and text[] operands) and EXPLAIN with a character(64)[] operand uses `ix_import_job_rows_ledger_mac` (the text[] plan is recorded) | the exact parameter type Npgsql sends for the product query is not observable here (the functional outcome is asserted); a true race of two open imports at the pre-registration check (both may yield) is not forced |
| M2 (b) the sweeper stages ledger entries of open jobs with an expired unreleased lease | same test: after the Worker is back and A's dead lease expired, one sweeper pass writes A's K1 entry (stored MAC, Authority-registered id), state and revision unchanged, lease columns NULL, not reconciled, row still Valid; a later dry run of K1 is ReviewRequired (Ledger); A resumes to Completed and the ledger holds K1 once, A's; no incident | — |
| M3 isolated, counted, least-recently-attempted reconciliation; integrity incident | DuplicateLedgerReview.AnUnreconcilableJobNeverBlocksTheSweep…: X (a DBA removed one stored MAC, then cancelled: ends unreconciled) and Y (completed; a DBA undid its reconciliation) → Y reconciled within two sweeps; X's attempt count rises with an advancing instant, X stays unreconciled with no entries, exactly one ConfirmedIntegrityMismatch incident (source ImportSweeper, `IMPORT_DIGEST_MISMATCH`) absorbing repeats (occurrences ≥ 2); with the organization's import lock held by another session for > 25 s, X's busy attempt is counted (no incident) and another job past retention is erased; LedgerEvidence.AJobThatStopsWhileTheAuthorityIsDown… (attempts counted while the Authority is down, no sweeper incident) | the least-recently-attempted order is exercised only implicitly (one healthy and one failing job; batch 50) |
| minor 1 `approved_keyed_item_count` frozen and checked | Migration (value 2 for a keyed approval, NULL otherwise; frozen for runtime and DBA; free but checked before approval); HostileDatabase (a cleared MAC leaves the stop unreconciled, a rewritten one does not); DuplicateLedgerReview M3 | — |
| minor 5 MACs of rows that did not commit cleared after erasure of a reconciled job | LedgerEvidence expiry rows, CrashRecovery expiry row, LedgerEvidence Authority-down test (only committed rows keep their MAC); Migration guard (clearable only on a not-committed row of a terminal, erased, reconciled job; never a committed row; never partly, with an outcome change, before erasure or when unreconciled) | — |
| MAC key that fails to unwrap → `IMPORT_DUPLICATE_MAC_KEY_TAMPERED` | DryRun.ATamperedMacKeyFailsTheApprovalAStepAndADryRunClosedAsAnIntegrityFailure (approval before the Authority is asked: no import authorization, no security command, no revision change; a step: nothing registered or created, the authorization revoked; a dry run: its job Failed; one incident, occurrences 1→2→3; no new key version; with the key restored a new import of the same source is approved) | — |
| schema (columns, check, indexes, grants, guard codes) | Migration (exact per-table constraint, index, trigger and runtime UPDATE-grant lists; exact guard refusal codes of the two replaced functions; column types, nullability and default); Upgrade (the upgraded import schema equals the fresh one object by object) | — |

## 4b. Not yet aligned (in progress when this pass was committed)

The late outcome reconciliation correction was uncommitted work in `src/` when this pass was committed; nothing here asserts it. When it
lands: add `outcome_evidence_read_on` to the `import_jobs` column list; replace `ix_import_jobs_ledger_reconciliation` by
`ix_import_jobs_evidence_reconciliation` (and its partial predicate) in the exact index list and the predicate assertions; add
`ck_import_jobs_outcome_evidence` to the constraint list; add the column to the runtime UPDATE-grant list if it is granted; extend the
guard tests (the timestamp set once; the one-time evidence-direction count correction of a terminal job — committed and document versions
never fall, not started never rises, their total never rises — and refusals otherwise; MAC clearing additionally requiring
`outcome_evidence_read_on`, which changes the `Accepted` MAC-clearing rows of `C13ImportMigrationTests`); assert the column on the
terminal jobs of LedgerEvidence, CrashRecovery and DuplicateLedgerReview; and add a Stage B case for a terminal job whose outcomes were
derived without complete evidence and are corrected later by the sweeper.

## 5. Observations recorded rather than asserted

- The raw defective evidence request: the current Authority's JSON options do not set `UnmappedMemberHandling.Disallow`, so the extra
  `import_authorization_id` is expected to be ignored and the job's own authorization returned; the test records the status and asserts
  only that no other authorization is ever returned.
- The API container's memory during the 18 MiB document import (`docker stats`), next to a hard assertion of the 4 MiB chunked transfer.
- The terminal state after an expanded item set plus row-index and target-version rewrites (the safety properties are asserted).
- The upload-session count after an expired session (the version count and single commit per version are asserted).
- (Second pass) The former "500 recorded, not asserted" observation for an unwrappable MAC key is now asserted behaviour
  (`IMPORT_DUPLICATE_MAC_KEY_TAMPERED`, §4a).
- The collision lookup's plan with a text[] operand (the column is character(64)) and the step's answer and timing in M1.
- Whether the import authorization of a job stopped while the Authority was down is revoked later (the stop's revocation is best effort;
  the Authority's 24 h expiry bounds it): recorded.
- Harness technique for the Authority-down stop: a superuser session holds an ACCESS EXCLUSIVE lock on `import_job_parts` (read by the
  step's re-plan after CheckImport and the evidence read); the test checks that no other backend waits on that table first, so the
  waiter seen is the step (the Worker's erasure is the only other reader).

## 6. Expected run order and duration (one fresh stack, sequential; estimates, not measurements)

| Order | Class | Tests | Estimate |
|---|---|---|---|
| 1 | C13ImportMigrationTests | 5 | 5 min |
| 2 | C13ImportAuthorityContractTests | 4 | 11 min (one sweeper wait, a second organization) |
| 3 | C13ImportDryRunTests | 8 | 10 min |
| 4 | C13ImportAuthorizationTests | 13 | 16 min (five permission rows, teams) |
| 5 | C13ImportHostileInputTests | 12 | 10 min (100 MiB source) |
| 6 | C13ImportHostileDatabaseTests | 17 | 15 min |
| 7 | C13ImportExecutionRecoveryTests | 5 | 10 min (Authority stop/start) |
| 8 | C13ImportConcurrencyAndPacingTests | 2 | 6 min |
| 9 | C13ImportArchiveAndDocumentTests | 8 | 20 min (exports, scanner, 18 MiB document) |
| 10 | C13ImportAuditAndDuplicateTests | 3 | 4 min |
| 11 | C13ImportLedgerEvidenceTests | 6 | 25 min (40-row jobs, two sweeper expiries, Authority stop/start with two sweeper waits) |
| 12 | C13ImportCrashRecoveryTests | 5 | 22 min (API kill/restart, 120 s dead lease, sweeper) |
| 13 | C13ImportDuplicateLedgerReviewTests | 4 | 25 min (two M1 rows with lock holds; M2 API kill/restart, Worker stop/start, dead lease and sweeper; M3 several sweeper passes and a > 25 s lock hold) |
| 14 | C13ImportUpgradeTests | 1 | 10–20 min (two image builds from `f97e15f5`) |

About 3 to 3.5 hours for the group, plus stack setup and the regression classes; the ledger-evidence, crash, review and upgrade classes are
last because they stop the Authority or the Worker, kill the API, hold the organization's import lock and build images. Run per class with `--filter-class` (or the `imports` group) on a stack started with
`docker compose -f compose.yaml -f compose.security-test.yaml --env-file .env up -d --build --wait` (`infrastructure/docker`); check that
port 5173 belongs to no developer stack before any Playwright step.
