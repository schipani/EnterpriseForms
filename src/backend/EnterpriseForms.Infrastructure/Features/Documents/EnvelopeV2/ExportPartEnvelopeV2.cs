using System.Buffers.Binary;
using System.Security.Cryptography;
using EnterpriseForms.Application.Features.Documents.Ports;

namespace EnterpriseForms.Infrastructure.Features.Documents.EnvelopeV2;

/// <summary>
/// Phase C12 WP2 (WP-0 §3.7, DR-20, C12-DR2-7): the Envelope v2 segment construction for export artifact parts. It reuses the v2 core —
/// the HKDF-SHA256 key schedule (<see cref="EnvelopeV2KeySchedule"/>: the key commitment over the header prefix and a single-use derived
/// key), the canonical writer/reader, the wrap-algorithm and scoped-reference registry and the 1 MiB AES-256-GCM segment framing
/// <c>[UInt32BE length][ciphertext][16-byte tag]</c> — under its own domain, so document envelopes and their vectors are unchanged:
/// <code>
/// H0    = "EFX2" ‖ u16 2 ‖ u8 aead(1) ‖ u8 kdf(1) ‖ u8 wrap ‖ u8 flags(0) ‖ organization(16) ‖ u8 len ‖ "export-artifact"
///         ‖ u16 len ‖ KEK reference ‖ part attempt id(16)
/// C_exp = u8 len ‖ "EnterpriseForms/ExportPart/v1" ‖ export job(16) ‖ u32 part sequence ‖ part attempt id(16) ‖ u8 final part
///         ‖ u32 segment size ‖ nonce prefix(8)
/// stored part = H0 ‖ commitment(32) ‖ C_exp ‖ segments
/// key   = HKDF-Expand(PRK, "EnterpriseForms/EnvelopeV2/ExportPart" ‖ H0 ‖ C_exp, 32)
/// AAD   = H0 ‖ commitment ‖ C_exp ‖ u32 segment ‖ u8 final segment;  nonce = prefix(8) ‖ u32 segment
/// </code>
/// The data key (the 32-byte seed) is fresh and random for every part attempt and wrapped by the organization's
/// <see cref="EncryptionKeyPurpose.ExportArtifact"/> key; the attempt id is the data key identifier, so a regenerated part never reuses a
/// key. Decryption checks the header against the expected identity and the row's key reference, then the key commitment, before any
/// segment; only authenticated segments reach the sink (caller contract as for documents: on any exception, discard the sink).
/// </summary>
internal static class ExportPartEnvelopeV2
{
    public const string Domain = "EnterpriseForms/ExportPart/v1";

    private const int FrameHeaderSize = 4;

    private static ReadOnlySpan<byte> Magic => "EFX2"u8;

    public static byte[] HeaderPrefix(EnvelopeV2WrapAlgorithm wrap, Guid organizationId, string kekReference, Guid partAttemptId)
    {
        if (!KeyScopeEncoding.TryParseReference(kekReference, EnvelopeV2Format.ReferencePrefixOf(wrap), out var referenceOrganization, out var purpose, out _)
            || referenceOrganization != organizationId || !ReferenceEquals(purpose, EncryptionKeyPurpose.ExportArtifact) || !EnvelopeV2Format.IsUuidVersion7(partAttemptId)
            || kekReference.Length > EnvelopeV2Format.MaximumReferenceLength)
        {
            throw EnvelopeV2Format.Malformed();
        }

        return new EnvelopeV2Writer().Bytes(Magic).U16(EnvelopeV2Format.FormatVersion).U8(EnvelopeV2Format.AeadAes256Gcm).U8(EnvelopeV2Format.KdfHkdfSha256).U8((byte)wrap).U8(0)
            .Uuid(organizationId).Ascii8(EncryptionKeyPurpose.ExportArtifact.Token).Ascii16(kekReference).Uuid(partAttemptId).ToArray();
    }

    public static byte[] Context(ExportPartIdentityV2 identity, ReadOnlySpan<byte> noncePrefix) =>
        new EnvelopeV2Writer().Ascii8(Domain).Uuid(identity.ExportJobId).U32((uint)identity.PartSequence).Uuid(identity.PartAttemptId).U8(identity.FinalPart ? (byte)1 : (byte)0)
            .U32(EnvelopeV2Format.SegmentSize).Bytes(noncePrefix).ToArray();

    /// <summary>Creates the encryptor of one part attempt from its seed (zeroed by the caller after this returns) and wrapped seed.</summary>
    public static Encryptor Begin(ExportPartIdentityV2 identity, byte[] seed, WrappedDataKey wrapped, byte[] noncePrefix)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(seed);
        ArgumentNullException.ThrowIfNull(wrapped);
        identity.Validate();
        if (noncePrefix is not { Length: EnvelopeV2Format.NoncePrefixSize } || wrapped.WrappedKeyBytes.Length != EnvelopeV2Format.WrappedSeedSize)
        {
            throw EnvelopeV2Format.Malformed();
        }

