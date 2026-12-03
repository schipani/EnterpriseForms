# Phase C14b focused Stage B coverage (organization catalogues and availability)

Design: `docs/architecture/PHASE_C14B_WP0_ORGANIZATION_CATALOGUES_PROPOSAL.md` (§6 acceptance criteria AC-C14b-01 to AC-C14b-28, §11
verification design), with the orchestrator dispositions of the delta review (M1–M12, m1–m13), the targeted re-review (CM-1, CM-2, X-1,
m-1 to m-7) and the L-AUTH AI review (M-5: the catalogue head protocol on a real AuthorityDb). Authored by verification lane L-SB. The tests
were **not run by the lane** (the lane brief forbids Docker and Stage B); the orchestrator runs them serially, release-testing only (C-131),
on a fresh isolated security-test stack. Nothing here is a production or certification claim. This is an AI-authored test plan, not an
independent review.

12 classes, 55 tests at the final run (53 when authored; the PD-1 reorder/re-save test and the blocked-command release test were added later). Final results: below. Shared helpers: `C14bCatalogueSupport.cs` (`C14bCatalogue`, no tests).

| Class | Tests | Main ACs | Notes |
|---|---:|---|---|
| `C14bMigrationTests` | 4 | 01, 20 | Seeds and persisted top-level order; fresh schema naming, grants and guards; the product bootstrap of an existing organization; upgrade from `main` `919b6394` (builds the pre-C14b API image: slow) |
| `C14bAuthorityCatalogueProtocolTests` | 11 | 11, 20, 25 (L-AUTH M-5) | Real AuthorityDb: bootstrap, prepare/commit/finalize, single pending, idempotency, multi-head CAS, invariants, abandonment, workload-only outcomes, mismatch reports, guard triggers (administrator, rolled back), runtime grants, content fence immutability, CM-1 crash windows, forged marker, RecoveryBlocked and the dual-approved operator reconciliation; a blocked command releases its rows so the reconciliation rebuild finalizes (PD-1 follow-up) |
| `C14bAvailabilityScenarioTests` | 6 | 03–10, 19 | The nine §4G scenarios |
| `C14bWritePathTests` | 5 | 06, 08, 18 | Every write path of §3.6; system operations copy verbatim; contributor hidden-parent non-disclosure |
| `C14bDependentMappingTests` | 4 | 13, 26 | Global Country → Province, repeating occurrences, m10 placement, organization associations and removal, reordering and re-saving without a wedge (PD-1), list defaults |
| `C14bPolicyRaceTests` | 5 | 11 | `PauseBeforeContentCommit` fault (record and import commits), settings vs policy CAS race, Committed-not-Finalized refusals (record save, new command, preference, export) |
| `C14bTenantIsolationTests` | 2 | 04, 14 | Conflicting policies, lists, associations and affinities; cross-tenant ids, cycles (own and through global edges), canonical codes |
| `C14bCatalogueAuthorizationTests` | 3 | 15, 28, 07 (M10 unreadable) | Owner-only management; no record/design authority; the OD-C14b-9 C boundary |
| `C14bHostileCatalogueTests` | 11 | 02, 25 | Theory of 8 hostile row kinds; tampered staged candidate; reference and global list rows (restarts the business API processes); stated residuals demonstrated |
| `C14bVersionComparisonTests` | 1 | 16 | D9-9b comparison aspect and publish-impact notices |
| `C14bLanguageAvailabilityTests` | 2 | 17 | M9 designer translations and source language; default language and `en` |
| `C14bPerformanceMeasurementTests` | 1 | 27 | `[Trait("Category","Benchmark")]`; p50/p95/p99 to the test output and `artifacts/perf/c14b-performance.txt` |

## AC map

