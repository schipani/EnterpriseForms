using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Application.Features.Imports.Sources;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.FormDefinitions;

namespace EnterpriseForms.Application.Features.Imports.Planning;

/// <summary>
/// Phase C13 WP2 (WP-0 §3.2 "Parsing presets", §3.4 item candidate digest): converts CSV cells into the invariant wire values of the shared
/// record validator under the job's presets (ambiguous values are rejected, never guessed), and computes the typed canonical encoding of a
/// wire value (UTF-8 NFC strings, invariant decimals, ISO dates, UTC instants, option ids) for the item candidate digest. Conversion failures
/// are row issues with a code only; no value is ever echoed.
/// </summary>
public static partial class ImportValueConverter
{
    public const string ValueInvalid = "IMPORT_VALUE_INVALID";
    public const string ValueAmbiguous = "IMPORT_VALUE_AMBIGUOUS";

    public static bool IsKnownZone(string? zone)
    {
        if (string.IsNullOrEmpty(zone) || zone.Length > 64)
        {
            return false;
        }

        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(zone);
            return zone.Contains('/', StringComparison.Ordinal) || zone == "UTC";
        }
        catch (TimeZoneNotFoundException)
        {
            return false;
        }
        catch (InvalidTimeZoneException)
        {
            return false;
        }
    }

    /// <summary>A CSV cell as a wire value of <paramref name="field"/>; null with an issue code when it cannot be converted unambiguously.</summary>
    public static string? FromCsv(FieldDefinition field, IReadOnlyList<FieldOption> options, string cell, ImportParsingPresets presets, out string? issue)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(presets);
        issue = null;
        var text = cell ?? string.Empty;
        switch (field.FieldDataType)
        {
            case FieldDataTypes.String:
                return text.Normalize(NormalizationForm.FormC);
            case FieldDataTypes.Integer:
            case FieldDataTypes.Decimal:
                {
                    var number = Number(text.Trim(), presets.NumberFormat);
                    if (number is null)
                    {
                        issue = ValueAmbiguous;
                        return null;
                    }

                    if (field.FieldDataType == FieldDataTypes.Integer && number.Contains('.', StringComparison.Ordinal))
                    {
                        issue = ValueInvalid;
                        return null;
                    }

                    return number;
                }

            case FieldDataTypes.Date:
                if (DateOnly.TryParseExact(text.Trim(), presets.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                }

                issue = ValueAmbiguous;
                return null;
            case FieldDataTypes.DateTime:
                return DateTime(text.Trim(), presets.TimeZone, out issue);
            case FieldDataTypes.Boolean:
                var flag = text.Trim();
                if (flag.Equals("true", StringComparison.OrdinalIgnoreCase) || flag.Equals("false", StringComparison.OrdinalIgnoreCase))
                {
                    return flag.ToLowerInvariant();
                }

                issue = ValueAmbiguous;
                return null;
            case FieldDataTypes.Guid:
                if (Guid.TryParseExact(text.Trim(), "D", out var guid))
                {
                    return guid.ToString("D");
                }

                issue = ValueInvalid;
                return null;
            case FieldDataTypes.Option:
                return OptionKeys(field, options, text.Split(',').Select(k => k.Trim()).Where(k => k.Length > 0), out issue);
            default:
                issue = ValueInvalid;
                return null;
        }
    }

    /// <summary>
    /// Option keys resolved exactly after NFC (TR39-confusable keys are refused with <c>IMPORT_IDENTIFIER_SPOOFED</c>); unknown keys pass through
    /// so the shared validator answers them; the wire value of a multi-select is the keys joined by a comma.
    /// </summary>
    public static string? OptionKeys(FieldDefinition field, IReadOnlyList<FieldOption> options, IEnumerable<string> keys, out string? issue)
    {
        issue = null;
        var targets = options.Where(o => o.FieldDefinitionId == field.FieldDefinitionId).Select(o => o.OptionKey).ToList();
        var resolved = new List<string>();
        foreach (var key in keys)
        {
            try
            {
                resolved.Add(ImportIdentifierGuard.Resolve(key, targets) ?? key.Normalize(NormalizationForm.FormC));
            }
            catch (ImportSourceException ex) when (ex.Code == ImportSourceErrorCodes.IdentifierSpoofed)
            {
                issue = ImportSourceErrorCodes.IdentifierSpoofed;
                return null;
            }
        }

        if (resolved.Count == 0)
        {
            return string.Empty;
        }

        if (!FieldValueCodec.IsMultiSelect(field) && resolved.Count > 1)
        {
            issue = ValueInvalid;
            return null;
        }

        return string.Join(',', resolved);
    }

    /// <summary>
    /// The typed canonical encoding of a wire value for the item candidate digest, independent of option activity and layout bounds (those are
    /// the validator's concern); null when the value has no canonical form (the item is then invalid).
    /// </summary>
    public static string? Canonical(FieldDefinition field, IReadOnlyList<FieldOption> options, string wire)
    {
        ArgumentNullException.ThrowIfNull(field);
        switch (field.FieldDataType)
        {
            case FieldDataTypes.String:
                return "s:" + wire.Normalize(NormalizationForm.FormC);
            case FieldDataTypes.Integer:
                return long.TryParse(wire, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer) ? "i:" + integer.ToString(CultureInfo.InvariantCulture) : null;
            case FieldDataTypes.Decimal:
                return decimal.TryParse(wire, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
                    ? "d:" + (number / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture) : null;
            case FieldDataTypes.Date:
                return DateOnly.TryParseExact(wire, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? "D:" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
            case FieldDataTypes.DateTime:
                return DateTimeOffset.TryParseExact(wire, ["yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mmK"], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var instant)
                    ? "T:" + instant.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) : null;
            case FieldDataTypes.Boolean:
                return wire is "true" or "false" ? "b:" + wire : null;
            case FieldDataTypes.Guid:
                return Guid.TryParseExact(wire, "D", out var guid) ? "g:" + guid.ToString("D") : null;
            case FieldDataTypes.Option:
                var ids = new List<string>();
                foreach (var key in wire.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var option = options.FirstOrDefault(o => o.FieldDefinitionId == field.FieldDefinitionId && o.OptionKey == key);
                    if (option is null)
                    {
                        return null;
                    }

                    ids.Add(option.FieldOptionId.ToString("D"));
                }

                return "o:" + string.Join(',', ids.Order(StringComparer.Ordinal));
            default:
                return null;
        }
    }

    private static string? Number(string text, string style)
    {
        var (group, separator) = style switch
        {
            "en-CA" => (",", "."),
            "fr-CA" => (" | | ", ","),
            "de-DE" => ("\\.", ","),
            _ => (string.Empty, "."),
        };
        var pattern = group.Length == 0
            ? "^(-?)(\\d+)(?:\\.(\\d+))?$"
            : "^(-?)(\\d{1,3}(?:(?:" + group + ")\\d{3})*|\\d+)(?:" + Regex.Escape(separator) + "(\\d+))?$";
        var match = Regex.Match(text, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (!match.Success)
        {
            return null;
        }

        var digits = NonDigits().Replace(match.Groups[2].Value, string.Empty);
        return match.Groups[1].Value + digits + (match.Groups[3].Success ? "." + match.Groups[3].Value : string.Empty);
    }

    private static string? DateTime(string text, string zone, out string? issue)
    {
        issue = null;
        if (DateTimeOffset.TryParseExact(text, ["yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mmK"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var withOffset)
            && (text.EndsWith('Z') || text.Contains('+', StringComparison.Ordinal) || text.LastIndexOf('-') > 10))
        {
            return withOffset.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        if (!System.DateTime.TryParseExact(text, ["yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            issue = ValueAmbiguous;
            return null;
        }

        var info = TimeZoneInfo.FindSystemTimeZoneById(zone);
        var unspecified = System.DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (info.IsInvalidTime(unspecified) || info.IsAmbiguousTime(unspecified))
        {
            // DST gap or fold: never chosen silently (CLAUDE.md §4E).
            issue = ValueAmbiguous;
            return null;
        }

        return TimeZoneInfo.ConvertTimeToUtc(unspecified, info).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }

    [GeneratedRegex("[^0-9]", RegexOptions.CultureInvariant)]
    private static partial Regex NonDigits();
}
