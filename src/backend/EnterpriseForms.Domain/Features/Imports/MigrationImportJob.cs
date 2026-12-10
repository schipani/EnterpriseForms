namespace EnterpriseForms.Domain.Features.Imports;

/// <summary>
/// Phase C17 (OD-AI-15, OD-AI-16): one personal migration import of a signed <c>MigrationPackage</c> (or <c>FullTenantAuthorized</c>) archive.
/// Untrusted business state (a hint): the package is verified again from its staged ciphertext on every step, every form, version, record,
/// revision and ownership change goes through the normal designer, record and Authority command paths under the importer's own authority,
/// and the identity mapping approval is the Authority's. Holds identifiers, counts, codes and digests only — never a value, label, claim
/// text or file name (identity claims are read from the staged package when the importer reviews the mapping).
/// </summary>
public sealed class MigrationImportJob
{
    public Guid MigrationImportJobId { get; set; }

    public Guid TenantId { get; set; }

    public Guid RequestedByUserId { get; set; }

    /// <summary><see cref="MigrationImportJobStates"/>.</summary>
    public string MigrationJobState { get; set; } = MigrationImportJobStates.Created;

    public long MigrationJobRevision { get; set; } = 1;

    /// <summary>SHA-256 (hex) of the creation's idempotency key (never the key).</summary>
    public string IdempotencyKeyDigest { get; set; } = string.Empty;

    public long PackageByteLength { get; set; }

    public int ReceivedPartCount { get; set; }

    /// <summary>The verified statement's source organization (an identifier of another organization when cross-organization).</summary>
    public Guid? SourceOrganizationId { get; set; }

    public bool IsCrossOrganization { get; set; }

    /// <summary>The signed statement's intent (<c>MigrationPackage</c> or <c>FullTenantAuthorized</c>).</summary>
    public string? PackageIntentName { get; set; }

    /// <summary>The signed statement's manifest SHA-256 (lower-case hex), rechecked on every step.</summary>
    public string? PackageManifestSha256 { get; set; }

    public Guid? SourceExportJobId { get; set; }

    public int PackageFormCount { get; set; }

    public int PackageVersionCount { get; set; }

    public int PackageRecordCount { get; set; }

    public int PackageHistoryRevisionCount { get; set; }

    public int PackageDocumentCount { get; set; }

    public int IdentityClaimCount { get; set; }

    /// <summary>The mapping as identifiers only: <c>[{principalKind, sourcePrincipalId, targetPrincipalId|null}]</c> (null target = ignored).</summary>
    public string? IdentityMappingJson { get; set; }

    /// <summary>SHA-256 (hex) of the canonical mapping, the digest the Authority approval binds.</summary>
    public string? IdentityMappingDigestHex { get; set; }

    public DateTimeOffset? IdentityMappingApprovedOn { get; set; }

    public Guid? IdentityMappingApprovedByUserId { get; set; }

    /// <summary>Whether the approval used development step-up (recorded only; review C17-m11: never replayed for a later command).</summary>
    public bool ApprovalUsedDevelopmentStepUp { get; set; }

    /// <summary>The execution cursor and source → target identifier maps (identifiers only; <c>MigrationImportProgress</c>).</summary>
    public string? MigrationProgressJson { get; set; }

    public int ImportedFormCount { get; set; }

    public int PublishedVersionCount { get; set; }

    public int ImportedRecordCount { get; set; }

    public int ImportedRevisionCount { get; set; }

    public int AppliedOwnerCount { get; set; }

    public int IgnoredClaimCount { get; set; }

    public int FailedItemCount { get; set; }

    public int SkippedDocumentCount { get; set; }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a review M1: the document versions the verified package's signed manifest withheld (Protected content), set at
    /// verification. A display hint: approval and every step decide from the verified package and the Authority.
    /// </summary>
    public int WithheldDocumentCount { get; set; }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a review M1: the partial-package acknowledgement the Authority recorded with the mapping approval (the package manifest
    /// digest), copied from its answer; cleared when the mapping changes. Every step requires it for a partial package.
    /// </summary>
    public string? AcknowledgedPartialPackageManifestSha256Hex { get; set; }

    public string? LastErrorCode { get; set; }

    public DateTimeOffset CreatedOn { get; set; }

    public DateTimeOffset JobModifiedOn { get; set; }

    public DateTimeOffset? TerminalOn { get; set; }
}

/// <summary>One staged package part (4 MiB plaintext chunk) sealed under <c>import-staging</c> with object kind <c>MigrationPackagePart</c>.</summary>
public sealed class MigrationImportJobPart
{
    public Guid MigrationImportJobPartId { get; set; }

