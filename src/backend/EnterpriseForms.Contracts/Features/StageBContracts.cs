namespace EnterpriseForms.Contracts.Features;

// Stage B business wire contracts (/api/v1). Values travel as invariant strings per field data type
// (ISO date, invariant decimal, "true"/"false", option key); the server validates and stores typed rows.

// ---- Session / bootstrap (BFF, B-01) ----

public sealed record DevelopmentPersonaResponse(string PersonaKey, string DisplayName, Guid OrganizationId, string OrganizationDisplayName, IReadOnlyList<string> OrganizationRoles);

public sealed record DevelopmentLoginRequest(string PersonaKey);

public sealed record SessionResponse(bool Authenticated, Guid? OrganizationId, string? OrganizationDisplayName, Guid? UserId, string? DisplayName, IReadOnlyList<string> Capabilities, string CsrfToken, DateTimeOffset? ExpiresOn, string IdentityProviderKind);

public sealed record BootstrapResponse(SessionResponse Session, BrandingResponse Branding, UiPreferenceResponse Preferences, long AuthorizationRevision);

public sealed record BrandingResponse(string OrganizationDisplayName, bool HasLogo, string? LogoAlternativeText, string PrimaryButtonBackgroundColor, string PrimaryButtonForegroundColor, string SecondaryButtonBackgroundColor, string SecondaryButtonForegroundColor, string SecondaryButtonBorderColor, decimal OrganizationDefaultTextScalePercent, string OrganizationColorMode, long BrandingRevision);

public sealed record UpdateBrandingRequest(long ExpectedBrandingRevision, string OrganizationDisplayName, string? LogoAlternativeText, string PrimaryButtonBackgroundColor, string PrimaryButtonForegroundColor, string SecondaryButtonBackgroundColor, string SecondaryButtonForegroundColor, string SecondaryButtonBorderColor, decimal OrganizationDefaultTextScalePercent, string OrganizationColorMode);

public sealed record UiPreferenceResponse(string TextScalePreferenceMode, decimal? ExplicitTextScalePercent, decimal EffectiveTextScalePercent, long PreferenceRevision);

public sealed record UpdateUiPreferenceRequest(string TextScalePreferenceMode, decimal? ExplicitTextScalePercent);

public sealed record DirectoryUserResponse(Guid UserId, string DisplayName);

// ---- Form definitions / designer (B-03) ----

/// <summary><c>VersionBehavior</c> (Phase C9): Historical, Latest or Hybrid — which published layout records are viewed and edited with.</summary>
/// <summary>
/// A form of the catalog. Phase C14 (WP-0 §3.5): <c>FormNameSourceLanguage</c> is the language of <c>FormDefinitionName</c> and
/// <c>FormDefinitionDescription</c>; <c>FormNameTranslations</c> maps language codes to translated texts (empty when none). Both are
/// returned only with an authorized form name.
/// </summary>
public sealed record FormDefinitionSummaryResponse(Guid FormDefinitionId, string FormDefinitionName, string FormDefinitionDescription, string LifecycleStatus, int? CurrentVersionNumber, Guid? CurrentFormVersionId, bool HasDraft, bool CanDesign, bool CanCreateRecord, DateTimeOffset ModifiedOn, long FormDefinitionRevision, string VersionBehavior = "Latest", string FormNameSourceLanguage = "en", IReadOnlyDictionary<string, FormNameTranslationResponse>? FormNameTranslations = null);

/// <summary>Phase C9: change of a form's version behaviour (no record, value or version changes). Reason 3-500 characters; ExpectedFormDefinitionRevision is the revision the editor saw.</summary>
public sealed record ChangeVersionBehaviorRequest(string VersionBehavior, long ExpectedFormDefinitionRevision, string ChangeReason);

/// <summary>Phase C16 (OD-AI-7): archive or unarchive a form (design on the form plus organization owner; step-up; audited).</summary>
public sealed record ChangeFormArchiveStateRequest(long ExpectedFormDefinitionRevision, string ChangeReason, bool UseDevelopmentStepUp = false);

/// <summary>Phase C16 (OD-AI-8): set a field's lifecycle to Available, Deprecated or Retired (design on the form; audited; values untouched).</summary>
public sealed record ChangeFieldLifecycleRequest(string LifecycleStatus, long ExpectedFieldRevision, string? ChangeReason = null);

/// <summary>
/// Phase C9 impact preview of a version-behaviour change, limited to records the caller may discover (Authority lookup,
/// one authorization revision). Counts are approximate: they come from unverified business metadata, and records the
/// caller cannot discover are never counted. No field values are inspected or counted.
/// </summary>
public sealed record VersionBehaviorImpactResponse(
    Guid FormDefinitionId,
    string CurrentVersionBehavior,
    string TargetVersionBehavior,
    int? CurrentVersionNumber,
    int VisibleRecordCount,
    int ViewLayoutChangeCount,
    int EditLayoutChangeCount,
    int UnavailableRecordCount,
    IReadOnlyList<VersionRecordCountResponse> RecordsByCreatedVersion,
    long FormDefinitionRevision,
    long AuthorizationRevision,
    bool CountsAreApproximate,
    string ScopeStatement,
    string ScopeStatementCode = "COUNTS_DISCOVERABLE_RECORDS_APPROXIMATE");

/// <summary>Visible records created with one published version (<c>VersionNumber</c> null when that version no longer exists).</summary>
public sealed record VersionRecordCountResponse(int? VersionNumber, int RecordCount);

/// <summary>Display-name change of a form (no new version). ExpectedFormDefinitionRevision is the revision the editor saw.</summary>
public sealed record RenameFormDefinitionRequest(string FormDefinitionName, long ExpectedFormDefinitionRevision);

public sealed record FieldDefinitionResponse(Guid FieldDefinitionId, string FieldKey, string FieldDisplayName, string FieldDescription, string FieldDataType, string FieldClassification, string LifecycleStatus, IReadOnlyList<FieldOptionResponse> Options, long FieldDefinitionRevision = 1, string FieldProtectionMode = "Standard", long ProtectionPolicyRevision = 1, string OptionSelectionMode = "Single", Guid? OptionListId = null, Guid? GroupDefinitionId = null);

/// <summary>A repeating group of a form (Phase C3): its fields have one value per entry. Placed by a section with "Allow multiple entries".</summary>
/// <summary><c>ParentGroupDefinitionId</c> (Phase C16): the group whose entries this group repeats inside; null for a record-level group.</summary>
public sealed record GroupDefinitionResponse(Guid GroupDefinitionId, string GroupKey, string GroupDisplayName, string LifecycleStatus, Guid? ParentGroupDefinitionId = null);

/// <summary>Creates the stable group behind a section that allows multiple entries. The key and the parent group (C16 nesting, at most three levels) are permanent.</summary>
public sealed record CreateGroupDefinitionRequest(string GroupKey, string GroupDisplayName, Guid? ParentGroupDefinitionId = null);

