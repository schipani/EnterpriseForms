using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;

/// <summary>The typed value kinds of <c>reference-catalog/v1</c> (tags as in row-integrity v1).</summary>
#pragma warning disable CA1720 // the names are the format's type tags (row-integrity v1)
public enum ReferenceCatalogValueKind : byte
{
    Null = 0x00,
    Boolean = 0x01,
    Int32 = 0x02,
    Int64 = 0x03,
    Uuid = 0x07,
    Text = 0x08,
}
#pragma warning restore CA1720

/// <summary>One typed column value.</summary>
public readonly record struct ReferenceCatalogValue(ReferenceCatalogValueKind Kind, object? Value)
{
    public static ReferenceCatalogValue Of(bool value) => new(ReferenceCatalogValueKind.Boolean, value);

    public static ReferenceCatalogValue Of(int? value) => value is { } v ? new(ReferenceCatalogValueKind.Int32, v) : Null;

    public static ReferenceCatalogValue Of(long value) => new(ReferenceCatalogValueKind.Int64, value);

    public static ReferenceCatalogValue Of(Guid? value) => value is { } v ? new(ReferenceCatalogValueKind.Uuid, v) : Null;

    public static ReferenceCatalogValue Of(string? value) => value is not null ? new(ReferenceCatalogValueKind.Text, value) : Null;

    public static ReferenceCatalogValue Null => new(ReferenceCatalogValueKind.Null, null);
}

/// <summary>One canonical row: its primary key and its designated columns.</summary>
public sealed record ReferenceCatalogCanonicalRow(Guid PrimaryKey, IReadOnlyDictionary<string, ReferenceCatalogValue> Columns);

/// <summary>A canonical-format refusal (non-NFC or invalid text, duplicate key, malformed identifier).</summary>
public sealed class ReferenceCatalogFormatException(string message) : Exception(message);

/// <summary>
/// Phase C14b (WP-0 §3.1, OD-C14b-1 A): <c>reference-catalog/v1</c>, the canonical digest of a global reference table, encoded with the G21
/// rules (row-integrity v1 tags, big-endian, UUID16 network order, explicit NULL, texts refused when not NFC; never normalized on read).
/// Format document: <c>docs/dynamic-forms/reference-catalog-format.md</c>; Python reference: <c>scripts/integrity/reference_catalog_v1.py</c>;
/// cross-language vectors: <c>trust_authority/reference-catalog-v1.test-vectors.json</c>.
/// <code>
/// table_digest = SHA-256( UInt16BE(len) || "EnterpriseForms/ReferenceCatalog/v1" || UInt16BE(len) || table_name || UInt32BE(row_count)
///                         || rows by UUID16(pk) ascending: UUID16(pk) || UInt32BE(column_count)
///                            || columns by name (ordinal): UInt16BE(len) || name || tag || value )
/// </code>
/// </summary>
public static class ReferenceCatalogCanonicalV1
{
    public const string Scheme = "reference-catalog/v1";

    public const string Domain = "EnterpriseForms/ReferenceCatalog/v1";

    public const string CombinedDomain = "EnterpriseForms/ReferenceCatalog/v1/combined";

    /// <summary>The SHA-256 digest of one table's canonical rows.</summary>
    public static byte[] TableDigest(string tableName, IEnumerable<ReferenceCatalogCanonicalRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var ordered = rows.Select(r => (Key: UuidBytes(r.PrimaryKey), Row: r)).OrderBy(r => r.Key, ByteOrder.Instance).ToList();
        using var buffer = new MemoryStream();
        WriteAscii(buffer, Domain);
        WriteAscii(buffer, tableName);
        WriteUInt32(buffer, (uint)ordered.Count);
        byte[]? previous = null;
        foreach (var (key, row) in ordered)
        {
            if (previous is not null && key.AsSpan().SequenceEqual(previous))
            {
                throw new ReferenceCatalogFormatException("duplicate primary key in " + tableName);
            }

            previous = key;
            buffer.Write(key);
            WriteUInt32(buffer, (uint)row.Columns.Count);
            foreach (var column in row.Columns.Keys.Order(StringComparer.Ordinal))
            {
                WriteAscii(buffer, column);
                WriteValue(buffer, row.Columns[column]);
            }
        }

        return SHA256.HashData(buffer.ToArray());
    }

    /// <summary>Lower-case hex form of <see cref="TableDigest"/>.</summary>
    public static string TableDigestHex(string tableName, IEnumerable<ReferenceCatalogCanonicalRow> rows) => Convert.ToHexStringLower(TableDigest(tableName, rows));

