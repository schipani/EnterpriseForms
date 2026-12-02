namespace EnterpriseForms.Contracts.Features;

// Phase C7 Advanced Field Search wire contracts (/api/v1, ADR-PB-004, docs/architecture/PHASE_C7_ADVANCED_FIELD_SEARCH.md §5.2).
// Predicate values travel in request bodies only (never in URLs) as invariant text per value type, like record values.

/// <summary>
/// Server-authoritative search capabilities for one form and the calling user. The browser never infers searchability
/// from a field's type or classification: only <c>Fields</c> may be offered as predicates. <c>NotSearchableFields</c> lists
/// fields the caller may know about that cannot be searched (for example "ENCRYPTED"); a field the caller may not know
/// about appears in neither list. Phase C7 M0: <c>FieldValueSearchAvailable</c> is false (reason
/// <c>TRUSTED_SEARCH_NOT_ENABLED</c>) and both lists are empty, because trusted execution does not exist yet.
/// </summary>
public sealed record FieldSearchCapabilitiesResponse(
    Guid FormDefinitionId,
    bool FieldValueSearchAvailable,
    string? UnavailableReasonCode,
    int MaximumConditions,
    string ConditionJoin,
    IReadOnlyList<FieldSearchCapabilityField> Fields,
    IReadOnlyList<FieldSearchNotSearchableField> NotSearchableFields,
    long? PolicyRevision,
    bool? IncludesUnavailableOptions = null);

/// <summary>
/// One searchable field: its value type, the operators the server allows for it, and (Option) the selectable option ids.
/// C-188: <c>InCurrentVersion</c> is false for a field that is no longer in the form, searched under a retained-field approval
/// (its latest retained values only).
/// </summary>
public sealed record FieldSearchCapabilityField(
    Guid FieldDefinitionId,
    string DisplayLabel,
    string ValueType,
    IReadOnlyList<string> Operators,
    IReadOnlyList<FieldSearchOptionChoice> Options,
    int? MinimumTextLength,
    int? MaximumTextLength,
    bool InCurrentVersion = true);

/// <summary>
/// One selectable option of a searchable dropdown field. Phase C14b (OD-C14b-5 A): <c>AvailabilityStatus</c> is the option's current
/// availability (<c>OptionAvailabilityStatuses</c>); a search builder shows options that are not <c>Available</c> in a separate "No longer
/// available" group, for finding records that hold them (no new value is chosen). Null when the organization's option catalogue could not
/// be verified. With <c>includeUnavailable=false</c> only available options are listed (<c>IncludesUnavailableOptions</c> false; true when every option is listed; null only from servers before C14b).
/// </summary>
public sealed record FieldSearchOptionChoice(Guid FieldOptionId, string DisplayText, string? AvailabilityStatus = null);

/// <summary>A field the caller may know about but cannot search; <c>ReasonCode</c> is <c>ENCRYPTED</c> or <c>NOT_APPROVED</c>.</summary>
public sealed record FieldSearchNotSearchableField(Guid FieldDefinitionId, string DisplayLabel, string ReasonCode);

/// <summary>
/// One AND-combined condition. <c>ValueType</c> is String, Integer, Decimal, Date (yyyy-MM-dd), DateTime (ISO 8601 with
/// offset), Boolean or Option (a field option id). <c>between</c> takes <c>LowerBound</c> and <c>UpperBound</c> (inclusive);
/// <c>isTrue</c>/<c>isFalse</c> take no value; every other operator takes <c>Value</c>.
/// </summary>
public sealed record FieldSearchCondition(
    Guid FieldDefinitionId,
    string Operator,
    string ValueType,
    string? Value = null,
    string? LowerBound = null,
    string? UpperBound = null);

/// <summary>Advanced field search over one selected form; the metadata filters, sort and page size mean what they mean in My Records.</summary>
public sealed record FieldSearchRequest(
    Guid FormDefinitionId,
    IReadOnlyList<FieldSearchCondition>? Conditions,
    string? RecordStatus = null,
    bool IncludeArchived = false,
    bool IncludeChildren = false,
    string? SortBy = null,
    string? SortDirection = null,
    int PageSize = 25);

/// <summary>Another page of a verified result: the opaque cursor is bound to the caller, session, query and verified snapshot.</summary>
public sealed record FieldSearchPageRequest(string? Cursor);

