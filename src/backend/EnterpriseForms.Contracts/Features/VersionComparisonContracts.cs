namespace EnterpriseForms.Contracts.Features;

// Phase C9 M2 (WP-3, WP-4, WP-5): semantic layout comparison, publish impact and version-to-version comparison. Form-design
// metadata only (labels, rules, limits, options as published); no record values are ever part of these responses.

/// <summary>One changed aspect of an element. <c>Aspect</c> is a stable code (Label, Required, MaxLength, OptionDeactivated, …); <c>Subject</c> names the option it concerns; <c>Tightened</c> marks a rule or limit that is proven to refuse input it accepted before (a replaced rule or pattern is a behaviour change of unknown direction and is not marked).</summary>
/// <remarks>Phase C14 (D9-9a): translation aspects (TitleTranslation, DescriptionTranslation, LabelTranslation, HelpTextTranslation, PlaceholderTranslation, OptionLabelTranslation) carry the translation's <c>LanguageCode</c>; SourceLanguage carries the before and after codes.</remarks>
/// <remarks>Phase C14b (D9-9b, WP-0 §3.9): aspect <c>OptionDisabledByOrganization</c> (value kind AVAILABILITY; <c>Subject</c> names the option) annotates an option of the compared versions that the organization currently disables; snapshots are unchanged and partial readers see no annotation outside their projection.</remarks>
/// <remarks>Phase C14 (§3.3): structured aspects carry <c>ValueKind</c> (BOOLEAN, PRESENCE, AVAILABILITY, PLACEMENT, REPEAT, UPLOAD_POLICY, PROTECTION) with typed <c>BeforeValues</c>/<c>AfterValues</c>; their English <c>Before</c>/<c>After</c> texts are a deprecated fallback.</remarks>
public sealed record LayoutChangeDetailResponse(string Aspect, string Significance, string? Before, string? After, string? Subject, bool Tightened, string? LanguageCode = null,
    string? ValueKind = null, IReadOnlyDictionary<string, object>? BeforeValues = null, IReadOnlyDictionary<string, object>? AfterValues = null);

/// <summary>
/// One changed element, identified by its stable id. <c>Target</c>: Form, Section, Field, DocumentCollection, RelatedFormList.
/// <c>ChangeType</c>: Added, Removed, Modified, Moved. <c>Significance</c>: Presentation (wording, width, position, order),
/// Behaviour (validation, rules, read-only, options, limits, protection) or Structure (added or removed).
/// </summary>
/// <remarks>Phase C14: <c>LabelMissing</c> is true when the element has no label (<c>Label</c> then holds a deprecated English placeholder).</remarks>
public sealed record LayoutChangeResponse(string Target, string ElementId, string ChangeType, string Significance, string Label, string? SectionTitle, IReadOnlyList<LayoutChangeDetailResponse> Details, bool LabelMissing = false);

/// <summary>Counts and changes, in the order of the later layout then removed items.</summary>
public sealed record LayoutComparisonResponse(int AddedCount, int RemovedCount, int BehaviourChangeCount, int PresentationChangeCount, bool HasChanges, IReadOnlyList<LayoutChangeResponse> Changes);

/// <summary>One side of a comparison: a published version (<c>Kind</c> = Version) or the current draft (<c>Kind</c> = Draft).</summary>
public sealed record ComparedLayoutResponse(string Kind, Guid? FormVersionId, int? VersionNumber, long? DraftRevision, DateTimeOffset? PublishedOn);

/// <summary>Phase C9 WP-5: comparison of two published versions, or of a published version and the draft (as it would be published).</summary>
public sealed record VersionComparisonResponse(Guid FormDefinitionId, ComparedLayoutResponse From, ComparedLayoutResponse To, LayoutComparisonResponse Comparison);

/// <summary>
/// A publish-impact notice. <c>Code</c>: NEW_REQUIRED_FIELDS, VALIDATION_TIGHTENED, OPTIONS_NO_LONGER_AVAILABLE,
/// LIMITS_TIGHTENED, ELEMENTS_REMOVED, READ_ONLY_OR_HIDDEN, PROTECTION_CHANGED, REPEATING_SECTIONS_CHANGED, PRESENTATION_ONLY,
/// NO_CHANGES; Phase C14b (D9-9b): OPTIONS_DISABLED_BY_ORGANIZATION, DEFAULT_OPTION_UNAVAILABLE, REQUIRED_WITHOUT_AVAILABLE_OPTION (current
/// organization availability; <c>OrganizationCatalogComparisonCodes</c>).
/// <c>Severity</c>: Attention (records edited with the new version may need attention) or Information. Notices describe
/// potential impact on future edits; publishing never deletes or changes stored values.
/// </summary>
/// <remarks>Phase C14: <c>Items</c> identify each element (and option) the notice concerns by stable id; <c>ElementLabels</c> (with the English "label: option" composition) is a deprecated fallback.</remarks>
public sealed record PublishImpactNoticeResponse(string Code, string Severity, IReadOnlyList<string> ElementLabels, IReadOnlyList<PublishImpactNoticeItemResponse>? Items = null);

/// <summary>Phase C14: one element of a publish-impact notice (<c>OptionLabel</c> only for option notices; labels are the designer's texts).</summary>
public sealed record PublishImpactNoticeItemResponse(string Target, string ElementId, string Label, bool LabelMissing, string? OptionLabel);

/// <summary>
/// Approximate record-level impact, over records the caller may discover only (D9-4): visible records of the form, how
/// many would be shown and how many edited with the new version under the form's version behaviour, authorized records
/// without listing details (not counted). No field values are counted.
/// </summary>
public sealed record PublishRecordImpactResponse(int VisibleRecordCount, int ShownWithNewVersionCount, int EditedWithNewVersionCount, int UnavailableRecordCount, long AuthorizationRevision, bool CountsAreApproximate, string ScopeStatement, string ScopeStatementCode = "COUNTS_DISCOVERABLE_RECORDS_APPROXIMATE");

/// <summary>
/// Phase C9 WP-4: what publishing the current draft would change, before confirming. <c>Comparison</c> is the current
/// version against the draft exactly as it would be published. <c>CanPublish</c> is false with a reason when the draft is
/// identical to the current version or invalid. Read-only: nothing is written or audited. Phase C14: the draft's <c>SourceLanguage</c> and
/// per-language <c>TranslationCompleteness</c> (publishing with missing translations is allowed, OD-C14-6 A).
/// </summary>
public sealed record PublishImpactResponse(
    Guid FormDefinitionId,
    long DraftRevision,
    int? CurrentVersionNumber,
    int NextVersionNumber,
    string VersionBehavior,
    bool CanPublish,
    string? BlockedReasonCode,
    string? BlockedReason,
    LayoutComparisonResponse Comparison,
    IReadOnlyList<PublishImpactNoticeResponse> Notices,
    PublishRecordImpactResponse Records,
    string DataStatement,
    string SourceLanguage = "en",
    IReadOnlyList<TranslationCompletenessResponse>? TranslationCompleteness = null,
    string DataStatementCode = "PUBLISH_PRESERVES_STORED_VALUES",
    ErrorReasonResponse? BlockedSubReason = null);