    /// <summary>The digest over every table digest (ordinal by table name); a compact catalogue version identifier.</summary>
    public static string CombinedDigestHex(IReadOnlyDictionary<string, string> tableDigestsHex)
    {
        ArgumentNullException.ThrowIfNull(tableDigestsHex);
        using var buffer = new MemoryStream();
        buffer.Write(Encoding.ASCII.GetBytes(CombinedDomain));
        WriteUInt32(buffer, (uint)tableDigestsHex.Count);
        foreach (var table in tableDigestsHex.Keys.Order(StringComparer.Ordinal))
        {
            var digest = Convert.FromHexString(tableDigestsHex[table]);
            if (digest.Length != 32)
            {
                throw new ReferenceCatalogFormatException("digest length");
            }

            WriteAscii(buffer, table);
            buffer.Write(digest);
        }

        return Convert.ToHexStringLower(SHA256.HashData(buffer.ToArray()));
    }

    /// <summary>The tag and bytes of one value.</summary>
    public static byte[] EncodeValue(ReferenceCatalogValue value)
    {
        using var buffer = new MemoryStream();
        WriteValue(buffer, value);
        return buffer.ToArray();
    }

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static void WriteValue(MemoryStream buffer, ReferenceCatalogValue value)
    {
        buffer.WriteByte((byte)value.Kind);
        Span<byte> scratch = stackalloc byte[8];
        switch (value.Kind)
        {
            case ReferenceCatalogValueKind.Null:
                if (value.Value is not null)
                {
                    throw new ReferenceCatalogFormatException("a NULL carries no value");
                }

                break;
            case ReferenceCatalogValueKind.Boolean:
                buffer.WriteByte(value.Value is true ? (byte)1 : value.Value is false ? (byte)0 : throw new ReferenceCatalogFormatException("boolean expected"));
                break;
            case ReferenceCatalogValueKind.Int32:
                BinaryPrimitives.WriteInt32BigEndian(scratch, value.Value is int i ? i : throw new ReferenceCatalogFormatException("int32 expected"));
                buffer.Write(scratch[..4]);
                break;
            case ReferenceCatalogValueKind.Int64:
                BinaryPrimitives.WriteInt64BigEndian(scratch, value.Value is long l ? l : throw new ReferenceCatalogFormatException("int64 expected"));
                buffer.Write(scratch);
                break;
            case ReferenceCatalogValueKind.Uuid:
                buffer.Write(UuidBytes(value.Value is Guid g ? g : throw new ReferenceCatalogFormatException("uuid expected")));
                break;
            case ReferenceCatalogValueKind.Text:
                var text = value.Value as string ?? throw new ReferenceCatalogFormatException("text expected");
                byte[] bytes;
                try
                {
                    if (!text.IsNormalized(NormalizationForm.FormC))
                    {
                        throw new ReferenceCatalogFormatException("text is not NFC");
                    }

                    bytes = StrictUtf8.GetBytes(text);
                }
                catch (Exception e) when (e is ArgumentException or EncoderFallbackException)
                {
                    throw new ReferenceCatalogFormatException("invalid unicode text");
                }

                WriteUInt32(buffer, (uint)bytes.Length);
                buffer.Write(bytes);
                break;
            default:
                throw new ReferenceCatalogFormatException("unknown value kind");
        }
    }

    private static byte[] UuidBytes(Guid value)
    {
        var bytes = new byte[16];
        if (!value.TryWriteBytes(bytes, bigEndian: true, out _))
        {
            throw new ReferenceCatalogFormatException("uuid");
        }

        return bytes;
    }

    private static void WriteAscii(MemoryStream buffer, string identifier)
    {
        if (string.IsNullOrEmpty(identifier) || identifier.Length > ushort.MaxValue || identifier.Any(c => c > 0x7F))
        {
            throw new ReferenceCatalogFormatException("identifier must be non-empty ASCII");
        }

        Span<byte> length = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)identifier.Length);
        buffer.Write(length);
        buffer.Write(Encoding.ASCII.GetBytes(identifier));
    }

    private static void WriteUInt32(MemoryStream buffer, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        buffer.Write(bytes);
    }

    private sealed class ByteOrder : IComparer<byte[]>
    {
        public static readonly ByteOrder Instance = new();

        public int Compare(byte[]? x, byte[]? y) => x.AsSpan().SequenceCompareTo(y);
    }
}
