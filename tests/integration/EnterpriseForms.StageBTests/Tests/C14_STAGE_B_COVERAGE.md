# Phase C14 focused Stage B coverage (localization and multilingual forms)

Design: `docs/architecture/PHASE_C14_WP0_LOCALIZATION_PROPOSAL.md` (§6 acceptance criteria, §11 required targeted verification).
Group: `localization` in `stage-b-groups.json` (14 classes, 28 tests; three added at the C14 closure, see below). Every class runs alone
(`-Class`); release-testing only (C-131),
on a fresh isolated security-test stack. Authored by verification lane L-SB; the tests were **not run by the lane** (no Docker in the
lane brief). The orchestrator ran all 11 classes with 28 regression classes (39 classes, 191/191 tests passed at `97ae42cd`; backend
unchanged to the PR head); results are recorded in WP-0 §17. Nothing here is a production or certification claim.

## Map from the brief and §11 to the tests

| # | Requirement (brief / §11) | Class → test | Notes |
|---|---|---|---|
| 1 | Fresh schema: `BusinessC14FormDefinitionTranslations` applied last; columns, constraints, partial unique index, guard trigger and function, runtime grants (no DELETE/TRUNCATE, no identity-column UPDATE), RLS parity with `form_definitions`; no Authority migration | `C14LocalizationSchemaTests` (3 tests) | Guard exercised as the runtime role and as the hostile DBA (triggers enabled), every probe rolled back (AC-C14-22) |
| 1 | Upgrade from pre-C14 `d67626f0` with existing rows: only the C14 migration applied; existing form gets `en` / revision 1; a stored v2 layout and its schema version unchanged byte for byte; upgraded schema equals the fresh one | `C14LocalizationUpgradeTests` | Builds the pre-C14 API image from a temporary worktree (slow). Rows are copied from the live stack (pre-C14 columns only) with `session_replication_role = replica` |
| 1 | Existing v1/v2 published versions keep the digest the Authority registered | — (contract) | No API path of this branch writes a v1/v2 version on the live stack; the codec property (v1/v2 re-serialize byte for byte) is `C14FormsLegacyLayoutVectorTests`. Stage B covers: stored v2 layouts untouched by the upgrade; published v3 versions untouched by later drafts and restores (digest unchanged) |
| 2 | Draft save v3 with translations in all nine non-source languages (incl. `ar`, `hi`, `zh-Hans`, `ru`); NFC; ZWJ/ZWNJ kept; publish freezes translations; option translations draft → snapshot; later drafts never change a version | `C14FormTranslationTests.ADesignerSaves…` | Also: stored record values (option key, entered text) unchanged |
| 2 | Bidi / Cf / control / markup / same-as-source / unsupported or regional language / empty / too long / bad digest / v2 with translations / unknown or foreign option / option translations on a text field — `LAYOUT_INVALID` + reason + typed parameters, nothing stored; ZWNJ/ZWJ accepted | `C14FormTranslationTests.RefusedTranslations…` | Code points U+202E, U+200F, U+200E, U+061C, U+2066, U+2069, U+202A, U+00AD, U+FEFF, U+2060, U+0007 |
| 2 | Restore round trip byte-identical (incl. option translations rebuilt into the draft); same Authority digest | `C14FormTranslationTests.ARestoredVersion…` | |
| 2 | Source language other than `en` (Spanish): translation into the source refused, `en`/`fr` accepted, unsupported source refused | `C14FormTranslationTests.AFormWithASpanishSource…` | Server side of "source-language fallback" |
| 3 | Comparison aspects with `languageCode` (D9-9a); publish impact `sourceLanguage` + per-language completeness; translation-only draft publishable; `FORM_TRANSLATIONS_PUBLISHED` with codes and counts only | `C14VersionComparisonTests.ATranslationOnlyDraft…` | Also: no source or translated text in any audit row of the form |
| 3 | Translation-only publish keeps the Authority's registered field entries and the Active search approval; search still runs | `C14VersionComparisonTests.ATranslationOnlyPublish…` | Search success may be transiently `SEARCH_SNAPSHOT_CHANGED` / `SEARCH_VERIFICATION_UNAVAILABLE` on this stack (300 s sweep, BH-1), as in `FieldSearchApprovalTests`; never `SEARCH_FIELD_NOT_ALLOWED` |
| 4 | Partial share recipient: record view and share-editor edit layout carry no label, text, option translation or language of hidden fields/options/sections; no `sourceDigest`; history, version view and restore preview closed (404/403) to a partial reader; form definition and name map closed | `C14TranslationProjectionTests` (3 tests) | Owner (form user without design) gets every translation without digests (projection, history version view, form detail); only design authority sees `sourceDigest` |
| 5 | v3 layout digest registered at the Authority equals SHA-256 of the canonical serialization (pure ASCII, pinned encoder) and the stored layout; the Authority's own business-digest comparison (C13 import approval) accepts it; a hostile rewrite of one translation is refused | `C14LayoutIntegrityTests` | Read-time verification of translations is the G21 gap (§3.9) and is deliberately not asserted |
| 6 | Name translations: design authority (404 otherwise, incl. another organization); `If-Match` 428/412 (stale and weak); validation reasons; soft removal and re-add as a new row; source-changed after rename; source-language change keeps rows (`sameAsSource`); audit with codes only | `C14NameTranslationTests.TheMapNeeds…` | |
| 6 | `formNameTranslations` on catalog, record list, record view and notifications only for visible forms; none for a hidden form or another organization; none after revocation | `C14NameTranslationTests.FormNameTranslationsAppear…` | Dashboard, audit explorer, sharing, imports/exports surfaces: contract tests (`C14TextFormNameTests`) and Playwright |
| 7 | Business refusals: `title` = code, `reason`, typed `reason_parameters`, `correlation_id`, no exception text; authorization refusals not refined (same 404 for foreign and absent) | `C14ProblemDetailsTests.BusinessRefusals…` | |
| 7 | Framework 404 / 405 / 415 / 401 codes with fixed generic detail; malformed JSON → `INVALID_REQUEST` without parser text | `C14ProblemDetailsTests.FrameworkResponses…` | |
| 7 | Unhandled 500 has no exception text | — (contract) | **Not covered in Stage B:** the stack has no Testing-only hook that raises an unhandled exception (`X-Testing-Fault` raises a business 503 `TESTING_FAULT_INJECTED`). Covered by `C14TextProblemDetailsTests`. Not added as a skipped test (the CI skip allowlist forbids unreviewed skips) |
| 8 | Language preference persistence through `/api/v1/me/preferences`; one person in two organizations; OrganizationDefault re-resolves per organization; Explicit never overwritten by an organization change; separate revisions; ten languages valid, regional tags refused | `C14LanguagePreferenceTests` | The second organization binds the same issuer/subject through the operator bootstrap |
| 9 | Deterministic exports: identical record values, field manifest and layout bytes whatever the requester's language; source labels in manifest and CSV header; values unaltered; layout without `sourceDigest` | `C14ExportLabelTests.ExportsKeepSourceLabels…` | |
| 9 | Manifest records `labelLanguage` = the form's source language (OD-C14-8 A) | `C14ExportLabelTests.TheExportManifestRecordsTheLabelLanguage…` | The request filed in `docs/architecture/c14-handoff/requests-l-sb.md` was implemented (`ExportGenerationService` writes `labelLanguage`); the test passed in the orchestrator's run |
| 10 | Sharing regression on a v3 form (field scope, revocation, other organization) | `C14RegressionTests.SharingAndRevocation…` | |
| 10 | Search regression on a v3 form (stored values only, a label is not a search term, refusals unchanged) | `C14RegressionTests.FieldSearchOnAMultilingualForm…` | Same transient-code tolerance as row 3 |

