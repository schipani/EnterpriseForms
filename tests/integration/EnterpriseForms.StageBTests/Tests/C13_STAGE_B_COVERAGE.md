# Phase C13 focused Stage B — coverage matrix (prepared, not run)

- **Status:** test-only preparation. Written against `0df3aa88` (`deaf68d5`), then aligned on `c13/import-center` with the four product
  corrections of the owner's decisions of 2026-11-29 (`c70a2595` CheckImportPermission, `ab6feadf` PG-076 form-list copy, `7bb87eb1`
  `GET /api/v1/teams/mine`, `d93e13e5` duplicate-ledger evidence; see §4). Nothing here has been executed: Stage B runs only under an
  explicit release-testing authorization (C-131) on a fresh isolated security-test stack. The classes were built with 0 warnings; no
  Docker, Stage B or Playwright run was made in this step. A passing run is evidence for Development/Test only, not production, owner
  acceptance or independent review.
- **Group:** `imports` in `stage-b-groups.json` (13 classes, 89 test cases including theory rows; `C13ImportLedgerEvidenceTests` added).
- **Harness:** `Harness/C13ImportHarness.cs` (import steps including chunk upload and source completion separately, both API instances,
  Authority oracle reads including the raw CheckImportPermission route, `teams/mine`, prohibited-write snapshots now including
  `import_duplicate_mac_keys`, ledger-evidence reads, the DBA ledger deletion and MAC-key zeroing, crash injection, a superuser table-lock
  hold), `Harness/C13StoredZip.cs` (consistent rebuilds of stored ZIP archives for tamper cases).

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
| 10 duplicates, explicit choice; ledger evidence whatever ends the job | AuditAndDuplicate.DuplicatesNeedAnExplicitChoice… (within source, re-upload, Exclude; one stored MAC for two rows of one key); DryRun.ADuplicateDetectingDryRunWritesNoLedgerOrMacKey… (no ledger/MAC key from the dry run; MACs of approved keyed rows only, 64 lowercase hex, version 1, no source-key text, keyed source digest, no entry before a commit; entries later equal the stored MACs), AnApprovalWhoseMacKeyCannotBeUnwrappedBindsNothing; CrashRecovery.ACrashBetweenARecordCommitAndItsLedgerEntry… (resume, cancel, expiry); LedgerEvidence.ALostLedgerEntry… (resume, cancel, expiry, cancel and expiry with an unusable MAC key), AJobThatStopsWhileTheAuthorityIsDown… (marker unset, erasure not waiting, sweeper reconciles once later); HostileDatabase.AClearedOrRewrittenStoredLedgerMac…; Migration guards (set-once MAC, set-once marker, marker on a terminal job with a higher revision) | **MAC key rotation**: the product has no rotation operation (§16.2 m7); detection across retained versions is contract-tested only. **Key-provider outage (503 `ENCRYPTION_UNAVAILABLE`) at approval and during cleanup**: not reachable on this stack (local keyring; dev-mode in-memory Vault serving only the Authority cannot be stopped without destroying the stack); simulated by an unwrappable key (see §5) |
| 11 cancellation report from evidence | ExecutionRecovery.CancellationAtAnItemBoundary…; CrashRecovery (cancel after orphan registrations, cancel after a lost ledger entry); LedgerEvidence (cancel); AuthorityContract (cancel of an unregistered job) | — |
| 12 stale / revoked / other-job approval | DryRun.AChangedMapping…, ARepublishedFormOrARevokedPermission…, AChangedSource…, AnApprovalIsBoundOnce…; HostileDatabase.ARePointedAuthorizationId…; AuthorityContract.AnApprovalReplayWithOtherInputs… | the Authority's 24 h expiry itself is not waited for; the sweeper expiry is driven by the business `expires_on` |
| 13 permission at creation/source completion/dry run/approval/step; self-grant | Authorization.WithoutTheImportPermission…, RecordCreationWithoutTheImportPermissionIsRefusedAtEveryImportStep (5 rows), GrantsNeedASecurityAdministratorWithStepUp…, EveryChildFormNeedsTheImportPermission…; DryRun.ARepublishedFormOrARevokedPermission…; AuthorityContract.TheReadOnlyImportPermissionCheck… | indirect self-grant (via a team) is Authority unit-tested only; CheckImportPermission's 50-form limit and an inactive form are Authority unit-tested only |
| 14 G10 stops | ExecutionRecovery.RevocationTeamRemovalSignOutAndRepublication…, AnAuthorityOutage… | organization switch does not exist (MO-2); the Authority first-content guard after revocation is exercised only indirectly (cancel after orphans; no further commit) |
| 15 archive authenticity and integrity | ArchiveAndDocument.AnUnchangedRebuild… (substituted statement, forged manifest, altered signature, missing/extra/duplicate/reordered entries, tampered document bytes), AnotherOrganizations… | an unknown signing key would need a second key pair (not configured on the stack) |
| 16 hostile BusinessDb | HostileDatabase (11 bound-input rewrites; re-pointed authorization; forged outcomes; forged completion; forged duplicate choice; expanded item set; row index; target version; layout; requester; a cleared or rewritten stored ledger MAC); LedgerEvidence (deleted ledger entries are rewritten from stored MACs) | by code reading (not asserted): a DBA rewrite of the stored MAC of an *already committed* row is not detected by execution (a lost entry would then be written from the rewritten value); the guard prevents it for every writer that does not disable triggers |
| 17 lease, concurrent jobs, open-job limit | ConcurrencyAndPacing.TwoTabsOnTwoApiInstancesShareOneLease…, PacingHoldsAcrossConcurrentJobs…; ExecutionRecovery.IndependentJobs… | — |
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
| Duplicate-ledger evidence whatever ends the job (item 4): stored MACs at approval, lost entries rewritten by a step, cancellation and expiry (also with an unusable MAC key), the Authority down when the job stops (marker unset, erasure unaffected, the sweeper reconciles once later), guards, a cleared or rewritten stored MAC | `C13ImportLedgerEvidenceTests`, `C13ImportDryRunTests`, `C13ImportCrashRecoveryTests`, `C13ImportHostileDatabaseTests`, `C13ImportMigrationTests` |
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

