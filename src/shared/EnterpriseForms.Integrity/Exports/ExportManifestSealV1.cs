using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EnterpriseForms.Integrity.Exports;

/// <summary>
/// Phase C12 (WP-0 §3.8.1, OD-C12-4 C): the statement the Authority signs (ES256) for one published export. Every property is
/// checked by the Authority before it signs; a recipient verifies the signature over the canonical bytes only and then compares
/// the statement with <c>manifest.json</c> (or the CSV) it received.
/// </summary>
/// <param name="ContentSha256">CSV only: SHA-256 (lower-case hex) of the delivered CSV bytes; null for <c>JsonArchive</c>.</param>
public sealed record ExportManifestStatementV1(
    Guid OrganizationId,
    Guid ExportJobId,
    Guid ExportAuthorizationId,
    Guid RequestedByUserId,
    string RecordSetDigest,
    string ManifestSha256,
    string? ContentSha256,
    string ArtifactPartsDigest,
    string Intent,
    string Format,
    DateTimeOffset PublishedOn,
    string SigningKeyName,
    int SigningKeyVersion);

/// <summary>One committed artifact part as the parts digest binds it.</summary>
public readonly record struct ExportArtifactPartV1(int PartSequence, Guid PartAttemptId, string CiphertextSha256);

/// <summary>One record line of the record-set digest.</summary>
public readonly record struct ExportRecordLineV1(Guid FormRecordId, Guid FormDefinitionId, Guid CommittedOperationId);

/// <summary>
/// Phase C12: canonical encoding of <see cref="ExportManifestStatementV1"/> and the two digests it carries.
/// <list type="bullet">
/// <item>Statement: UTF-8 JSON, one object, the properties in the fixed order <c>domain, organizationId, exportJobId,
/// exportAuthorizationId, requestedByUserId, recordSetDigest, manifestSha256, contentSha256, artifactPartsDigest, intent, format,
/// publishedOn, signingKeyName, signingKeyVersion</c>; no insignificant whitespace; UUIDs canonical lower-case (<c>D</c>); digests
/// lower-case hex of 32 bytes; <c>publishedOn</c> UTC with millisecond precision (<c>yyyy-MM-ddTHH:mm:ss.fffZ</c>);
/// <c>contentSha256</c> is <c>null</c> unless the format is <c>Csv</c>.</item>
/// <item><see cref="Parse"/> is strict: duplicate or unknown properties, a missing property, another type, another order, extra
/// whitespace or any non-canonical value are refused (the parsed statement must re-serialize to exactly the given bytes).</item>
/// <item>Record-set digest: SHA-256 over the lines <c>formRecordId:formDefinitionId:committedOperationId</c> (lower-case UUIDs),
/// sorted ordinally and joined with <c>\n</c> (no trailing newline).</item>
/// <item>Parts digest: SHA-256 over the lines <c>partSequence:partAttemptId:ciphertextSha256</c> in ascending sequence order, joined
/// with <c>\n</c>; sequences are contiguous from 1.</item>
/// </list>
/// The domain differs from the search entry seal (<c>DynamicForms/SearchEntrySeal/v1</c>), and the Authority signs these statements
/// with a separate key purpose, so neither kind of signature can stand for the other.
/// </summary>
public static partial class ExportManifestSealV1
{
    public const string Domain = "EnterpriseForms/ExportManifestSeal/v1";

    public const string Algorithm = "ES256";

    public const string TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";

    public const int MaximumStatementBytes = 4096;

    private static readonly string[] PropertyOrder =
    [
        "domain", "organizationId", "exportJobId", "exportAuthorizationId", "requestedByUserId", "recordSetDigest", "manifestSha256",
        "contentSha256", "artifactPartsDigest", "intent", "format", "publishedOn", "signingKeyName", "signingKeyVersion",
    ];

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex DigestHex();

