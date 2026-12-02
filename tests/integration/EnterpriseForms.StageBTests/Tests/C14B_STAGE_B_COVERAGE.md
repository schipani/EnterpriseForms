# Phase C14b focused Stage B coverage (organization catalogues and availability)

Design: `docs/architecture/PHASE_C14B_WP0_ORGANIZATION_CATALOGUES_PROPOSAL.md` (§6 acceptance criteria AC-C14b-01 to AC-C14b-28, §11
verification design), with the orchestrator dispositions of the delta review (M1–M12, m1–m13), the targeted re-review (CM-1, CM-2, X-1,
m-1 to m-7) and the L-AUTH AI review (M-5: the catalogue head protocol on a real AuthorityDb). Authored by verification lane L-SB. The tests
were **not run by the lane** (the lane brief forbids Docker and Stage B); the orchestrator runs them serially, release-testing only (C-131),
on a fresh isolated security-test stack. Nothing here is a production or certification claim. This is an AI-authored test plan, not an
independent review.

12 classes, 53 tests (discovery count of the Release build). Shared helpers: `C14bCatalogueSupport.cs` (`C14bCatalogue`, no tests).

| Class | Tests | Main ACs | Notes |
|---|---:|---|---|
| `C14bMigrationTests` | 4 | 01, 20 | Seeds and persisted top-level order; fresh schema naming, grants and guards; the product bootstrap of an existing organization; upgrade from `main` `919b6394` (builds the pre-C14b API image: slow) |
| `C14bAuthorityCatalogueProtocolTests` | 10 | 11, 20, 25 (L-AUTH M-5) | Real AuthorityDb: bootstrap, prepare/commit/finalize, single pending, idempotency, multi-head CAS, invariants, abandonment, workload-only outcomes, mismatch reports, guard triggers (administrator, rolled back), runtime grants, content fence immutability, CM-1 crash windows, forged marker, RecoveryBlocked and the dual-approved operator reconciliation |
| `C14bAvailabilityScenarioTests` | 6 | 03–10, 19 | The nine §4G scenarios |
| `C14bWritePathTests` | 5 | 06, 08, 18 | Every write path of §3.6; system operations copy verbatim; contributor hidden-parent non-disclosure |
| `C14bDependentMappingTests` | 3 | 13, 26 | Global Country → Province, repeating occurrences, m10 placement, organization associations and removal, list defaults |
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
