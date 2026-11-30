using System.Buffers.Binary;
using System.Security.Cryptography;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Imports.Ports;

namespace EnterpriseForms.Infrastructure.Features.Documents.EnvelopeV2;

/// <summary>
/// Phase C13 WP2 (WP-0 §2 invariant 8, §3.3, review 2 m5): the Envelope v2 segment construction for staged import objects (source parts,
/// reports, the job seed). The sibling of <see cref="ExportPartEnvelopeV2"/>: it reuses the v2 core — the HKDF-SHA256 key schedule
/// (<see cref="EnvelopeV2KeySchedule"/>: the key commitment over the header prefix and a single-use derived key), the canonical writer, the
/// wrap-algorithm and scoped-reference registry and the 1 MiB AES-256-GCM segment framing <c>[UInt32BE length][ciphertext][16-byte tag]</c> —
/// under its own magic, purpose, domain and key label, so document and export envelopes and their vectors are unchanged:
/// <code>
/// H0    = "EFI2" ‖ u16 2 ‖ u8 aead(1) ‖ u8 kdf(1) ‖ u8 wrap ‖ u8 flags(0) ‖ organization(16) ‖ u8 len ‖ "import-staging"
///         ‖ u16 len ‖ KEK reference ‖ attempt id(16)
/// C_imp = u8 len ‖ "EnterpriseForms/ImportStaging/v1" ‖ import job(16) ‖ u8 len ‖ object kind (ASCII: SourcePart | DryRunReport | ExecutionReport | JobSeed)
///         ‖ u32 sequence ‖ attempt id(16) ‖ u32 segment size ‖ nonce prefix(8)
/// stored object = H0 ‖ commitment(32) ‖ C_imp ‖ segments
/// key   = HKDF-Expand(PRK, "EnterpriseForms/EnvelopeV2/ImportStaging" ‖ H0 ‖ C_imp, 32)
/// AAD   = H0 ‖ commitment ‖ C_imp ‖ u32 segment ‖ u8 final segment;  nonce = prefix(8) ‖ u32 segment
/// </code>
/// The data key (the 32-byte seed) is fresh and random for every object and wrapped by the organization's
/// <see cref="EncryptionKeyPurpose.ImportStaging"/> key; the attempt id is the data key identifier. Objects are sealed and opened whole, in
/// memory (parts are at most 4 MiB of plaintext; reports a few MiB; the seed 32 bytes), bounded by <see cref="MaximumPlaintextBytes"/>. The
/// segment layout is canonical: every segment but the last is exactly 1 MiB, an empty object is one empty final segment. Opening checks the
/// header against the expected identity and key reference, then the key commitment, then authenticates every segment; plaintext is returned
/// only when all of them authenticate (it is zeroed otherwise).
/// </summary>
internal static class ImportStagingEnvelopeV2
{
    public const string Domain = "EnterpriseForms/ImportStaging/v1";

    /// <summary>The largest object this construction seals or opens (engineering bound; far above a 4 MiB part or a report).</summary>
    public const int MaximumPlaintextBytes = 64 * 1024 * 1024;

    private const int FrameHeaderSize = 4;

    private const int MaximumSegments = MaximumPlaintextBytes / EnvelopeV2Format.SegmentSize;

    private static ReadOnlySpan<byte> Magic => "EFI2"u8;

    public static byte[] HeaderPrefix(EnvelopeV2WrapAlgorithm wrap, Guid organizationId, string kekReference, Guid attemptId)
    {
        if (kekReference is null || kekReference.Length is < 1 or > EnvelopeV2Format.MaximumReferenceLength || !EnvelopeV2Format.IsAscii(kekReference, EnvelopeV2Format.IsReferenceChar)
            || !KeyScopeEncoding.TryParseReference(kekReference, EnvelopeV2Format.ReferencePrefixOf(wrap), out var referenceOrganization, out var purpose, out _)
            || referenceOrganization != organizationId || !ReferenceEquals(purpose, EncryptionKeyPurpose.ImportStaging) || !EnvelopeV2Format.IsUuidVersion7(attemptId))
        {
            throw EnvelopeV2Format.Malformed();
        }

        return new EnvelopeV2Writer().Bytes(Magic).U16(EnvelopeV2Format.FormatVersion).U8(EnvelopeV2Format.AeadAes256Gcm).U8(EnvelopeV2Format.KdfHkdfSha256).U8((byte)wrap).U8(0)
            .Uuid(organizationId).Ascii8(EncryptionKeyPurpose.ImportStaging.Token).Ascii16(kekReference).Uuid(attemptId).ToArray();
    }

    public static byte[] Context(ImportObjectIdentityV2 identity, ReadOnlySpan<byte> noncePrefix) =>
        new EnvelopeV2Writer().Ascii8(Domain).Uuid(identity.ImportJobId).Ascii8(identity.ObjectKind).U32((uint)identity.Sequence).Uuid(identity.AttemptId)
            .U32(EnvelopeV2Format.SegmentSize).Bytes(noncePrefix).ToArray();

