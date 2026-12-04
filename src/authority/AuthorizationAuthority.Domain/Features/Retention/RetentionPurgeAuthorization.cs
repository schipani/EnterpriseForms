namespace AuthorizationAuthority.Domain.Features.Retention;

/// <summary>Phase C16 (OD-AI-9): states of a retention purge authorization.</summary>
public static class RetentionPurgeAuthorizationStates
{
    public const string Proposed = "Proposed";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string Withdrawn = "Withdrawn";
}

/// <summary>Phase C16: why a purge is authorized (mirrors the business <c>RetentionDispositionBases</c>).</summary>
public static class RetentionDispositionBasisNames
{
    public const string RetentionPolicy = "RetentionPolicy";
    public const string OrganizationOffboarding = "OrganizationOffboarding";
}

/// <summary>Phase C16: kinds of an Authority-held content disposition.</summary>
public static class RecordContentDispositionKinds
{
    /// <summary>The whole record's content was purged: its head answers <c>RECORD_PURGED</c> instead of being verified.</summary>
    public const string RecordPurged = "RecordPurged";

    /// <summary>The field's value items of every accepted revision before <c>DisposedBeforeContentRevision</c> may be absent (DR-C7-4).</summary>
    public const string FieldHistoryDisposed = "FieldHistoryDisposed";

    /// <summary>C16-AIR-02: the ciphertext of one attachment version that is not in the current head was deleted.</summary>
    public const string AttachmentVersionDisposed = "AttachmentVersionDisposed";
}

/// <summary>Phase C16 (C16-AIR-01): the categories an authorization may name (mirrors the business retention categories).</summary>
public static class RetentionAuthorizedCategories
{
    public const string DeletedRecords = "DeletedRecords";
    public const string ArchivedRecords = "ArchivedRecords";
    public const string SoftDeletedAttachmentVersions = "SoftDeletedAttachmentVersions";
    public const string ImportJobMetadata = "ImportJobMetadata";
    public const string ExportJobMetadata = "ExportJobMetadata";
    public const string ResolvedAccessRequests = "ResolvedAccessRequests";
    public const string PreEncryptionPlaintextHistory = "PreEncryptionPlaintextHistory";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        DeletedRecords, ArchivedRecords, SoftDeletedAttachmentVersions, ImportJobMetadata, ExportJobMetadata, ResolvedAccessRequests, PreEncryptionPlaintextHistory,
    };
}

public static class RetentionScopeKinds
{
    public const string Organization = "Organization";
    public const string Form = "Form";
}

public static class RetentionLegalHoldScopes
{
    public const string Organization = "Organization";
    public const string Form = "Form";
    public const string Record = "Record";
}

public static class RetentionLegalHoldStates
{
    public const string Active = "Active";
    public const string Released = "Released";
}

/// <summary>
/// Phase C16 (C16-AIR-01): an Authority-held legal hold. While Active, the Authority refuses every disposition in its scope (the whole
/// organization, one form's records, or one record), whatever the business database says. Placed and released with step-up by an
/// Organization Owner or Security Administrator; both transitions are journaled on the audit stream.
/// </summary>
public sealed class RetentionLegalHold
{
    public Guid RetentionLegalHoldId { get; set; }

    public Guid OrganizationId { get; set; }

    public string HoldScopeName { get; set; } = RetentionLegalHoldScopes.Organization;

    public Guid? FormDefinitionId { get; set; }

    public Guid? FormRecordId { get; set; }

    public string HoldStatusName { get; set; } = RetentionLegalHoldStates.Active;

    /// <summary>The Organization Owner or Security Administrator who placed it (null when platform operators placed it; C17 re-review R-4).</summary>
    public Guid? PlacedByAuthorityUserId { get; set; }

    /// <summary>
    /// C17 re-review R-4: set instead of <see cref="PlacedByAuthorityUserId"/> when two platform operators placed the hold while re-evaluating
    /// the holds of an organization being offboarded (no organization role is left after revocation). Exactly one of the two is set.
    /// </summary>
    public Guid? PlacedByPlatformOperatorId { get; set; }

    public DateTimeOffset HoldPlacedOn { get; set; }

    public Guid? ReleasedByAuthorityUserId { get; set; }

    public DateTimeOffset? HoldReleasedOn { get; set; }
}