        var wrap = EnvelopeV2Format.WrapAlgorithmOf(wrapped.KeyReference);
        var h0 = HeaderPrefix(wrap, identity.OrganizationId, wrapped.KeyReference, identity.PartAttemptId);
        var context = Context(identity, noncePrefix);
        byte[] key;
        byte[] commitment;
        using (var schedule = new EnvelopeV2KeySchedule(seed))
        {
            commitment = schedule.Commitment(h0);
            key = schedule.ExportPartKey(h0, context);
        }

        return new Encryptor(new EnvelopeV2Writer().Bytes(h0).Bytes(commitment).Bytes(context).ToArray(), key, noncePrefix);
    }

    /// <summary>
    /// Decrypts one stored part. The header must name exactly <paramref name="expected"/> and <paramref name="expectedKeyReference"/>; the
    /// seed is unwrapped with that reference (export-artifact purpose of the organization), the commitment checked, then every segment.
    /// </summary>
    public static async Task DecryptAsync(Stream ciphertext, Stream plaintextSink, ExportPartIdentityV2 expected, string expectedKeyReference, byte[] wrappedSeed, IEncryptionKeyProvider keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        ArgumentNullException.ThrowIfNull(plaintextSink);
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(keys);
        expected.Validate();
        var wrap = EnvelopeV2Format.WrapAlgorithmOf(expectedKeyReference);
        var h0 = HeaderPrefix(wrap, expected.OrganizationId, expectedKeyReference, expected.PartAttemptId);
        var prefixLength = h0.Length + EnvelopeV2Format.CommitmentSize;
        var contextLength = 1 + Domain.Length + 16 + 4 + 16 + 1 + 4 + EnvelopeV2Format.NoncePrefixSize;
        var header = new byte[prefixLength + contextLength];
        if (await ReadFullAsync(ciphertext, header, cancellationToken).ConfigureAwait(false) != header.Length
            || !CryptographicOperations.FixedTimeEquals(header.AsSpan(0, h0.Length), h0))
        {
            throw new EnvelopeV2Exception(EnvelopeV2FailureReason.IdentityMismatch);
        }

        var storedCommitment = header.AsSpan(h0.Length, EnvelopeV2Format.CommitmentSize).ToArray();
        var storedContext = header.AsSpan(prefixLength).ToArray();
        var noncePrefix = storedContext.AsSpan(storedContext.Length - EnvelopeV2Format.NoncePrefixSize).ToArray();
        if (!CryptographicOperations.FixedTimeEquals(storedContext, Context(expected, noncePrefix)))
        {
            throw new EnvelopeV2Exception(EnvelopeV2FailureReason.IdentityMismatch);
        }

        if (wrappedSeed is not { Length: EnvelopeV2Format.WrappedSeedSize })
        {
            throw EnvelopeV2Format.Malformed();
        }

        byte[] key;
        var seed = await keys.UnwrapDataKeyAsync(new DataKeyScope(expected.OrganizationId, EncryptionKeyPurpose.ExportArtifact), expectedKeyReference, wrappedSeed, cancellationToken).ConfigureAwait(false);
        try
        {
            using var schedule = new EnvelopeV2KeySchedule(seed);
            if (!schedule.Commits(h0, storedCommitment))
            {
                throw new EnvelopeV2Exception(EnvelopeV2FailureReason.KeyCommitmentMismatch);
            }

            key = schedule.ExportPartKey(h0, storedContext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
        }

        try
        {
            using var aes = new AesGcm(key, EnvelopeV2Format.TagSize);
            var aad = AadPrefix(header);
            var nonce = new byte[EnvelopeV2Format.NonceSize];
            noncePrefix.CopyTo(nonce, 0);
            var tag = new byte[EnvelopeV2Format.TagSize];
            var frame = new byte[FrameHeaderSize];
            if (await ReadFullAsync(ciphertext, frame, cancellationToken).ConfigureAwait(false) != FrameHeaderSize)
            {
                throw EnvelopeV2Format.Malformed();
            }

            uint segment = 0;
            var finished = false;
            while (!finished)
            {
                var declared = BinaryPrimitives.ReadUInt32BigEndian(frame);
                if (declared > EnvelopeV2Format.SegmentSize)
                {
                    throw EnvelopeV2Format.Malformed();
                }

                var length = (int)declared;
                var cipher = new byte[length];
                if (await ReadFullAsync(ciphertext, cipher, cancellationToken).ConfigureAwait(false) != length || await ReadFullAsync(ciphertext, tag, cancellationToken).ConfigureAwait(false) != EnvelopeV2Format.TagSize)
                {
                    throw EnvelopeV2Format.Malformed();
                }

                var probed = await ReadFullAsync(ciphertext, frame, cancellationToken).ConfigureAwait(false);
                finished = probed == 0;
                if (!finished && probed != FrameHeaderSize)
                {
                    throw EnvelopeV2Format.Malformed();
                }

                BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(8), segment);
                SetSegment(aad, segment, finished);
                var plain = new byte[length];
                try
                {
                    try
                    {
                        aes.Decrypt(nonce, cipher, tag, plain, aad);
                    }
                    catch (AuthenticationTagMismatchException)
                    {
                        throw new EnvelopeV2Exception(EnvelopeV2FailureReason.AuthenticationFailed);
                    }

                    await plaintextSink.WriteAsync(plain, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plain);
                }

                segment++;
            }

            await plaintextSink.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] AadPrefix(byte[] header) => new EnvelopeV2Writer().Bytes(header).U32(0).U8(0).ToArray();

    private static void SetSegment(byte[] aad, uint segment, bool isFinal)
    {
        BinaryPrimitives.WriteUInt32BigEndian(aad.AsSpan(aad.Length - 5, 4), segment);
        aad[^1] = isFinal ? (byte)1 : (byte)0;
    }

    private static async Task<int> ReadFullAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[total..], cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    /// <summary>
    /// Push encryptor: plaintext arrives in arbitrary writes; full 1 MiB segments are held back one segment (only the last one is final, as
    /// in the document cipher's look-ahead); ciphertext accumulates in memory, bounded by the part size.
    /// </summary>
    internal sealed class Encryptor : IDisposable
    {
        private readonly byte[] key;
        private readonly AesGcm aes;
        private readonly byte[] aad;
        private readonly byte[] nonce = new byte[EnvelopeV2Format.NonceSize];
        private readonly MemoryStream ciphertext = new();
        private readonly IncrementalHash plainHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private byte[] segmentBuffer = new byte[EnvelopeV2Format.SegmentSize];
        private int segmentFilled;
        private bool pendingFull;
        private uint segment;
        private bool completed;

        public Encryptor(byte[] header, byte[] key, byte[] noncePrefix)
        {
            this.key = key;
            aes = new AesGcm(key, EnvelopeV2Format.TagSize);
            aad = AadPrefix(header);
            noncePrefix.CopyTo(nonce, 0);
            ciphertext.Write(header);
        }

        public long PlaintextLength { get; private set; }

        public void Write(ReadOnlySpan<byte> data)
        {
            ObjectDisposedException.ThrowIf(completed, this);
            while (data.Length > 0)
            {
                if (pendingFull)
                {
                    // More plaintext follows a full segment, so that segment is not the last one.
                    Seal(segmentBuffer.AsSpan(0, segmentFilled), isFinal: false);
                    segmentFilled = 0;
                    pendingFull = false;
                }

                var take = Math.Min(EnvelopeV2Format.SegmentSize - segmentFilled, data.Length);
                data[..take].CopyTo(segmentBuffer.AsSpan(segmentFilled));
                plainHash.AppendData(data[..take]);
                segmentFilled += take;
                PlaintextLength += take;
                data = data[take..];
                if (segmentFilled == EnvelopeV2Format.SegmentSize)
                {
                    pendingFull = true;
                }
            }
        }

        /// <summary>Seals the last (possibly empty) segment and returns the complete part, its plaintext SHA-256 and ciphertext SHA-256.</summary>
        public (byte[] Ciphertext, byte[] PlaintextSha256, byte[] CiphertextSha256) Complete()
        {
            ObjectDisposedException.ThrowIf(completed, this);
            Seal(segmentBuffer.AsSpan(0, segmentFilled), isFinal: true);
            completed = true;
            var bytes = ciphertext.ToArray();
            return (bytes, plainHash.GetHashAndReset(), SHA256.HashData(bytes));
        }

        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(segmentBuffer);
            CryptographicOperations.ZeroMemory(key);
            aes.Dispose();
            plainHash.Dispose();
            ciphertext.Dispose();
            segmentBuffer = [];
            completed = true;
        }

        private void Seal(ReadOnlySpan<byte> plain, bool isFinal)
        {
            BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(8), segment);
            SetSegment(aad, segment, isFinal);
            var cipher = new byte[plain.Length];
            var tag = new byte[EnvelopeV2Format.TagSize];
            aes.Encrypt(nonce, plain, cipher, tag, aad);
            Span<byte> frame = stackalloc byte[FrameHeaderSize];
            BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)plain.Length);
            ciphertext.Write(frame);
            ciphertext.Write(cipher);
            ciphertext.Write(tag);
            segment++;
        }
    }
}

/// <summary>The identity an export part is bound to (mirror of the application's ExportPartIdentity, internal to the core).</summary>
internal sealed record ExportPartIdentityV2(Guid OrganizationId, Guid ExportJobId, int PartSequence, Guid PartAttemptId, bool FinalPart)
{
    public void Validate()
    {
        if (OrganizationId == Guid.Empty || ExportJobId == Guid.Empty || PartSequence < 1 || !EnvelopeV2Format.IsUuidVersion7(PartAttemptId))
        {
            throw EnvelopeV2Format.Malformed();
        }
    }
}