/// <summary>
/// Phase C14b (WP-0 §3.2, §3.6; OD-C14b-9 C): in a record's authorized view and edit projections, <c>AvailabilityStatus</c> is the option's
/// current effective availability (<c>OptionAvailabilityStatuses</c>: Available, DisabledByOrganization, DeactivatedByDesigner) and
/// <c>UnavailableCause</c> the matching <c>unavailable_options</c> cause, so an editor offers NEW choices only among available options (a
/// <c>FIELD_OPTION</c> overlay can narrow a field that is not list-bound). Given only for option fields inside the caller's projection; null
/// elsewhere, and null when the organization's option catalogue could not be verified (m3). Parent compatibility is per stored value.
/// </summary>
public sealed record FieldOptionResponse(Guid FieldOptionId, string OptionKey, string OptionDisplayText, int OptionSortOrder, bool IsActive, Guid? OptionListItemId = null,
    string? AvailabilityStatus = null, string? UnavailableCause = null);

/// <summary><c>AuthorityRegistered</c> (Phase C7 M2, OD-3): the publish response says whether the Authority recorded this version; only registered versions can have fields approved for search.</summary>
/// <remarks>C-188 BF-1: <c>AuthorityRegistrationPending</c> - the version is published but its registration with the Authority is not
/// complete; field search on the form is unavailable (fails closed) until it is (designer action: retry registration).</remarks>
public sealed record FormVersionResponse(Guid FormVersionId, int VersionNumber, int LayoutSchemaVersion, string LayoutJson, string ChangeReason, Guid? RestoredFromFormVersionId, DateTimeOffset PublishedOn, Guid PublishedByUserId, bool AuthorityRegistered = false, bool AuthorityRegistrationPending = false);

/// <summary>
/// C-188 BF-1: whether the form's current published version is registered with the Authorization Authority (designers only).
/// <c>RegistrationState</c>: <c>Registered</c> (the Authority's latest registered version is the current one), <c>Pending</c> (a publication
/// awaits registration; field search on the form is unavailable until it is resolved), <c>NotRegistered</c> (a current version the Authority
/// never recorded and no longer awaits, e.g. one published before this safeguard: publish the form again), <c>RecoveryBlocked</c> (C-191: the
/// pending version is committed but its stored layout no longer has the staged digest; field search stays unavailable and the form cannot be
/// published again until an exceptional, separately authorized repair), <c>NotPublished</c>.
/// <c>Outcome</c> (recovery only): <c>AlreadyRegistered</c>, <c>Registered</c>, <c>Abandoned</c> (a staged publication that was never committed
/// was withdrawn), <c>NotRecoverable</c> (publish the form again), <c>RecoveryBlocked</c> (see above; <c>FailureReason</c>
/// <c>STAGED_VERSION_MISMATCH</c>) or <c>Refused</c> (nothing was resolved; see <c>FailureReason</c>: the Authority's refusal,
/// <c>ABANDONMENT_ATTESTATION_UNAVAILABLE</c> or <c>NON_COMMITMENT_NOT_ESTABLISHED</c>).
/// </summary>
public sealed record FormAuthorityRegistrationResponse(Guid FormDefinitionId, int? CurrentVersionNumber, int? RegisteredVersionNumber, int? PendingVersionNumber, string RegistrationState, string? Outcome = null, string? FailureReason = null);

public sealed record FormDraftResponse(Guid FormDraftId, Guid? BasedOnFormVersionId, int LayoutSchemaVersion, string LayoutJson, long DraftRevision, DateTimeOffset UpdatedOn);

/// <summary>Phase C14: <c>ChildFormNameSourceLanguage</c> / <c>ChildFormNameTranslations</c> describe the child form's name like <see cref="FormDefinitionSummaryResponse"/> (null where not provided).</summary>
public sealed record RelationshipDefinitionResponse(Guid FormRelationshipDefinitionId, Guid ParentFormDefinitionId, Guid ChildFormDefinitionId, string ChildFormDefinitionName, string RelationshipDefinitionKey, string RelationshipDisplayName, int MinimumChildCount, int MaximumChildCount, string LifecycleStatus, string? ChildFormNameSourceLanguage = null, IReadOnlyDictionary<string, FormNameTranslationResponse>? ChildFormNameTranslations = null);

public sealed record FormDefinitionDetailResponse(
    FormDefinitionSummaryResponse Summary,
    IReadOnlyList<FieldDefinitionResponse> Fields,
    FormVersionResponse? CurrentVersion,
    FormDraftResponse? Draft,
    IReadOnlyList<RelationshipDefinitionResponse> Relationships,
    IReadOnlyList<GroupDefinitionResponse>? Groups = null);

/// <summary>Phase C14: <c>SourceLanguage</c> (one of the ten form languages; default <c>en</c>) is the first draft's layout source language and the form name's source language.</summary>
public sealed record CreateFormDefinitionV2Request(string FormDefinitionName, string FormDefinitionDescription, IReadOnlyList<Guid> FormUserUserIds, IReadOnlyList<Guid> FormUserTeamIds, string? SourceLanguage = null);

/// <summary>
/// Edits the catalog metadata of an existing field. <c>FieldKey</c> and <c>FieldDataType</c> are accepted only so a client can
/// state what it believes they are: any value that differs from the stored identity is refused (the key and storage type are
/// permanent; use a new field instead). Labels, help text and validation of a form version live in the layout draft.
/// </summary>
/// <summary>
/// Phase C16: moves a field into a repeating section's group, into another group, or out to the record level (<c>GroupDefinitionId</c> null).
/// Allowed only while the field holds no stored value and is not placed in any published version, so no value can change meaning.
/// </summary>
public sealed record ChangeFieldGroupRequest(Guid? GroupDefinitionId, long ExpectedFieldRevision);

public sealed record UpdateFieldDefinitionRequest(string FieldDisplayName, string? FieldDescription, long ExpectedFieldRevision, string? FieldKey = null, string? FieldDataType = null);

/// <summary>Delta of who may create records for a form (authority form_user edges). Independent of form versions.</summary>
public sealed record UpdateFormAccessRequest(IReadOnlyList<Guid> GrantUserIds, IReadOnlyList<Guid> GrantTeamIds, IReadOnlyList<Guid> RevokeUserIds, IReadOnlyList<Guid> RevokeTeamIds, string ChangeReason);

/// <summary>A principal in a form's access state; the display name comes from the local directory projection and confers nothing.</summary>
public sealed record FormAccessSubjectResponse(string SubjectKind, Guid SubjectId, string DisplayName);

/// <summary>
/// Authoritative form access read from the independent Authorization Authority (not from business tables). C14: <c>SourceCode</c> is rendered
/// by the client; <c>Source</c> is a deprecated English fallback.
/// </summary>
public sealed record FormAccessResponse(Guid FormDefinitionId, long AuthorizationRevision, string Source, IReadOnlyList<FormAccessSubjectResponse> Designers, IReadOnlyList<FormAccessSubjectResponse> FormUsers, IReadOnlyList<DirectoryTeamResponse> AvailableTeams,
    string SourceCode = "FORM_ACCESS_AUTHORITY_STATE");

