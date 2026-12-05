namespace AuthorizationAuthority.Contracts.V1;

// BL-LANG-01 (C-245): organization language pack entitlements. Platform-supported languages → platform-permitted organization languages →
// organization-enabled languages → user-selectable languages. The platform plane (Platform Console credential + operator assertion) sets the
// permitted set; the organization's localization manager (manage_organization_localization) enables permitted languages through the existing
// LANGUAGE catalogue policy. An organization with no entitlement row is unrestricted (every supported language permitted, none awaiting):
// that is the backward-compatible state of every existing organization. Design: docs/architecture/BL_LANG_01_LANGUAGE_ENTITLEMENTS.md.

/// <summary>Why an entitlement command was refused (stable codes; the Platform Console and the business map them to localized text).</summary>
public static class OrganizationLanguageEntitlementErrorCodes
{
    /// <summary>The permitted set is empty, names an unknown language, or does not contain the fallback language <c>en</c>.</summary>
    public const string PermittedSetInvalid = "LANGUAGE_ENTITLEMENT_INVALID";

    /// <summary>The change would withdraw the organization's default language.</summary>
    public const string DefaultLanguageWithdrawn = "LANGUAGE_ENTITLEMENT_DEFAULT_REQUIRED";

    /// <summary>The language is not permitted for the organization (enable, default or preference).</summary>
    public const string NotPermitted = "LANGUAGE_NOT_PERMITTED_FOR_ORGANIZATION";

    /// <summary>The expected entitlement revision is stale.</summary>
    public const string RevisionStale = "LANGUAGE_ENTITLEMENT_REVISION_STALE";
}

/// <summary>
/// The entitlement as the business reads it, embedded in <see cref="OrganizationCatalogHeads"/> (null: no entitlement row = unrestricted).
/// <c>AwaitingEnablementLanguageCodes</c> ⊆ <c>PermittedLanguageCodes</c>: permitted but not yet enabled by the organization, so they are not
/// available to users. A language is effectively available only when it is permitted, not awaiting enablement and not disabled by the
/// organization's LANGUAGE policy.
/// </summary>
public sealed record OrganizationLanguageEntitlement(IReadOnlyList<string> PermittedLanguageCodes, IReadOnlyList<string> AwaitingEnablementLanguageCodes, long EntitlementRevision);

/// <summary>Platform plane: one organization's entitlement with the reference needed to edit it.</summary>
public sealed record OrganizationLanguageEntitlementView(
    Guid OrganizationId,
    string DefaultLanguageCode,
    IReadOnlyList<string> SupportedLanguageCodes,
    IReadOnlyList<string> PermittedLanguageCodes,
    IReadOnlyList<string> AwaitingEnablementLanguageCodes,
    long EntitlementRevision,
    bool IsRestricted,
    DateTimeOffset? ModifiedOn,
    Guid CorrelationId);

/// <summary>
/// Platform plane (operator assertion): replaces the permitted set. Must contain <c>en</c> and the organization's default language. Languages
/// newly permitted (not in the previous permitted set) become awaiting enablement; withdrawn languages leave the awaiting set. Stored
/// translations, form versions and preferences are never touched.
/// </summary>
public sealed record SetOrganizationLanguageEntitlementRequest(IReadOnlyList<string> PermittedLanguageCodes, long ExpectedEntitlementRevision, string Justification);

/// <summary>
/// Business workload with the delegated organization-localization manager: clears the awaiting flag of permitted languages (the organization
/// accepts them). Refuses a language that is not permitted. Idempotent for languages already accepted.
/// </summary>
public sealed record EnableOrganizationLanguagesRequest(Guid OrganizationId, IReadOnlyList<string> LanguageCodes, long ExpectedEntitlementRevision);
