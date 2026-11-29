using System.Security.Cryptography;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Domain.Features.Exports;

namespace EnterpriseForms.Application.Features.Exports.ArtifactFormat;

/// <summary>An assembled entry of the artifact (chunks joined): name, plaintext SHA-256, length and CRC-32.</summary>
public sealed record ExportEntryInventory(string Name, string Sha256Hex, long ByteLength, uint Crc32, string PartKind);

/// <summary>
/// Reads committed parts back: fetches ciphertext from <c>exports</c>, hashes it as it streams (the ciphertext digest the parts digest binds),
/// decrypts and authenticates each part under its identity, parses frames and joins chunked entries across parts. Every inconsistency —
/// a part out of sequence, a chunk without its entry, an entry split by another, a trailer or digest mismatch — throws
/// <see cref="ExportArtifactFormatException"/> or <see cref="ExportPartAuthenticationException"/>; nothing is released from a failing pass.
/// </summary>
public sealed class ExportArtifactReader(IExportArtifactCipher cipher, IFileStorageProvider storage)
{
    /// <summary>Visits every entry of the committed parts in order: <paramref name="onEntryStart"/>, data, then <paramref name="onEntryEnd"/> with the entry's inventory.</summary>
    public async Task<List<ExportEntryInventory>> ReadAsync(Guid organizationId, Guid exportJobId, IReadOnlyList<ExportJobPart> committedParts,
        Func<string, string, CancellationToken, Task>? onEntryStart, Func<ReadOnlyMemory<byte>, CancellationToken, Task>? onData, Func<ExportEntryInventory, CancellationToken, Task>? onEntryEnd,
        CancellationToken cancellationToken, Func<ExportJobPart, bool>? includePart = null)
    {
        ArgumentNullException.ThrowIfNull(committedParts);
        var inventory = new List<ExportEntryInventory>();
        var ordered = committedParts.OrderBy(p => p.PartSequenceNumber).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].PartSequenceNumber != i + 1 || ordered[i].PartCommittedOn is null || ordered[i].PartPurgedOn is not null)
            {
                throw new ExportArtifactFormatException("PARTS_NOT_CONTIGUOUS");
            }
        }

        string? openName = null;
        string? openKind = null;
        IncrementalHash? entryHash = null;
        var entryCrc = Crc32Accumulator.Create();
        long entryLength = 0;
        try
        {
            foreach (var part in ordered)
            {
                if (includePart is not null && !includePart(part))
                {
                    continue;
                }

                if (part.WrappedDataKeyBytes is null || part.EncryptionKeyReference is null || part.CiphertextSha256Hex is null)
                {
                    throw new ExportArtifactFormatException("PART_INCOMPLETE");
                }

                var kind = part.PartContentKindName;
                var parser = new ExportFrameParserStream(
                    async (frame, ct) =>
                    {
                        if (openName is not null)
                        {
                            // A continuation chunk of the open entry, or an error (another entry cannot interleave).
                            if (frame.Name != openName || frame.Kind == ExportFrames.WholeEntry)
                            {
                                throw new ExportArtifactFormatException("ENTRY_INTERLEAVED");
                            }

                            return;
                        }

                        if (ExportEntryNames.IsUnsafeEntryName(frame.Name))
                        {
                            throw new ExportArtifactFormatException("ENTRY_NAME_UNSAFE");
                        }

                        openName = frame.Name;
                        openKind = kind;
                        entryHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        entryCrc = Crc32Accumulator.Create();
                        entryLength = 0;
                        if (onEntryStart is not null)
                        {
                            await onEntryStart(frame.Name, kind, ct).ConfigureAwait(false);
                        }
                    },
                    async (data, ct) =>
                    {
                        entryHash!.AppendData(data.Span);
                        entryCrc.Append(data.Span);
                        entryLength += data.Length;
                        if (onData is not null)
                        {
                            await onData(data, ct).ConfigureAwait(false);
                        }
                    },
                    async (frame, ct) =>
                    {
                        if (frame.Kind == ExportFrames.ChunkWithMore)
                        {
                            return;
                        }

                        var entry = new ExportEntryInventory(openName!, Convert.ToHexStringLower(entryHash!.GetHashAndReset()), entryLength, entryCrc.Value, openKind!);
                        entryHash.Dispose();
                        entryHash = null;
                        openName = null;
                        inventory.Add(entry);
                        if (onEntryEnd is not null)
                        {
                            await onEntryEnd(entry, ct).ConfigureAwait(false);
                        }
                    });
                Stream opened;
                try
                {
                    opened = await storage.OpenReadAsync(StorageArea.Exports, part.StorageObjectKey, cancellationToken).ConfigureAwait(false);
                }
                catch (StoredObjectMissingException)
                {
                    // DOC-MO1 (G14): a published part is gone, so the artifact no longer authenticates (tamper handling: incident and
                    // invalidation), never the transient storage answer an IOException produces.
                    throw new ExportArtifactFormatException("PART_OBJECT_MISSING");
                }

                await using var blob = opened;
                await using var hashing = new HashingReadStream(blob);
                await cipher.DecryptPartAsync(hashing, parser, new ExportPartIdentity(organizationId, exportJobId, part.PartSequenceNumber, part.PartAttemptId, kind == ExportPartKinds.Manifest),
                    part.EncryptionKeyReference, part.WrappedDataKeyBytes, cancellationToken).ConfigureAwait(false);
                parser.Complete();
                await hashing.DrainAsync(cancellationToken).ConfigureAwait(false);
                if (!string.Equals(Convert.ToHexStringLower(hashing.Hash()), part.CiphertextSha256Hex, StringComparison.Ordinal))
                {
                    throw new ExportArtifactFormatException("PART_CIPHERTEXT_DIGEST_MISMATCH");
                }
            }

            if (openName is not null)
            {
                throw new ExportArtifactFormatException("ENTRY_TRUNCATED");
            }
        }
        finally
        {
            entryHash?.Dispose();
        }

        return inventory;
    }

    /// <summary>The whole plaintext of entries named by <paramref name="select"/> in the given parts (small entries only: index, layouts, manifest, records).</summary>
    public async Task<Dictionary<string, byte[]>> ReadEntriesAsync(Guid organizationId, Guid exportJobId, IReadOnlyList<ExportJobPart> committedParts, Func<ExportJobPart, bool> includePart, Func<string, bool> select, long maximumBytes, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        MemoryStream? current = null;
        long total = 0;
        await ReadAsync(organizationId, exportJobId, committedParts,
            (name, _, _) =>
            {
                current = select(name) ? new MemoryStream() : null;
                return Task.CompletedTask;
            },
            async (data, ct) =>
            {
                if (current is not null)
                {
                    total += data.Length;
                    if (total > maximumBytes)
                    {
                        throw new ExportArtifactFormatException("ENTRY_TOO_LARGE");
                    }

                    await current.WriteAsync(data, ct).ConfigureAwait(false);
                }
            },
            (entry, _) =>
            {
                if (current is not null)
                {
                    if (!result.TryAdd(entry.Name, current.ToArray()))
                    {
                        throw new ExportArtifactFormatException("ENTRY_DUPLICATED");
                    }

                    current.Dispose();
                    current = null;
                }

                return Task.CompletedTask;
            }, cancellationToken, includePart).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// Validates the committed parts as a whole: sequences contiguous from 1, exactly one manifest part and it is the last, attempts unique.
    /// The result lists the parts as the parts digest binds them.
    /// </summary>
    public static IReadOnlyList<Integrity.Exports.ExportArtifactPartV1> PartList(IReadOnlyList<ExportJobPart> committedParts)
    {
        ArgumentNullException.ThrowIfNull(committedParts);
        var ordered = committedParts.OrderBy(p => p.PartSequenceNumber).ToList();
        if (ordered.Count == 0 || ordered.Where((p, i) => p.PartSequenceNumber != i + 1).Any() || ordered.Select(p => p.PartAttemptId).Distinct().Count() != ordered.Count
            || ordered.Count(p => p.PartContentKindName == ExportPartKinds.Manifest) != 1 || ordered[^1].PartContentKindName != ExportPartKinds.Manifest || ordered.Any(p => p.CiphertextSha256Hex is null))
        {
            throw new ExportArtifactFormatException("PART_LIST_INVALID");
        }

        return ordered.Select(p => new Integrity.Exports.ExportArtifactPartV1(p.PartSequenceNumber, p.PartAttemptId, p.CiphertextSha256Hex!)).ToList();
    }

    /// <summary>A read-through stream that hashes every byte the decryptor consumes (and, at the end, any trailing bytes).</summary>
    private sealed class HashingReadStream(Stream inner) : Stream
    {
        private readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public byte[] Hash() => hash.GetHashAndReset();

        public async Task DrainAsync(CancellationToken cancellationToken)
        {
            var buffer = new byte[8192];
            while (await ReadAsync(buffer, cancellationToken).ConfigureAwait(false) > 0)
            {
                // Trailing bytes after the last segment are hashed too, so an appended suffix fails the ciphertext digest.
            }
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("synchronous I/O is not supported");

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            hash.AppendData(buffer.Span[..read]);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                hash.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
