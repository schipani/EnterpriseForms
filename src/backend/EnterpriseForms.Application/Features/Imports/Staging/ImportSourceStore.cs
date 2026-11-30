using System.Security.Cryptography;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Imports.Planning;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Sources;
using EnterpriseForms.Domain.Features.Imports;

namespace EnterpriseForms.Application.Features.Imports.Staging;

/// <summary>
/// An integrity failure of an import's own staged objects: a part that is present but fails its digest or authentication is tamper
/// evidence (<c>Failed</c>, incident); a part that storage confirms missing is an integrity failure (<c>Quarantined</c>, incident; §3.8
/// "Missing staged import parts", DOC-MO1 semantics). Never a row error and never retried.
/// </summary>
public sealed class ImportIntegrityException(string reasonCode, bool quarantine, Exception? inner = null) : Exception("import integrity failure: " + reasonCode, inner)
{
    public string ReasonCode { get; } = reasonCode;

    public bool Quarantine { get; } = quarantine;
}

/// <summary>
/// Phase C13 WP2 (WP-0 §3.3, §3.12): the import's encrypted objects in the staging area under <c>imports/</c> — source parts (4 MiB plaintext
/// chunks), reports and the sealed job seed — each sealed under the organization's <c>import-staging</c> key with its object kind in the AAD.
/// A part row is written pending before its upload and committed after it, so the sweeper can always find and erase what was uploaded.
/// Reads verify the ciphertext SHA-256 against the row before decrypting; plaintext exists only in memory.
/// </summary>
public sealed class ImportSourceStore(IBusinessStore store, IImportStagingCipher cipher, IFileStorageProvider storage, TimeProvider clock)
{
    public const int ChunkBytes = 4 * 1024 * 1024;

    /// <summary>Seals and uploads one source chunk (pending row first, committed after the upload).</summary>
    public async Task<ImportJobPart> WriteSourceChunkAsync(ImportJob job, int chunkNumber, ReadOnlyMemory<byte> plaintext, CancellationToken cancellationToken) =>
        await WriteAsync(job, ImportPartKinds.SourcePart, null, chunkNumber, ImportObjectKinds.SourcePart, plaintext, cancellationToken).ConfigureAwait(false);

    public async Task<ImportJobPart> WriteReportAsync(ImportJob job, string reportKind, int sequence, ReadOnlyMemory<byte> plaintext, CancellationToken cancellationToken) =>
        await WriteAsync(job, ImportPartKinds.Report, reportKind, sequence, ImportObjectKinds.Report(reportKind), plaintext, cancellationToken).ConfigureAwait(false);