| AC | Stage B evidence (class → test) | Not in Stage B (other verifier) |
|---|---|---|
| AC-C14b-01 | `C14bMigrationTests.TheReferenceCataloguesAreSeeded…` (counts CA 13 / US 57 / MX 32 = 102, 10 languages in order, 321 zones, 93 sourced mappings, presets, top-level order CA, Europe, MX, US with Europe a region, French names, zone.tab-only Canadian tier) | Reference vectors and `validate_reference_data.py` (contract/CI) |
| AC-C14b-02 | `C14bHostileCatalogueTests` (all; reference, global list, policy, default, dependency, affinity, list configuration; incident in the triage store and RecoveryBlocked at the Authority; never served; no silent repair); reconciliation: `C14bAuthorityCatalogueProtocolTests.ARevertedCommittedChange…` | `catalogIntegrityUnverified` on record reads (m3) is asserted only indirectly (projection checks in `C14bAvailabilityScenarioTests`); a dedicated read-under-blocked-head test is a gap (see below) |
| AC-C14b-03 | `C14bAvailabilityScenarioTests.Scenario1And2…` | Playwright |
| AC-C14b-04 | `C14bAvailabilityScenarioTests.Scenario1And2…`, `C14bTenantIsolationTests.TwoOrganizations…` | — |
| AC-C14b-05 | `C14bAvailabilityScenarioTests.Scenario3To5…` (stored value and item unchanged, `availabilityStatus`, `reason` + `cause`) | Renderer marker: vitest, Playwright |
| AC-C14b-06 | `C14bAvailabilityScenarioTests.Scenario3To5…`, `C14bWritePathTests.SubmissionAndRestore…` | — |
| AC-C14b-07 | `C14bAvailabilityScenarioTests.Scenario6…` (atomic default replacement, empty catalogue, `en`, M10 named), `C14bCatalogueAuthorizationTests.ARequiredFieldOfAnUnreadableForm…` (M10 unnamed), `C14bAuthorityCatalogueProtocolTests.MultiHead…` | — |
| AC-C14b-08 | `C14bWritePathTests` (all), `C14bAvailabilityScenarioTests.Scenario7…` (preferences, BrowserDefault) | Notice rendering: vitest, Playwright |
| AC-C14b-09 | `C14bAvailabilityScenarioTests.Scenario8…` | — |
| AC-C14b-10 | `C14bAvailabilityScenarioTests.Scenario9…` (428/412, idempotency, lost update, audit codes without reason text, refusal audited) | Audit explorer UI reads the same projection rows (`AuditExplorerTests`) |
| AC-C14b-11 | `C14bPolicyRaceTests` (all), `C14bAuthorityCatalogueProtocolTests.APreparedCommand…` and `.MultiHead…` | Authority fence unit tests |
| AC-C14b-12 | Partial: `C14bAvailabilityScenarioTests.Scenario1And2…` (tier, database order, `effectiveSortOrder`, default not moved), `C14bTenantIsolationTests` (affinity override tiering), `C14bMigrationTests` (zone.tab-only mapping facts) | Contract and vitest (full ordering rules) |
| AC-C14b-13 | `C14bDependentMappingTests` (first two tests), `C14bWritePathTests.Creation…` (group occurrence) | Client clearing of an incompatible child: Playwright |
| AC-C14b-14 | `C14bTenantIsolationTests.CrossTenantReferences…` | — |
| AC-C14b-15 | `C14bCatalogueAuthorizationTests.OnlyTheOrganizationOwner…`, `C14bAuthorityCatalogueProtocolTests.OnlyAPreparedCommand…` | Authority tests |
| AC-C14b-16 | `C14bVersionComparisonTests` | vitest |
| AC-C14b-17 | `C14bLanguageAvailabilityTests` (both) | vitest, Playwright |
| AC-C14b-18 | `C14bWritePathTests.AContributorIsBlocked…` (no hidden parent, no `IncompatibleWithParent` outside the projection), `C14bCatalogueAuthorizationTests` (unreadable form ≡ nonexistent, M10 without disclosure), `C14bTenantIsolationTests` | Value-count rules for Confidential fields: contract |
| AC-C14b-19 | Fingerprint (`StoredStateFingerprint`: every `field_*`/history/group table row, published layouts, field options, Authority content heads) equal before/after in `Scenario3To5`, `Scenario8`, `C14bDependentMappingTests.AnOrganizationAssociation…`, `C14bHostileCatalogueTests` | — |
| AC-C14b-20 | `C14bMigrationTests` (fresh schema, grants, guards, product bootstrap, upgrade), `C14bAuthorityCatalogueProtocolTests.BootstrapRegisters…` | Naming and signed-column registry tests (contract/CI) |
| AC-C14b-21 | — | vitest, Playwright (axe at 320/768/1440 px, 200%/400%) |
| AC-C14b-22 | — | Catalogue parity, lint, spelling check, C-233 process record |
| AC-C14b-23 | `OrganizationOnboardingStackTests` sends the explicit Canadian defaults on every create and asserts that initialization registered all twelve heads (baseline provenance `Command`, Finalized at revision 1) with ORGANIZATION_DEFAULTS from the confirmed defaults | Console vitest (editable preview), Playwright |
| AC-C14b-24 | — | vitest, Playwright |
| AC-C14b-25 | `C14bAuthorityCatalogueProtocolTests` (CM-1 windows, forged marker, reverted committed change, guards, recovery lock indirectly through single pending), `C14bHostileCatalogueTests` (rollback, staged candidate) | Cross-language vectors (contract/CI) |
| AC-C14b-26 | `C14bDependentMappingTests.TheOrganizationListDefault…` (served only when available and parent-compatible; never stored server-side; submitted value validated) | Renderer preselection: vitest, Playwright |
| AC-C14b-27 | `C14bPerformanceMeasurementTests` | — |
| AC-C14b-28 | `C14bCatalogueAuthorizationTests.FieldOptionOverlays…` (direct vs team grant, unreadable ≡ nonexistent, published-only for create_record, draft-only refused, revocation between prepare and commit, cannot re-enable a designer-deactivated option, orphan count only, audit) | Authority tests, vitest |

