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

    /// <summary>A Proposed authorization expires undecided at this time; an Approved one may start dispositions only before it.</summary>
    public DateTimeOffset AuthorizationExpiresOn { get; set; }

    public DateTimeOffset AuthorizationModifiedOn { get; set; }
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
}
