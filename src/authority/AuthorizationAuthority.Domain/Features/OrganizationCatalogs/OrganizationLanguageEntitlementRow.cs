namespace AuthorizationAuthority.Domain.Features.OrganizationCatalogs;

/// <summary>
/// BL-LANG-01 (C-245): the Authority-held language pack entitlement of one organization (table <c>organization_language_entitlements</c>, at
/// most one row per organization). <see cref="PermittedLanguageCodes"/> are the supported languages the platform permits the organization to
/// offer; <see cref="AwaitingEnablementLanguageCodes"/> (a subset) are permitted languages the organization has not yet accepted, so they are
/// not available to users. No row means unrestricted: every supported language permitted, none awaiting (the state of every organization
/// that existed before this feature). The row never holds a language, translation or preference of the organization's own data: stored
/// translations, form versions and preference rows are never changed by an entitlement change. <see cref="EntitlementRevision"/> only grows.
/// The row is Authority state outside the security-command journal (design §4); changes are audited on the organization's audit stream.
/// </summary>
public sealed class OrganizationLanguageEntitlementRow
{
    public Guid OrganizationLanguageEntitlementId { get; set; }

    public Guid OrganizationId { get; set; }

    /// <summary>Sorted, distinct, supported language codes; always contains <c>en</c> and the organization's default language.</summary>
    public string[] PermittedLanguageCodes { get; set; } = [];

    /// <summary>Sorted, distinct subset of <see cref="PermittedLanguageCodes"/>; never contains <c>en</c>.</summary>
    public string[] AwaitingEnablementLanguageCodes { get; set; } = [];

    public long EntitlementRevision { get; set; }

    public DateTimeOffset EntitlementCreatedOn { get; set; }

    public DateTimeOffset EntitlementModifiedOn { get; set; }

    /// <summary>The Platform Operator who last changed the row (set by the platform plane and by onboarding); null after an organization acceptance.</summary>
    public Guid? ModifiedByPlatformOperatorId { get; set; }

    /// <summary>The organization's localization manager who last accepted languages; null after a platform change.</summary>
    public Guid? ModifiedByAuthorityUserId { get; set; }
}

/// <summary>
/// BL-LANG-01: the pure entitlement rules (design §2). The set of supported languages is the ten of the reference catalogue (§4F); a test pins
/// it to the business reference seed.
/// </summary>
public static class OrganizationLanguageEntitlementRules
{
    /// <summary>The translation fallback language: always permitted and never awaiting enablement (design §2 invariant 1).</summary>
    public const string FallbackLanguageCode = "en";

    /// <summary>The ten supported languages in the reference catalogue's display order.</summary>
    public static readonly IReadOnlyList<string> SupportedLanguageCodes = ["en", "fr", "es", "it", "zh-Hans", "de", "pt", "ar", "hi", "ru"];

    public static bool IsSupported(string? code) => code is not null && SupportedLanguageCodes.Contains(code, StringComparer.Ordinal);

    /// <summary>The codes in catalogue display order (the canonical stored and wire order).</summary>
    public static string[] Ordered(IEnumerable<string> codes)
    {
        ArgumentNullException.ThrowIfNull(codes);
        var set = codes.ToHashSet(StringComparer.Ordinal);
        return [.. SupportedLanguageCodes.Where(set.Contains)];
    }

    /// <summary>
    /// Design §2 invariants 1 and 2: a non-empty, duplicate-free subset of the supported languages that contains <c>en</c> and the default
    /// language. Returns the offending rule or null.
    /// </summary>
    public static EntitlementCheck Check(IReadOnlyList<string>? permitted, string defaultLanguageCode)
    {
        if (permitted is null || permitted.Count == 0 || permitted.Any(c => !IsSupported(c)) || permitted.Distinct(StringComparer.Ordinal).Count() != permitted.Count || !permitted.Contains(FallbackLanguageCode, StringComparer.Ordinal))
        {
            return EntitlementCheck.Invalid;
        }

        return permitted.Contains(defaultLanguageCode, StringComparer.Ordinal) ? EntitlementCheck.Valid : EntitlementCheck.DefaultLanguageWithdrawn;
    }

    /// <summary>
    /// Design §2 invariant 7: <c>awaiting' = (awaiting ∩ permitted') ∪ (permitted' ∖ permitted)</c>, always without <c>en</c>. A row-less
    /// organization's previous permitted set is all ten (the caller passes <see cref="SupportedLanguageCodes"/>).
    /// </summary>
    public static string[] NextAwaiting(IReadOnlyCollection<string> previousPermitted, IReadOnlyCollection<string> previousAwaiting, IReadOnlyCollection<string> nextPermitted)
    {
        ArgumentNullException.ThrowIfNull(previousPermitted);
        ArgumentNullException.ThrowIfNull(previousAwaiting);
        ArgumentNullException.ThrowIfNull(nextPermitted);
        var next = nextPermitted.ToHashSet(StringComparer.Ordinal);
        var previous = previousPermitted.ToHashSet(StringComparer.Ordinal);
        var awaiting = previousAwaiting.Where(next.Contains).Concat(next.Where(c => !previous.Contains(c))).Where(c => c != FallbackLanguageCode);
        return Ordered(awaiting);
    }

    /// <summary>The initial row of an organization onboarded with an explicit permitted set: everything but <c>en</c> and the default language awaits (design §3).</summary>
    public static string[] InitialAwaiting(IReadOnlyCollection<string> permitted, string defaultLanguageCode)
    {
        ArgumentNullException.ThrowIfNull(permitted);
        return Ordered(permitted.Where(c => c != FallbackLanguageCode && !string.Equals(c, defaultLanguageCode, StringComparison.Ordinal)));
    }

    /// <summary>A supported language the platform permits the organization to offer (it may still await the organization's acceptance). No row: every supported language.</summary>
    public static bool IsPermitted(OrganizationLanguageEntitlementRow? row, string code) =>
        IsSupported(code) && (row is null || row.PermittedLanguageCodes.Contains(code, StringComparer.Ordinal));

    /// <summary>A language the organization may offer to its users: permitted and not awaiting enablement (design §1). No row: every supported language.</summary>
    public static bool IsEffective(OrganizationLanguageEntitlementRow? row, string code) =>
        IsSupported(code) && (row is null || (row.PermittedLanguageCodes.Contains(code, StringComparer.Ordinal) && !row.AwaitingEnablementLanguageCodes.Contains(code, StringComparer.Ordinal)));
}

public enum EntitlementCheck
{
    Valid,

    /// <summary>Empty, unknown, duplicated or missing <c>en</c>.</summary>
    Invalid,

    /// <summary>A valid set that does not contain the organization's default language.</summary>
    DefaultLanguageWithdrawn,
}