public sealed record DirectoryTeamResponse(Guid TeamId, string TeamName);

/// <summary>Classification defaults to Confidential for String/File and Internal otherwise; protection defaults to ApplicationEncrypted for Confidential/Restricted and for String, and may be requested explicitly for Public/Internal. Plaintext requires the organization policy to permit it.</summary>
public sealed record AddFieldDefinitionRequest(string FieldKey, string FieldDisplayName, string FieldDescription, string FieldDataType, IReadOnlyList<CreateFieldOptionRequest>? Options, string? FieldClassification = null, string? FieldProtectionMode = null, string? OptionSelectionMode = null, Guid? OptionListId = null, Guid? GroupDefinitionId = null);

/// <summary>Strengthening only (higher classification and/or Standard → ApplicationEncrypted); a reason is recorded with the audit event.</summary>
public sealed record StrengthenFieldProtectionRequest(string? TargetClassification, string? TargetProtectionMode, string ChangeReason, long ExpectedProtectionRevision);

/// <summary>
/// Protection state of a field. <c>MigrationState</c>: Plaintext, Encrypted, or EncryptionPendingRewrite (records still
/// carrying a legacy plaintext copy). <c>LegacyPlaintextRecordCount</c> / <c>LegacyEncryptedRecordCount</c> are a local
/// business-database <b>estimate</b> over records whose accepted version resolves locally; <c>EstimateUnresolvedRecordCount</c>
/// counts records holding rows of the field whose accepted version cannot be resolved locally (never guessed, Phase C6 M0).
/// <c>Verification</c> is the migration worker's last check against the Authorization Authority's accepted versions, stored in
/// the business database. <c>FullyEncrypted</c> / <c>FullyPlaintext</c> mean "every record the business database lists was
/// converted, the worker's check against their Authority-accepted versions found none remaining or unreadable, and the local
/// estimate agrees"; they are not an independently verified completeness guarantee (security finding G19) and not
/// protected against a hostile business-database administrator.
/// </summary>
/// <remarks>
/// Phase C7 M4 (G19): <c>Reconciliation</c> is the latest reconciliation of the field against the Authorization Authority's
/// complete record population; <c>AuthorityReconciledComplete</c> is true only when it is Complete under the field's current
/// protection decision (the Authority attested every accepted record's current revision and every decrypt check passed). It
/// covers current versions only — never retained history — and the copy shown is held by the business database; the
/// Authority audit journal holds the original attestation.
/// </remarks>
public sealed record FieldProtectionResponse(Guid FieldDefinitionId, string FieldKey, string FieldClassification, string FieldProtectionMode, long ProtectionPolicyRevision, DateTimeOffset? ProtectionChangedOn, string MigrationState, int LegacyPlaintextRecordCount, string SearchImpact, string OrganizationMinimumClassification, bool OrganizationPermitsPlaintext,
    bool FullyEncrypted = false, FieldProtectionMigrationResponse? Migration = null, bool FullyPlaintext = false, int LegacyEncryptedRecordCount = 0,
    int EstimateUnresolvedRecordCount = 0, FieldProtectionVerificationResponse? Verification = null, FieldProtectionReconciliationResponse? Reconciliation = null, bool AuthorityReconciledComplete = false);

/// <summary>
/// Phase C7 M4: progress and result of one reconciliation (Mode MigrationCompletion or VerifyOnly; State Queued, Running,
/// Blocked, Complete, Incomplete, Unavailable, Superseded). Counts from <c>Attestation</c> are the Authority's; the
/// <c>BusinessOnly…</c>, <c>BusinessMissing…</c>, <c>Decrypt…</c> and <c>RetainedOldFormRowCount</c> counts are the worker's
/// (untrusted business-side observations reported next to the Authority's, never used to narrow it). <c>Basis</c> states
/// what the result does and does not establish.
/// </summary>
public sealed record FieldProtectionReconciliationResponse(Guid FieldProtectionReconciliationId, string Mode, string State, string? LastErrorCode, DateTimeOffset RequestedOn, DateTimeOffset? CompletedOn,
    int RoundCount, int? CatalogueEntryCount, int CensusProcessedCount, int CensusVerifiedRecordCount, int CensusReusedRecordCount, int CensusFailedRecordCount,
    int? BusinessOnlyRecordCount, int? BusinessMissingRecordCount, int DecryptCheckedValueCount, int DecryptFailedValueCount, int LogicalTypeMismatchCount, int? RetainedOldFormRowCount,
    FieldProtectionAttestationResponse? Attestation, string Basis, string BasisCode = "PROTECTION_RECONCILIATION_BASIS");

/// <summary>Phase C7 M4: the Authority's attestation (copy). Complete only when nothing is quarantined, unverified, uncensused or still in the old form and no search approval is active.
/// C14: <c>IncompleteReason</c> is already a stable code (RECORDS_QUARANTINED, RECORDS_UNVERIFIED, RECORDS_NOT_CENSUSED, OLD_FORM_REMAINING, ENVELOPE_ISSUES,
/// SEARCH_APPROVAL_ACTIVE); <c>CoverageStatementCode</c> is the code of <c>CoverageStatement</c> (a deprecated English fallback; its counts are this response's fields).</summary>
public sealed record FieldProtectionAttestationResponse(Guid AttestationId, string DigestHex, long AuditJournalRevision, DateTimeOffset AttestedOn, bool Complete, string? IncompleteReason,
    int ExpectedRecordCount, int AcceptedRecordCount, int PendingCreationRecordCount, int QuarantinedRecordCount, int CompliantRecordCount, int NotApplicableRecordCount,
    int OldFormRemainingRecordCount, int OldFormRemainingOccurrenceCount, int TargetFormOccurrenceCount, int UnverifiedRecordCount, int NotYetCensusedRecordCount, int EnvelopeIssueRecordCount,
    int ArchivedRecordCount, int RetiredRecordCount, long RetainedHistoryRevisionCount, int ActiveSearchApprovalCount, string CoverageStatement,
    string CoverageStatementCode = "PROTECTION_ATTESTATION_COVERAGE");

/// <summary>Phase C7 M4: an authorized request to verify a field's protection against the Authority's complete record population (never converts anything).</summary>
public sealed record RequestFieldProtectionReconciliationRequest(string RequestReason);

