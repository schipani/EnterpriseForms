namespace EnterpriseForms.Application.Features.Exports.Ports;

/// <summary>
/// The identity one part attempt is bound to (WP-0 §3.7 AAD domain <c>EnterpriseForms/ExportPart/v1</c>): organization, export job, part
/// sequence, <b>part attempt id</b> (C12-DR2-7) and whether it is the artifact's final part. Reordering, truncation, cross-job and
/// cross-attempt substitution and substitution of document ciphertext all fail authentication.
/// </summary>
public sealed record ExportPartIdentity(Guid OrganizationId, Guid ExportJobId, int PartSequence, Guid PartAttemptId, bool FinalPart);

/// <summary>The sealed part: ciphertext (in memory, bounded by the part size; nothing on disk) and what its row records.</summary>
public sealed record ExportSealedPart(byte[] Ciphertext, string EncryptionKeyReference, byte[] WrappedDataKey, long PlaintextByteLength, string PlaintextSha256Hex, string CiphertextSha256Hex);

/// <summary>An open part attempt: plaintext is written to <see cref="Plaintext"/> (asynchronous writes only) and sealed by <see cref="CompleteAsync"/>.</summary>
public interface IExportPartEncryptor : IAsyncDisposable
{
    Stream Plaintext { get; }

    long PlaintextBytesWritten { get; }

    Task<ExportSealedPart> CompleteAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Phase C12 WP2 (WP-0 §3.7): the export artifact cipher. Purpose <c>ExportArtifact</c> ("export-artifact"): each part attempt has a fresh
/// random 256-bit data key wrapped by the organization's export-artifact key (never reused, never the document key); segments use the
/// Envelope v2 construction (HKDF-derived part key, key commitment checked before any segment, 1 MiB AES-256-GCM segments) with the export
/// AAD domain. Decryption verifies the part header against the expected identity and key reference and authenticates every segment; the
/// sink receives only authenticated segments and must be discarded on any exception.
/// </summary>
public interface IExportArtifactCipher
{
    Task<IExportPartEncryptor> BeginPartAsync(ExportPartIdentity identity, CancellationToken cancellationToken);

    Task DecryptPartAsync(Stream ciphertext, Stream plaintextSink, ExportPartIdentity identity, string encryptionKeyReference, byte[] wrappedDataKey, CancellationToken cancellationToken);
}

/// <summary>A part that failed authentication or does not belong to the expected identity (tamper, substitution, truncation).</summary>
public sealed class ExportPartAuthenticationException(string reasonCode, Exception? inner = null) : Exception("export part refused: " + reasonCode, inner)
{
    public string ReasonCode { get; } = reasonCode;
}
