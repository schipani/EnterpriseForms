using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using EnterpriseForms.Domain.Features.Imports;

namespace EnterpriseForms.Application.Features.Imports.Planning;

/// <summary>
/// Phase C13 WP2/WP3 (WP-0 §3.3–§3.6, §3.8, §15 B1, M1, M3, m5): every digest and deterministic key of an import, each under its own label.
/// <list type="bullet">
/// <item>Parts digest: SHA-256 over <c>DynamicForms/ImportParts/v1</c>, the part count and one line <c>sequence:attempt:ciphertextSha256</c>
/// per committed source part in sequence order.</item>
/// <item>Item candidate digest: HMAC-SHA-256(K_item, RFC 8785 canonical mapped candidate), K_item = HKDF-SHA-256(seed, info
/// <c>DynamicForms/ImportItemDigest/v1</c>).</item>
/// <item>Item idempotency key: HMAC-SHA-256(seed, <c>DynamicForms/ImportItem/v1</c> ‖ job ‖ row ‖ item path); the record id is
/// <c>DeterministicId(key)</c>.</item>
/// <item>Document keys: HMAC-SHA-256(K_doc, job ‖ item path ‖ attachment ordinal ‖ version), K_doc = HKDF(seed, <c>DynamicForms/ImportDocument/v1</c>).</item>
/// <item>Mapping exclusion MACs: HMAC-SHA-256(K_map, key), K_map = HKDF(seed, <c>DynamicForms/ImportMapping/v1</c>) (JSON source keys are never stored).</item>
/// <item>Dry-run digest: SHA-256 over the RFC 8785 canonical <c>DynamicForms/ImportDryRun/v1</c> structure.</item>
/// <item>Batch idempotency key: SHA-256 over the authorization id, the sorted item tuples and the attempt number.</item>
/// </list>
/// The seed is never stored unsealed and never leaves the process; derived keys are zeroed after use.
/// </summary>
public static class ImportDigests
{
    public const string PartsDomain = "DynamicForms/ImportParts/v1";
    public const string ItemDigestLabel = "DynamicForms/ImportItemDigest/v1";
    public const string ItemKeyLabel = "DynamicForms/ImportItem/v1";
    public const string DocumentLabel = "DynamicForms/ImportDocument/v1";
    public const string MappingLabel = "DynamicForms/ImportMapping/v1";
    public const string DryRunDomain = "DynamicForms/ImportDryRun/v1";
    public const string BatchDomain = "DynamicForms/ImportBatch/v1";
    public const string SourceDigestDomain = "DynamicForms/ImportSource/v1";
    public const string RecordKeyDomain = "DynamicForms/ImportRecordKey/v1";

    public static string PartsDigest(IEnumerable<ImportJobPart> committedSourceParts)
    {
        ArgumentNullException.ThrowIfNull(committedSourceParts);
        var parts = committedSourceParts.OrderBy(p => p.PartSequenceNumber).ToList();
        var builder = new StringBuilder(PartsDomain).Append('\n').Append(parts.Count.ToString(CultureInfo.InvariantCulture));
        for (var i = 0; i < parts.Count; i++)
        {
            if (parts[i].PartSequenceNumber != i + 1 || parts[i].CiphertextSha256Hex is not { Length: 64 } cipher)
            {
                throw new InvalidOperationException("source parts are not contiguous from 1 or lack a ciphertext digest");
            }

            builder.Append('\n').Append(string.Create(CultureInfo.InvariantCulture, $"{parts[i].PartSequenceNumber}:{parts[i].PartAttemptId:D}:{cipher}"));
        }

        return Sha256Hex(builder.ToString());
    }

    public static string ItemCandidateDigest(byte[] seed, JsonNode canonicalCandidate)
    {
        var key = Derive(seed, ItemDigestLabel);
        try
        {
            return Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(ImportCanonicalJson.Serialize(canonicalCandidate))));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static string ItemIdempotencyKey(byte[] seed, Guid importJobId, int rowNumber, string itemPath)
    {
        ArgumentNullException.ThrowIfNull(seed);
        var message = Message(ItemKeyLabel, importJobId, itemPath, rowNumber);
        return "import-item:" + Base64Url(HMACSHA256.HashData(seed, message));
    }