/// <summary>
/// The migration worker's last post-check (Phase C6 M0): it read the Authority-accepted version of each record the business
/// database lists and counted rows of the old form in exactly that version. <c>RemainingRecordCount</c> / <c>RemainingValueCount</c>:
/// records and rows still in the old form; <c>UnverifiedRecordCount</c>: listed records whose accepted version could not be
/// read (never counted as converted); <c>CheckedRecordCount</c> is null for checks recorded before Phase C6. The result is
/// stored in the business database, so it is not protected against a hostile business-database administrator, and it covers
/// only the records the business database lists (G19). <c>Basis</c> says this in words for display.
/// </summary>
public sealed record FieldProtectionVerificationResponse(DateTimeOffset CheckedOn, int? CheckedRecordCount, int RemainingRecordCount, int RemainingValueCount, int UnverifiedRecordCount, string Basis, string BasisCode = "PROTECTION_MIGRATION_VERIFICATION_BASIS");

/// <summary>
/// Progress of the background plaintext→encrypted migration of a field (B-28). <c>MigrationState</c>: Queued, Running,
/// Blocked (dependency unavailable, retried), Failed (bounded attempts exhausted for some records; retry available),
/// Completed (every record re-protected through the authority and the post-check found no plaintext copy).
/// </summary>
public sealed record FieldProtectionMigrationResponse(Guid FieldProtectionMigrationId, string MigrationState, int TotalRecordCount, int TotalValueCount, int CompletedRecordCount, int FailedRecordCount, int PendingRecordCount, string? LastErrorCode, DateTimeOffset StartedOn, DateTimeOffset? CompletedOn, DateTimeOffset? VerifiedOn, Guid AuthorityCommandId,
    string MigrationDirection = "Encrypt", DateTimeOffset? CancelledOn = null, Guid? RollbackOfMigrationId = null);

public sealed record RetryFieldProtectionMigrationRequest(string RetryReason);

/// <summary>Amendment A1 step 1 (organization owner / system administrator): declassify an encrypted Confidential/Restricted field to Public or Internal; the governance approval reference is journaled by the authority.</summary>
public sealed record ReclassifyFieldRequest(string TargetClassification, string ApprovalReference, string ChangeReason);

/// <summary>Amendment A1 step 2 (a distinct organization owner / system administrator for sensitive fields): release the field from application encryption and start the audited decryption migration.</summary>
public sealed record DowngradeFieldProtectionRequest(string ChangeReason, long ExpectedProtectionRevision);

/// <summary>Amendment A1 rollback: re-require encryption; already decrypted active values are re-encrypted by a new migration. Historical plaintext revisions, logs, WAL and backups are not reversible.</summary>
public sealed record CancelFieldProtectionDowngradeRequest(string ChangeReason);

public sealed record OrganizationSecurityPolicyResponse(string MinimumFieldClassification, bool PlaintextInternalFieldsPermitted, string PolicyStatementText, DateTimeOffset? PolicyReviewedOn, Guid? PolicyReviewedByUserId, long SecurityPolicyRevision, bool IsUnreviewedDefault, bool PlaintextDowngradePermitted = false, Guid? AuthorityCommandId = null, bool PlaintextSearchPermitted = false);

public sealed record UpdateOrganizationSecurityPolicyRequest(string MinimumFieldClassification, bool PlaintextInternalFieldsPermitted, string PolicyStatementText, long ExpectedPolicyRevision, bool PlaintextDowngradePermitted = false, bool PlaintextSearchPermitted = false);

public sealed record CreateFieldOptionRequest(string OptionKey, string OptionDisplayText);

public sealed record UpdateFieldOptionsRequest(IReadOnlyList<FieldOptionChange> Changes);

/// <summary>Add (FieldOptionId null) or update display text/active flag/sort of an existing option; options are never deleted.</summary>
public sealed record FieldOptionChange(Guid? FieldOptionId, string OptionKey, string OptionDisplayText, int OptionSortOrder, bool IsActive);

/// <summary>Shared option list (Phase C2): a tenant-wide template whose items are copied into fields on bind.</summary>
/// <summary>
/// Phase C14b (WP-0 §3.2, §3.3, m11): <c>ListScopeName</c> is <c>Organization</c> (a designer-edited list of the organization) or <c>Global</c>
/// (a built-in, build-verified list such as countries or Canadian provinces; read-only for designers). <c>IsListEnabled</c> is the
/// organization's list configuration: a disabled list cannot be newly bound (<c>LIST_DISABLED_BY_ORGANIZATION</c>); null when the
/// organization's configuration could not be verified (binding then fails closed) and on create and update responses, which do not report it. <c>BoundFieldCount</c> counts the organization's own
/// fields only (0 for a global list, whose bindings are never counted across organizations). <c>GlobalListKey</c> is the stable key of a built-in list (null for an organization list); clients localize built-in list names by it.
/// </summary>
public sealed record OptionListResponse(Guid OptionListId, string OptionListName, string OptionListDescription, string LifecycleStatus, long OptionListRevision, IReadOnlyList<OptionListItemResponse> Items, int BoundFieldCount = 0,
    bool? IsListEnabled = null, string? ListScopeName = null, string? GlobalListKey = null);

public sealed record OptionListItemResponse(Guid OptionListItemId, string OptionKey, string OptionDisplayText, int OptionSortOrder, bool IsActive);

public sealed record CreateOptionListRequest(string OptionListName, string? OptionListDescription, IReadOnlyList<CreateFieldOptionRequest> Items);

/// <summary>Add (OptionListItemId null) or update the display text/order/active flag of items; keys are permanent and items are never deleted. The expected revision guards against lost updates.</summary>
public sealed record UpdateOptionListRequest(long ExpectedOptionListRevision, string? OptionListName, string? OptionListDescription, IReadOnlyList<OptionListItemChange> Changes);

public sealed record OptionListItemChange(Guid? OptionListItemId, string OptionKey, string OptionDisplayText, int OptionSortOrder, bool IsActive);

public sealed record SaveDraftRequest(long ExpectedDraftRevision, string LayoutJson);

/// <remarks>BL-DOCSEC-01 DS-1 (§9.2): <c>UseDevelopmentStepUp</c> supplies step-up evidence, which the Authority requires at Prepare when the
/// version loosens a File field's document-security settings; it is omitted from the Authority payload otherwise.</remarks>
public sealed record PublishFormRequest(long ExpectedDraftRevision, int ExpectedCurrentVersionNumber, string ChangeReason, bool UseDevelopmentStepUp = false);

public sealed record RestoreVersionRequest(Guid FromFormVersionId);

public sealed record CreateRelationshipDefinitionRequest(Guid ChildFormDefinitionId, string RelationshipDefinitionKey, string RelationshipDisplayName, int MinimumChildCount, int MaximumChildCount);

// ---- Records (B-02, B-04, B-07) ----

public sealed record CreateRecordV2Request(IReadOnlyDictionary<string, string> Values, Guid? OwnerTeamId = null);

