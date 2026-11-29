using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;
using EnterpriseForms.Domain.Features.Imports;

namespace EnterpriseForms.Application.Features.Imports.Sources;

/// <summary>
/// Phase C13 WP2 (WP-0 §3.1, §3.11): the strict reader of <c>enterpriseforms.import.records.v1</c>
/// (<c>docs/dynamic-forms/import-records-format.md</c>). The schema is closed. The source (at most
/// <see cref="ImportSourceLimits.MaximumTextSourceBytes"/>) is read into one pooled buffer, validated as UTF-8 and then tokenized once
/// with <see cref="Utf8JsonReader"/>; every token is counted and every container's depth checked before the reader's own depth limit could
/// fire, so a limit breach is always <see cref="ImportSourceErrorCodes.LimitExceeded"/>.
/// <para>Refused as <see cref="ImportSourceErrorCodes.Malformed"/>: unknown properties anywhere, duplicate property names in any object
/// (ordinal after unescaping; value maps keyed by field, group or relationship key also refuse NFC-equal keys), a wrong <c>format</c>, wrong
/// types, lone surrogates (raw or escaped, in strings and names), invalid UTF-8, comments and trailing content.</para>
/// Records are produced in preorder (a parent before its children), numbered from 1. Ownership and permission claims are accepted
/// syntactically, their names reported, their values never kept.
/// </summary>
public static class JsonImportReader
{
    public const string FormatName = "enterpriseforms.import.records.v1";

    public const int MaximumRecordKeyLength = 256;

    private const int MaximumNestingAllowance = 1;

    private static ReadOnlySpan<byte> ByteOrderMark => [0xEF, 0xBB, 0xBF];

    /// <summary>Ownership and permission claims: allowed, never read, reported by name (<c>IMPORT_OWNER_CLAIM_IGNORED</c>).</summary>
    public static IReadOnlySet<string> OwnershipClaimProperties { get; } =
        new HashSet<string>(["owner", "ownerTeam", "team", "shares", "roles", "classification", "organizationId", "createdBy"], StringComparer.Ordinal);