    [GeneratedRegex("^[A-Za-z0-9._-]{1,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyNamePattern();

    [GeneratedRegex("^[A-Za-z]{1,40}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    public static bool IsDigestHex(string? value) => value is not null && DigestHex().IsMatch(value);

    /// <summary>The canonical statement bytes. Throws <see cref="IntegrityFormatException"/> for a value that cannot be canonical.</summary>
    public static byte[] Serialize(ExportManifestStatementV1 statement)
    {
        ArgumentNullException.ThrowIfNull(statement);
        Validate(statement);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false, SkipValidation = false }))
        {
            writer.WriteStartObject();
            writer.WriteString("domain", Domain);
            writer.WriteString("organizationId", statement.OrganizationId.ToString("D"));
            writer.WriteString("exportJobId", statement.ExportJobId.ToString("D"));
            writer.WriteString("exportAuthorizationId", statement.ExportAuthorizationId.ToString("D"));
            writer.WriteString("requestedByUserId", statement.RequestedByUserId.ToString("D"));
            writer.WriteString("recordSetDigest", statement.RecordSetDigest);
            writer.WriteString("manifestSha256", statement.ManifestSha256);
            if (statement.ContentSha256 is null)
            {
                writer.WriteNull("contentSha256");
            }
            else
            {
                writer.WriteString("contentSha256", statement.ContentSha256);
            }

            writer.WriteString("artifactPartsDigest", statement.ArtifactPartsDigest);
            writer.WriteString("intent", statement.Intent);
            writer.WriteString("format", statement.Format);
            writer.WriteString("publishedOn", statement.PublishedOn.ToUniversalTime().ToString(TimestampFormat, CultureInfo.InvariantCulture));
            writer.WriteString("signingKeyName", statement.SigningKeyName);
            writer.WriteNumber("signingKeyVersion", statement.SigningKeyVersion);
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    /// <summary>Strict parse of canonical statement bytes (see the type remarks). Any deviation throws <see cref="IntegrityFormatException"/>.</summary>
    public static ExportManifestStatementV1 Parse(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length is 0 or > MaximumStatementBytes)
        {
            throw Invalid("the statement is empty or too large");
        }

        var values = new Dictionary<string, (JsonTokenType Type, string? Text, int? Number)>(StringComparer.Ordinal);
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false, MaxDepth = 2 });
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                throw Invalid("the statement is not a JSON object");
            }

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    throw Invalid("unexpected token");
                }

                var name = reader.GetString()!;
                if (Array.IndexOf(PropertyOrder, name) < 0)
                {
                    throw Invalid("unknown property");
                }

                if (values.ContainsKey(name))
                {
                    throw Invalid("duplicate property");
                }

                if (!reader.Read())
                {
                    throw Invalid("truncated statement");
                }

                values[name] = reader.TokenType switch
                {
                    JsonTokenType.String => (JsonTokenType.String, reader.GetString(), null),
                    JsonTokenType.Null => (JsonTokenType.Null, null, null),
                    JsonTokenType.Number when reader.TryGetInt32(out var number) => (JsonTokenType.Number, null, number),
                    _ => throw Invalid("unsupported property value"),
                };
            }

            if (reader.TokenType != JsonTokenType.EndObject || reader.Read())
            {
                throw Invalid("trailing content after the statement");
            }
        }
        catch (JsonException ex)
        {
            throw Invalid("malformed JSON: " + ex.Message);
        }

        if (values.Count != PropertyOrder.Length)
        {
            throw Invalid("missing property");
        }

        string Text(string name) => values[name] is { Type: JsonTokenType.String, Text: { } text } ? text : throw Invalid(name + " must be a string");
        Guid Id(string name) => Guid.TryParseExact(Text(name), "D", out var id) ? id : throw Invalid(name + " must be a canonical UUID");
        if (!string.Equals(Text("domain"), Domain, StringComparison.Ordinal))
        {
            throw Invalid("the statement domain is not " + Domain);
        }

        if (!DateTimeOffset.TryParseExact(Text("publishedOn"), TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var publishedOn))
        {
            throw Invalid("publishedOn must be a UTC millisecond timestamp");
        }

        var content = values["contentSha256"] switch
        {
            { Type: JsonTokenType.Null } => null,
            { Type: JsonTokenType.String, Text: { } hex } => hex,
            _ => throw Invalid("contentSha256 must be a string or null"),
        };
        var keyVersion = values["signingKeyVersion"] is { Type: JsonTokenType.Number, Number: { } version } ? version : throw Invalid("signingKeyVersion must be an integer");
        var statement = new ExportManifestStatementV1(Id("organizationId"), Id("exportJobId"), Id("exportAuthorizationId"), Id("requestedByUserId"), Text("recordSetDigest"),
            Text("manifestSha256"), content, Text("artifactPartsDigest"), Text("intent"), Text("format"), publishedOn, Text("signingKeyName"), keyVersion);
        if (!Serialize(statement).AsSpan().SequenceEqual(utf8))
        {
            throw Invalid("the statement bytes are not canonical");
        }

        return statement;
    }

    /// <summary>SHA-256 (lower-case hex) over the sorted record lines (§3.8.1); a recipient recomputes it from <c>manifest.json</c>.</summary>
    public static string RecordSetDigest(IEnumerable<ExportRecordLineV1> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var lines = records.Select(r => string.Create(CultureInfo.InvariantCulture, $"{r.FormRecordId:D}:{r.FormDefinitionId:D}:{r.CommittedOperationId:D}")).ToList();
        if (lines.Distinct(StringComparer.Ordinal).Count() != lines.Count || lines.Select(l => l[..36]).Distinct(StringComparer.Ordinal).Count() != lines.Count)
        {
            throw Invalid("a record appears more than once in the record set");
        }

        lines.Sort(StringComparer.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
    }

    /// <summary>SHA-256 (lower-case hex) over the committed parts in sequence order; sequences must be contiguous from 1.</summary>
    public static string PartsDigest(IEnumerable<ExportArtifactPartV1> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var ordered = parts.OrderBy(p => p.PartSequence).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].PartSequence != i + 1 || ordered[i].PartAttemptId == Guid.Empty || !IsDigestHex(ordered[i].CiphertextSha256))
            {
                throw Invalid("parts must have contiguous sequences from 1, an attempt id and a lower-case SHA-256 ciphertext digest");
            }
        }

        if (ordered.Count == 0)
        {
            throw Invalid("an export has at least one part");
        }

        var lines = ordered.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.PartSequence}:{p.PartAttemptId:D}:{p.CiphertextSha256}"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
    }

    private static void Validate(ExportManifestStatementV1 s)
    {
        if (s.OrganizationId == Guid.Empty || s.ExportJobId == Guid.Empty || s.ExportAuthorizationId == Guid.Empty || s.RequestedByUserId == Guid.Empty)
        {
            throw Invalid("statement identifiers must not be empty");
        }

        if (!IsDigestHex(s.RecordSetDigest) || !IsDigestHex(s.ManifestSha256) || !IsDigestHex(s.ArtifactPartsDigest) || (s.ContentSha256 is not null && !IsDigestHex(s.ContentSha256)))
        {
            throw Invalid("statement digests must be lower-case SHA-256 hex");
        }

        if (!CodePattern().IsMatch(s.Intent) || !CodePattern().IsMatch(s.Format) || !KeyNamePattern().IsMatch(s.SigningKeyName) || s.SigningKeyVersion < 1)
        {
            throw Invalid("intent, format, key name or key version is not canonical");
        }

        if ((s.ContentSha256 is null) == string.Equals(s.Format, "Csv", StringComparison.Ordinal))
        {
            throw Invalid("contentSha256 is required for Csv and absent otherwise");
        }

        if (s.PublishedOn.Offset != TimeSpan.Zero || s.PublishedOn.Ticks % TimeSpan.TicksPerMillisecond != 0)
        {
            throw Invalid("publishedOn must be UTC with millisecond precision");
        }
    }

    private static IntegrityFormatException Invalid(string message) => new(IntegrityFormatErrorCode.TypeMismatch, "export manifest statement: " + message);
}
