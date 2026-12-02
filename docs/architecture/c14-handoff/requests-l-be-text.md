# C14 — requests from L-BE-TEXT to other owners

Lane L-BE-TEXT cannot edit these files; the orchestrator routes each request to its owner.

## To the orchestrator

1. **Regenerate** `contracts/openapi/enterprise-forms-v1.json` and the generated client (`packages/api-client`) after merging the
   L-BE-TEXT phase-1 commit. The diff is additive: the `ProblemDetails` schema gains `reason` (string|null) and
   `reason_parameters` (object|null, values string|integer|boolean); `RecordVersionItemResponse` gains `changeKind` (string|null)
   and `restoredFromVersion` (integer|null). L-BE-TEXT did not commit the regenerated contract.

## To L-I18N

2. **Catalog entries** for every row of `docs/architecture/c14-handoff/be-text-codes.md` (code titles; reasons once phase 2 adds
   them) in `en` and `fr`. New framework codes not yet in `packages/app-runtime/src/errors.ts`: `INTERNAL_ERROR`,
   `METHOD_NOT_ALLOWED`, `NOT_ACCEPTABLE`, `REQUEST_TIMEOUT`, `CONFLICT`, `PRECONDITION_REQUIRED`, `REQUEST_TOO_LARGE`,
   `UNSUPPORTED_MEDIA_TYPE`, `RATE_LIMITED`, `SERVICE_UNAVAILABLE`, `REQUEST_REFUSED`. Before C14 the framework answered with titles
   such as `Not Found`, `Unauthorized` or `Bad Request`; it now answers with these codes (and `NOT_FOUND`, `UNAUTHORIZED`,
   `FORBIDDEN`, `INVALID_REQUEST`, `CSRF_TOKEN_INVALID`).
3. **Problem shape in the client** (`packages/work-queue` `ProblemDetails`, `packages/app-runtime` `presentError`): read the optional
   `reason` and `reason_parameters` extensions; render the reason sentence from the catalog with the parameters inserted as text
   (types: number, boolean, key, code, id); tolerate a missing parameter (the server drops a value that is not of its type's
   shape); never display `detail` when the code is catalogued.
4. **Record history** (via L-WEB-1, `features/form-records`): render `changeKind` (+ `restoredFromVersion`) from the catalog
   instead of `actionLabel`; the kinds are listed in the handoff file's "Record history change kinds" section.

## To L-BE-FORMS

5. **Carry the reason when re-wrapping** a caught `BusinessException` in FormDesigner
   (`Features/FormDesigner/Publication/FormDesignerHandlers.AuthorityRegistration.cs` around line 124 wraps an Authority refusal; any
   site that rethrows a caught `BusinessException` with another detail or field keys should set `Reason = ex.Reason`).
6. **`be-forms-codes.md`** must list (at least) these FormDefinitions/FormDesigner-only codes found by the scan on `d67626f0`:
   `CLASSIFICATION_BELOW_FLOOR`, `DECLASSIFICATION_REQUIRED`, `DRAFT_REVISION_CONFLICT`, `FIELD_KEY_EXISTS`, `FIELD_KEY_IMMUTABLE`,
   `FIELD_PROTECTION_DOWNGRADE_REFUSED`, `FIELD_PROTECTION_REQUIRED`, `FIELD_REVISION_CONFLICT`, `FIELD_TYPE_IMMUTABLE`,
   `FORM_DEFINITION_MODIFIED_CONCURRENTLY`, `GROUP_KEY_EXISTS`, `IDEMPOTENCY_KEY_REQUIRED`, `LAYOUT_INVALID`,
   `MIGRATION_IN_PROGRESS`, `MIGRATION_NOT_RETRYABLE`, `NO_DOWNGRADE_TO_CANCEL`, `NO_DRAFT`, `NO_DRAFT_CHANGES`,
   `NO_PROTECTION_CHANGE`, `NO_PROTECTION_DECISION`, `OPTION_LIST_EXISTS`, `OPTION_LIST_REVISION_CONFLICT`,
   `OPTION_MANAGED_BY_LIST`, `PLAINTEXT_DOWNGRADE_NOT_PERMITTED`, `PLAINTEXT_NOT_PERMITTED`, `RECONCILIATION_IN_PROGRESS`,
   `RELATIONSHIP_CYCLE`, `RELATIONSHIP_KEY_EXISTS`, `VERSION_CONFLICT`. Use the same table layout as `be-text-codes.md` (section
   `## Codes and reasons`, columns Code | Reason | Parameters | English meaning | Owner lane); the scan
   (`C14TextCoverageScanTests.FormsFeatureCodesAndReasonsAreListedInAHandoffList`) is skipped until the file exists and enforced
   afterwards. Write reasons as one fluent `ErrorReason.Of("…").Key("…", …)…` expression with literal names so the scan reads them.

