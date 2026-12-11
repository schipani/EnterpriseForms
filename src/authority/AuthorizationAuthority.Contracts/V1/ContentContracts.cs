namespace AuthorizationAuthority.Contracts.V1;

/// <summary>Merkle v1 item kinds (MERKLE_RECORD_MANIFEST_PROTOCOL.md §2.1). Wire values equal the kind codes.</summary>
public enum ManifestItemKind
{
    RecordHeader = 1,
    RepeatedGroup = 2,
    FieldValue = 3,
    FieldSelection = 4,
    Attachment = 5,
    AttachmentLifecycle = 6,
}

/// <summary>
/// One candidate item of the complete proposed snapshot. The canonical bytes are DynamicForms/RowHmac/v1 framed
/// bytes produced by the trusted business runtime from the staged values; the authority binds them to the approved
/// organization/key version/entity kind before signing (no arbitrary sign-any-bytes endpoint, invariant A9).
/// </summary>
public sealed record CandidateContentItem(ManifestItemKind ItemKind, Guid ItemId, string CanonicalBytesBase64);

/// <summary>
/// Full-snapshot prepare (v1 policy: every leaf is re-signed under the candidate operation). The caller proposes the
/// operation id (derived from its idempotency key) because the canonical bytes of every candidate item bind that id;
/// the authority enforces uniqueness and records it as the only acceptable committed operation id for this candidate.
/// </summary>
public sealed record PrepareContentChangeRequest(
    Guid OrganizationId,
    Guid FormRecordId,
    Guid OperationId,
    long ExpectedAuthorizationRevision,
    long ExpectedContentRevision,
    string ExpectedManifestRootBase64,
    IReadOnlyList<CandidateContentItem> CandidateItems,
    Guid? ReprotectionCommandId = null,
    IReadOnlyList<StagedContentItem>? CurrentItems = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CatalogPolicyFenceEntry>? CatalogPolicyFence = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? OperationIntent = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? RestoredFromOperationId = null);

/// <summary>
/// Phase C16 AC-3: the application's statement of what a user content operation does (<c>operation_intent</c>), recorded in the
/// immutable operation and in its <c>ContentHeadCommitted</c> checkpoint body (version 2). The intent is an application assertion;
/// <c>restored_from_operation_id</c> is validated by the Authority: an accepted earlier manifest commit of the same record below the
/// head. Both are omitted from the canonical request when null, so digests of requests without them are unchanged.
/// </summary>
public static class ContentOperationIntents
{
    public const string Edit = "Edit";
    public const string Submit = "Submit";
    public const string Reopen = "Reopen";
    public const string Archive = "Archive";
    public const string Unarchive = "Unarchive";
    public const string Restore = "Restore";

    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal) { Edit, Submit, Reopen, Archive, Unarchive, Restore };
}

/// <summary>
/// Phase C14b (OD-C14b-4 A): one organization catalogue head revision a validating write checked option availability against. The
/// fence is bound into the immutable content operation (it is part of the Prepare request digest when present; omitted from the
/// canonical request when null, so digests of requests without a fence are unchanged). Prepare and Commit refuse with 409
/// <c>CATALOG_POLICY_CHANGED</c> (retryable after revalidation) when a fenced head advanced, and 409 <c>CATALOG_RECOVERY_BLOCKED</c>
/// when it is blocked. No fence = no catalogue validation happened (paths that do not validate availability).
/// </summary>
public sealed record CatalogPolicyFenceEntry(string CatalogTypeKey, long HeadRevision);

/// <summary>
/// Reprotection operation (workload-only, no delegated user): <c>reprotection_command_id</c> names an effective
/// PublishFormSecurityRevision command and <c>current_items</c> the complete accepted snapshot the candidate was built
/// from. The authority verifies the current snapshot against the head and accepts the candidate only if it replaces
/// plaintext rows of that command's field with encrypted rows of the same item identity and changes nothing else.
/// </summary>
public static class ReprotectionRequestNotes
{
}

public sealed record SignedCandidateItem(ManifestItemKind ItemKind, Guid ItemId, string RowSignatureBase64, string CanonicalPayloadDigestBase64, string MutationKind);

public sealed record PreparedContentOperation(
    Guid OperationId,
    long CandidateContentRevision,
    int SignatureKeyVersion,
    string CandidateManifestRootBase64,
    IReadOnlyList<SignedCandidateItem> SignedItems,
    string OperationStatus,
    Guid CorrelationId);

/// <summary>An item as read back from the (untrusted) business store after durable staging.</summary>
public sealed record StagedContentItem(ManifestItemKind ItemKind, Guid ItemId, string CanonicalBytesBase64, string RowSignatureBase64);