    public static ImportParsedSource Read(Stream utf8, ImportSourceLimits limits)
    {
        ArgumentNullException.ThrowIfNull(utf8);
        ArgumentNullException.ThrowIfNull(limits);
        var (buffer, length) = ReadAll(utf8, limits.MaximumTextSourceBytes);
        try
        {
            var data = buffer.AsSpan(0, length);
            if (data.StartsWith(ByteOrderMark))
            {
                data = data[ByteOrderMark.Length..];
            }

            if (!Utf8.IsValid(data))
            {
                throw Malformed("the JSON source is not valid UTF-8");
            }

            return new Parser(limits).Parse(data);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private static (byte[] Buffer, int Length) ReadAll(Stream stream, long maximum)
    {
        var cap = (int)Math.Min(maximum, Array.MaxLength - 1);
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var length = 0;
        try
        {
            while (true)
            {
                if (length == buffer.Length)
                {
                    if (length > cap)
                    {
                        throw new ImportSourceException(ImportSourceErrorCodes.LimitExceeded, "the JSON source exceeds the maximum source size");
                    }

                    var larger = ArrayPool<byte>.Shared.Rent((int)Math.Min((long)buffer.Length * 2, cap + 1L));
                    buffer.AsSpan(0, length).CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
                    buffer = larger;
                }

                var read = stream.Read(buffer, length, buffer.Length - length);
                if (read == 0)
                {
                    break;
                }

                length += read;
                if (length > cap)
                {
                    throw new ImportSourceException(ImportSourceErrorCodes.LimitExceeded, "the JSON source exceeds the maximum source size");
                }
            }

            return (buffer, length);
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            throw;
        }
    }

    private static ImportSourceException Malformed(string detail, int? rowNumber = null) => new(ImportSourceErrorCodes.Malformed, detail, rowNumber);

    private static ImportSourceException Limit(string detail, int? rowNumber = null) => new(ImportSourceErrorCodes.LimitExceeded, detail, rowNumber);

    private sealed class Parser(ImportSourceLimits limits)
    {
        private readonly List<ImportSourceRecord?> records = [];
        private long tokens;

        public ImportParsedSource Parse(ReadOnlySpan<byte> data)
        {
            var reader = new Utf8JsonReader(data, new JsonReaderOptions
            {
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false,
                AllowMultipleValues = false,
                MaxDepth = limits.MaximumJsonDepth + MaximumNestingAllowance,
            });
            try
            {
                Next(ref reader);
                Expect(ref reader, JsonTokenType.StartObject, "the JSON source is not one object");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                string? format = null;
                var sawRecords = false;
                while (Next(ref reader) != JsonTokenType.EndObject)
                {
                    var name = PropertyName(ref reader, seen, null);
                    Next(ref reader);
                    switch (name)
                    {
                        case "format":
                            Expect(ref reader, JsonTokenType.String, "format must be a string");
                            format = Text(ref reader, null);
                            break;
                        case "records":
                            sawRecords = true;
                            Expect(ref reader, JsonTokenType.StartArray, "records must be an array");
                            while (Next(ref reader) != JsonTokenType.EndArray)
                            {
                                ReadRecord(ref reader, 1, null, null);
                            }

                            break;
                        default:
                            throw Malformed("the source object has an unknown property");
                    }
                }

                if (reader.Read())
                {
                    throw Malformed("the JSON source has trailing content");
                }

                if (!string.Equals(format, FormatName, StringComparison.Ordinal))
                {
                    throw Malformed("format is missing or is not " + FormatName);
                }

                if (!sawRecords)
                {
                    throw Malformed("records is missing");
                }
            }
            catch (JsonException)
            {
                throw Malformed("the JSON source is not well-formed JSON");
            }

            return new ImportParsedSource(ImportSourceFormats.Json, 0, [], records.Select(r => r!).ToList(), null);
        }

        private void ReadRecord(ref Utf8JsonReader reader, int treeDepth, int? parentRow, string? parentRelationship)
        {
            if (records.Count >= limits.MaximumItems)
            {
                throw Limit("the JSON source exceeds the maximum number of records", records.Count + 1);
            }

            var rowNumber = records.Count + 1;
            if (treeDepth > limits.MaximumTreeDepth)
            {
                throw Limit("a record is nested deeper than the maximum tree depth", rowNumber);
            }

            Expect(ref reader, JsonTokenType.StartObject, "a record must be an object", rowNumber);
            records.Add(null); // reserves the preorder position; filled when the record object ends
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? recordKey = null;
            var values = new List<ImportSourceValue>();
            var groups = new List<ImportSourceGroupEntry>();
            var claims = new SortedSet<string>(StringComparer.Ordinal);
            var valueCount = 0;
            while (Next(ref reader) != JsonTokenType.EndObject)
            {
                var name = PropertyName(ref reader, seen, rowNumber);
                Next(ref reader);
                switch (name)
                {
                    case "recordKey":
                        Expect(ref reader, JsonTokenType.String, "recordKey must be a string", rowNumber);
                        recordKey = Text(ref reader, rowNumber).Normalize(NormalizationForm.FormC);
                        if (recordKey.Length is 0 or > MaximumRecordKeyLength)
                        {
                            throw Malformed("recordKey must have 1 to 256 characters", rowNumber);
                        }

                        break;
                    case "values":
                        valueCount += ReadValueMap(ref reader, values, rowNumber, valueCount);
                        break;
                    case "groups":
                        valueCount += ReadGroups(ref reader, groups, rowNumber, valueCount);
                        break;
                    case "children":
                        ReadChildren(ref reader, treeDepth, rowNumber);
                        break;
                    default:
                        if (!OwnershipClaimProperties.Contains(name))
                        {
                            throw Malformed("a record has an unknown property", rowNumber);
                        }

                        claims.Add(name);
                        SkipValue(ref reader, rowNumber);
                        break;
                }
            }

            records[rowNumber - 1] = new ImportSourceRecord(rowNumber, recordKey, null, parentRow, parentRelationship, values, groups, [], claims.ToList(), false);
        }

        private void ReadChildren(ref Utf8JsonReader reader, int treeDepth, int rowNumber)
        {
            Expect(ref reader, JsonTokenType.StartObject, "children must be an object", rowNumber);
            var keys = new KeySet();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (Next(ref reader) != JsonTokenType.EndObject)
            {
                var relationship = keys.Add(PropertyName(ref reader, seen, rowNumber), rowNumber);
                Next(ref reader);
                Expect(ref reader, JsonTokenType.StartArray, "a child list must be an array", rowNumber);
                while (Next(ref reader) != JsonTokenType.EndArray)
                {
                    ReadRecord(ref reader, treeDepth + 1, rowNumber, relationship);
                }
            }
        }

        private int ReadGroups(ref Utf8JsonReader reader, List<ImportSourceGroupEntry> groups, int rowNumber, int valueCount)
        {
            Expect(ref reader, JsonTokenType.StartObject, "groups must be an object", rowNumber);
            var keys = new KeySet();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var added = 0;
            while (Next(ref reader) != JsonTokenType.EndObject)
            {
                var groupKey = keys.Add(PropertyName(ref reader, seen, rowNumber), rowNumber);
                Next(ref reader);
                Expect(ref reader, JsonTokenType.StartArray, "a group must be an array of entries", rowNumber);
                var occurrence = 0;
                while (Next(ref reader) != JsonTokenType.EndArray)
                {
                    occurrence++;
                    var entryValues = new List<ImportSourceValue>();
                    added += ReadValueMap(ref reader, entryValues, rowNumber, valueCount + added);
                    groups.Add(new ImportSourceGroupEntry(groupKey, occurrence.ToString(System.Globalization.CultureInfo.InvariantCulture), entryValues));
                }
            }

            return added;
        }

        /// <summary>Reads <c>{ "&lt;fieldKey&gt;": value, ... }</c> into <paramref name="values"/>; returns the number of values read.</summary>
        private int ReadValueMap(ref Utf8JsonReader reader, List<ImportSourceValue> values, int rowNumber, int valueCount)
        {
            Expect(ref reader, JsonTokenType.StartObject, "a value map must be an object", rowNumber);
            var keys = new KeySet();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var added = 0;
            while (Next(ref reader) != JsonTokenType.EndObject)
            {
                var fieldKey = keys.Add(PropertyName(ref reader, seen, rowNumber), rowNumber);
                if (valueCount + added + 1 > limits.MaximumFieldsPerRow)
                {
                    throw Limit("a record exceeds the maximum number of values", rowNumber);
                }

                Next(ref reader);
                values.Add(ReadValue(ref reader, fieldKey, rowNumber));
                added++;
            }

            return added;
        }

        private ImportSourceValue ReadValue(ref Utf8JsonReader reader, string fieldKey, int rowNumber)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.String:
                    return new ImportSourceValue(fieldKey, ImportSourceValueKind.Text, Text(ref reader, rowNumber).Normalize(NormalizationForm.FormC));
                case JsonTokenType.Number:
                    // The exact token text (numbers carry no escapes); never re-formatted.
                    return new ImportSourceValue(fieldKey, ImportSourceValueKind.Number, Encoding.UTF8.GetString(reader.ValueSpan));
                case JsonTokenType.True:
                    return new ImportSourceValue(fieldKey, ImportSourceValueKind.Boolean, "true");
                case JsonTokenType.False:
                    return new ImportSourceValue(fieldKey, ImportSourceValueKind.Boolean, "false");
                case JsonTokenType.Null:
                    return new ImportSourceValue(fieldKey, ImportSourceValueKind.Null, null);
                case JsonTokenType.StartArray:
                    var items = new List<string>();
                    while (Next(ref reader) != JsonTokenType.EndArray)
                    {
                        Expect(ref reader, JsonTokenType.String, "a list value may contain only strings", rowNumber);
                        items.Add(Text(ref reader, rowNumber).Normalize(NormalizationForm.FormC));
                    }

                    return new ImportSourceValue(fieldKey, ImportSourceValueKind.List, null, items);
                default:
                    throw Malformed("a value must be a string, number, boolean, null or an array of strings", rowNumber);
            }
        }

        /// <summary>Consumes an ignored value (an ownership claim), still checking names, strings, depth and the token budget.</summary>
        private void SkipValue(ref Utf8JsonReader reader, int rowNumber)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    while (Next(ref reader) != JsonTokenType.EndObject)
                    {
                        _ = PropertyName(ref reader, seen, rowNumber);
                        Next(ref reader);
                        SkipValue(ref reader, rowNumber);
                    }

                    break;
                case JsonTokenType.StartArray:
                    while (Next(ref reader) != JsonTokenType.EndArray)
                    {
                        SkipValue(ref reader, rowNumber);
                    }

                    break;
                case JsonTokenType.String:
                    _ = Text(ref reader, rowNumber);
                    break;
                case JsonTokenType.Number or JsonTokenType.True or JsonTokenType.False or JsonTokenType.Null:
                    break;
                default:
                    throw Malformed("unexpected JSON token", rowNumber);
            }
        }

        private JsonTokenType Next(ref Utf8JsonReader reader)
        {
            if (!reader.Read())
            {
                throw Malformed("the JSON source is truncated");
            }

            if (++tokens > limits.MaximumJsonTokens)
            {
                throw Limit("the JSON source exceeds the maximum number of tokens");
            }

            if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray && reader.CurrentDepth + 1 > limits.MaximumJsonDepth)
            {
                throw Limit("the JSON source is nested deeper than the maximum depth");
            }

            return reader.TokenType;
        }

        private static void Expect(ref Utf8JsonReader reader, JsonTokenType type, string detail, int? rowNumber = null)
        {
            if (reader.TokenType != type)
            {
                throw Malformed(detail, rowNumber);
            }
        }

        private static string PropertyName(ref Utf8JsonReader reader, HashSet<string> seen, int? rowNumber)
        {
            Expect(ref reader, JsonTokenType.PropertyName, "a property name was expected", rowNumber);
            var name = Text(ref reader, rowNumber);
            if (!seen.Add(name))
            {
                throw Malformed("an object has a duplicate property name", rowNumber);
            }

            return name;
        }

        /// <summary>The unescaped string or property name; an escaped lone surrogate is refused.</summary>
        private static string Text(ref Utf8JsonReader reader, int? rowNumber)
        {
            string text;
            try
            {
                text = reader.GetString()!;
            }
            catch (InvalidOperationException)
            {
                throw Malformed("a string contains a lone surrogate or invalid escape", rowNumber);
            }

            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    i++;
                }
                else if (char.IsSurrogate(text[i]))
                {
                    throw Malformed("a string contains a lone surrogate", rowNumber);
                }
            }

            return text;
        }
    }

    /// <summary>Keys of a value, group or children map: NFC-normalized, and two keys equal after NFC are a duplicate.</summary>
    private sealed class KeySet
    {
        private readonly HashSet<string> keys = new(StringComparer.Ordinal);

        public string Add(string key, int rowNumber)
        {
            var normalized = key.Normalize(NormalizationForm.FormC);
            return keys.Add(normalized) ? normalized : throw Malformed("an object has a duplicate key", rowNumber);
        }
    }
}