## Added at the C14 closure (owner assignment of 2026-12-01; lane L-AC-BE; run by the orchestrator)

| # | Requirement | Class → test | Notes |
|---|---|---|---|
| 11 | AC-C14-09: the search builder's capabilities, version comparison, publish impact, a manager's projection, share list, share details and effective scope carry no translation, language or digest of an unauthorized field, option or section | `C14ProjectionLeakTests` (3 tests) | Searcher, user without search permission, designer, owner, share reader, administrator |
| 12 | AC-C14-13: values, an uploaded document (SHA-256, original file name) and audit evidence (stored description, user-entered reason as UTF-8 bytes) read back unaltered under `en`/`fr`/`ar` preferences, `Accept-Language` and `formLang`/`lang` queries | `C14UnalteredContentTests` | |
| 13 | AC-C14-25 (API level): interleaved reads in two organizations resolve only the active organization's defaults (`no-store`, per-organization ETag); another organization's revision is refused (412) | `C14OrganizationPreferenceIsolationTests` | The browser two-organization case needs organization switching (MO-2; design §12) |

**Closure runs (focused classes; isolated security-test stack; images rebuilt for each batch):** the four R-BF-10-affected classes
(`C14FormTranslationTests`, `C14LocalizationUpgradeTests`, `C14LayoutIntegrityTests`, `C14NameTranslationTests`) 9/9 at `c021b153` and 9/9
again at `2761278d` (after AI-review fixes m-1/m-2); the three new classes with `C11AccessRequestTests` (typed `CommandRejected` fix),
`C14VersionComparisonTests`, `FormVersionComparisonTests` (comparison `LabelMissing` fix) and `C14LanguagePreferenceTests` 16/16 at
`54c176da`. The other classes were not re-run (the closure assignment forbids repeating all 39): the closure's backend changes (R-BF-10
title codec, PX-C14-1 scope disposal, `CommandRejected`, `LabelMissing`) touch paths those classes use, and are covered instead by the
classes above, the .NET contract and Authority suites and the browser regression cycle (WP-0 §18.6). Their last run is the 191/191 of WP-0
§17.

## Playwright-only parts (orchestrator, `src/frontend/e2e/**`)

- Cross-tab synchronization of the preference and the Console language choice (AC-C14-02); no stale formatting after an organization
  change in the browser (AC-C14-25 client half).
- Platform Console localization (AC-C14-21) — Stage B has no Console surface beyond the existing `PlatformConsoleStackTests`.
- Right-to-left rendering of an Arabic form (`dir="rtl"`, mirrored grid, logical spacing, tab order, `<bdi>` isolation; AC-C14-18).
- Independent form display language (selector from the authorized projection, `formLang` URL state, four EN/FR combinations; AC-C14-20)
  and the §4F per-text fallback chain with `lang`/`dir` marking (AC-C14-05, -10, -23). Stage B proves the server inputs: projections
  carry only authorized languages (row 4) and the Spanish-source layout (row 2).
- Rendered interface language, browser without a supported locale (AC-C14-24), language pickers with native names (AC-C14-26; Stage B
  checks the catalog serves ten distinct native names), PG-036, axe at 320/768/1440 px and 200%/400% zoom.

## Running

`scripts/dev/stage-b.ps1` with the group `localization`, or one class with `-Class C14…Tests`. The classes need the security-test
overlay only (no `stackEnvironment`). `C14LocalizationUpgradeTests` builds a Docker image (several minutes) and creates and drops a scratch
database and a temporary git worktree.