public sealed record CommitContentChangeRequest(Guid OrganizationId, Guid FormRecordId, IReadOnlyList<StagedContentItem> StagedItems);

public sealed record ContentRevision(
    Guid FormRecordId,
    long CommittedContentRevision,
    Guid? CommittedOperationId,
    string CommittedManifestRootBase64,
    long AuthorizationRevision,
    int IntegrityKeyVersion,
    int CurrentSigningKeyVersion,
    string ArchiveState,
    Guid CorrelationId);

/// <summary>
/// AC-1 (Phase C6): one accepted content revision of a record, from the Authority's own rows only (accepted manifest commit,
/// the operation that produced it, the actor's identity binding). <c>ActorKind</c> is <c>User</c> (with the actor's Authority
/// user id) or <c>ProtectionMigration</c> (with the authorizing reprotection command). <c>VerifiableNow</c>: the revision's
/// integrity key version is still accepted for verification. Says nothing about whether the business rows of the revision
/// are intact — that is decided when the revision is verified.
/// </summary>
public sealed record ContentHistoryEntry(
    long ContentRevision,
    Guid CommittedOperationId,
    DateTimeOffset AcceptedOn,
    string ActorKind,
    Guid? ActorAuthorityUserId,
    Guid? ReprotectionCommandId,
    long ManifestLeafCount,
    int RowSignatureKeyVersion,
    bool VerifiableNow,
    bool IsCurrent,
    string? OperationIntent = null,
    Guid? RestoredFromOperationId = null,
    long? RestoredFromContentRevision = null);

/// <summary>AC-1 page of accepted revisions in ascending revision order; <c>NextAfterRevision</c> continues the listing.</summary>
/// <summary>Actor kinds of <see cref="ContentHistoryEntry"/>.</summary>
public static class ContentHistoryActorKinds
{
    public const string User = "User";
    public const string ProtectionMigration = "ProtectionMigration";
    public const string Unknown = "Unknown";
}

public sealed record ContentHistoryPage(
    Guid OrganizationId,
    Guid FormRecordId,
    long CurrentContentRevision,
    IReadOnlyList<ContentHistoryEntry> Entries,
    long? NextAfterRevision,
    long AuthorizationRevision,
    Guid CorrelationId);

/// <summary>
/// historic_committed_operation_id (optional): verify the observed items against the complete manifest the authority accepted
/// for that earlier operation of the same record instead of the current head (historic document versions). Requires full
/// read permission now, an open gate and an unquarantined head; never authorizes anything the current head would not.
/// </summary>
public sealed record VerifyRecordProjectionRequest(Guid OrganizationId, Guid FormRecordId, RequestedAction RequestedAction, IReadOnlyList<StagedContentItem> ObservedItems, Guid? HistoricCommittedOperationId = null);

public sealed record VerifiedProjectionItem(ManifestItemKind ItemKind, Guid ItemId);

/// <summary>
/// verified=true only when the observed set equals the authority's complete accepted leaf index for the current head,
/// every row signature verifies under the recorded key version, the recomputed root equals the accepted root, the
/// organization gate is open and the content checkpoint is archived. authorized_items is the subset the caller may release.
/// Phase C5 (D7, additive): for a partial projection readable_items and editable_items are both returned (advisory only;
/// prepare and commit decide) and contributor_writes_enabled reports the Authority's deployment switch (D10).
/// </summary>
public sealed record VerifyRecordProjectionResult(
    bool Verified,
    string? FailureReasonCode,
    long CommittedContentRevision,
    Guid? CommittedOperationId,
    long AuthorizationRevision,
    IReadOnlyList<VerifiedProjectionItem> AuthorizedItems,
    bool IsCompleteProjection,
    Guid CorrelationId,
    IReadOnlyList<VerifiedProjectionItem>? ReadableItems = null,
    IReadOnlyList<VerifiedProjectionItem>? EditableItems = null,
    bool ContributorWritesEnabled = false,
    IReadOnlyList<VerifiedProjectionItem>? DownloadableItems = null,
    IReadOnlyList<VerifiedProjectionItem>? ReplaceableItems = null,
    IReadOnlyList<VerifiedProjectionItem>? RetentionDisposedItems = null,
    IReadOnlyList<DisposedAttachmentVersion>? RetentionDisposedAttachmentVersions = null, IReadOnlyList<Guid>? RetentionDisposedFieldDefinitionIds = null,
    IReadOnlyList<AttachmentDocumentSecurity>? AttachmentDocumentSecurityLevels = null);