## Phase 2 (L-BE-TEXT phase 2 commit)

7. **To L-BE-FORMS:** `AuditActions.FormTranslationsPublished` and `AuditActions.FormDefinitionTranslationsUpdated` now exist in
   `Domain.Features.Audit.AuditActions` (identical values) with catalog entries in `AuditEventCatalog` that show exactly the metadata
   keys your writers record (`versionNumber`, `sourceLanguage`, `previousSourceLanguage`, `translationLanguages`,
   `translationLanguageCount`, `translatedTextCount`, `translatableTextCount`, `changedTranslationCount`; `languagesAdded`,
   `languagesChanged`, `languagesRemoved`, `previousNameSourceLanguage`, `nameSourceLanguage`, `nameTranslationsRevision`). The
   catalog shows comma-separated code lists (`"fr,es"`) as lists. Replace `FormTranslationAuditActions` with these constants and delete
   it, as your own comment plans. `AuditExplorerTests.EveryCatalogKeyExistsAtSomeCallSite` checks the keys against the writers as soon
   as they name the actions.
8. **To L-I18N (and L-WEB-2/L-WEB-1):** catalog entries for the new handoff rows: about 134 reason rows (`## Codes and reasons`), 126
   audit actions (`## Audit actions`), the metadata key labels (`## Audit metadata keys`, with per-action labels for `revision`,
   `returnedCount`, `registrationSource`), and the presentation codes (`## Audit and history presentation codes`: withheld policy codes,
   description sources, statement codes, history actor name kinds). Clients should render `reason`/`reason_parameters`,
   `blockedSubReason`, `RestoreValidationResponse.reason`, `policyCode`, `descriptionSource` (mark `StoredEvidence` text `lang="en"`),
   the statement codes and `actorNameKind`; the English fields stay as deprecated fallbacks until the switch.
9. **To the orchestrator:** regenerate the OpenAPI contract and the client again (phase 2 adds `ErrorReasonResponse`,
   `RestorePreviewResponse.blockedSubReason`, `RestoreValidationResponse.reason`, `AuditWithheldMetadataResponse.key`/`policyCode`,
   `AuditEventDetailResponse.descriptionSource`, statement codes on the audit page/detail/timeline responses,
   `AuditAccessEvidenceResponse.statementCode`, `RecordVersionItemResponse.actorNameKind`).

## Phase 3 (L-BE-TEXT phase 3 commits)

10. **To L-BE-FORMS:** `be-forms-codes.md` lists only the new C14 reasons; 28 pre-C14 FormDefinitions/FormDesigner codes are still not
    listed in any handoff list (`C14TextCoverageScanTests.FormsFeatureCodesAndReasonsAreListedInAHandoffList` reports them and is
    skipped until they are, because the file is yours). Its tables are read in your format (any `| Code | Reason | … |` table).
11. **To the orchestrator:** R-BF-2, R-BF-3 and R-BF-4 are done on this branch (see the handoff list's "Form-name translations on read
    surfaces" section). Regenerate the contract and client again (phase 3: statement codes, `booleanValue`, `displayNameKind`,
    `formNameSourceLanguage`/`formNameTranslations` on eight responses; `decimal` reason parameters are JSON strings).
12. **To L-I18N / web lanes:** render the new statement and member-directory codes, `booleanValue`, `actor.displayNameKind`, the
    `decimal` parameter type (parse the invariant string, format in the rendered language), and form names through
    `formNameTranslations` with the §4F chain on the surfaces listed in the handoff file.

## Phase 4 (L-BE-TEXT phase 4 commit)

13. **To L-CONSOLE (R-CONSOLE-2 answered):** render `consequenceItems`, `warningItems`, `keyCustody.detailCode`, `approvalAssuranceMode` /
    `evidenceAssuranceMode`, `authenticationModeCode` and `environmentNoticeCode` from the Console catalog (codes in the handoff file's
    "Authority and Platform Console text codes" section); the English fields remain as deprecated fallbacks.
14. **To L-BE-FORMS / L-WEB-1:** `FieldProtectionAttestationResponse.coverageStatementCode` (`PROTECTION_ATTESTATION_COVERAGE`) is added with a
    default; `incompleteReason` is already a code (six values listed in the handoff file).