    public Guid TenantId { get; set; }

    public Guid MigrationImportJobId { get; set; }

    public int PartSequenceNumber { get; set; }

    public Guid PartAttemptId { get; set; }

    public string StorageObjectKey { get; set; } = string.Empty;

    public byte[]? WrappedDataKeyBytes { get; set; }

    public string? EncryptionKeyReference { get; set; }

    public long CiphertextByteLength { get; set; }

    public long PlaintextByteLength { get; set; }

    public string? CiphertextSha256Hex { get; set; }

    public DateTimeOffset PartCreatedOn { get; set; }

    public DateTimeOffset? PartCommittedOn { get; set; }
}

/// <summary>
/// Phase C17 (OD-AI-16): the imported-provenance marker of one content revision written by a migration import. The revision itself was
/// committed through the normal Prepare/Commit path by the importer at the import time (the Authority journal says so); the original actor
/// and acceptance time are provenance metadata only, never claimed as native. The source actor is an identifier of the source organization.
/// </summary>
public sealed class ImportedRecordRevision
{
    public Guid ImportedRecordRevisionId { get; set; }

    public Guid TenantId { get; set; }

    public Guid FormRecordId { get; set; }

    public long ContentRevision { get; set; }

    public Guid? CommittedOperationId { get; set; }

    public Guid MigrationImportJobId { get; set; }

    public Guid SourceOrganizationId { get; set; }

    public Guid SourceFormRecordId { get; set; }

    public long SourceContentRevision { get; set; }

    /// <summary><c>User</c>, <c>ProtectionMigration</c> or <c>Unknown</c> (the package's actor kind).</summary>
    public string SourceActorKindName { get; set; } = "Unknown";

    public Guid? SourceActorPrincipalId { get; set; }

    /// <summary>The target user the approved mapping resolved the source actor to (provenance only; confers nothing).</summary>
    public Guid? MappedActorUserId { get; set; }

    public DateTimeOffset? SourceAcceptedOn { get; set; }

    public DateTimeOffset ImportedOn { get; set; }

    public Guid ImportedByUserId { get; set; }
}

/// <summary>
/// <c>Created → Verified → MappingApproved → Running → Completed | PartiallyCompleted | Failed | Cancelled</c>. Saving the mapping again in
/// <c>MappingApproved</c> returns the job to <c>Verified</c> (the approval binds the mapping digest).
/// </summary>
public static class MigrationImportJobStates
{
    public const string Created = "Created";
    public const string Verified = "Verified";
    public const string MappingApproved = "MappingApproved";
    public const string Running = "Running";
    public const string Completed = "Completed";
    public const string PartiallyCompleted = "PartiallyCompleted";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";

    public static readonly IReadOnlyList<string> All = [Created, Verified, MappingApproved, Running, Completed, PartiallyCompleted, Failed, Cancelled];

    public static readonly IReadOnlyList<(string From, string To)> Transitions =
    [
        (Created, Verified), (Created, Failed), (Created, Cancelled),
        (Verified, MappingApproved), (Verified, Failed), (Verified, Cancelled),
        (MappingApproved, Verified), (MappingApproved, Running), (MappingApproved, Failed), (MappingApproved, Cancelled),
        (Running, Completed), (Running, PartiallyCompleted), (Running, Failed), (Running, Cancelled),
    ];

    public static bool IsTerminal(string state) => state is Completed or PartiallyCompleted or Failed or Cancelled;

    public static bool CanTransition(string from, string to) => (from == to && !IsTerminal(from)) || Transitions.Contains((from, to));
}

public static class ImportedRevisionActorKinds
{
    public const string User = "User";
    public const string ProtectionMigration = "ProtectionMigration";
    public const string Unknown = "Unknown";

    public static readonly IReadOnlyList<string> All = [User, ProtectionMigration, Unknown];
}
