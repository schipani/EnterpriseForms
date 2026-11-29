using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace EnterpriseForms.Application.Features.Exports.ArtifactFormat;

/// <summary>
/// Phase C12 WP2 (WP-0 §3.7, DR-16): the plaintext of an export part is a sequence of framed entries, so bytes stream without buffering
/// and every frame carries its own SHA-256 <b>trailer</b>:
/// <code>u8 frame kind ‖ u16 BE name length ‖ UTF-8 name ‖ u64 BE data length ‖ data ‖ SHA-256(data) (32 bytes)</code>
/// Kind 1 is a whole entry; kinds 2 and 3 are chunks of one entry (2: more follow, possibly in the next part; 3: the last chunk), so a
/// document larger than a part spans several parts. The part itself is AEAD-authenticated (the export part cipher); the trailers let the
/// reader check each entry before it is released and detect a frame reordered or substituted between passes.
/// </summary>
public static class ExportFrames
{
    public const byte WholeEntry = 1;
    public const byte ChunkWithMore = 2;
    public const byte FinalChunk = 3;

    public const int MaximumNameBytes = 1024;

    public const int TrailerSize = 32;

    public static int HeaderSize(string name) => 1 + 2 + Encoding.UTF8.GetByteCount(name) + 8;

    public static byte[] Header(byte kind, string name, long length)
    {
        ArgumentNullException.ThrowIfNull(name);
        var nameBytes = Encoding.UTF8.GetBytes(name);
        if (kind is < WholeEntry or > FinalChunk || nameBytes.Length is 0 or > MaximumNameBytes || length < 0)
        {
            throw new ArgumentException("invalid export frame");
        }

        var header = new byte[1 + 2 + nameBytes.Length + 8];
        header[0] = kind;
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(1), (ushort)nameBytes.Length);
        nameBytes.CopyTo(header, 3);
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(3 + nameBytes.Length), (ulong)length);
        return header;
    }
}

/// <summary>Writes frames to a plaintext sink (the part encryptor). One frame is open at a time; its declared length must be written exactly.</summary>
public sealed class ExportFrameWriter(Stream sink)
{
    private IncrementalHash? frameHash;
    private long frameRemaining;

    public long BytesWritten { get; private set; }

    public bool FrameOpen => frameHash is not null;

    public async Task WriteWholeAsync(string name, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        await BeginAsync(ExportFrames.WholeEntry, name, data.Length, cancellationToken).ConfigureAwait(false);
        await WriteAsync(data, cancellationToken).ConfigureAwait(false);
        await EndAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task BeginAsync(byte kind, string name, long length, CancellationToken cancellationToken)
    {
        if (frameHash is not null)
        {
            throw new InvalidOperationException("a frame is already open");
        }

        var header = ExportFrames.Header(kind, name, length);
        await sink.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        BytesWritten += header.Length;
        frameHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        frameRemaining = length;
    }

    public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        if (frameHash is null || data.Length > frameRemaining)
        {
            throw new ExportArtifactFormatException("FRAME_LENGTH_EXCEEDED");
        }

        frameHash.AppendData(data.Span);
        await sink.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        frameRemaining -= data.Length;
        BytesWritten += data.Length;
    }

    public long FrameRemaining => frameRemaining;

    public async Task EndAsync(CancellationToken cancellationToken)
    {
        if (frameHash is null || frameRemaining != 0)
        {
            throw new ExportArtifactFormatException("FRAME_LENGTH_MISMATCH");
        }

        var trailer = frameHash.GetHashAndReset();
        frameHash.Dispose();
        frameHash = null;
        await sink.WriteAsync(trailer, cancellationToken).ConfigureAwait(false);
        BytesWritten += trailer.Length;
    }
}

/// <summary>A frame as the parser reports it.</summary>
public readonly record struct ExportFrameHeader(byte Kind, string Name, long Length);

/// <summary>
/// A write-only sink that parses frames as plaintext arrives (from the part decryptor) and checks each trailer before reporting the frame
/// complete. Callbacks: <c>onStart</c> (header), <c>onData</c> (frame bytes, in order), <c>onEnd</c> (trailer verified). Any malformed
/// frame or trailer mismatch throws <see cref="ExportArtifactFormatException"/>. <see cref="Complete"/> requires the stream to end
/// between frames.
/// </summary>
public sealed class ExportFrameParserStream(Func<ExportFrameHeader, CancellationToken, Task> onStart, Func<ReadOnlyMemory<byte>, CancellationToken, Task> onData, Func<ExportFrameHeader, CancellationToken, Task> onEnd) : Stream
{
    private readonly byte[] small = new byte[8 + ExportFrames.MaximumNameBytes];
    private int smallFilled;
    private Phase phase = Phase.Kind;
    private byte kind;
    private int nameLength;
    private string name = string.Empty;
    private long remaining;
    private ExportFrameHeader current;
    private IncrementalHash? hash;

