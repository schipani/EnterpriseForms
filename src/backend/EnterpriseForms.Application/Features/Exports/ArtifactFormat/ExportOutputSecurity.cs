using System.Globalization;
using System.Text;

namespace EnterpriseForms.Application.Features.Exports.ArtifactFormat;

/// <summary>
/// WP-0 §3.11: archive entry names are built from ids; a document's original file name is sanitized (no separators, <c>..</c>, control
/// characters or reserved device names; at most 120 characters), so no entry can escape the archive root (zip-slip safe). Original names
/// appear only inside the encrypted artifact and the user's own download.
/// </summary>
public static class ExportEntryNames
{
    public const int MaximumFileNameLength = 120;

    public const string Manifest = "manifest.json";

    public const string ManifestSignature = "manifest.signature.json";

    public const string CsvEntry = "export.csv";

    /// <summary>Prefix of the internal step indexes (never delivered, never listed in the manifest).</summary>
    public const string IndexPrefix = "_index/";

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CLOCK$", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    public static string Record(Guid formRecordId) => "records/" + formRecordId.ToString("D") + ".json";

    public static string Layout(Guid formVersionId) => "layouts/" + formVersionId.ToString("D") + ".json";

    /// <summary>Phase C17 (format §3): governance archive entries.</summary>
    public const string DefinitionFormPrefix = "definitions/forms/";

    public static string DefinitionForm(Guid formDefinitionId) => DefinitionFormPrefix + formDefinitionId.ToString("D") + ".json";

    public static string DefinitionVersion(Guid formVersionId) => "definitions/versions/" + formVersionId.ToString("D") + ".json";

    public const string Principals = "identities/principals.json";

    public static string History(Guid formRecordId, long contentRevision) => "history/" + formRecordId.ToString("D") + "/" + contentRevision.ToString(CultureInfo.InvariantCulture) + ".json";

    public static string Index(int partSequence) => IndexPrefix + partSequence.ToString(CultureInfo.InvariantCulture) + ".json";

    public static string Document(Guid fileAttachmentId, int versionNumber, string originalFileName) =>
        "documents/" + fileAttachmentId.ToString("D") + "/" + versionNumber.ToString(CultureInfo.InvariantCulture) + "/" + SanitizeFileName(originalFileName);

    /// <summary>A single safe path segment derived from an untrusted file name (never empty, never <c>.</c> or <c>..</c>).</summary>
    public static string SanitizeFileName(string? original)
    {
        var builder = new StringBuilder();
        foreach (var rune in (original ?? string.Empty).Normalize(NormalizationForm.FormC).EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            var unsafeRune = Rune.IsControl(rune) || category is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                             or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
                             || rune.Value is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' or 0x2215 or 0x2044 or 0xFF0F or 0xFF3C or 0x29F8 or 0x29F9;
            builder.Append(unsafeRune ? "_" : rune.ToString());
        }

        var name = builder.ToString().Trim().TrimEnd('.', ' ');
        while (name.Contains("..", StringComparison.Ordinal))
        {
            name = name.Replace("..", ".", StringComparison.Ordinal);
        }

        name = name.TrimStart('.');
        if (name.Length > MaximumFileNameLength)
        {
            var extension = System.IO.Path.GetExtension(name);
            extension = extension.Length is > 0 and <= 16 ? extension : string.Empty;
            var stem = name[..(MaximumFileNameLength - extension.Length)];
            if (stem.Length > 0 && char.IsHighSurrogate(stem[^1]))
            {
                stem = stem[..^1];
            }

            name = stem.TrimEnd('.', ' ') + extension;
        }

        if (name.Length == 0)
        {
            return "file";
        }

        return ReservedDeviceNames.Contains(name.Split('.')[0].Trim()) ? "file_" + name : name;
    }

    /// <summary>True for a name a reader must refuse: empty, absolute, with a backslash, a control character, or an empty, <c>.</c> or <c>..</c> segment.</summary>
    public static bool IsUnsafeEntryName(string? name) =>
        string.IsNullOrEmpty(name) || name.Length > 300 || name.StartsWith('/') || name.Contains('\\', StringComparison.Ordinal) || name.Contains(':', StringComparison.Ordinal)
        || name.Any(char.IsControl) || name.Split('/').Any(segment => segment is "" or "." or "..");
}

/// <summary>
/// WP-0 §3.11 CSV (RFC 4180, the lossy convenience): every field quoted (a quote doubled), UTF-8 with a BOM, CRLF line endings. Formula
/// neutralization: a <b>string</b> cell (text, option label) starting with <c>=</c>, <c>+</c>, <c>-</c>, <c>@</c>, tab, CR or LF, or the
/// full-width forms of the first four, is prefixed with <c>'</c>. Typed numbers and dates we serialize are never prefixed.
/// </summary>
public static class ExportCsv
{
    public static ReadOnlySpan<byte> ByteOrderMark => [0xEF, 0xBB, 0xBF];

    public const string LineEnding = "\r\n";

    private static readonly HashSet<char> FormulaPrefixes = ['=', '+', '-', '@', '\t', '\r', '\n', '＝', '＋', '－', '＠'];

    /// <summary>True when a string cell must be prefixed with an apostrophe.</summary>
    public static bool NeedsNeutralization(string value) => value.Length > 0 && FormulaPrefixes.Contains(value[0]);

    /// <summary>A string-typed cell (text or option label), neutralized.</summary>
    public static string StringCell(string? value)
    {
        var text = value ?? string.Empty;
        return Quote(NeedsNeutralization(text) ? "'" + text : text);
    }

    /// <summary>A typed cell we serialized ourselves (number, date, date-time, boolean, id): never prefixed.</summary>
    public static string TypedCell(string? value) => Quote(value ?? string.Empty);

    public static string Row(IEnumerable<string> quotedCells) => string.Join(',', quotedCells) + LineEnding;

    private static string Quote(string value) => "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