    /// <summary>
    /// Seals one whole object under its seed (zeroed by the caller after this returns) and wrapped seed. Returns the stored object bytes.
    /// </summary>
    public static byte[] Seal(ImportObjectIdentityV2 identity, byte[] seed, WrappedDataKey wrapped, byte[] noncePrefix, ReadOnlySpan<byte> plaintext)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(seed);
        ArgumentNullException.ThrowIfNull(wrapped);
        identity.Validate();
        if (noncePrefix is not { Length: EnvelopeV2Format.NoncePrefixSize } || wrapped.WrappedKeyBytes.Length != EnvelopeV2Format.WrappedSeedSize || plaintext.Length > MaximumPlaintextBytes)
        {
            throw EnvelopeV2Format.Malformed();
        }

        var wrap = EnvelopeV2Format.WrapAlgorithmOf(wrapped.KeyReference);
        var h0 = HeaderPrefix(wrap, identity.OrganizationId, wrapped.KeyReference, identity.AttemptId);
        var context = Context(identity, noncePrefix);
        byte[] key;
        byte[] commitment;
        using (var schedule = new EnvelopeV2KeySchedule(seed))
        {
            commitment = schedule.Commitment(h0);
            key = schedule.ImportStagingKey(h0, context);
        }

        try
        {
            var header = new EnvelopeV2Writer().Bytes(h0).Bytes(commitment).Bytes(context).ToArray();
            var segments = Math.Max(1, (plaintext.Length + EnvelopeV2Format.SegmentSize - 1) / EnvelopeV2Format.SegmentSize);
            var output = new byte[header.Length + (segments * (FrameHeaderSize + EnvelopeV2Format.TagSize)) + plaintext.Length];
            header.CopyTo(output, 0);
            var aad = AadPrefix(header);
            var nonce = new byte[EnvelopeV2Format.NonceSize];
            noncePrefix.CopyTo(nonce, 0);
            using var aes = new AesGcm(key, EnvelopeV2Format.TagSize);
            var offset = header.Length;
            for (var segment = 0; segment < segments; segment++)
            {
                var start = segment * EnvelopeV2Format.SegmentSize;
                var length = Math.Min(EnvelopeV2Format.SegmentSize, plaintext.Length - start);
                var isFinal = segment == segments - 1;
                BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(8), (uint)segment);
                SetSegment(aad, (uint)segment, isFinal);
                BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(offset, FrameHeaderSize), (uint)length);
                offset += FrameHeaderSize;
                aes.Encrypt(nonce, plaintext.Slice(start, length), output.AsSpan(offset, length), output.AsSpan(offset + length, EnvelopeV2Format.TagSize), aad);
                offset += length + EnvelopeV2Format.TagSize;
            }

            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// Opens one stored object. The header must name exactly <paramref name="expected"/> and <paramref name="expectedKeyReference"/>; the seed
    /// is unwrapped with that reference (import-staging purpose of the organization), the commitment checked, then every segment.
    /// </summary>
    public static async Task<byte[]> OpenAsync(ReadOnlyMemory<byte> ciphertext, ImportObjectIdentityV2 expected, string expectedKeyReference, byte[] wrappedSeed, IEncryptionKeyProvider keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(keys);
        expected.Validate();
        var wrap = EnvelopeV2Format.WrapAlgorithmOf(expectedKeyReference);
        var h0 = HeaderPrefix(wrap, expected.OrganizationId, expectedKeyReference, expected.AttemptId);
        var (storedCommitment, storedContext, noncePrefix) = ReadHeader(ciphertext.Span, h0, expected);
        if (wrappedSeed is not { Length: EnvelopeV2Format.WrappedSeedSize })
        {
            throw EnvelopeV2Format.Malformed();
        }

        byte[] key;
        var seed = await keys.UnwrapDataKeyAsync(new DataKeyScope(expected.OrganizationId, EncryptionKeyPurpose.ImportStaging), expectedKeyReference, wrappedSeed, cancellationToken).ConfigureAwait(false);
        try
        {
            using var schedule = new EnvelopeV2KeySchedule(seed);
            if (!schedule.Commits(h0, storedCommitment))
            {
                throw new EnvelopeV2Exception(EnvelopeV2FailureReason.KeyCommitmentMismatch);
            }

            key = schedule.ImportStagingKey(h0, storedContext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
        }

        try
        {
            return DecryptSegments(ciphertext.Span, h0.Length + EnvelopeV2Format.CommitmentSize + storedContext.Length, key, noncePrefix);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static (byte[] Commitment, byte[] Context, byte[] NoncePrefix) ReadHeader(ReadOnlySpan<byte> stored, byte[] h0, ImportObjectIdentityV2 expected)
    {
        var contextLength = 1 + Domain.Length + 16 + 1 + expected.ObjectKind.Length + 4 + 16 + 4 + EnvelopeV2Format.NoncePrefixSize;
        var headerLength = h0.Length + EnvelopeV2Format.CommitmentSize + contextLength;
        if (stored.Length < headerLength || !CryptographicOperations.FixedTimeEquals(stored[..h0.Length], h0))
        {
            throw new EnvelopeV2Exception(EnvelopeV2FailureReason.IdentityMismatch);
        }

        var commitment = stored.Slice(h0.Length, EnvelopeV2Format.CommitmentSize).ToArray();
        var context = stored.Slice(h0.Length + EnvelopeV2Format.CommitmentSize, contextLength).ToArray();
        var noncePrefix = context.AsSpan(contextLength - EnvelopeV2Format.NoncePrefixSize).ToArray();
        if (!CryptographicOperations.FixedTimeEquals(context, Context(expected, noncePrefix)))
        {
            throw new EnvelopeV2Exception(EnvelopeV2FailureReason.IdentityMismatch);
        }

        return (commitment, context, noncePrefix);
    }

    /// <summary>Validates the canonical frame layout, then authenticates every segment into one buffer; zeroes it if any segment fails.</summary>
    private static byte[] DecryptSegments(ReadOnlySpan<byte> stored, int headerLength, byte[] key, byte[] noncePrefix)
    {
        // Structure first: frame lengths, canonical segment sizes and the exact end, before any decryption.
        var frames = new List<(int Offset, int Length)>();
        var offset = headerLength;
        var total = 0;
        do
        {
            if (frames.Count >= MaximumSegments || stored.Length - offset < FrameHeaderSize)
            {
                throw EnvelopeV2Format.Malformed();
            }

            var declared = BinaryPrimitives.ReadUInt32BigEndian(stored.Slice(offset, FrameHeaderSize));
            if (declared > EnvelopeV2Format.SegmentSize || stored.Length - offset - FrameHeaderSize < (long)declared + EnvelopeV2Format.TagSize)
            {
                throw EnvelopeV2Format.Malformed();
            }

            frames.Add((offset + FrameHeaderSize, (int)declared));
            offset += FrameHeaderSize + (int)declared + EnvelopeV2Format.TagSize;
            total += (int)declared;
        }
        while (offset < stored.Length);

        for (var i = 0; i < frames.Count - 1; i++)
        {
            if (frames[i].Length != EnvelopeV2Format.SegmentSize)
            {
                throw EnvelopeV2Format.Malformed();
            }
        }

        if (frames.Count > 1 && frames[^1].Length == 0)
        {
            throw EnvelopeV2Format.Malformed();
        }

        var header = stored[..headerLength].ToArray();
        var aad = AadPrefix(header);
        var nonce = new byte[EnvelopeV2Format.NonceSize];
        noncePrefix.CopyTo(nonce, 0);
        var plaintext = new byte[total];
        var written = 0;
        try
        {
            using var aes = new AesGcm(key, EnvelopeV2Format.TagSize);
            for (var segment = 0; segment < frames.Count; segment++)
            {
                var (start, length) = frames[segment];
                BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(8), (uint)segment);
                SetSegment(aad, (uint)segment, segment == frames.Count - 1);
                try
                {
                    aes.Decrypt(nonce, stored.Slice(start, length), stored.Slice(start + length, EnvelopeV2Format.TagSize), plaintext.AsSpan(written, length), aad);
                }
                catch (AuthenticationTagMismatchException)
                {
                    throw new EnvelopeV2Exception(EnvelopeV2FailureReason.AuthenticationFailed);
                }

                written += length;
            }

            return plaintext;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
    }

    private static byte[] AadPrefix(byte[] header) => new EnvelopeV2Writer().Bytes(header).U32(0).U8(0).ToArray();

    private static void SetSegment(byte[] aad, uint segment, bool isFinal)
    {
        BinaryPrimitives.WriteUInt32BigEndian(aad.AsSpan(aad.Length - 5, 4), segment);
        aad[^1] = isFinal ? (byte)1 : (byte)0;
    }
}

/// <summary>The identity a staged import object is bound to (mirror of the application's ImportObjectIdentity, internal to the core).</summary>
internal sealed record ImportObjectIdentityV2(Guid OrganizationId, Guid ImportJobId, string ObjectKind, int Sequence, Guid AttemptId)
{
    public void Validate()
    {
        if (OrganizationId == Guid.Empty || ImportJobId == Guid.Empty || ObjectKind is null || !ImportObjectKinds.All.Contains(ObjectKind, StringComparer.Ordinal)
            || Sequence < 0 || !EnvelopeV2Format.IsUuidVersion7(AttemptId))
        {
            throw EnvelopeV2Format.Malformed();
        }
    }
}