## 5. Observations recorded rather than asserted

- The raw defective evidence request: the current Authority's JSON options do not set `UnmappedMemberHandling.Disallow`, so the extra
  `import_authorization_id` is expected to be ignored and the job's own authorization returned; the test records the status and asserts
  only that no other authorization is ever returned.
- The API container's memory during the 18 MiB document import (`docker stats`), next to a hard assertion of the 4 MiB chunked transfer.
- The terminal state after an expanded item set plus row-index and target-version rewrites (the safety properties are asserted).
- The upload-session count after an expired session (the version count and single commit per version are asserted).
- An approval, and a step, whose MAC key cannot be unwrapped (the wrapped bytes zeroed by a DBA): status recorded; asserted only that the
  approval binds nothing, stores no MAC and creates no key version, and that the step commits nothing and leaves the job running. By
  code reading the unwrap failure (`ImportStagingAuthenticationException`) is not mapped at approval or in a step (only
  `EncryptionUnavailableException`/`IOException` are), so a 500 is expected there; a product follow-up candidate, not asserted.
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
| 13 | C13ImportUpgradeTests | 1 | 10–20 min (two image builds from `f97e15f5`) |

About 2.5 to 3 hours for the group, plus stack setup and the regression classes; the ledger-evidence, crash and upgrade classes are last
because they stop the Authority, kill the API and build images. Run per class with `--filter-class` (or the `imports` group) on a stack started with
`docker compose -f compose.yaml -f compose.security-test.yaml --env-file .env up -d --build --wait` (`infrastructure/docker`); check that
port 5173 belongs to no developer stack before any Playwright step.