/// <summary>
/// One discoverable record (C-29). The record id comes from the authority; every other property is unverified business
/// metadata (allowlisted discovery metadata only — never a field value). <c>CanEdit</c> is the authority's current answer.
/// </summary>
public sealed record RecordListItemResponse(Guid FormRecordId, Guid FormDefinitionId, string FormDefinitionName, string RecordStatus, DateTimeOffset CreatedOn, DateTimeOffset ModifiedOn, Guid? ParentFormRecordId, bool ProjectionVerified,
    string RecordReference = "", string? CreatedByDisplayName = null, bool CreatedByCurrentUser = false, bool CanEdit = false,
    string? FormNameSourceLanguage = null, IReadOnlyDictionary<string, FormNameTranslationResponse>? FormNameTranslations = null);

/// <summary>C14 (WP-0 §3.5): <c>FormNameSourceLanguage</c> / <c>FormNameTranslations</c> describe the form name (only for forms the caller may see).</summary>
public sealed record RecordListFormOption(Guid FormDefinitionId, string FormDefinitionName, string? FormNameSourceLanguage = null, IReadOnlyDictionary<string, FormNameTranslationResponse>? FormNameTranslations = null);

/// <summary>
/// A page of the caller's discoverable records (C-29). <c>TotalCount</c> counts the listed records matching the filters
/// — only records the caller may discover, never anything else. <c>ContinuationToken</c> / <c>PreviousToken</c> are
/// opaque, expiring cursors bound to the caller, organization, filters, sort and authorization revision (PB-06).
/// <c>UnavailableRecordCount</c>: records the authority lists for the caller that have no business metadata to filter
/// or sort by; they are reported, never silently dropped (<c>UnavailableRecordIds</c> holds up to 50 of them).
/// </summary>
public sealed record RecordListResponse(IReadOnlyList<RecordListItemResponse> Items, long AuthorizationRevision, string? ContinuationToken,
    int TotalCount = 0, int PageStart = 0, int PageSize = 0, string? PreviousToken = null, IReadOnlyList<RecordListFormOption>? AvailableForms = null,
    int UnavailableRecordCount = 0, IReadOnlyList<Guid>? UnavailableRecordIds = null, string SortBy = "modifiedOn", string SortDirection = "desc");

/// <summary>
/// <c>LayoutVersion</c> is the view layout, or the edit layout when the projection was read with <c>purpose=edit</c>
/// (<c>LayoutPurpose</c>). Phase C9: <c>VersionBehavior</c>, <c>CreatedFormVersionNumber</c> and the edit layout the record
/// is edited with now (<c>EditLayoutVersionId</c>/<c>EditLayoutVersionNumber</c>; null when no edit layout is available).
/// </summary>
public sealed record RecordProjectionResponse(
    FormRecordResponse Record,
    string FormDefinitionName,
    FormVersionResponse LayoutVersion,
    IReadOnlyList<FieldDefinitionResponse> Fields,
    IReadOnlyList<DocumentSummaryResponse> Documents,
    IReadOnlyList<RelationshipDefinitionResponse> Relationships,
    RecordPermissionsResponse Permissions,
    Guid? ParentFormRecordId,
    Guid? FormRelationshipDefinitionId,
    string ETag,
    RecordProjectionSummaryResponse? Summary = null,
    IReadOnlyList<SharedFieldAccessResponse>? SharedFieldAccess = null,
    RecordLifecycleStateResponse? Lifecycle = null,
    string VersionBehavior = "Latest",
    string LayoutPurpose = "View",
    int? CreatedFormVersionNumber = null,
    Guid? EditLayoutVersionId = null,
    int? EditLayoutVersionNumber = null,
    IReadOnlyList<Guid>? ReplaceableDocumentIds = null,
    string? FormNameSourceLanguage = null, IReadOnlyDictionary<string, FormNameTranslationResponse>? FormNameTranslations = null);

/// <summary>
/// Phase C5: for a share editor's partial projection, whether each readable field can be changed and, if not, why
/// (ViewOnlyShare, ReadOnly, RuleDependency, Restricted, MultiSelect, FileField, NotInForm, MultipleValues,
/// ProtectionMigrationPending). Advisory for the UI; the server and the Authority decide on save.
/// </summary>
public sealed record SharedFieldAccessResponse(string FieldKey, bool Editable, string? NotEditableReason);

/// <summary>
/// Record header for the workspace summary (C-30): the same allowlisted metadata as a My Records row. The creator comes
/// from the verified signed header; the timestamps are unverified business metadata (not part of the signed content).
/// </summary>
public sealed record RecordProjectionSummaryResponse(string RecordReference, DateTimeOffset? CreatedOn, DateTimeOffset? ModifiedOn, string? CreatedByDisplayName, bool CreatedByCurrentUser);

/// <summary><c>CanEditSharedFields</c> (Phase C5): a share editor may change at least one shared value now; <c>ContributorWritesEnabled</c> reports the Authority's switch (D10).</summary>
/// <summary>
/// Lifecycle state from the Authority-verified signed header (Phase C6 M1). <c>Status</c> is Draft, Submitted or Archived
/// (also for a partial share projection: status is not field content). <c>AllowedTransitions</c> lists what the caller may
/// start now (owner only); <c>ContentEditable</c> is false once the record is Submitted or Archived. Advisory for the UI —
/// the server decides every transition and every content write again.
/// </summary>
public sealed record RecordLifecycleStateResponse(string Status, DateTimeOffset? SubmittedOn, IReadOnlyList<string> AllowedTransitions, bool ContentEditable);

/// <summary>
/// Phase C6 M2: one accepted version of a record. Revision, <c>AcceptedOn</c>, actor (<c>ActorKind</c> User,
/// ProtectionMigration or Unknown), <c>IsCurrent</c> and <c>VerifiableNow</c> are Authorization Authority facts; the display name
/// is the local user directory's name for that actor. <c>ActionLabel</c> is reported with its source: <c>Authority</c> (first
/// version, protection migration), <c>ActivityLog</c> (the local, unverified activity projection) or <c>None</c>.
/// C14 (design §3.3): <c>ChangeKind</c> is the stable code of the same action (Created, ProtectionUpdated, Edited, SharedEdited,
/// Submitted, Reopened, Archived, Unarchived, DocumentAdded, DocumentRemoved, Restored; null when no action is shown), with
/// <c>RestoredFromVersion</c> for Restored; the client renders it from its catalogs. <c>ActionLabel</c> is the English label,
/// kept until the client has moved to the codes (deprecated). <c>ActorNameKind</c> says where <c>ActorDisplayName</c> comes from:
/// <c>Directory</c> (the user's directory name, user content), <c>UnknownUser</c> or <c>ProtectionMigrationSystem</c> (the client
/// renders these from its catalogs; the English display name is a deprecated fallback), or null when no actor is shown.
/// </summary>
public sealed record RecordVersionItemResponse(long ContentRevision, DateTimeOffset AcceptedOn, string ActorKind, Guid? ActorUserId, string? ActorDisplayName, bool IsCurrent, bool VerifiableNow, string? ActionLabel, string ActionSource, string? ChangeKind = null, long? RestoredFromVersion = null, string? ActorNameKind = null)
{
    /// <summary>
    /// Phase C17 (review C17-m13): set when a migration import committed this version. The version itself was committed by the importer at
    /// <see cref="AcceptedOn"/> (the Authority's fact); the original actor and time are provenance metadata only, never claimed as native.
    /// </summary>
    public RecordVersionImportProvenanceResponse? ImportedProvenance { get; init; }
}

