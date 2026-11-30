# Phase C13 focused Stage B — coverage matrix (prepared, not run)

- **Status:** test-only preparation on `c13/stage-b-coverage` (based on PR #99 head `0df3aa88`). Nothing here has been executed:
  Stage B runs only under an explicit release-testing authorization (C-131) on a fresh isolated security-test stack. The classes were
  built with 0 warnings; no Docker, Stage B or Playwright run was made in this step. A passing run is evidence for Development/Test only,
  not production, owner acceptance or independent review.
- **Group:** `imports` in `stage-b-groups.json` (12 classes, 72 test cases including theory rows).
- **Harness:** `Harness/C13ImportHarness.cs` (import steps, both API instances, Authority oracle reads, prohibited-write snapshots,
  crash injection), `Harness/C13StoredZip.cs` (consistent rebuilds of stored ZIP archives for tamper cases).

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
| key references | `prefix:organization:purpose-token:version` (`KeyScopeEncoding`); purposes `import-staging`, `import-duplicate-mac`, `document` | ArchiveAndDocument |

## 2. Acceptance criteria → Stage B tests

| AC | Stage B tests (class.method) | Remaining gap |
|---|---|---|
| 01 no-write dry run | DryRun.TheDryRunWritesNothingProhibited… (before/after snapshot: 21 business tables, 8 Authority tables, revision, non-import notifications and audits; staging only under `imports/`; repeated dry run) | search-index writes are proxied (no content head, no record, no security command); SpiceDB is proxied by `authority_relationship_edges` |
| 02 malformed / oversized / spoofing | HostileInput.MalformedOrSpoofed… (8 rows), InvalidUtf8AndUnsupportedFormats…, EverySection311Limit… (items, JSON depth, values per record, CSV columns, CSV line, 100 MiB source) | JSON token limit (5 M), archive entry count (10,000), documents per record (100), 2 GiB archive, scanner 600M limit: not exercised (cost); unit-tested |
| 03 unknown fields, classification claims, policy | Authorization.FieldRestrictionsUnknownKeysAndSourceClaims… | — |
| 04 cross-tenant ids, foreign archive | Authorization.CrossTenantTeamsAndFormsConferNothing, AnotherOrganizationsJobIsOneNotFound; ArchiveAndDocument.AnotherOrganizationsOrAnotherUsersArchiveIsRefused | — |
| 05 forged owner/role columns; owner choice | Authorization.ForgedOwnerColumnsAreRefusedOrIgnored… (refused mapping, ignored column, foreign team refused, own team owns roots) | — |
| 06 crash/replay without duplicates | CrashRecovery.ACrashInTheMiddleOfABatch… (2 rows), ACrashBetweenARecordCommitAndItsLedgerEntry… (3 rows); AuthorityContract.TheRegistrationCommand…ReplaysADifferentCompositionIdempotently; ExecutionRecovery.AnAuthorityOutage… | a crash *during* the Authority's batch command itself (between its journal and response) is not injectable from the business side |
| 07 tree, parent before child | Authorization.EveryChildFormNeedsTheImportPermissionAndATreeImportsParentsBeforeChildren (commit order, separate registration commands, links); unrelated relationship key is a row error | cycles and double parents cannot be expressed in nested JSON; for archives they are reader unit tests |
| 08 scanning, bombs, traversal, limits | HostileInput.AnInfectedSourceIsRejectedByTheRealScanner; ArchiveAndDocument.AnUnchangedRebuild… (traversal, deflate, nested), DocumentLimitsOfTheTargetVersion… | **EICAR inside a signed archive**: the stack signs only what its own export produced and the upload path rejects EICAR before export; forging a signed archive would need the Authority's export key |
| 09 documents in order, encryption, resume | ArchiveAndDocument.ASameOrganizationRoundTrip…, DocumentsResumeFromAuthorityEvidence…, ALargeDocumentIsTransferredInBoundedChunks…, StagingIsCiphertext… | repeating groups: the Stage B Accused workspace has none; a rejected version stopping its chain needs a malware version (see 08) |
| 10 duplicates, explicit choice | AuditAndDuplicate.DuplicatesNeedAnExplicitChoice… (within source, re-upload, Exclude); CrashRecovery ledger variants | **MAC key rotation**: the product has no rotation operation (§16.2 m7); detection across retained versions is contract-tested only |
| 11 cancellation report from evidence | ExecutionRecovery.CancellationAtAnItemBoundary…; CrashRecovery (cancel after orphan registrations); AuthorityContract (cancel of an unregistered job) | — |
| 12 stale / revoked / other-job approval | DryRun.AChangedMapping…, ARepublishedFormOrARevokedPermission…, AChangedSource…, AnApprovalIsBoundOnce…; HostileDatabase.ARePointedAuthorizationId…; AuthorityContract.AnApprovalReplayWithOtherInputs… | the Authority's 24 h expiry itself is not waited for; the sweeper expiry is driven by the business `expires_on` |
| 13 permission at creation/dry run/approval; self-grant | Authorization.WithoutTheImportPermission…, GrantsNeedASecurityAdministratorWithStepUp…, EveryChildFormNeedsTheImportPermission…; DryRun.ARepublishedFormOrARevokedPermission… | indirect self-grant (via a team) is Authority unit-tested only |
| 14 G10 stops | ExecutionRecovery.RevocationTeamRemovalSignOutAndRepublication…, AnAuthorityOutage… | organization switch does not exist (MO-2); the Authority first-content guard after revocation is exercised only indirectly (cancel after orphans; no further commit) |
| 15 archive authenticity and integrity | ArchiveAndDocument.AnUnchangedRebuild… (substituted statement, forged manifest, altered signature, missing/extra/duplicate/reordered entries, tampered document bytes), AnotherOrganizations… | an unknown signing key would need a second key pair (not configured on the stack) |
| 16 hostile BusinessDb | HostileDatabase (11 bound-input rewrites; re-pointed authorization; forged outcomes; forged completion; forged duplicate choice; expanded item set; row index; target version; layout; requester) | — |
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
| Crashes: mid-batch orphans (resume after rebind; cancel), record commit vs ledger entry (resume; cancel; sweeper expiry with erasure) | `C13ImportCrashRecoveryTests` |
| Two tabs (one session) on two API instances, second sign-in, open-job limit on both instances, pacing 5·t + 25 across concurrent jobs from Authority commit instants, another organization not blocked | `C13ImportConcurrencyAndPacingTests` |
| Hostile input | `C13ImportHostileInputTests`, `C13ImportArchiveAndDocumentTests` |
| Hostile DB modification and false-incident prevention (every legitimate-flow test asserts zero `Import*` incidents) | `C13ImportHostileDatabaseTests` and all classes |
| Archive and documents (ES256 with the pinned key, tamper before rows, same organization and requester, real scanner, ciphertext, key purposes, ordered versions, bounded chunks with API memory observed, expired upload session, resume from evidence without re-traversal, DOC-MO1 missing staged objects) | `C13ImportArchiveAndDocumentTests` |
| Audit and reports | `C13ImportAuditAndDuplicateTests`, `C13ImportCrashRecoveryTests` (expiry, erase), `C13ImportAuthorityContractTests` (erase) |
| Regression classes named by §12 (`DocumentTests`, `DocumentEncryptionAuditTests`, `C10DownloadRecheckTests`, a record-creation class, `C10ShareLifecycleTests`, `ParentChildTests`, `C11NotificationTests`, `FieldSearchExecutionTests`, `C12ExportArtifactTests`) | existing classes in other groups; run them in the same release run |

## 4. Product correction pending (marked in the code)

`C13ImportCrashRecoveryTests.ACrashBetweenARecordCommitAndItsLedgerEntryIsRecoveredByResumeCancellationOrExpiry` rows `cancel` and
`expiry` assert the corrected behaviour another worktree is implementing (cancellation and the sweeper's expiry backfill the duplicate
ledger from Authority evidence; §3.14 "Residual"): the ledger entry of the committed record exists and a later import of the same source
key is flagged (`Ledger` collision). Until that correction is integrated these two rows are expected to fail at those assertions; adjust
them to the final product behaviour, never weaken them to the residual.

## 5. Observations recorded rather than asserted

- The raw defective evidence request: the current Authority's JSON options do not set `UnmappedMemberHandling.Disallow`, so the extra
  `import_authorization_id` is expected to be ignored and the job's own authorization returned; the test records the status and asserts
  only that no other authorization is ever returned.
- The API container's memory during the 18 MiB document import (`docker stats`), next to a hard assertion of the 4 MiB chunked transfer.
- The terminal state after an expanded item set plus row-index and target-version rewrites (the safety properties are asserted).
- The upload-session count after an expired session (the version count and single commit per version are asserted).

## 6. Expected run order and duration (one fresh stack, sequential; estimates, not measurements)

| Order | Class | Tests | Estimate |
|---|---|---|---|
| 1 | C13ImportMigrationTests | 5 | 4 min |
| 2 | C13ImportAuthorityContractTests | 3 | 9 min (one sweeper wait) |
| 3 | C13ImportDryRunTests | 6 | 7 min |
| 4 | C13ImportAuthorizationTests | 7 | 8 min |
| 5 | C13ImportHostileInputTests | 12 | 10 min (100 MiB source) |
| 6 | C13ImportHostileDatabaseTests | 15 | 13 min |
| 7 | C13ImportExecutionRecoveryTests | 5 | 10 min (Authority stop/start) |
| 8 | C13ImportConcurrencyAndPacingTests | 2 | 6 min |
| 9 | C13ImportArchiveAndDocumentTests | 8 | 20 min (exports, scanner, 18 MiB document) |
| 10 | C13ImportAuditAndDuplicateTests | 3 | 4 min |
| 11 | C13ImportCrashRecoveryTests | 5 | 22 min (API kill/restart, 120 s dead lease, sweeper) |
| 12 | C13ImportUpgradeTests | 1 | 10–20 min (two image builds from `f97e15f5`) |

About 2 to 2.5 hours for the group, plus stack setup and the regression classes; the crash and upgrade classes are last because they kill
the API and build images. Run per class with `--filter-class` (or the `imports` group) on a stack started with
`docker compose -f compose.yaml -f compose.security-test.yaml --env-file .env up -d --build --wait` (`infrastructure/docker`); check that
port 5173 belongs to no developer stack before any Playwright step.