/// <summary>
/// A complete, verified result page (returned only when every eligible record was authenticated at one snapshot; anything
/// else is a typed failure, never a partial page). Rows reuse the My Records item so results render in the same table.
/// </summary>
/// <remarks>
/// IX-4 (design §6.6): <c>ResultBasis</c> names the engine. <c>VerifiedScan</c>: every record in scope was read and verified at search
/// time (rows carry <c>ProjectionVerified=true</c>). <c>AuthorityAcceptedContent</c>: the Authority's index evaluated the content it
/// last accepted for each record; the business copy was not checked by the search (rows carry <c>ProjectionVerified=false</c>) and
/// is fully verified when a record is opened. Optional; older clients ignore it.
/// </remarks>
public sealed record FieldSearchResponse(
    IReadOnlyList<RecordListItemResponse> Items,
    int TotalCount,
    int PageStart,
    int PageSize,
    string SnapshotReference,
    long AuthorizationRevision,
    string Completeness,
    string ScopeStatement,
    string? ContinuationToken = null,
    string? PreviousToken = null,
    string? ResultBasis = null,
    string? ScopeStatementCode = null,
    IReadOnlyDictionary<string, object>? ScopeStatementParameters = null);

/// <summary>
/// Testing environment only (Phase C7 M1 proof, never part of the published API): outcome and cost of verifying the caller's
/// complete scope of one form through the Authority catalogue and batch verification. Counts and identifiers only.
/// </summary>
public sealed record SearchScopeVerificationResponse(
    Guid SearchCatalogueSnapshotId,
    Guid FormDefinitionId,
    long AuthorizationRevision,
    long ContentIntegrityRevision,
    int CatalogueEntryCount,
    int RecordsWithoutContent,
    int VerifiedRecordCount,
    int CompleteProjectionCount,
    IReadOnlyList<Guid> VerifiedRecordIds,
    int AuthorityCalls,
    int VerificationBatches,
    long VerifiedBytes,
    double ElapsedMilliseconds);

public sealed record SearchScopeVerificationRequest(Guid FormDefinitionId);

/// <summary>IX-2 Testing only: O-2 parity of the per-record and the set-based content reader over the caller's own catalogue (counts only).</summary>
/// <summary>IX-3 (Testing only): V1's answer and the shadow comparison for one search — ids and counts only, never values.</summary>
public sealed record FieldSearchShadowTestingResponse(int? VerifiedScanTotal, string? VerifiedScanError, string Classification, string? SkippedReason, int? IndexedTotal, string? IndexedError, int? FirstDifferingPosition, long ShadowElapsedMilliseconds);

public sealed record AcceptedContentReaderParityResponse(int RecordsCompared, int ItemsCompared, int ValuesCompared, int Mismatches, double PerRecordMilliseconds, double SetBasedMilliseconds);

// ---- Phase C7 M2 (AC-6): search approval configuration (Form Designer "Search" section). Decisions are the Authority's.

/// <summary>
/// One field of the form's latest Authority-registered published version. <c>Eligibility</c>: Eligible, Encrypted,
/// ClassificationNotPermitted, OrganizationSearchDisabled, OrganizationPolicyMissing, ProtectionPending, TypeNotSearchable.
/// <c>ApprovalState</c>: None, Active, Withdrawn, Invalidated.
/// </summary>
/// <remarks>C-188: fields of earlier registered versions that the latest one no longer places are listed with <c>InCurrentVersion</c>
/// false ("No longer in the form") and <c>LastPlacedVersionNumber</c>; <c>ApprovalScope</c> is CurrentVersion or RetainedField
/// (null when the field has never been approved).</remarks>
public sealed record FieldSearchStatusResponse(Guid FieldDefinitionId, string FieldLabel, string FieldDataType, string FieldClassification, string ProtectionMode, string Eligibility,
    string ApprovalState, string? InvalidationReason, IReadOnlyList<string> ApprovedOperators, IReadOnlyList<string> PermittedOperators,
    bool InCurrentVersion = true, int? LastPlacedVersionNumber = null, string? ApprovalScope = null);

