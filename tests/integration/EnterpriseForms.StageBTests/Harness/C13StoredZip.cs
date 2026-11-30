using System.Text;

namespace EnterpriseForms.StageBTests.Harness;

/// <summary>
/// Phase C13 focused Stage B (test-only): reads a C12 JsonArchive (stored entries only) into its entries and writes a structurally valid
/// stored ZIP again, so that a test can substitute, reorder, drop, add, rename or alter entries while keeping every CRC, size and header
/// consistent. The reader then refuses (or accepts) the archive for the reason under test, not for a broken container. The header fields
/// the import reader compares (method 0, UTF-8 flag only, times, no extra fields or comments, no data descriptor) are copied from the
/// original central directory, so an unchanged rebuild is byte-for-byte equivalent in every checked field (a control test proves it).
/// </summary>
public sealed class C13StoredZip
{
    public sealed class Entry(string name, byte[] data, ushort versionMadeBy, ushort versionNeeded, ushort flags, ushort method, ushort time, ushort date, uint externalAttributes)
    {
        public string Name { get; set; } = name;

        public byte[] Data { get; set; } = data;

        public ushort VersionMadeBy { get; } = versionMadeBy;

        public ushort VersionNeeded { get; } = versionNeeded;

        public ushort Flags { get; } = flags;

        public ushort Method { get; set; } = method;

        public ushort Time { get; } = time;

        public ushort Date { get; } = date;

        public uint ExternalAttributes { get; } = externalAttributes;

        public Entry Copy(string? newName = null, byte[]? newData = null) => new(newName ?? Name, newData ?? Data, VersionMadeBy, VersionNeeded, Flags, Method, Time, Date, ExternalAttributes);
    }

    public List<Entry> Entries { get; } = [];

    public Entry this[string name] => Entries.Single(e => e.Name == name);

    public Entry First(string prefix) => Entries.First(e => e.Name.StartsWith(prefix, StringComparison.Ordinal));

    public static C13StoredZip Read(byte[] zip)
    {
        ArgumentNullException.ThrowIfNull(zip);
        var eocd = zip.Length - 22;
        if (BitConverter.ToUInt32(zip, eocd) != 0x06054b50)
        {
            throw new InvalidOperationException("the archive does not end with an empty-comment End Of Central Directory record");
        }

        var count = BitConverter.ToUInt16(zip, eocd + 10);
        var offset = (int)BitConverter.ToUInt32(zip, eocd + 16);
        var result = new C13StoredZip();
        for (var i = 0; i < count; i++)
        {
            if (BitConverter.ToUInt32(zip, offset) != 0x02014b50)
            {
                throw new InvalidOperationException("central directory header expected");
            }

            var madeBy = BitConverter.ToUInt16(zip, offset + 4);
            var needed = BitConverter.ToUInt16(zip, offset + 6);
            var flags = BitConverter.ToUInt16(zip, offset + 8);
            var method = BitConverter.ToUInt16(zip, offset + 10);
            var time = BitConverter.ToUInt16(zip, offset + 12);
            var date = BitConverter.ToUInt16(zip, offset + 14);
            var size = (int)BitConverter.ToUInt32(zip, offset + 20);
            var nameLength = BitConverter.ToUInt16(zip, offset + 28);
            var extraLength = BitConverter.ToUInt16(zip, offset + 30);
            var commentLength = BitConverter.ToUInt16(zip, offset + 32);
            var external = BitConverter.ToUInt32(zip, offset + 38);
            var local = (int)BitConverter.ToUInt32(zip, offset + 42);
            var name = Encoding.UTF8.GetString(zip, offset + 46, nameLength);
            var localName = BitConverter.ToUInt16(zip, local + 26);
            var localExtra = BitConverter.ToUInt16(zip, local + 28);
            var data = zip.AsSpan(local + 30 + localName + localExtra, size).ToArray();
            result.Entries.Add(new Entry(name, data, madeBy, needed, flags, method, time, date, external));
            offset += 46 + nameLength + extraLength + commentLength;
        }

        return result;
    }

    /// <summary>Writes the entries in list order as a stored ZIP (CRC-32 and sizes recomputed; method as set on each entry).</summary>
    public byte[] Write()
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        var central = new List<(Entry Entry, byte[] Name, uint Crc, uint Offset)>();
        foreach (var entry in Entries)
        {
            var name = Encoding.UTF8.GetBytes(entry.Name);
            var crc = Crc32(entry.Data);
            var offset = (uint)output.Position;
            writer.Write(0x04034b50u);
            writer.Write(entry.VersionNeeded);
            writer.Write(entry.Flags);
            writer.Write(entry.Method);
            writer.Write(entry.Time);
            writer.Write(entry.Date);
            writer.Write(crc);
            writer.Write((uint)entry.Data.Length);
            writer.Write((uint)entry.Data.Length);
            writer.Write((ushort)name.Length);
            writer.Write((ushort)0);
            writer.Write(name);
            writer.Write(entry.Data);
            central.Add((entry, name, crc, offset));
        }

        var centralStart = (uint)output.Position;
        foreach (var (entry, name, crc, offset) in central)
        {
            writer.Write(0x02014b50u);
            writer.Write(entry.VersionMadeBy);
            writer.Write(entry.VersionNeeded);
            writer.Write(entry.Flags);
            writer.Write(entry.Method);
            writer.Write(entry.Time);
            writer.Write(entry.Date);
            writer.Write(crc);
            writer.Write((uint)entry.Data.Length);
            writer.Write((uint)entry.Data.Length);
            writer.Write((ushort)name.Length);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write(entry.ExternalAttributes);
            writer.Write(offset);
            writer.Write(name);
        }

        var centralSize = (uint)output.Position - centralStart;
        writer.Write(0x06054b50u);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)central.Count);
        writer.Write((ushort)central.Count);
        writer.Write(centralSize);
        writer.Write(centralStart);
        writer.Write((ushort)0);
        writer.Flush();
        return output.ToArray();
    }

    /// <summary>A one-entry stored ZIP (a nested archive for the refusal tests).</summary>
    public static byte[] OneEntry(string name, byte[] data)
    {
        var zip = new C13StoredZip();
        zip.Entries.Add(new Entry(name, data, 20, 20, 1 << 11, 0, 0, 0x21, 0));
        return zip.Write();
    }

    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }

    public static uint Crc32(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFu;
    }
}
