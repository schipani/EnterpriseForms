namespace EnterpriseForms.Application.Features.Imports.Ports;

/// <summary>
/// The object kinds of the import staging AAD (WP-0 §3.3, review 2 m5): a sealed seed, a source part and a report never substitute, and the
/// report kind is bound too (AI review m8), so a dry-run report and an execution report cannot be swapped by relabelling their part rows.
/// </summary>
public static class ImportObjectKinds
{
    public const string SourcePart = "SourcePart";
    public const string DryRunReport = "DryRunReport";
    public const string ExecutionReport = "ExecutionReport";
    public const string JobSeed = "JobSeed";

    /// <summary>Phase C17: a staged MigrationPackage part; the "import job" of its identity is the migration import job.</summary>
    public const string MigrationPackagePart = "MigrationPackagePart";

    public static readonly IReadOnlyList<string> All = [SourcePart, DryRunReport, ExecutionReport, JobSeed, MigrationPackagePart];

    /// <summary>The AAD object kind of a report of <paramref name="reportKind"/> (<c>ImportReportKinds</c>).</summary>
    public static string Report(string? reportKind) => reportKind switch
    {
        "DryRun" => DryRunReport,
        "Execution" => ExecutionReport,
        _ => throw new ArgumentOutOfRangeException(nameof(reportKind), "unknown import report kind"),
    };
}

/// <summary>
/// The identity one sealed import object is bound to (AAD domain <c>EnterpriseForms/ImportStaging/v1</c>): organization, the purpose token
/// (<c>import-staging</c>, in the header), import job, object kind, sequence and attempt id. The attempt id (UUIDv7) is the data key
/// identifier: every object gets a fresh random data key.
/// </summary>
public sealed record ImportObjectIdentity(Guid OrganizationId, Guid ImportJobId, string ObjectKind, int Sequence, Guid AttemptId);

/// <summary>A sealed object: ciphertext, its key reference and wrapped data key, and the ciphertext SHA-256 (lower-case hex) the parts digest binds.</summary>
public sealed record ImportSealedObject(byte[] Ciphertext, string EncryptionKeyReference, byte[] WrappedDataKey, string CiphertextSha256Hex);

/// <summary>A sealed duplicate-ledger MAC key version (import-duplicate-mac purpose).</summary>
public sealed record ImportWrappedMacKey(byte[] WrappedKeyBytes, string KeyReference);

/// <summary>
/// Phase C13 WP2 (WP-0 §2 invariant 8, §3.3, §3.9): the import staging cipher.
/// <list type="bullet">
/// <item><c>import-staging</c> ("ImportStaging"): source parts, reports and the job seed, each with a fresh random 256-bit data key wrapped by
/// the organization's import-staging key; segments use the Envelope v2 construction with the import AAD domain (key commitment checked before
/// any segment). Never the document, export or idempotency key.</item>
/// <item><c>import-duplicate-mac</c> ("ImportDuplicateMac"): wraps the organization's random duplicate-ledger MAC key versions. A wrap key is
/// never used as a MAC key; the MAC key is random.</item>
/// </list>
/// Opening checks the header against the expected identity and key reference and authenticates every segment; a failure throws
/// <see cref="ImportStagingAuthenticationException"/>.
/// </summary>
public interface IImportStagingCipher
{
    Task<ImportSealedObject> SealAsync(ImportObjectIdentity identity, ReadOnlyMemory<byte> plaintext, CancellationToken cancellationToken);

    Task<byte[]> OpenAsync(ImportObjectIdentity identity, ReadOnlyMemory<byte> ciphertext, string encryptionKeyReference, byte[] wrappedDataKey, CancellationToken cancellationToken);

    Task<ImportWrappedMacKey> WrapDuplicateMacKeyAsync(Guid organizationId, byte[] macKey, CancellationToken cancellationToken);

    Task<byte[]> UnwrapDuplicateMacKeyAsync(Guid organizationId, string keyReference, byte[] wrappedKeyBytes, CancellationToken cancellationToken);
}

/// <summary>An import object that failed authentication or does not belong to the expected identity (tamper, substitution, truncation, wrong kind).</summary>
public sealed class ImportStagingAuthenticationException(string reasonCode, Exception? inner = null) : Exception("import object refused: " + reasonCode, inner)
{
    public string ReasonCode { get; } = reasonCode;
}