/// <summary>
/// <c>CanApprove</c>: the caller holds administer_security. <c>ApprovalOperational</c>: the Authority can accept approvals
/// at all (false in production and staging until PB-08 step-up exists; reason in <c>ApprovalUnavailableReason</c>).
/// <c>RegisteredFormVersionNumber</c> is null when no published version is registered with the Authority.
/// <c>FieldSearchers</c> (who may run field searches on this form) is listed only for security administrators; null otherwise.
/// </summary>
/// <remarks>C-188: <c>RetainedFieldApprovalsEnabled</c> — whether this environment accepts approvals of fields that are no longer in the form.</remarks>
public sealed record FieldSearchConfigurationResponse(Guid FormDefinitionId, bool PlaintextSearchPermitted, long SearchPolicyRevision, bool CanApprove, bool ApprovalOperational,
    string ApprovalUnavailableReason, int? RegisteredFormVersionNumber, IReadOnlyList<FieldSearchStatusResponse> Fields, IReadOnlyList<FormAccessSubjectResponse>? FieldSearchers = null,
    bool RetainedFieldApprovalsEnabled = false);

/// <summary><c>UseDevelopmentStepUp</c> presents the development-only synthetic step-up marker; the Authority accepts it only where that path is enabled (never production or staging).</summary>
/// <remarks>C-188: <c>ApprovalScope</c> null or <c>CurrentVersion</c> approves a field of the latest registered version; <c>RetainedField</c>
/// approves searching the latest retained values of a field that is no longer in the form (where the environment enables it).</remarks>
public sealed record ApproveFieldSearchRequest(IReadOnlyList<string>? Operators, string? ApprovalReference, bool UseDevelopmentStepUp = false, string? ApprovalScope = null);

public sealed record WithdrawFieldSearchRequest(string? Reason);

public sealed record UpdateFieldSearchersRequest(IReadOnlyList<Guid>? GrantUserIds, IReadOnlyList<Guid>? GrantTeamIds, IReadOnlyList<Guid>? RevokeUserIds, IReadOnlyList<Guid>? RevokeTeamIds);

/// <summary>
/// Phase C12 WP1 (OD-C12-3 A): grants or revokes the form's Record exporter permission (<c>record_exporter</c>). Users only (no teams);
/// security administrators only; requires step-up (<c>UseDevelopmentStepUp</c> is the synthetic Development/Testing path only); the
/// Authority refuses a grant to the caller (403 EXPORT_SELF_GRANT_REFUSED). Export never implies read and read never implies export.
/// </summary>
/// <summary>C12 review finding 15: the users who may export the form's records (Authority desired state; display names from the local directory).</summary>
public sealed record RecordExportersResponse(Guid FormDefinitionId, IReadOnlyList<FormAccessSubjectResponse> Exporters);

public sealed record UpdateRecordExportersRequest(IReadOnlyList<Guid>? GrantUserIds, IReadOnlyList<Guid>? RevokeUserIds, bool UseDevelopmentStepUp = false);

// ---- Phase C7 M3: search-approval administration (security administrators; no Designer or record access) ----

/// <summary>A form with an Authority-registered published version: registered title (null before M3 registrations), version and counts.</summary>
/// <remarks>C-188 (D-H8): <c>RetainedApprovalCount</c> — Active approvals of fields no longer in the form (review inventory).</remarks>
public sealed record FieldSearchAdministrationFormResponse(Guid FormDefinitionId, string FormTitle, bool FormTitleRegistered, int RegisteredFormVersionNumber, DateTimeOffset RegisteredOn,
    int FieldCount, int EligibleFieldCount, int ActiveApprovalCount, int InvalidatedApprovalCount, int RetainedApprovalCount = 0);

/// <summary><c>ApprovalOperational</c> false (with <c>ApprovalUnavailableReason</c>) where approvals cannot be accepted (production and staging until PB-08).</summary>
public sealed record FieldSearchAdministrationResponse(bool PlaintextSearchPermitted, bool ApprovalOperational, string ApprovalUnavailableReason, IReadOnlyList<FieldSearchAdministrationFormResponse> Forms);

/// <summary>IX-2 SearchProjectionRebuild: an upper-case reason code (3..64 characters: A-Z, 0-9, _), journaled with the request.</summary>
public sealed record SearchProjectionRebuildRequest(string? RebuildReasonCode);

/// <summary>IX-2: the index state before and after the rebuild request (Rebuilding until the builder and the Authority's attestations complete).</summary>
public sealed record SearchProjectionRebuildResponse(string PreviousProjectionStatus, string? PreviousStatusReasonCode, string ProjectionStatus, int EntriesPurged, int CoveragesReturnedToBuilding);
