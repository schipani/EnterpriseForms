using System.Security.Cryptography;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Sources;
using EnterpriseForms.Application.Features.Imports.Staging;
using EnterpriseForms.Domain.Features.Imports;

namespace EnterpriseForms.Application.Features.Imports.Migration;

/// <summary>
/// Phase C17: the staged parts of a migration package under <c>imports/</c> in the staging area, each 4 MiB plaintext chunk sealed under the
/// organization's <c>import-staging</c> key with object kind <c>MigrationPackagePart</c> (the C13 construction: a pending row first, committed
/// after the upload; reads verify the ciphertext SHA-256 against the row before decrypting; plaintext exists only in memory).
/// </summary>
public sealed class MigrationPackageStore(IBusinessStore store, IImportStagingCipher cipher, IFileStorageProvider storage, TimeProvider clock)
{
    public const int ChunkBytes = ImportSourceStore.ChunkBytes;

    public async Task<MigrationImportJobPart> WriteChunkAsync(MigrationImportJob job, int sequence, ReadOnlyMemory<byte> plaintext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        var attempt = Guid.CreateVersion7();
        var part = new MigrationImportJobPart
        {
            MigrationImportJobPartId = Guid.CreateVersion7(),
            TenantId = job.TenantId,
            MigrationImportJobId = job.MigrationImportJobId,
            PartSequenceNumber = sequence,
            PartAttemptId = attempt,
            StorageObjectKey = ImportJobLifecycle.ObjectKey(job.TenantId, job.MigrationImportJobId, ImportObjectKinds.MigrationPackagePart, sequence, attempt),
            PartCreatedOn = clock.GetUtcNow(),
        };
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            scope.AddMigrationImportJobPart(part);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        var sealedObject = await cipher.SealAsync(Identity(job, sequence, attempt), plaintext, cancellationToken).ConfigureAwait(false);
        using (var content = new MemoryStream(sealedObject.Ciphertext, writable: false))
        {
            await storage.UploadAsync(StorageArea.Staging, part.StorageObjectKey, content, "application/octet-stream", cancellationToken).ConfigureAwait(false);
        }

        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var tracked = (await scope.GetMigrationImportJobPartsAsync(job.MigrationImportJobId, cancellationToken).ConfigureAwait(false)).Single(p => p.MigrationImportJobPartId == part.MigrationImportJobPartId);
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

    /// <summary>Random access over the committed parts (one committed part per sequence, contiguous from 1, 4 MiB except the last).</summary>
    public IImportSourceBytes Open(MigrationImportJob job, IReadOnlyList<MigrationImportJobPart> parts)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(parts);
        var committed = parts.Where(p => p.PartCommittedOn is not null).OrderBy(p => p.PartSequenceNumber).ToList();
        if (committed.Where((p, i) => p.PartSequenceNumber != i + 1).Any() || committed.Count != job.ReceivedPartCount)
        {
            throw new ImportIntegrityException(ImportErrorCodes.PartsTampered, quarantine: false);
        }

        return new PackageBytes(this, job, committed);
    }

    private static ImportObjectIdentity Identity(MigrationImportJob job, int sequence, Guid attempt) =>
        new(job.TenantId, job.MigrationImportJobId, ImportObjectKinds.MigrationPackagePart, sequence, attempt);

    private async Task<byte[]> ReadAsync(MigrationImportJob job, MigrationImportJobPart part, CancellationToken cancellationToken)
    {
        if (part.WrappedDataKeyBytes is not { } wrapped || part.EncryptionKeyReference is not { } reference || part.CiphertextSha256Hex is not { } digest)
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
            var plaintext = await cipher.OpenAsync(Identity(job, part.PartSequenceNumber, part.PartAttemptId), ciphertext, reference, wrapped, cancellationToken).ConfigureAwait(false);
            return plaintext.LongLength == part.PlaintextByteLength ? plaintext : throw new ImportIntegrityException(ImportErrorCodes.PartsTampered, quarantine: false);
        }
        catch (ImportStagingAuthenticationException ex)
        {
            throw new ImportIntegrityException(ImportErrorCodes.PartsTampered, quarantine: false, ex);
        }
    }

    private sealed class PackageBytes(MigrationPackageStore owner, MigrationImportJob job, List<MigrationImportJobPart> parts) : IImportSourceBytes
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

            var plaintext = await owner.ReadAsync(job, parts[index], cancellationToken).ConfigureAwait(false);
            cached = (index, plaintext);
            return plaintext;
        }
    }
}