## Stated residuals demonstrated, not claimed closed

`C14bHostileCatalogueTests.StatedResiduals…`: (1) `field_options` list links are unsigned until G21 (a DBA re-pointing the copied option's
`option_list_item_id` escapes a `LIST_OPTION` disable for new writes — the test asserts the residual is still present and must be updated
when G21 closes it); (2) `user_preferences` are unsigned (a DBA-stored disabled Explicit value is shown as disabled and blocks the next
save). The business-only check race (m-2) and the preference residual are covered by their pending-state refusals only: the instant between
check and commit is not deterministically reproducible on the stack.

## Known gaps of this Stage B set

- m12 is asserted twice: prevention (runtime grants and the schema-owned guards with triggers enabled, `C14bMigrationTests`) and detection of a write with the triggers disabled (reference digest, `C14bHostileCatalogueTests`, global list item and global dependency).
- Existing classes updated for the C14b settings ETag (the ORGANIZATION_DEFAULTS head revision, read from the GET): `RegionalPreferencesTests`, `C14LanguagePreferenceTests`, `C14OrganizationPreferenceIsolationTests`.
- `catalogIntegrityUnverifiedTypes` on a record read while a head is blocked (m3) is not asserted in a dedicated test.
- The reference-row test restarts `api` and `api-secondary`; the worker process is not restarted: it does not serve catalogue lookups, and its catalogue recovery pass keeps its own snapshot verified at its start.
- `CrashAfterCommandCommit` (the Authority's catalogue fault point) is not armable through `/operator/fault-injection` (not in the allowed
  fault list), so the Authority-side crash is simulated by driving prepare/commit directly and placing the business rows by SQL.

## Final results (C-236; orchestrator runs; release-testing authorization of the owner assignment of 2026-12-02, C-131)

All runs on the isolated security-test stack, `-Class`, serial. Evidence logs and summaries are in the orchestrator's run directory (not
committed); the design record is `PHASE_C14B_WP0_ORGANIZATION_CATALOGUES_PROPOSAL.md` §18.6.