/// <summary>
/// Phase C16 (OD-AI-9, two-person rule): the Authority-held authorization of one retention purge. A user holding
/// <c>manage_configuration</c> or <c>administer_security</c> proposes; a different such user approves with step-up. Only an Approved,
/// unexpired authorization lets the business worker dispose content; every disposition journals the authorization and both users.
/// The authorization binds the business proposal's scope digest (scope, form, categories and cut-offs) but does not itself enumerate items.
/// </summary>
public sealed class RetentionPurgeAuthorization
{
    public Guid RetentionPurgeAuthorizationId { get; set; }

    public Guid OrganizationId { get; set; }

    public string DispositionBasisName { get; set; } = RetentionDispositionBasisNames.RetentionPolicy;

    public string AuthorizationStatusName { get; set; } = RetentionPurgeAuthorizationStates.Proposed;

    /// <summary>Lower-case hex SHA-256 of the business proposal's canonical scope (bound at proposal, never changed).</summary>
    public string AuthorizationScopeDigestHex { get; set; } = string.Empty;

    public Guid ProposedByAuthorityUserId { get; set; }

    public DateTimeOffset AuthorizationProposedOn { get; set; }

    public Guid? DecidedByAuthorityUserId { get; set; }

    public DateTimeOffset? AuthorizationDecidedOn { get; set; }

    /// <summary>
    /// C17 re-review m10: the platform operator who completed an offboarding case's AuthorizeDisposition stage. Set (with
    /// <see cref="DecidedByAuthorityUserId"/> null) only on the authorization an offboarding case confers; a platform operator id is never
    /// stored as an Authority user id.
    /// </summary>
    public Guid? DecidedByPlatformOperatorId { get; set; }

    /// <summary>A Proposed authorization expires undecided at this time; an Approved one may start dispositions only before it.</summary>
    public DateTimeOffset AuthorizationExpiresOn { get; set; }

    public DateTimeOffset AuthorizationModifiedOn { get; set; }

    /// <summary>C16-AIR-01: Organization or Form (immutable; the Authority checks every disposition against it).</summary>
    public string AuthorizedScopeKindName { get; set; } = RetentionScopeKinds.Organization;

    public Guid? AuthorizedFormDefinitionId { get; set; }

    /// <summary>C16-AIR-01: the authorized categories, sorted, comma-separated (immutable).</summary>
    public string AuthorizedCategoryNames { get; set; } = string.Empty;

    /// <summary>C16-AIR-01: canonical JSON object category → eligibility cut-off (UTC ISO 8601); empty object for offboarding (immutable).</summary>
    public string AuthorizedCutoffsJson { get; set; } = "{}";
}

/// <summary>
/// Phase C16: an accepted content disposition of one record (insert-only). It changes how the record's accepted manifests are verified,
/// never the manifests, leaves or journal themselves (immutable evidence is never purged).
/// </summary>
public sealed class RecordContentDisposition
{
    public Guid RecordContentDispositionId { get; set; }

    public Guid OrganizationId { get; set; }

    public Guid FormRecordId { get; set; }

    public string DispositionKindName { get; set; } = RecordContentDispositionKinds.RecordPurged;

    /// <summary>The field whose historic values were disposed (FieldHistoryDisposed only).</summary>
    public Guid? DisposedFieldDefinitionId { get; set; }

    /// <summary>Accepted revisions strictly below this revision are affected (the head revision at disposition time).</summary>
    public long DisposedBeforeContentRevision { get; set; }

    public Guid RetentionPurgeAuthorizationId { get; set; }

    public DateTimeOffset ContentDisposedOn { get; set; }

    /// <summary>C16-AIR-02: the attachment whose version was disposed (AttachmentVersionDisposed only).</summary>
    public Guid? DisposedFileAttachmentId { get; set; }

    public int? DisposedAttachmentVersionNumber { get; set; }
}

/// <summary>
/// C16-AIR-R02: the first time the Authority accepted an encryption requirement for a field (write-once: a later re-publication, classification
/// raise or re-encryption never moves it). Only revisions accepted before it can hold the field's pre-encryption plaintext, so it bounds which
/// historical leaves a field-history disposition may excuse.
/// </summary>
public sealed class FieldProtectionFirstUpgrade
{
    public Guid FieldProtectionFirstUpgradeId { get; set; }

    public Guid OrganizationId { get; set; }

    public Guid FieldDefinitionId { get; set; }

    public Guid? FormDefinitionId { get; set; }

    public DateTimeOffset FirstUpgradedOn { get; set; }

    public Guid FirstUpgradeSecurityCommandId { get; set; }
}