    /// <summary>
    /// The deterministic Begin and Commit key of one document version (§3.8, review 2 M3). <paramref name="attempt"/> 0 is the design's key;
    /// a later attempt (after the previous attempt's upload session expired, AI review M7) appends the attempt number, so it never equals an
    /// earlier attempt's key (the two high bytes of a small attempt number are 0, where the shorter message holds the item path length, which
    /// is never 0).
    /// </summary>
    public static string DocumentKey(byte[] seed, Guid importJobId, string itemPath, int attachmentOrdinal, int versionNumber, int attempt = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(attempt);
        var key = Derive(seed, DocumentLabel);
        try
        {
            var message = attempt == 0
                ? Message(DocumentLabel, importJobId, itemPath, attachmentOrdinal, versionNumber)
                : Message(DocumentLabel, importJobId, itemPath, attachmentOrdinal, versionNumber, attempt);
            return "import-doc:" + Base64Url(HMACSHA256.HashData(key, message));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static string MappingKeyMac(byte[] seed, string sourceKey)
    {
        var key = Derive(seed, MappingLabel);
        try
        {
            return Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(sourceKey.Normalize(NormalizationForm.FormC))));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static string DryRunDigest(JsonNode structure) => Sha256Hex(ImportCanonicalJson.Serialize(structure));

    public static string BatchIdempotencyKey(Guid importAuthorizationId, IEnumerable<string> itemTuples, int attemptNumber)
    {
        var builder = new StringBuilder(BatchDomain).Append('\n').Append(importAuthorizationId.ToString("D")).Append('\n').Append(attemptNumber.ToString(CultureInfo.InvariantCulture));
        foreach (var tuple in itemTuples.Order(StringComparer.Ordinal))
        {
            builder.Append('\n').Append(tuple);
        }

        return "import-batch:" + Sha256Hex(builder.ToString());
    }

    /// <summary>The organization-keyed re-upload digest of a whole source (import-duplicate-mac key version; review 2 M5).</summary>
    public static IncrementalHash SourceDigest(byte[] macKey)
    {
        var hash = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, macKey);
        hash.AppendData(Encoding.UTF8.GetBytes(SourceDigestDomain + "\n"));
        return hash;
    }

    /// <summary>The organization-keyed MAC of a source record key, bound to the target form (§3.9 ledger).</summary>
    public static string RecordKeyMac(byte[] macKey, Guid targetFormDefinitionId, string sourceRecordKey) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(macKey, Encoding.UTF8.GetBytes(RecordKeyDomain + "\n" + targetFormDefinitionId.ToString("D") + "\n" + sourceRecordKey.Normalize(NormalizationForm.FormC))));

    public static string Sha256Hex(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static string Sha256Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static byte[] Derive(byte[] seed, string label)
    {
        ArgumentNullException.ThrowIfNull(seed);
        if (seed.Length != 32)
        {
            throw new InvalidOperationException("the import job seed is 32 bytes");
        }

        return HKDF.DeriveKey(HashAlgorithmName.SHA256, seed, 32, salt: null, info: Encoding.UTF8.GetBytes(label));
    }

    private static byte[] Message(string label, Guid importJobId, string itemPath, params int[] numbers)
    {
        var labelBytes = Encoding.UTF8.GetBytes(label);
        var pathBytes = Encoding.UTF8.GetBytes(itemPath);
        var buffer = new byte[labelBytes.Length + 1 + 16 + (4 * numbers.Length) + 2 + pathBytes.Length];
        var offset = 0;
        labelBytes.CopyTo(buffer, offset);
        offset += labelBytes.Length;
        buffer[offset++] = 0;
        importJobId.TryWriteBytes(buffer.AsSpan(offset, 16), bigEndian: true, out _);
        offset += 16;
        foreach (var number in numbers)
        {
            BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(offset, 4), number);
            offset += 4;
        }

        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(offset, 2), (ushort)pathBytes.Length);
        offset += 2;
        pathBytes.CopyTo(buffer, offset);
        return buffer;
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// The RFC 8785 (JCS) serialization of the import digest structures: objects with members sorted by UTF-16 code units, no insignificant
/// whitespace, strings escaped as ECMAScript JSON.stringify does, integers only (no floating point: decimals are carried as invariant strings).
/// </summary>
public static class ImportCanonicalJson
{
    public static string Serialize(JsonNode? node)
    {
        var builder = new StringBuilder();
        Write(builder, node);
        return builder.ToString();
    }

    private static void Write(StringBuilder builder, JsonNode? node)
    {
        switch (node)
        {
            case null:
                builder.Append("null");
                break;
            case JsonObject obj:
                builder.Append('{');
                var first = true;
                foreach (var (name, value) in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (!first)
                    {
                        builder.Append(',');
                    }

                    first = false;
                    WriteString(builder, name);
                    builder.Append(':');
                    Write(builder, value);
                }

                builder.Append('}');
                break;
            case JsonArray array:
                builder.Append('[');
                for (var i = 0; i < array.Count; i++)
                {
                    if (i > 0)
                    {
                        builder.Append(',');
                    }

                    Write(builder, array[i]);
                }

                builder.Append(']');
                break;
            case JsonValue value:
                if (value.TryGetValue<string>(out var text))
                {
                    WriteString(builder, text);
                }
                else if (value.TryGetValue<bool>(out var flag))
                {
                    builder.Append(flag ? "true" : "false");
                }
                else if (value.TryGetValue<long>(out var integer))
                {
                    builder.Append(integer.ToString(CultureInfo.InvariantCulture));
                }
                else if (value.TryGetValue<int>(out var small))
                {
                    builder.Append(small.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    throw new InvalidOperationException("import canonical JSON carries strings, booleans and integers only");
                }

                break;
        }
    }

    private static void WriteString(StringBuilder builder, string value)
    {
        builder.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (c < 0x20)
                    {
                        builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        builder.Append('"');
    }
}
