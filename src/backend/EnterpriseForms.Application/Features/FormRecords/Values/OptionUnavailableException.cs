using EnterpriseForms.Application.Common;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Organizations;

namespace EnterpriseForms.Application.Features.FormRecords.Values;

/// <summary>
/// OPT-4G1 (C-222): one stored selection that is no longer available, in a field the caller can read and change in this
/// submission. <paramref name="FieldPath"/> is the field key as the record form addresses it (<c>groupKey[n].fieldKey</c> inside
/// a repeating section); <paramref name="FieldOptionId"/> is the stored (historical) option's stable id.
/// Phase C14b (WP-0 §3.2, m2): <paramref name="Cause"/> says why — <c>DISABLED_BY_ORGANIZATION</c>, <c>DESIGNER_DEACTIVATED</c> or
/// <c>INCOMPATIBLE_WITH_PARENT</c> (<see cref="OptionUnavailableCauses"/>); the wire <c>reason</c> stays <c>ORGANIZATION_OPTION_DISABLED</c>.
/// </summary>
public sealed record UnavailableOptionReference(string FieldPath, Guid FieldOptionId, string OptionKey, string Cause = OptionUnavailableCauses.DesignerDeactivated)
{
    /// <summary>The reference of an option whose effective availability is <paramref name="status"/> (not <c>Available</c>).</summary>
    public static UnavailableOptionReference For(string fieldPath, Domain.Features.FormDefinitions.FieldOption option, CatalogAvailabilityStatus status)
    {
        ArgumentNullException.ThrowIfNull(option);
        return new UnavailableOptionReference(fieldPath, option.FieldOptionId, option.OptionKey, OptionUnavailableCauseCodes.Of(status));
    }
}

/// <summary>Phase C14b (m2): the <c>cause</c> of an <c>unavailable_options</c> entry for an effective status (codes: <see cref="OptionUnavailableCauses"/>).</summary>
public static class OptionUnavailableCauseCodes
{
    public static string Of(CatalogAvailabilityStatus status) => status switch
    {
        CatalogAvailabilityStatus.DisabledByOrganization => OptionUnavailableCauses.DisabledByOrganization,
        CatalogAvailabilityStatus.IncompatibleWithParent => OptionUnavailableCauses.IncompatibleWithParent,
        _ => OptionUnavailableCauses.DesignerDeactivated,
    };
}

/// <summary>
/// OPT-4G1 (C-222): the save still contains a no-longer-available option in its effective editable submission scope (CLAUDE.md
/// §4G: "Block the save of an edited entity if it still contains any tenant-disabled value in an actively validated field ...
/// structured validation error with field path, historical option ID, and reason <c>ORGANIZATION_OPTION_DISABLED</c>"). The
/// references are built only for fields in the caller's editable scope, which the caller can read; values hidden outside that
/// scope never produce one. The host adds them to Problem Details as the additive <c>unavailable_options</c> extension.
/// Phase C14b: also raised for a new selection of an unavailable option (one reference, from the caller's own submission); the
/// problem's <c>reason</c> is the cause when every reference shares one.
/// </summary>
public sealed class OptionUnavailableException : BusinessException
{
    public const string Code = "ORGANIZATION_OPTION_DISABLED";

    public OptionUnavailableException(IReadOnlyList<UnavailableOptionReference> unavailableOptions)
        : base(Code, 422, Describe(unavailableOptions))
    {
        UnavailableOptions = unavailableOptions;
        FieldKeys = unavailableOptions.Select(o => o.FieldPath).Distinct(StringComparer.Ordinal).ToList();
        var causes = unavailableOptions.Select(o => o.Cause).Distinct(StringComparer.Ordinal).ToList();
        Reason = causes.Count != 1 ? null : ReasonFor(causes[0]);
    }

    /// <summary>The problem's reason for one cause (the C14b <c>ORGANIZATION_OPTION_DISABLED</c> reason rows).</summary>
    public static ErrorReason ReasonFor(string cause) => cause switch
    {
        OptionUnavailableCauses.DisabledByOrganization => ErrorReason.Of("DISABLED_BY_ORGANIZATION"),
        OptionUnavailableCauses.IncompatibleWithParent => ErrorReason.Of("INCOMPATIBLE_WITH_PARENT"),
        _ => ErrorReason.Of("DESIGNER_DEACTIVATED"),
    };

    public IReadOnlyList<UnavailableOptionReference> UnavailableOptions { get; }

    /// <summary>The same refusal with every bare field path prefixed (inside an entry of a repeating section: <c>groupKey[n].</c>).</summary>
    public OptionUnavailableException WithPathPrefix(string prefix) =>
        new(UnavailableOptions.Select(o => o.FieldPath.Contains('[', StringComparison.Ordinal) ? o : o with { FieldPath = prefix + o.FieldPath }).ToList());

    private static string Describe(IReadOnlyList<UnavailableOptionReference> unavailableOptions)
    {
        ArgumentNullException.ThrowIfNull(unavailableOptions);
        if (unavailableOptions.Count == 0)
        {
            throw new ArgumentException("at least one unavailable option is required", nameof(unavailableOptions));
        }

        return string.Join("; ", unavailableOptions.Select(o => $"option '{o.OptionKey}' of field '{o.FieldPath}' is no longer available ({o.Cause}); choose an available option"));
    }
}