/// <summary>
/// Phase C17 (review C17-m13): the provenance of an imported version — the source organization and revision, the original actor kind and
/// time, and the person of this organization the approved identity mapping named for the original actor (display name when known; it
/// confers nothing). Null members are unknown.
/// </summary>
public sealed record RecordVersionImportProvenanceResponse(Guid MigrationImportJobId, Guid SourceOrganizationId, long SourceContentRevision, string SourceActorKind, DateTimeOffset? SourceAcceptedOn,
    Guid? MappedActorUserId, string? MappedActorDisplayName);

/// <summary>Phase C6 M2: accepted versions of a record in chronological order; <c>NextAfterRevision</c> continues the list.</summary>
public sealed record RecordVersionListResponse(Guid FormRecordId, long CurrentContentRevision, IReadOnlyList<RecordVersionItemResponse> Versions, long? NextAfterRevision, long AuthorizationRevision);

/// <summary>
/// Phase C6 M2: one earlier version, verified by the Authority against the manifest it accepted for that version, read-only.
/// <c>Projection</c> uses the current form layout and current field labels (labels are not part of the signed content); its
/// values, documents and status are those of the version.
/// </summary>
public sealed record RecordVersionViewResponse(RecordVersionItemResponse Version, RecordProjectionResponse Projection, long CurrentContentRevision)
{
    /// <summary>Phase C16 (DR-C7-4): values of this earlier version disposed by an approved retention purge (shown as "disposed by retention", never as an integrity failure).</summary>
    public int RetentionDisposedValueCount { get; init; }
}

/// <summary>
/// Phase C6 M3: restore request. <c>SourceOperationId</c> is the operation the Authority's history lists for the version (the
/// preview returns it); <c>ExpectedCurrentContentRevision</c> is the head the person reviewed. <c>RestoreReason</c> is required
/// (1–500 characters, recorded in the activity log). <c>AcknowledgePlaintext</c> must be true when the preview listed values that
/// would now be stored as plaintext (OD-13).
/// </summary>
/// <summary><c>ExpectedLayoutVersionId</c> (Phase C9, D9-5, optional): the edit layout the restore preview validated against; a different current edit layout is 409 EDIT_LAYOUT_CHANGED. Omitted: validated against the current edit layout without stale-layout detection (compatibility exception).</summary>
/// <summary><c>Selection</c> (Phase C16 FR-C6-02/FR-C6-05, optional): restore only part of the version and/or its documents; omitted = the whole version's values, no documents (C6 behaviour).</summary>
public sealed record RecordRestoreRequest(long ExpectedCurrentContentRevision, Guid SourceOperationId, string? RestoreReason, bool AcknowledgePlaintext = false, Guid? ExpectedLayoutVersionId = null, RestoreSelectionRequest? Selection = null);

/// <summary>
/// Phase C16 FR-C6-02 / FR-C6-05: which parts of an earlier version a restore applies. Everything not selected stays exactly as it is
/// now. <c>FieldKeys</c>: top-level fields to restore (null = all; a form section is selected by listing its fields).
/// <c>GroupKeys</c>: repeating sections to restore (null = all). <c>GroupEntryIds</c>: when set, only these entries (stable ids of the
/// version's entries) of the selected sections are restored; other current entries are kept unchanged and none is removed.
/// <c>ExcludedFieldKeys</c>: fields never restored anywhere (top level and in entries). <c>DocumentIds</c>: documents of the version
/// whose version is restored as a new current version (null = none). Unknown keys or ids are refused (422 RESTORE_SELECTION_INVALID).
/// </summary>
public sealed record RestoreSelectionRequest(
    IReadOnlyList<string>? FieldKeys = null,
    IReadOnlyList<string>? GroupKeys = null,
    IReadOnlyList<Guid>? GroupEntryIds = null,
    IReadOnlyList<string>? ExcludedFieldKeys = null,
    IReadOnlyList<Guid>? DocumentIds = null);

/// <summary>Phase C16: preview of a (partial) restore; <c>Selection</c> null = the whole version's values (as the GET preview).</summary>
public sealed record RestorePreviewRequest(RestoreSelectionRequest? Selection = null);

/// <summary>Phase C6 M3: the new accepted revision created by a restore (earlier revisions are unchanged).</summary>
public sealed record RecordRestoreResponse(Guid FormRecordId, long RestoredFromContentRevision, long ContentRevision, Guid? CommittedOperationId, string ETag, IReadOnlyList<string> ChangedFieldKeys, IReadOnlyList<string> ClearedFieldKeys,
    IReadOnlyList<Guid>? RestoredDocumentIds = null);

/// <summary>
/// Phase C6 M3: one field in a restore preview. Values are shown to the owner only (Cache-Control: no-store). <c>Change</c> is
/// Unchanged, Changed, Added or Cleared. <c>InCurrentForm</c> false = the field is no longer placed (OD-12). <c>StoredEncrypted</c>
/// says how the restored value will be stored under the field's CURRENT policy; <c>PlaintextAcknowledgementRequired</c> marks a
/// value that was encrypted in the version and would now be stored as plaintext (OD-13).
/// </summary>
public sealed record RestoreFieldChangeResponse(string FieldKey, string Label, string? SectionPath, string CurrentValue, string RestoredValue, string Change, bool InCurrentForm, bool StoredEncrypted, bool PlaintextAcknowledgementRequired);

/// <summary>Phase C6 M3: entries of one repeating section before and after a restore (new entries get new identities).</summary>
public sealed record RestoreSectionChangeResponse(string GroupKey, string Label, int CurrentEntryCount, int RestoredEntryCount, int NewEntryCount, int RemovedEntryCount, bool InCurrentForm,
    IReadOnlyList<RestoreEntryChangeResponse>? Entries = null);

/// <summary>
/// Phase C16 FR-C6-02: one entry of the version in a repeating section (selectable for a partial restore). <c>FormRecordGroupId</c> is
/// the version's stable entry id; <c>Change</c> is Unchanged, Changed (the entry exists now with other values) or Added (the entry exists
/// only in the version and would be restored as a new entry).
/// </summary>
public sealed record RestoreEntryChangeResponse(Guid FormRecordGroupId, int Position, string Change);

/// <summary>
/// Phase C16 FR-C6-05: one document of the version. <c>Change</c>: Unchanged (same version now), Replaced (another version is current; the
/// version's document is restored as a new current version) or Readded (removed since; restored as a new document). <c>Restorable</c>
/// false with <c>BlockedCode</c> when it cannot be restored (not scanned clean, not a document field of the current form, file type or
/// size no longer accepted, too many documents). Values are shown to the owner only.
/// </summary>
public sealed record RestoreDocumentChangeResponse(Guid FileAttachmentId, string FieldKey, string FileName, int? CurrentVersionNumber, int RestoredVersionNumber, string Change, bool Restorable, string? BlockedCode);

