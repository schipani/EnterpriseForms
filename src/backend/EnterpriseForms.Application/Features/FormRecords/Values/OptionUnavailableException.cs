using EnterpriseForms.Application.Common;

namespace EnterpriseForms.Application.Features.FormRecords.Values;

/// <summary>
/// OPT-4G1 (C-222): one stored selection that is no longer available, in a field the caller can read and change in this
/// submission. <paramref name="FieldPath"/> is the field key as the record form addresses it (<c>groupKey[n].fieldKey</c> inside
/// a repeating section); <paramref name="FieldOptionId"/> is the stored (historical) option's stable id.
/// </summary>
public sealed record UnavailableOptionReference(string FieldPath, Guid FieldOptionId, string OptionKey);

/// <summary>
/// OPT-4G1 (C-222): the save still contains a no-longer-available option in its effective editable submission scope (CLAUDE.md
/// §4G: "Block the save of an edited entity if it still contains any tenant-disabled value in an actively validated field ...
/// structured validation error with field path, historical option ID, and reason <c>ORGANIZATION_OPTION_DISABLED</c>"). The
/// references are built only for fields in the caller's editable scope, which the caller can read; values hidden outside that
/// scope never produce one. The host adds them to Problem Details as the additive <c>unavailable_options</c> extension.
/// </summary>
public sealed class OptionUnavailableException : BusinessException
{
    public const string Code = "ORGANIZATION_OPTION_DISABLED";

    public OptionUnavailableException(IReadOnlyList<UnavailableOptionReference> unavailableOptions)
        : base(Code, 422, Describe(unavailableOptions))
    {
        UnavailableOptions = unavailableOptions;
        FieldKeys = unavailableOptions.Select(o => o.FieldPath).Distinct(StringComparer.Ordinal).ToList();
    }

    public IReadOnlyList<UnavailableOptionReference> UnavailableOptions { get; }

    private static string Describe(IReadOnlyList<UnavailableOptionReference> unavailableOptions)
    {
        ArgumentNullException.ThrowIfNull(unavailableOptions);
        if (unavailableOptions.Count == 0)
        {
            throw new ArgumentException("at least one unavailable option is required", nameof(unavailableOptions));
        }

        return string.Join("; ", unavailableOptions.Select(o => $"option '{o.OptionKey}' of field '{o.FieldPath}' is no longer available; choose an available option"));
    }
}