    private enum Phase
    {
        Kind,
        NameLength,
        Name,
        DataLength,
        Data,
        Trailer,
    }

    public int FrameCount { get; private set; }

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

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("synchronous I/O is not supported");

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (buffer.Length > 0)
        {
            switch (phase)
            {
                case Phase.Kind:
                    kind = buffer.Span[0];
                    buffer = buffer[1..];
                    if (kind is < ExportFrames.WholeEntry or > ExportFrames.FinalChunk)
                    {
                        throw new ExportArtifactFormatException("FRAME_KIND_INVALID");
                    }

                    phase = Phase.NameLength;
                    smallFilled = 0;
                    break;
                case Phase.NameLength:
                    buffer = Fill(buffer, 2);
                    if (smallFilled == 2)
                    {
                        nameLength = BinaryPrimitives.ReadUInt16BigEndian(small);
                        if (nameLength is 0 or > ExportFrames.MaximumNameBytes)
                        {
                            throw new ExportArtifactFormatException("FRAME_NAME_INVALID");
                        }

                        phase = Phase.Name;
                        smallFilled = 0;
                    }

                    break;
                case Phase.Name:
                    buffer = Fill(buffer, nameLength);
                    if (smallFilled == nameLength)
                    {
                        try
                        {
                            name = new UTF8Encoding(false, true).GetString(small, 0, nameLength);
                        }
                        catch (DecoderFallbackException)
                        {
                            throw new ExportArtifactFormatException("FRAME_NAME_INVALID");
                        }

                        phase = Phase.DataLength;
                        smallFilled = 0;
                    }

                    break;
                case Phase.DataLength:
                    buffer = Fill(buffer, 8);
                    if (smallFilled == 8)
                    {
                        var length = BinaryPrimitives.ReadUInt64BigEndian(small);
                        if (length > long.MaxValue)
                        {
                            throw new ExportArtifactFormatException("FRAME_LENGTH_INVALID");
                        }

                        remaining = (long)length;
                        current = new ExportFrameHeader(kind, name, remaining);
                        hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        await onStart(current, cancellationToken).ConfigureAwait(false);
                        phase = remaining == 0 ? Phase.Trailer : Phase.Data;
                        smallFilled = 0;
                    }

                    break;
                case Phase.Data:
                    var take = (int)Math.Min(remaining, buffer.Length);
                    var slice = buffer[..take];
                    hash!.AppendData(slice.Span);
                    await onData(slice, cancellationToken).ConfigureAwait(false);
                    remaining -= take;
                    buffer = buffer[take..];
                    if (remaining == 0)
                    {
                        phase = Phase.Trailer;
                        smallFilled = 0;
                    }

                    break;
                case Phase.Trailer:
                    buffer = Fill(buffer, ExportFrames.TrailerSize);
                    if (smallFilled == ExportFrames.TrailerSize)
                    {
                        var expected = hash!.GetHashAndReset();
                        hash.Dispose();
                        hash = null;
                        if (!CryptographicOperations.FixedTimeEquals(expected, small.AsSpan(0, ExportFrames.TrailerSize)))
                        {
                            throw new ExportArtifactFormatException("FRAME_TRAILER_MISMATCH");
                        }

                        FrameCount++;
                        await onEnd(current, cancellationToken).ConfigureAwait(false);
                        phase = Phase.Kind;
                        smallFilled = 0;
                    }

                    break;
            }
        }
    }

    /// <summary>Throws unless the plaintext ended exactly between frames.</summary>
    public void Complete()
    {
        if (phase != Phase.Kind || smallFilled != 0)
        {
            throw new ExportArtifactFormatException("PART_TRUNCATED");
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            hash?.Dispose();
        }

        base.Dispose(disposing);
    }

    private ReadOnlyMemory<byte> Fill(ReadOnlyMemory<byte> buffer, int needed)
    {
        var take = Math.Min(needed - smallFilled, buffer.Length);
        buffer.Span[..take].CopyTo(small.AsSpan(smallFilled));
        smallFilled += take;
        return buffer[take..];
    }
}

/// <summary>A malformed or tampered artifact (frames, entries, manifest); the code is a fixed reason, never content.</summary>
public sealed class ExportArtifactFormatException(string reasonCode) : Exception("export artifact refused: " + reasonCode)
{
    public string ReasonCode { get; } = reasonCode;
}
