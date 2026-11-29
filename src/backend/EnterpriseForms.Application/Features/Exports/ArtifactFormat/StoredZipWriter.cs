using System.Buffers.Binary;
using System.Text;

namespace EnterpriseForms.Application.Features.Exports.ArtifactFormat;

/// <summary>One entry of a stored ZIP: name, exact size and CRC-32 (known from the authentication pass before the first byte).</summary>
public sealed record StoredZipEntry(string Name, long Size, uint Crc32);

/// <summary>
/// WP-0 §3.1: the <c>JsonArchive</c> is a ZIP of <b>stored</b> (uncompressed) entries, written deterministically (fixed DOS time, UTF-8
/// names, no extra fields, no data descriptors) so the same artifact always yields the same bytes and its exact length is known before
/// the first byte (the response carries the full Content-Length). Sizes and CRCs come from the authentication pass; the writer checks
/// that each entry's streamed bytes match them. ZIP64 is not needed: the artifact is bounded at 2 GiB.
/// </summary>
public sealed class StoredZipWriter(Stream output, DateTimeOffset timestamp)
{
    private const uint LocalHeaderSignature = 0x04034b50;
    private const uint CentralHeaderSignature = 0x02014b50;
    private const uint EndOfCentralDirectorySignature = 0x06054b50;
    private const ushort Version = 20;
    private const ushort Utf8Flag = 1 << 11;

    private readonly List<(StoredZipEntry Entry, long Offset)> written = [];
    private readonly (ushort Time, ushort Date) dos = DosTime(timestamp);
    private StoredZipEntry? open;
    private long openRemaining;
    private Crc32Accumulator crc;
    private long position;

    public static long ComputeLength(IEnumerable<StoredZipEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        long total = 0;
        long central = 0;
        var count = 0;
        foreach (var entry in entries)
        {
            var name = Encoding.UTF8.GetByteCount(entry.Name);
            total += 30 + name + entry.Size;
            central += 46 + name;
            count++;
        }

        return total + central + 22;
    }

    public async Task BeginEntryAsync(StoredZipEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (open is not null || ExportEntryNames.IsUnsafeEntryName(entry.Name) || entry.Size is < 0 or > uint.MaxValue - 1 || position > uint.MaxValue - 1)
        {
            throw new ExportArtifactFormatException("ZIP_ENTRY_INVALID");
        }

        var name = Encoding.UTF8.GetBytes(entry.Name);
        var header = new byte[30 + name.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(header, LocalHeaderSignature);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), Version);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), Utf8Flag);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), 0); // stored
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), dos.Time);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), dos.Date);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(14), entry.Crc32);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(18), (uint)entry.Size);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(22), (uint)entry.Size);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(26), (ushort)name.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28), 0);
        name.CopyTo(header, 30);
        written.Add((entry, position));
        await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        position += header.Length;
        open = entry;
        openRemaining = entry.Size;
        crc = Crc32Accumulator.Create();
    }

    public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        if (open is null || data.Length > openRemaining)
        {
            throw new ExportArtifactFormatException("ZIP_ENTRY_LENGTH_MISMATCH");
        }

        crc.Append(data.Span);
        openRemaining -= data.Length;
        await output.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        position += data.Length;
    }

    public void EndEntry()
    {
        if (open is null || openRemaining != 0 || crc.Value != open.Crc32)
        {
            throw new ExportArtifactFormatException("ZIP_ENTRY_CHANGED_BETWEEN_PASSES");
        }

        open = null;
    }

    public async Task FinishAsync(CancellationToken cancellationToken)
    {
        if (open is not null || written.Count > ushort.MaxValue)
        {
            throw new ExportArtifactFormatException("ZIP_INCOMPLETE");
        }

        var centralStart = position;
        foreach (var (entry, offset) in written)
        {
            var name = Encoding.UTF8.GetBytes(entry.Name);
            var header = new byte[46 + name.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(header, CentralHeaderSignature);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), Version);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), Version);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), Utf8Flag);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), dos.Time);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), dos.Date);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), entry.Crc32);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), (uint)entry.Size);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), (uint)entry.Size);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28), (ushort)name.Length);
            // extra, comment, disk, internal attributes: 0; external attributes 0; local header offset.
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(42), (uint)offset);
            name.CopyTo(header, 46);
            await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            position += header.Length;
        }

        var end = new byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(end, EndOfCentralDirectorySignature);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(8), (ushort)written.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(10), (ushort)written.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(12), (uint)(position - centralStart));
        BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(16), (uint)centralStart);
        await output.WriteAsync(end, cancellationToken).ConfigureAwait(false);
        position += end.Length;
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public long Position => position;

    private static (ushort Time, ushort Date) DosTime(DateTimeOffset instant)
    {
        var utc = instant.UtcDateTime;
        var year = Math.Clamp(utc.Year, 1980, 2107);
        return ((ushort)((utc.Hour << 11) | (utc.Minute << 5) | (utc.Second / 2)), (ushort)(((year - 1980) << 9) | (utc.Month << 5) | utc.Day));
    }
}

/// <summary>CRC-32 (IEEE 802.3, reflected 0xEDB88320) as ZIP requires; an integrity code for the container, never a security check.</summary>
public struct Crc32Accumulator
{
    private static readonly uint[] Table = BuildTable();
    private uint state;

    public static Crc32Accumulator Create() => new() { state = 0xFFFFFFFFu };

    public readonly uint Value => ~state;

    public void Append(ReadOnlySpan<byte> data)
    {
        var value = state;
        foreach (var b in data)
        {
            value = Table[(value ^ b) & 0xFF] ^ (value >> 8);
        }

        state = value;
    }

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[i] = c;
        }

        return table;
    }
}
