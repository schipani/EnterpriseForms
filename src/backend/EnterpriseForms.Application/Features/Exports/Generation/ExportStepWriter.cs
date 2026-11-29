using System.Globalization;
using System.Security.Cryptography;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Exports.ArtifactFormat;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Domain.Features.Exports;

namespace EnterpriseForms.Application.Features.Exports.Generation;

/// <summary>
/// The part side of one step (WP-0 §3.5 steps 4-6, DR-10, DR-16): frames go into the current part attempt's encryptor; when a part reaches
/// its plaintext budget it is sealed, its <b>pending</b> row (object key, wrapped data key) is committed in a short transaction, and only
/// then is the ciphertext uploaded. A document larger than the remaining budget continues as chunks in the next part attempt. Nothing is
/// committed here: the step commits all its parts with its progress, and an uncommitted attempt is deleted by the sweeper using its row.
/// </summary>
public sealed class ExportStepWriter(IBusinessStore store, IExportArtifactCipher cipher, IFileStorageProvider storage, TimeProvider clock, ExportJob job, int firstSequence, long partBudget,
    Func<CancellationToken, Task>? heartbeat = null) : IAsyncDisposable
{
    private readonly long budget = partBudget;
    private readonly Func<CancellationToken, Task>? heartbeat = heartbeat;
    private readonly List<ExportJobPart> written = [];
    private IExportPartEncryptor? encryptor;
    private ExportFrameWriter? frames;
    private string currentKind = ExportPartKinds.Entries;
    private int nextSequence = firstSequence;
    private long partPlaintext;

    /// <summary>The pending (uploaded, uncommitted) part rows of this step, in sequence order.</summary>
    public IReadOnlyList<ExportJobPart> Parts => written;

    public long PlaintextBytes { get; private set; }

    public int NextSequence => nextSequence;

    public async Task<ExportManifestEntry> WriteWholeAsync(string name, byte[] data, string kind, CancellationToken cancellationToken)
    {
        await EnsurePartAsync(kind, ExportFrames.HeaderSize(name) + data.Length + ExportFrames.TrailerSize, cancellationToken).ConfigureAwait(false);
        await frames!.WriteWholeAsync(name, data, cancellationToken).ConfigureAwait(false);
        Account(ExportFrames.HeaderSize(name) + data.Length + ExportFrames.TrailerSize);
        return new ExportManifestEntry(name, Convert.ToHexStringLower(SHA256.HashData(data)), data.Length);
    }

    /// <summary>
    /// Streams an entry of exactly <paramref name="length"/> bytes produced by <paramref name="produce"/> (a verified document decryption),
    /// as one frame or as chunks across parts; returns its SHA-256, which the caller compares with the verified document digest.
    /// </summary>
    public async Task<ExportManifestEntry> WriteStreamAsync(string name, long length, Func<Stream, CancellationToken, Task> produce, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(produce);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var sink = new ChunkSink(this, name, length, hash);
        await sink.StartAsync(cancellationToken).ConfigureAwait(false);
        await produce(sink, cancellationToken).ConfigureAwait(false);
        await sink.FinishAsync(cancellationToken).ConfigureAwait(false);
        return new ExportManifestEntry(name, Convert.ToHexStringLower(hash.GetHashAndReset()), length);
    }

    /// <summary>Seals and uploads the open part (if any).</summary>
    public async Task CloseAsync(CancellationToken cancellationToken)
    {
        if (encryptor is null)
        {
            return;
        }

        if (frames!.FrameOpen)
        {
            throw new InvalidOperationException("a frame is still open");
        }

        var sealedPart = await encryptor.CompleteAsync(cancellationToken).ConfigureAwait(false);
        var row = pendingRow!;
        row.WrappedDataKeyBytes = sealedPart.WrappedDataKey;
        row.EncryptionKeyReference = sealedPart.EncryptionKeyReference;
        row.CiphertextByteLength = sealedPart.Ciphertext.LongLength;
        row.PlaintextByteLength = sealedPart.PlaintextByteLength;
        row.PlaintextSha256Hex = sealedPart.PlaintextSha256Hex;
        row.CiphertextSha256Hex = sealedPart.CiphertextSha256Hex;
        await encryptor.DisposeAsync().ConfigureAwait(false);
        encryptor = null;
        frames = null;
        pendingRow = null;

        // C12 review finding 6: the step still holds its lease before anything more is uploaded.
        if (heartbeat is not null)
        {
            await heartbeat(cancellationToken).ConfigureAwait(false);
        }

        // DR-10: the pending attempt row exists before the object does, so the sweeper can always find and delete an uncommitted upload.
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            scope.AddExportJobPart(row);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        using var content = new MemoryStream(sealedPart.Ciphertext, writable: false);
        await storage.UploadAsync(StorageArea.Exports, row.StorageObjectKey, content, "application/octet-stream", cancellationToken).ConfigureAwait(false);
        written.Add(row);
    }

    public async ValueTask DisposeAsync()
    {
        if (encryptor is not null)
        {
            await encryptor.DisposeAsync().ConfigureAwait(false);
            encryptor = null;
        }
    }

    private ExportJobPart? pendingRow;

    private async Task EnsurePartAsync(string kind, long frameBytes, CancellationToken cancellationToken)
    {
        if (encryptor is not null && (currentKind != kind || (partPlaintext > 0 && partPlaintext + frameBytes > budget)))
        {
            await CloseAsync(cancellationToken).ConfigureAwait(false);
        }

        if (encryptor is null)
        {
            await OpenAsync(kind, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task OpenAsync(string kind, CancellationToken cancellationToken)
    {
        var attempt = Guid.CreateVersion7();
        var sequence = nextSequence++;
        encryptor = await cipher.BeginPartAsync(new ExportPartIdentity(job.TenantId, job.ExportJobId, sequence, attempt, kind == ExportPartKinds.Manifest), cancellationToken).ConfigureAwait(false);
        frames = new ExportFrameWriter(encryptor.Plaintext);
        currentKind = kind;
        partPlaintext = 0;
        pendingRow = new ExportJobPart
        {
            ExportJobPartId = Guid.CreateVersion7(),
            TenantId = job.TenantId,
            ExportJobId = job.ExportJobId,
            PartSequenceNumber = sequence,
            PartAttemptId = attempt,
            PartContentKindName = kind,
            StorageObjectKey = ObjectKey(job, sequence, attempt),
            PartCreatedOn = clock.GetUtcNow(),
        };
    }

    private void Account(long bytes)
    {
        partPlaintext += bytes;
        PlaintextBytes += bytes;
    }

    /// <summary>WP-0 §3.7: opaque keys <c>{org}/{exportJobId}/{partSequence}-{partAttemptId}</c> (ids only).</summary>
    public static string ObjectKey(ExportJob job, int sequence, Guid attempt)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.TenantId.ToString("N") + "/" + job.ExportJobId.ToString("N") + "/" + sequence.ToString(CultureInfo.InvariantCulture) + "-" + attempt.ToString("N");
    }

    /// <summary>The sink a document decryptor writes into: frames of the remaining part budget, rolling into the next part attempt.</summary>
    private sealed class ChunkSink(ExportStepWriter owner, string name, long length, IncrementalHash hash) : Stream
    {
        private long remaining = length;
        private bool chunked;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public async Task StartAsync(CancellationToken cancellationToken) => await BeginFrameAsync(cancellationToken).ConfigureAwait(false);

        public async Task FinishAsync(CancellationToken cancellationToken)
        {
            if (remaining != 0 || owner.frames!.FrameRemaining != 0)
            {
                throw new ExportRecordException(ExportRecordFailures.Integrity, "DOCUMENT_LENGTH_MISMATCH");
            }

            await owner.frames.EndAsync(cancellationToken).ConfigureAwait(false);
            owner.Account(ExportFrames.TrailerSize);
        }

        public override void Flush()
        {
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("synchronous I/O is not supported");

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (owner.heartbeat is not null)
            {
                // C12 review finding 6: a single large document streams within one step; the lease is renewed while it does.
                await owner.heartbeat(cancellationToken).ConfigureAwait(false);
            }

            while (buffer.Length > 0)
            {
                if (remaining == 0)
                {
                    throw new ExportRecordException(ExportRecordFailures.Integrity, "DOCUMENT_LENGTH_MISMATCH");
                }

                if (owner.frames!.FrameRemaining == 0)
                {
                    // The chunk of this part is full: close it (kind 2, more follows) and continue in the next part attempt.
                    await owner.frames.EndAsync(cancellationToken).ConfigureAwait(false);
                    owner.Account(ExportFrames.TrailerSize);
                    await owner.CloseAsync(cancellationToken).ConfigureAwait(false);
                    await BeginFrameAsync(cancellationToken).ConfigureAwait(false);
                }

                var take = (int)Math.Min(buffer.Length, owner.frames!.FrameRemaining);
                var slice = buffer[..take];
                hash.AppendData(slice.Span);
                await owner.frames.WriteAsync(slice, cancellationToken).ConfigureAwait(false);
                owner.Account(take);
                remaining -= take;
                buffer = buffer[take..];
            }
        }

        private async Task BeginFrameAsync(CancellationToken cancellationToken)
        {
            var header = ExportFrames.HeaderSize(name);
            await owner.EnsurePartAsync(ExportPartKinds.Entries, header + remaining + ExportFrames.TrailerSize, cancellationToken).ConfigureAwait(false);
            var available = owner.budget - owner.partPlaintext - header - ExportFrames.TrailerSize;
            var whole = !chunked && remaining <= Math.Max(available, 0);
            long frameLength;
            byte kind;
            if (whole)
            {
                frameLength = remaining;
                kind = ExportFrames.WholeEntry;
            }
            else
            {
                frameLength = Math.Min(remaining, Math.Max(available, 1));
                kind = frameLength == remaining ? ExportFrames.FinalChunk : ExportFrames.ChunkWithMore;
                chunked = true;
            }

            await owner.frames!.BeginAsync(kind, name, frameLength, cancellationToken).ConfigureAwait(false);
            owner.Account(header);
        }
    }
}

/// <summary>An entry as the manifest lists it.</summary>
public sealed record ExportManifestEntry(string EntryName, string Sha256, long ByteLength);