| Run | Head | Result |
|---|---|---|
| Attempt | `66f9c735` | Stack build failed: the Platform Console image lacked the Domain project (fixed `c6738da3`) |
| b1 (fresh) | `c6738da3` | Platform Console 7/7; C14b 33/53 — Migration 2/4, Protocol 9/10, Availability 4/6, WritePath 3/5, DependentMapping 3/3, PolicyRace 3/5, TenantIsolation 2/2, Authorization 3/3, Hostile 2/11, VersionComparison 0/1, LanguageAvailability 1/2, Performance 1/1. Triage: 4 product defects (verified-state cache deferred detection; import approval availability; designer `FIELD_OPTION` pre-check; import content not fenced on `TIME_ZONE`) and 11 test defects (several failures shared a cause), fixed in `5ec1e3bf` and `7ce8e3ba` |
| Triage reruns (bounded, reused stack) | `5ec1e3bf`…`7ce8e3ba` | Every C14b class passed on its latest rerun; Platform Console 0/7 on the reused stack (`PLATFORM_JOURNAL_BEHIND_ARCHIVE` after rebuilds; it passes on fresh stacks) |
| b2 (fresh; 31 classes) | `7ce8e3ba` | Platform Console 7/7; C14b 52/53 (Hostile 10/11: attacker SQL command line too long — test infrastructure); regression 71/74 over 18 classes (Dropdown 2/3: global lists now listed; C13ImportUpgrade 0/1 and C13ImportMigration 4/5: stale "C13 migrations last" assertions) — all four test defects, fixed in `86ff4965`; reruns Hostile 11/11, Dropdown 3/3, C13ImportUpgrade 1/1, C13ImportMigration 5/5. Passing regression classes: OrganizationOnboarding 6/6, OptionAvailabilityCorrection 2/2, RegionalPreferences 3/3, C14LanguagePreference 1/1, C14OrganizationPreferenceIsolation 1/1, FormVersionComparison 1/1, C14VersionComparison 2/2, RecordRestore 11/11, C14FormTranslation 4/4, C14LocalizationSchema 3/3, C14LocalizationUpgrade 1/1, C13ImportDryRun 8/8, C13ImportExecutionRecovery 5/5, C13ImportConcurrencyAndPacing 2/2, FieldSearchExecution 15/15 |
| PD-1 lane (reused stack) | up to `d2ae17d3` | Protocol 10/10 then 11/11, Availability 6/6, DependentMapping 4/4, Hostile 11/11 |
| **b3 (fresh) — final** | **`d2ae17d3`** | **All green, 17 classes, 76/76:** Platform Console 7/7; Migration 4/4, Protocol 11/11, Availability 6/6, WritePath 5/5, DependentMapping 4/4, PolicyRace 5/5, TenantIsolation 2/2, Authorization 3/3, Hostile 11/11, VersionComparison 1/1, LanguageAvailability 2/2, Performance 1/1 (12 C14b classes 55/55); OrganizationOnboarding 6/6, Dropdown 3/3, OptionAvailabilityCorrection 2/2, RegionalPreferences 3/3 |

`C14bPerformanceMeasurementTests` at `d2ae17d3` (Development/Test stack, verification enabled, one client): `GET catalog/time-zones` n=40
p95 24.9 ms; `GET lists/{id}/options?parent` n=40 p95 13.8 ms; `GET policies TIME_ZONE` n=40 p95 67.6 ms; `PATCH record` (option fields)
n=20 p95 664.1 ms. Not a PB-09 load test.

**Not rerun after `7ce8e3ba`:** the C13 import, C14 localization, RecordRestore, version-comparison and FieldSearchExecution classes (latest
evidence: b2 and the `86ff4965` reruns). The gaps listed above (a dedicated read-under-blocked-head test for m3; the Authority-side crash
simulated by driving prepare and commit directly) remain. No result here is an acceptance, an independent review or staging evidence.