/// <summary>
/// C14 (OD-C14-12 B): the stable sub-code of an error code with its typed safe parameters (name → string, integer or boolean),
/// rendered by the client catalogs; the same shape as the Problem Details <c>reason</c> / <c>reason_parameters</c> extensions.
/// </summary>
public sealed record ErrorReasonResponse(string Reason, IReadOnlyDictionary<string, object> Parameters);

/// <summary>
/// Phase C6 M3: why the restored record would not pass the current form's rules (nothing is restored partially). C14:
/// <c>Reason</c> is the rule's stable sub-code; <c>Message</c> is a deprecated English diagnostic kept as a fallback.
/// </summary>
public sealed record RestoreValidationResponse(string Code, string Message, IReadOnlyList<string> FieldKeys, ErrorReasonResponse? Reason = null);

/// <summary>
/// Phase C6 M3: restore preview of one verified earlier version against the verified current head. Nothing is written.
/// <c>CanRestore</c> is false with a reason when the record is not a Draft, the version cannot be restored exactly, or the result
/// would fail validation. Related records are never restored; the counts say what stays as it is. Phase C16: <c>Documents</c> lists the
/// version's documents (restored only when selected); with a selection, <c>Fields</c>, validation and <c>CanRestore</c> cover the selection.
/// C14: <c>BlockedReasonCode</c> is the code and <c>BlockedSubReason</c> its sub-code with parameters, rendered by the client;
/// <c>BlockedReason</c> is a deprecated English fallback.
/// </summary>
public sealed record RestorePreviewResponse(
    Guid FormRecordId,
    RecordVersionItemResponse Version,
    Guid SourceOperationId,
    long CurrentContentRevision,
    string CurrentETag,
    string CurrentStatus,
    bool CanRestore,
    string? BlockedReasonCode,
    string? BlockedReason,
    bool HasChanges,
    IReadOnlyList<RestoreFieldChangeResponse> Fields,
    IReadOnlyList<RestoreSectionChangeResponse> Sections,
    int UnchangedDocumentCount,
    bool FormHasRelatedRecords,
    RestoreValidationResponse? Validation,
    IReadOnlyList<string> PlaintextAcknowledgementFieldKeys,
    Guid? LayoutVersionId = null,
    int? LayoutVersionNumber = null,
    ErrorReasonResponse? BlockedSubReason = null,
    IReadOnlyList<RestoreDocumentChangeResponse>? Documents = null);

/// <summary>Request of a lifecycle transition. <c>ExpectedStatus</c> guards against acting on a stale view; <c>Reason</c> is mandatory for Reopen (1..500 characters) and optional for Archive. <c>ExpectedLayoutVersionId</c> (Phase C9, D9-5, Submit only, optional): the edit layout the client validated against; a different current edit layout is 409 EDIT_LAYOUT_CHANGED. Omitted: validated against the current edit layout without stale-layout detection (compatibility exception). Other transitions validate no content and ignore it.</summary>
public sealed record RecordLifecycleRequest(long ExpectedContentRevision, string? ExpectedStatus = null, string? Reason = null, Guid? ExpectedLayoutVersionId = null);

/// <summary>Result of a committed lifecycle transition (the new accepted revision and the state it produced).</summary>
public sealed record RecordLifecycleResponse(Guid FormRecordId, string Transition, string PreviousStatus, string Status, DateTimeOffset? SubmittedOn, long ContentRevision, Guid? CommittedOperationId, string ETag, IReadOnlyList<string> AllowedTransitions);

public sealed record RecordPermissionsResponse(bool CanRead, bool CanEdit, bool CanManageAccess, bool CanTransferOwnership, bool IsCompleteProjection, bool CanEditSharedFields = false, bool ContributorWritesEnabled = false);

public sealed record CreateChildRecordRequest(Guid FormRelationshipDefinitionId, IReadOnlyDictionary<string, string> Values, IReadOnlyList<RecordGroupValuesRequest>? Groups = null);

public sealed record ChildRecordListResponse(RelationshipDefinitionResponse Relationship, IReadOnlyList<ChildRecordSummaryResponse> Items, long AuthorizationRevision);

public sealed record ChildRecordSummaryResponse(Guid FormRecordId, long ListSortOrder, string RecordStatus, long ContentRevision, IReadOnlyList<FieldValueResponse> SummaryValues, string IntegrityStatus);

public sealed record UnlinkChildRecordRequest(string RemovalReason);

/// <summary>
/// One local audit event. C14: <c>SharedEdit</c> is true for a record edit committed by a share editor (false for another edit, null for any
/// other action), from the event's <c>sharedEdit</c> metadata flag or, for older events, the server's fixed description; clients classify by it,
/// never by <c>EventDescription</c> (stored evidence text).
/// </summary>
public sealed record AuditEventResponse(Guid AuditEventId, DateTimeOffset EventOccurredOn, string EventCategory, string EventAction, string EventOutcome, Guid? ActorUserId, string? ActorDisplayName, string EventDescription, Guid CorrelationIdentifier, Guid? FileAttachmentId, Guid? TargetEntityId,
    bool? SharedEdit = null);

/// <summary>C14: <c>TrustNoteCode</c> is rendered by the client; <c>TrustNote</c> is a deprecated English fallback.</summary>
public sealed record RecordActivityResponse(Guid FormRecordId, IReadOnlyList<AuditEventResponse> Events, string TrustNote, string? TrustNoteCode = null);

// ---- Documents (B-05) ----

/// <summary>
/// <c>ExpectedLayoutVersionId</c> (Phase C9, D9-5, optional): the record's edit layout the client showed the upload policy for; a
/// different current edit layout is 409 EDIT_LAYOUT_CHANGED. A client that omits it is checked against the current edit layout's policy
/// without stale-layout detection (compatibility exception).
/// </summary>
/// <remarks>BL-DOCSEC-01 DS-1: <c>RequestedDocumentSecurityLevel</c> (optional) is the level asked for; null means the field's effective
/// default (new documents) or the document's current level (replacements). Only Secured is available in DS-1; the Authority refuses
/// Protected and Sealed with DOCUMENT_SECURITY_LEVEL_UNAVAILABLE.</remarks>
public sealed record BeginUploadRequest(Guid FormRecordId, Guid FieldDefinitionId, string OriginalFileName, string ContentType, long SizeBytes, Guid? ReplacesFileAttachmentId = null, Guid? ExpectedLayoutVersionId = null, string? RequestedDocumentSecurityLevel = null, string? DocumentPin = null)
{
    // BL-DOCSEC-01 DS-2b: the PIN of a new Protected document; never part of ToString, never persisted by the business runtime.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("FormRecordId = ").Append(FormRecordId).Append(", FieldDefinitionId = ").Append(FieldDefinitionId).Append(", RequestedDocumentSecurityLevel = ").Append(RequestedDocumentSecurityLevel).Append(", DocumentPin = ").Append(DocumentPin is null ? "null" : "[redacted]");
        return true;
    }
}

