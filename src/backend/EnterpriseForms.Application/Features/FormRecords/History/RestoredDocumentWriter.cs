using System.IO.Pipelines;
using System.Security.Cryptography;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.FormRecords.Integrity;
using EnterpriseForms.Domain.Features.Documents;

namespace EnterpriseForms.Application.Features.FormRecords.History;

/// <summary>
/// Phase C16 FR-C6-05: writes the bytes of a verified earlier document version as a new document version (or a re-added document) for a
/// restore. The ciphertext is never copied: the AEAD associated data binds the attachment id and version number, so the verified source is
/// decrypted and re-encrypted under the target identity with a fresh data key into a new create-only object. Plaintext flows through a
/// bounded in-memory pipe only (never to disk). The re-encrypted plaintext must equal the source's verified digest and size, or nothing is
/// used. The scan verdict is the source version's (it was scanned clean; the bytes are proven identical). The returned row is unsigned
/// (operation 0) until the restore's candidate is committed; a restore that fails afterwards leaves an orphaned object, never a visible one.
/// </summary>
public sealed class RestoredDocumentWriter(IFileStorageProvider storage, IFileEncryptionService encryption, TimeProvider clock)
{
    /// <summary>Plaintext buffered between decryption and re-encryption (back-pressure above this).</summary>
    private const long PipeBufferBytes = 1024 * 1024;

    public async Task<FileAttachmentVersion> WriteAsync(RestoreDocumentPlanner.DocumentRestore restore, Guid uploadedByUserId, Guid restoreAttemptId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(restore);
        try
        {
            return await WriteCoreAsync(restore, uploadedByUserId, restoreAttemptId, cancellationToken).ConfigureAwait(false);
        }
        catch (StoredObjectMissingException)
        {
            // DOC-MO1: the verified version's ciphertext is gone; nothing is substituted and nothing is restored.
            throw new BusinessException(Documents.Documents.DocumentHandlers.MissingContentCode, 423, "the stored content of a document of this version is missing; nothing was restored") { FieldKeys = [restore.Source.FileAttachmentId.ToString("D")] };
        }
        catch (Exception ex) when (ex is EncryptionUnavailableException or CryptographicException)
        {
            var refused = new BusinessException("HISTORIC_KEY_UNAVAILABLE", 503, "a key needed to read a document of this version is not available; nothing was restored");
            Encryption.DecryptionFailure.CarryOver(ex, refused); // E0-4: the API boundary records the decryption failure once
            throw refused;
        }
    }

