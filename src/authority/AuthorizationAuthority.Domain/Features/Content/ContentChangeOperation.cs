namespace AuthorizationAuthority.Domain.Features.Content;

/// <summary>Prepared/committed content operation (CROSS_SYSTEM §3). The candidate leaf set the authority signed is stored alongside so commit can prove the staged bytes are exactly what was approved.</summary>
public sealed class ContentChangeOperation
{
    public Guid ContentChangeOperationId { get; set; }

    public Guid OrganizationId { get; set; }

    public Guid FormRecordId { get; set; }

    public Guid ActorIdentityBindingId { get; set; }

    public string OperationIdempotencyKey { get; set; } = string.Empty;

    public byte[] OperationRequestDigest { get; set; } = [];

    public long ExpectedAuthorizationRevision { get; set; }

    public long ExpectedContentRevision { get; set; }

    public long CandidateContentRevision { get; set; }

    public int CandidateKeyVersion { get; set; }

    public byte[] CandidateManifestRoot { get; set; } = [];

    public byte[] CandidateLeafIndexDigest { get; set; } = [];

    public long CandidateLeafCount { get; set; }

    public string OperationStateName { get; set; } = ContentOperationStates.Prepared;

    public string? OperationQuarantineReasonCode { get; set; }

    public Guid CorrelationIdentifier { get; set; }

    public DateTimeOffset OperationCreatedOn { get; set; }

    public DateTimeOffset OperationExpiresOn { get; set; }

    public DateTimeOffset? OperationCommittedOn { get; set; }

    /// <summary>Set for workload reprotection operations: the effective PublishFormSecurityRevision command that authorizes them. Null for user operations.</summary>
    public Guid? ReprotectionCommandId { get; set; }

    /// <summary>
    /// Phase C14b (OD-C14b-4 A): the canonical JSON of the organization catalogue head revisions the write validated option availability
    /// against (the Prepare request's catalog_policy_fence), or null when it validated none. Re-checked at Commit under the organization lock.
    /// </summary>
    public string? CatalogPolicyFenceJson { get; set; }

    /// <summary>
    /// Phase C16 AC-3: the application's statement of what this user operation does (Edit, Submit, Reopen, Archive, Unarchive, Restore),
    /// or null when the caller stated none (older builds, reprotection, document and upload writes). Immutable after the Prepare insert.
    /// </summary>
    public string? OperationIntentName { get; set; }

    /// <summary>Phase C16 AC-3: for a Restore, the accepted earlier operation of the same record it restores (validated at Prepare). Immutable.</summary>
    public Guid? RestoredFromOperationId { get; set; }

    /// <summary>
    /// E3-M2b-1 CARV (P): the content acceptance rule version the preparing build applied, written once in the Prepare insert and
    /// immutable afterwards (database state guard). NULL for operations prepared by a build that predates CARV.
    /// </summary>
    public int? PrepareAcceptanceRuleVersion { get; set; }

    /// <summary>
    /// E3-M2b-1 CARV (C): the rule version of the build that committed the operation, written only with the Committed transition.
    /// The database requires C = P for a stamped operation (or both NULL for a legacy one) and C NULL for any other state.
    /// </summary>
    public int? CommitAcceptanceRuleVersion { get; set; }
}

public static class ContentOperationStates
{
    public const string Prepared = "Prepared";
    public const string Committed = "Committed";
    public const string Aborted = "Aborted";
    public const string Quarantined = "Quarantined";
}

/// <summary>One candidate leaf the authority signed during prepare. Immutable.</summary>
public sealed class ContentCandidateLeaf
{
    public Guid ContentCandidateLeafId { get; set; }

    public Guid ContentChangeOperationId { get; set; }

    public byte[] ManifestItemKey { get; set; } = [];

    public byte ManifestItemKindCode { get; set; }

    public Guid ManifestItemId { get; set; }

    public string MutationKindName { get; set; } = string.Empty;

    public byte[] CanonicalPayloadDigest { get; set; } = [];

    public byte[] RowSignature { get; set; } = [];

    public byte[] LeafDigest { get; set; } = [];

    /// <summary>C10 WP8: the verified attachment version number of an attachment candidate (see <see cref="RecordManifestLeaf.AttachmentVersionNumber"/>).</summary>
    public int? AttachmentVersionNumber { get; set; }

    /// <summary>
    /// C10 (review D-1): for an attachment candidate also present in the accepted head, the accepted version number Prepare read from the
    /// verified current snapshot (proven equal to the accepted head). Used at Commit only when the accepted leaf carries no evidence (a
    /// head accepted before this evidence existed); never business-supplied. Null otherwise.
    /// </summary>
    public int? AcceptedAttachmentVersionNumber { get; set; }

    /// <summary>C10 (review D-1): the accepted content fingerprint Prepare derived from the same verified current row (see <see cref="AcceptedAttachmentVersionNumber"/>).</summary>
    public byte[]? AcceptedAttachmentContentFingerprint { get; set; }
}

public static class ContentMutationKinds
{
    public const string Add = "Add";
    public const string Update = "Update";
    public const string Remove = "Remove";
    public const string Unchanged = "Unchanged";

    /// <summary>A plaintext row of a field replaced by an encrypted row of the same item (reprotection operations only).</summary>
    public const string Reprotect = "Reprotect";

    /// <summary>An encrypted row of a field replaced by a plaintext row of the same item (deprotection operations only, Amendment A1).</summary>
    public const string Deprotect = "Deprotect";
}