    public async Task<byte[]> ReadReportAsync(ImportJob job, ImportJobPart part, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (part.PartContentKindName != ImportPartKinds.Report || !ImportReportKinds.All.Contains(part.ReportKindName ?? string.Empty, StringComparer.Ordinal))
        {
            throw new ImportIntegrityException(ImportErrorCodes.PartsTampered, quarantine: false);
        }

        // The report kind is part of the AAD: a part row relabelled to the other kind opens under the wrong identity and is refused.
        return await ReadAsync(job, part, ImportObjectKinds.Report(part.ReportKindName), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A fresh random 256-bit job seed, sealed under import-staging (object kind JobSeed); the job's seed columns are set (the caller commits).</summary>
    public async Task<byte[]> CreateSeedAsync(ImportJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        var seed = RandomNumberGenerator.GetBytes(32);
        var attempt = Guid.CreateVersion7();
        var sealedSeed = await cipher.SealAsync(ImportJobLifecycle.Identity(job, ImportObjectKinds.JobSeed, 1, attempt), seed, cancellationToken).ConfigureAwait(false);
        job.SealedJobSeedBytes = sealedSeed.Ciphertext;
        job.JobSeedWrappedKeyBytes = sealedSeed.WrappedDataKey;
        job.JobSeedKeyReference = sealedSeed.EncryptionKeyReference;
        job.JobSeedAttemptId = attempt;
        job.JobSeedDigestHex = sealedSeed.CiphertextSha256Hex;
        return seed;
    }

    /// <summary>Unseals the job seed (its recorded key version, so key rotation never changes record ids); the caller zeroes it after use.</summary>
    public async Task<byte[]> OpenSeedAsync(ImportJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.SealedJobSeedBytes is not { } sealedSeed || job.JobSeedWrappedKeyBytes is not { } wrapped || job.JobSeedKeyReference is not { } reference || job.JobSeedAttemptId is not { } attempt)
        {
            throw new ImportIntegrityException("IMPORT_SEED_UNAVAILABLE", quarantine: false);
        }

        if (job.JobSeedDigestHex is { } digest && ImportDigests.Sha256Hex(sealedSeed) != digest)
        {
            throw new ImportIntegrityException("IMPORT_SEED_TAMPERED", quarantine: false);
        }

        try
        {
            var seed = await cipher.OpenAsync(ImportJobLifecycle.Identity(job, ImportObjectKinds.JobSeed, 1, attempt), sealedSeed, reference, wrapped, cancellationToken).ConfigureAwait(false);
            return seed.Length == 32 ? seed : throw new ImportIntegrityException("IMPORT_SEED_TAMPERED", quarantine: false);
        }
        catch (ImportStagingAuthenticationException ex)
        {
            throw new ImportIntegrityException("IMPORT_SEED_TAMPERED", quarantine: false, ex);
        }
    }

    /// <summary>Random access over the committed source parts in sequence order (contiguous from 1); each read verifies and decrypts its parts.</summary>
    public IImportSourceBytes Open(ImportJob job, IReadOnlyList<ImportJobPart> committedSourceParts)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(committedSourceParts);
        var parts = committedSourceParts.OrderBy(p => p.PartSequenceNumber).ToList();
        if (parts.Where((p, i) => p.PartSequenceNumber != i + 1 || p.PartCommittedOn is null || p.PartPurgedOn is not null).Any())
        {
            throw new ImportIntegrityException(ImportErrorCodes.PartsTampered, quarantine: false);
        }

        return new SourceBytes(this, job, parts);
    }

    public async Task DeleteAsync(ImportJobPart part, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(part);
        await storage.DeleteAsync(StorageArea.Staging, part.StorageObjectKey, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ImportJobPart> WriteAsync(ImportJob job, string partKind, string? reportKind, int sequence, string objectKind, ReadOnlyMemory<byte> plaintext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        var attempt = Guid.CreateVersion7();
        var now = clock.GetUtcNow();
        var part = new ImportJobPart
        {
            ImportJobPartId = Guid.CreateVersion7(),
            TenantId = job.TenantId,
            ImportJobId = job.ImportJobId,
            PartContentKindName = partKind,
            ReportKindName = reportKind,
            PartSequenceNumber = sequence,
            PartAttemptId = attempt,
            StorageObjectKey = ImportJobLifecycle.ObjectKey(job.TenantId, job.ImportJobId, objectKind, sequence, attempt),
            PartCreatedOn = now,
        };
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            scope.AddImportJobPart(part);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        var sealedObject = await cipher.SealAsync(ImportJobLifecycle.Identity(job, objectKind, sequence, attempt), plaintext, cancellationToken).ConfigureAwait(false);
        using (var content = new MemoryStream(sealedObject.Ciphertext, writable: false))
        {
            await storage.UploadAsync(StorageArea.Staging, part.StorageObjectKey, content, "application/octet-stream", cancellationToken).ConfigureAwait(false);
        }

        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var tracked = (await scope.GetImportJobPartsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false)).Single(p => p.ImportJobPartId == part.ImportJobPartId);
            tracked.WrappedDataKeyBytes = sealedObject.WrappedDataKey;
            tracked.EncryptionKeyReference = sealedObject.EncryptionKeyReference;
            tracked.CiphertextByteLength = sealedObject.Ciphertext.Length;
            tracked.PlaintextByteLength = plaintext.Length;
            tracked.CiphertextSha256Hex = sealedObject.CiphertextSha256Hex;
            tracked.PartCommittedOn = clock.GetUtcNow();
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            return tracked;
        }
    }