public sealed record UploadSessionResponse(Guid UploadSessionId, Guid FormRecordId, Guid FieldDefinitionId, string OriginalFileName, long DeclaredSizeBytes, int ChunkSizeBytes, int ExpectedChunkCount, IReadOnlyList<int> ReceivedChunkIndexes, long ReceivedBytes, string SessionState, string? FailureReasonCode, string ProcessingStage, DateTimeOffset SessionExpiresOn, Guid? FileAttachmentId, int? VersionNumber, string? ScanVerdict)
{
    /// <summary>
    /// BL-DOCSEC-01 DS-1 (§5.2): the Authority's one-time content token of this session's document intent, present only in the response
    /// of the Begin call that registered it (never on a replayed Begin or any later read). The browser keeps it in memory only and returns
    /// it with the SHA-256 of the exact uploaded bytes to <c>/content-binding</c>. It is never stored or logged by the server.
    /// </summary>
    public string? DocumentIntentToken { get; init; }

    /// <summary>BL-DOCSEC-01 DS-1: true once the content digest is bound to the session's intent (or the intent was bound at registration).</summary>
    public bool? DocumentContentBound { get; init; }

    /// <summary>BL-DOCSEC-01 DS-1: the level the Authority recorded for this session's intent (a hint; the Authority is authoritative).</summary>
    public string? DocumentSecurityLevel { get; init; }

    public override string ToString() => $"UploadSessionResponse {{ UploadSessionId = {UploadSessionId}, SessionState = {SessionState}, DocumentIntentToken = {(DocumentIntentToken is null ? "null" : "[redacted]")} }}";
}

/// <summary>
/// BL-DOCSEC-01 DS-1 (§5.2 step 4): binds the SHA-256 of the exact bytes the browser sent to the session's Authority intent, with the
/// token from Begin. Sent when the last chunk is acknowledged and before Complete. The token is never stored or logged.
/// </summary>
public sealed record BindUploadContentRequest(string DocumentIntentToken, string ContentSha256Hex)
{
    public override string ToString() => $"BindUploadContentRequest {{ DocumentIntentToken = [redacted], ContentSha256Hex = {ContentSha256Hex} }}";
}

public sealed record UploadChunkReceiptResponse(Guid UploadSessionId, int ChunkIndex, long ReceivedBytes, IReadOnlyList<int> ReceivedChunkIndexes, bool Complete);

public sealed record DocumentSummaryResponse(Guid FileAttachmentId, Guid FieldDefinitionId, string OriginalFileName, int CurrentVersionNumber, string DetectedContentType, long PlaintextSizeBytes, string ScanVerdict, string AttachmentLifecycleState, DateTimeOffset UploadedOn, Guid UploadedByUserId, bool InAcceptedManifest)
{
    /// <summary>
    /// BL-DOCSEC-01 DS-1: the document security level from the Authority's verified projection, present only for an authorized
    /// attachment (null when the Authority did not report one).
    /// </summary>
    public string? DocumentSecurityLevel { get; init; }

    /// <summary>Phase C16 (OD-AI-9): this version's ciphertext was deleted by an approved retention purge (no download; not an integrity failure).</summary>
    public bool IsDisposedByRetention { get; init; }
}

public sealed record DocumentVersionResponse(Guid FileAttachmentVersionId, int VersionNumber, string OriginalFileName, string DetectedContentType, long PlaintextSizeBytes, string ScanVerdict, string ScannerName, DateTimeOffset UploadedOn, Guid UploadedByUserId, string VersionState, long? ContentRevision)
{
    /// <summary>Phase C16 (OD-AI-9): this version's ciphertext was deleted by an approved retention purge (no download; not an integrity failure).</summary>
    public bool IsDisposedByRetention { get; init; }
}

public sealed record DocumentDetailResponse(DocumentSummaryResponse Document, IReadOnlyList<DocumentVersionResponse> Versions);

public sealed record RemoveDocumentRequest(long ExpectedContentRevision, string RemovalReason);

// ---- Dashboard ----

public sealed record DashboardWidgetDefinitionResponse(string WidgetIdentifier, string WidgetTitle, string WidgetType, int MinimumColumnSpan, string DataEndpointKey);

public sealed record DashboardResponse(IReadOnlyList<DashboardWidgetDefinitionResponse> Widgets, IReadOnlyList<string> Capabilities);

public sealed record DashboardCountResponse(string WidgetIdentifier, long Count, DateTimeOffset ComputedOn, string Scope);

/// <summary>One share of a record as projected locally; the authority remains the only permission source.</summary>
public sealed record RecordShareSummaryResponse(Guid RecordShareId, Guid FormRecordId, Guid SharedByUserId, string? SharedByDisplayName, Guid? RecipientUserId, string? RecipientDisplayName, Guid? RecipientTeamId, string RecipientRole, string ShareScope, string ShareStatus, long ShareRevision, DateTimeOffset ShareCreatedOn, DateTimeOffset? ShareRevokedOn, IReadOnlyList<string> FieldKeys);

public sealed record RecordShareListResponse(IReadOnlyList<RecordShareSummaryResponse> Items, long AuthorizationRevision);

// ---- Owner message 7: Security Administrators (Organization settings) ----

/// <summary>A current Security Administrator: display name (directory label), verified identity and appointment time.</summary>
public sealed record SecurityAdministratorResponse(Guid UserId, string DisplayName, string IdentityIssuer, string IdentitySubject, DateTimeOffset AppointedOn, bool IsCurrentUser);

/// <summary>A verified member of the organization who can be appointed (shown to Security Administrators only).</summary>
public sealed record SecurityAdministratorCandidateResponse(Guid UserId, string DisplayName, string IdentityIssuer, string IdentitySubject);

/// <summary>
/// <c>CanManage</c>: the caller is a Security Administrator (may appoint and remove). Organization owners see the roster
/// read-only. <c>AppointmentOperational</c> is false where the Authority cannot accept the required step-up (production
/// and staging until PB-08).
/// </summary>
public sealed record SecurityAdministratorsResponse(bool CanManage, bool AppointmentOperational, string AppointmentUnavailableReason, IReadOnlyList<SecurityAdministratorResponse> Administrators,
    IReadOnlyList<SecurityAdministratorCandidateResponse> Candidates);

/// <summary><c>UseDevelopmentStepUp</c> presents the development-only synthetic step-up (accepted only where that path is enabled).</summary>
public sealed record AppointSecurityAdministratorRequest(Guid UserId, string? Reason, bool UseDevelopmentStepUp = false);

public sealed record RemoveSecurityAdministratorRequest(string? Reason, bool UseDevelopmentStepUp = false);
