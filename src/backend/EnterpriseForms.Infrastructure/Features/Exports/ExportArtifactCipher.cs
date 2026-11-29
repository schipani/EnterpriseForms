using System.Security.Cryptography;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Infrastructure.Features.Documents.EnvelopeV2;

namespace EnterpriseForms.Infrastructure.Features.Exports;

/// <summary>
/// Phase C12 WP2 (WP-0 §3.7): the export artifact cipher — the only product door into the Envelope v2 export part construction
/// (<see cref="ExportPartEnvelopeV2"/>; EnvelopeV2IsolationTests). Every part attempt gets a fresh random 256-bit data key wrapped by the
/// organization's <c>export-artifact</c> key through <see cref="IEncryptionKeyProvider"/>; the key is zeroed once the part key is derived.
/// </summary>
public sealed class ExportArtifactCipher(IEncryptionKeyProvider keys) : IExportArtifactCipher
{
    public async Task<IExportPartEncryptor> BeginPartAsync(ExportPartIdentity identity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var seed = RandomNumberGenerator.GetBytes(32);
        try
        {
            var wrapped = await keys.WrapDataKeyAsync(new DataKeyScope(identity.OrganizationId, EncryptionKeyPurpose.ExportArtifact), seed, cancellationToken).ConfigureAwait(false);
            var encryptor = ExportPartEnvelopeV2.Begin(Internal(identity), seed, wrapped, RandomNumberGenerator.GetBytes(8));
            return new PartEncryptor(encryptor, wrapped);
        }
        catch (EnvelopeV2Exception ex)
        {
            throw new ExportPartAuthenticationException("PART_ENVELOPE_INVALID", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
        }
    }

    public async Task DecryptPartAsync(Stream ciphertext, Stream plaintextSink, ExportPartIdentity identity, string encryptionKeyReference, byte[] wrappedDataKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identity);
        try
        {
            await ExportPartEnvelopeV2.DecryptAsync(ciphertext, plaintextSink, Internal(identity), encryptionKeyReference, wrappedDataKey, keys, cancellationToken).ConfigureAwait(false);
        }
        catch (EnvelopeV2Exception ex)
        {
            throw new ExportPartAuthenticationException(ex.Reason switch
            {
                EnvelopeV2FailureReason.AuthenticationFailed => "PART_AUTHENTICATION_FAILED",
                EnvelopeV2FailureReason.IdentityMismatch => "PART_IDENTITY_MISMATCH",
                EnvelopeV2FailureReason.KeyCommitmentMismatch or EnvelopeV2FailureReason.InvalidDataKey => "PART_KEY_MISMATCH",
                _ => "PART_MALFORMED",
            }, ex);
        }
        catch (CryptographicException ex)
        {
            // A wrapped key of another organization or purpose, or one that does not authenticate (the key provider refuses it).
            throw new ExportPartAuthenticationException("PART_KEY_MISMATCH", ex);
        }
    }

    private static ExportPartIdentityV2 Internal(ExportPartIdentity identity) =>
        new(identity.OrganizationId, identity.ExportJobId, identity.PartSequence, identity.PartAttemptId, identity.FinalPart);

    private sealed class PartEncryptor(ExportPartEnvelopeV2.Encryptor encryptor, WrappedDataKey wrapped) : IExportPartEncryptor
    {
        private readonly PlaintextStream plaintext = new(encryptor);

        public Stream Plaintext => plaintext;

        public long PlaintextBytesWritten => encryptor.PlaintextLength;

        public Task<ExportSealedPart> CompleteAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (bytes, plainHash, cipherHash) = encryptor.Complete();
            return Task.FromResult(new ExportSealedPart(bytes, wrapped.KeyReference, wrapped.WrappedKeyBytes, encryptor.PlaintextLength, Convert.ToHexStringLower(plainHash), Convert.ToHexStringLower(cipherHash)));
        }

        public ValueTask DisposeAsync()
        {
            encryptor.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>The write side handed to the frame writer (asynchronous writes only; nothing is buffered outside the encryptor).</summary>
    private sealed class PlaintextStream(ExportPartEnvelopeV2.Encryptor encryptor) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => encryptor.Write(buffer.AsSpan(offset, count));

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            encryptor.Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }
}