    private async Task<FileAttachmentVersion> WriteCoreAsync(RestoreDocumentPlanner.DocumentRestore restore, Guid uploadedByUserId, Guid restoreAttemptId, CancellationToken cancellationToken)
    {
        var source = restore.Source;
        if (!string.Equals(source.ScanVerdict, ScanVerdicts.Clean, StringComparison.Ordinal))
        {
            throw new BusinessException("RESTORE_DOCUMENT_NOT_RESTORABLE", 422, "a document version that did not scan clean is never restored") { FieldKeys = [source.FileAttachmentId.ToString("D")] };
        }

        var objectKey = $"documents/{source.TenantId:N}/{source.FormRecordId:N}/{restore.TargetFileAttachmentId:N}/v{restore.TargetVersionNumber}-restore-{restoreAttemptId:N}";
        var target = new FileEncryptionContext(source.TenantId, source.FormRecordId, restore.TargetFileAttachmentId, restore.TargetVersionNumber);
        var sourceContext = new FileEncryptionContext(source.TenantId, source.FormRecordId, source.FileAttachmentId, source.VersionNumber);
        EncryptionOutcome outcome;
        var temp = Path.Combine(Path.GetTempPath(), "ef-restore-" + Guid.NewGuid().ToString("N")); // ciphertext only
        try
        {
            await using (var ciphertext = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous))
            {
                var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: PipeBufferBytes, resumeWriterThreshold: PipeBufferBytes / 2, useSynchronizationContext: false));
                var decrypt = DecryptIntoAsync(pipe.Writer, source, sourceContext, cancellationToken);
                try
                {
                    await using (var plaintext = pipe.Reader.AsStream())
                    {
                        outcome = await encryption.EncryptAsync(plaintext, ciphertext, target, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (Exception)
                {
                    // A decryption failure is the cause the caller must see (key or missing object), not the encryptor's view of it.
                    await decrypt.ConfigureAwait(false);
                    throw;
                }

                await decrypt.ConfigureAwait(false);
                if (outcome.PlaintextSizeBytes != source.PlaintextSizeBytes || !CryptographicOperations.FixedTimeEquals(outcome.PlaintextSha256, source.PlaintextSha256))
                {
                    throw new BusinessException("INTEGRITY_VERIFICATION_FAILED", 423, "the restored document's content does not match the verified version; nothing was restored");
                }

                ciphertext.Position = 0;
                await storage.UploadAsync(StorageArea.Documents, objectKey, ciphertext, "application/octet-stream", cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }

        var now = SignedTimestamp.Truncate(clock.GetUtcNow());
        return new FileAttachmentVersion
        {
            FileAttachmentVersionId = Guid.CreateVersion7(),
            TenantId = source.TenantId,
            FormRecordId = source.FormRecordId,
            FileAttachmentId = restore.TargetFileAttachmentId,
            FieldDefinitionId = source.FieldDefinitionId,
            VersionNumber = restore.TargetVersionNumber,
            OriginalFileName = source.OriginalFileName,
            DetectedContentType = source.DetectedContentType,
            PlaintextSizeBytes = outcome.PlaintextSizeBytes,
            PlaintextSha256 = outcome.PlaintextSha256,
            CiphertextSizeBytes = outcome.CiphertextSizeBytes,
            CiphertextSha256 = outcome.CiphertextSha256,
            StorageProviderName = storage.ProviderName,
            StorageObjectKey = objectKey,
            EncryptionAlgorithmName = outcome.Envelope.AlgorithmName,
            EncryptionKeyReference = outcome.Envelope.KeyReference,
            EncryptionEnvelopeVersion = outcome.Envelope.EnvelopeVersion,
            WrappedDataKey = outcome.Envelope.WrappedDataKey,
            EncryptionNoncePrefix = outcome.Envelope.NoncePrefix,
            EncryptionSegmentSizeBytes = outcome.Envelope.SegmentSizeBytes,
            ScanVerdict = source.ScanVerdict,
            ScannerName = source.ScannerName,
            ScanSignatureName = source.ScanSignatureName,
            ScannedOn = source.ScannedOn,
            UploadedByUserId = uploadedByUserId,
            UploadedOn = now,
            ContentChangeOperationId = Guid.Empty,
            ContentRevision = 1,
            RowRevision = 1,
            RowSignature = [],
            RowSignatureKeyVersion = 1,
            RowSignatureSchemaVersion = BusinessSignedSchemas.SchemaForEnvelope(outcome.Envelope.EnvelopeVersion), // E3-M2b-2: follows the envelope produced
            VersionState = "Processed",
        };
    }

    /// <summary>Decrypts the verified source into the pipe; any failure completes the pipe with it so the encryptor fails too (no partial use).</summary>
    private async Task DecryptIntoAsync(PipeWriter writer, FileAttachmentVersion source, FileEncryptionContext context, CancellationToken cancellationToken)
    {
        await Task.Yield();
        try
        {
            await using (var ciphertext = await storage.OpenReadAsync(StorageArea.Documents, source.StorageObjectKey, cancellationToken).ConfigureAwait(false))
            await using (var sink = writer.AsStream(leaveOpen: true))
            {
                await encryption.DecryptVerifiedAsync(ciphertext, sink, VerifiedDocumentEnvelope.Of(source), context, cancellationToken).ConfigureAwait(false);
            }

            await writer.CompleteAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await writer.CompleteAsync(ex).ConfigureAwait(false);
            throw;
        }
    }
}