    internal async Task<byte[]> ReadAsync(ImportJob job, ImportJobPart part, string objectKind, CancellationToken cancellationToken)
    {
        if (part.PartCommittedOn is null || part.PartPurgedOn is not null || part.WrappedDataKeyBytes is not { } wrapped || part.EncryptionKeyReference is not { } reference || part.CiphertextSha256Hex is not { } digest)
        {
            throw new ImportIntegrityException(ImportErrorCodes.PartsTampered, quarantine: false);
        }

        byte[] ciphertext;
        try
        {
            await using var stream = await storage.OpenReadAsync(StorageArea.Staging, part.StorageObjectKey, cancellationToken).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            ciphertext = buffer.ToArray();
        }
        catch (StoredObjectMissingException ex)
        {
            throw new ImportIntegrityException(ImportErrorCodes.PartMissing, quarantine: true, ex);
        }

        if (ciphertext.LongLength != part.CiphertextByteLength || !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(digest), SHA256.HashData(ciphertext)))
        {
            throw new ImportIntegrityException(ImportErrorCodes.PartsTampered, quarantine: false);
        }

        try
        {
            var plaintext = await cipher.OpenAsync(ImportJobLifecycle.Identity(job, objectKind, part.PartSequenceNumber, part.PartAttemptId), ciphertext, reference, wrapped, cancellationToken).ConfigureAwait(false);
            return plaintext.LongLength == part.PlaintextByteLength ? plaintext : throw new ImportIntegrityException(ImportErrorCodes.PartsTampered, quarantine: false);
        }
        catch (ImportStagingAuthenticationException ex)
        {
            throw new ImportIntegrityException(ImportErrorCodes.PartsTampered, quarantine: false, ex);
        }
    }

    private sealed class SourceBytes(ImportSourceStore owner, ImportJob job, List<ImportJobPart> parts) : IImportSourceBytes
    {
        private (int Index, byte[] Plaintext)? cached;

        public long Length { get; } = parts.Sum(p => p.PlaintextByteLength);

        public async Task<Stream> OpenAsync(long offset, long length, CancellationToken cancellationToken)
        {
            if (offset < 0 || length < 0 || offset + length > Length)
            {
                throw new ImportSourceException(ImportSourceErrorCodes.Malformed, "a read outside the source");
            }

            var result = new MemoryStream(length <= int.MaxValue ? (int)length : 0);
            var position = offset;
            var remaining = length;
            while (remaining > 0)
            {
                var index = (int)(position / ChunkBytes);
                var plaintext = await PartAsync(index, cancellationToken).ConfigureAwait(false);
                var within = (int)(position - ((long)index * ChunkBytes));
                var take = (int)Math.Min(remaining, plaintext.Length - within);
                if (take <= 0)
                {
                    throw new ImportIntegrityException(ImportErrorCodes.PartsTampered, quarantine: false);
                }

                result.Write(plaintext, within, take);
                position += take;
                remaining -= take;
            }

            result.Position = 0;
            return result;
        }

        private async Task<byte[]> PartAsync(int index, CancellationToken cancellationToken)
        {
            if (cached is { } hit && hit.Index == index)
            {
                return hit.Plaintext;
            }

            if (index >= parts.Count || (index < parts.Count - 1 && parts[index].PlaintextByteLength != ChunkBytes))
            {
                throw new ImportIntegrityException(ImportErrorCodes.PartsTampered, quarantine: false);
            }

            var plaintext = await owner.ReadAsync(job, parts[index], ImportObjectKinds.SourcePart, cancellationToken).ConfigureAwait(false);
            cached = (index, plaintext);
            return plaintext;
        }
    }
}