15. **To the orchestrator:** regenerate all three OpenAPI documents (the private Authority contract, the Platform Console contract and the
    business contract) and the generated clients.

## Phase 5 (L-BE-TEXT phase 5 commit)

16. **To L-WEB-2:** R-L-WEB-2-1 `AuditEventResponse.sharedEdit` (record activity, dashboard activity, incident trail); R-L-WEB-2-2
    `RecordActivityResponse.trustNoteCode` (`RECORD_ACTIVITY_LOCAL_PROJECTION`); R-L-WEB-2-3 timeline codes listed in the handoff
    section "Security-command timeline and record activity codes"; R-L-WEB-2-4 the audit event detail already carries the translations on
    `event`; the search approvals `formTitle` stays untranslated (justified exception, see the handoff file). Regenerate the client.

## Phase 6 (L-BE-TEXT phase 6 commit)

17. **To the orchestrator (R-SB-1):** `manifest.json` schema 2 writes `labelLanguage` in `formVersions[]` and `fields[]` — the property
    name `C14ExportLabelTests.TheExportManifestRecordsTheLabelLanguageOfTheSourceLabels` searches for; no test change is needed.
18. **To L-WEB-3 (R-L-WEB-3-5):** `scopeStatementCode` (dashboard record statistics), `sourceCode` (team directory),
    `status.unavailableReasonCode`, `memberCountSourceCode` and `statusExplanationCode` (organization overview); codes in the handoff
    file's presentation codes. Regenerate the client.

## Phase 7 (L-BE-TEXT phase 7 commit)

19. **To L-WEB-3:** `pairKey` on the design-tokens `ContrastFailure` (equal to your `organizations.branding.pair.*` suffixes) and the
    server reason `CONTRAST_PAIR_BELOW_MINIMUM` on `THEME_CONTRAST_FAILED`; `TeamDetailResponse.sourceCode`.
20. **To L-WEB-1 / L-WEB-2:** `FieldSearchResponse.scopeStatementCode` + `scopeStatementParameters`; `FormAccessResponse.sourceCode`.
21. **To the orchestrator:** `packages/design-tokens/src/contrast.ts` and its colocated test were changed (additive `pairKey`,
    `CONTRAST_PAIR_KEYS`, `ContrastPairKey`); this worktree has no `node_modules`, so `vitest`/typecheck for that package were not run here.
    Regenerate the OpenAPI contract and client.

## Review follow-up (filter codes, assurance modes, CodedText free text)

22. **To L-CONSOLE:** `tests/platform-console/EnterpriseForms.PlatformConsole.Tests/ConsoleTestHost.cs` builds `PlatformOperatorProfile`,
    `PlatformMembershipRequestPage`, `PlatformMembershipRequestDetail` and `PlatformMembershipDecisionResponse` positionally; their
    `EvidenceAssuranceMode` is now an explicit constructor value (optional on these four records only, so the host still compiles). Please
    pass `EvidenceAssuranceMode: PlatformOperatorPolicy.SyntheticAssuranceMode` in each, so the fake Authority's JSON carries the mode the
    real Authority sends; after that, L-BE-TEXT makes the parameter required on these records too.
23. **To L-CONSOLE:** add a literal-rendering test: the CodedText parameters `organizationDisplayName`, `subjectIdentifier`, `issuerUri`
    and `incidentReference` (codes `MEMBERSHIP_GRANTED`, `SECURITY_ADMINISTRATOR_GRANTED`, `OWNER_MEMBER_ELSEWHERE`,
    `RECOVERY_REMOVES_ADMINISTRATORS`) carry free text and must render as plain text (for example a value `<b>x</b>{count}` appears
    verbatim, unformatted and uninterpreted).
24. **To L-I18N:** `FILTER_VALUE_INVALID` now names every list filter by code: `action`, `category`, `outcome`, `entityType`, `kind`,
    `state`, `uploadStatus`, `formAccess`, `formStatus`, `recordStatus`, `status`, `role`, `signInStatus`, `membershipState`,
    `incidentType`, `severity`. The catalogs render `{filter}` verbatim; the sentence's code list (which still names `type` and
    `actorType`, neither of which is emitted) can be aligned with the handoff row, and the filter codes can be given display names
    (proposed keys in the lane report).
25. **To the orchestrator:** regenerate `contracts/openapi/authorization-authority-internal-v1.json` and `platform-console-v1.json`
    (assurance modes are now constructor values: required non-null on most Authority responses, nullable on the four records above and
    on the Console views) and the Platform Console client.
