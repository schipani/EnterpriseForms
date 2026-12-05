namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;

/// <summary>
/// Phase C14b (WP-0 §3.2, §3.3, §3.7, §5): the catalogue problem codes (RFC 9457 <c>title</c>), listed with their reasons in
/// <c>docs/architecture/c14-handoff/be-text-codes.md</c> and rendered by the client from the C14 catalogues. Codes are stable identifiers.
/// Refusals name only what the caller may see (no hidden field, option, count, record or other organization).
/// </summary>
public static class OrganizationCatalogErrorCodes
{
    /// <summary>503: the reference snapshot or the organization's headed rows of this type do not match the build digest or Authority head; fails closed for the affected type only.</summary>
    public const string CatalogIntegrityUnverified = "CATALOG_INTEGRITY_UNVERIFIED";

    /// <summary>409, retryable after revalidation: a record or import commit was validated against a catalogue head that has since advanced (OD-C14b-4 A).</summary>
    public const string CatalogPolicyChanged = "CATALOG_POLICY_CHANGED";

    /// <summary>422: the change would leave a mandatory catalogue (country, time zone, date or number preset, language) without an enabled entry, or would disable English.</summary>
    public const string CatalogWouldBeEmpty = "CATALOG_WOULD_BE_EMPTY";

    /// <summary>422: the change disables a configured organization default without replacing it in the same command.</summary>
    public const string OrganizationDefaultDisabled = "ORGANIZATION_DEFAULT_DISABLED";

    /// <summary>422: the list dependencies would form a cycle (or a self reference).</summary>
    public const string DependencyCycle = "DEPENDENCY_CYCLE";

    /// <summary>422: a dependency names items of the same list, of lists outside the map, or a global association (read-only).</summary>
    public const string DependencyScopeInvalid = "DEPENDENCY_SCOPE_INVALID";

    /// <summary>
    /// 422 (delta review M10): the policy batch would leave a required field of the current published version of a form in the organization
    /// with no available option. The refusal names the field only if the caller may read the form (reason <c>REQUIRED_FIELD_NAMED</c>),
    /// otherwise only "a form you cannot read" (reason <c>FORM_NOT_READABLE</c>; no ids, counts or labels).
    /// </summary>
    public const string RequiredFieldWouldHaveNoOption = "REQUIRED_FIELD_WOULD_HAVE_NO_OPTION";

    /// <summary>422 (delta review m11): a list the organization disabled cannot be newly bound to a field.</summary>
    public const string ListDisabledByOrganization = "LIST_DISABLED_BY_ORGANIZATION";

    /// <summary>
    /// 409, retryable (WP-0 §3.7.2): a command touches a head that has a pending (Prepared or Committed) command — never superseded; or a
    /// record or import commit was validated against a head whose committed change is not yet resolved; or the head's recovery lock is held.
    /// </summary>
    public const string CatalogPolicyPending = "CATALOG_POLICY_PENDING";

    /// <summary>422 (delta review M9): a translation in, or a form source language set to, a language the organization disabled.</summary>
    public const string LanguageDisabledByOrganization = "LANGUAGE_DISABLED_BY_ORGANIZATION";

    /// <summary>422 (WP-A2 rule): English is the translation fallback of every form and cannot be disabled (§4G, WP-0 §3.10).</summary>
    public const string FallbackLanguageRequired = "FALLBACK_LANGUAGE_REQUIRED";

    /// <summary>422 (WP-A2 rule): the organization's default region does not contain its default country.</summary>
    public const string DefaultRegionMismatch = "DEFAULT_REGION_MISMATCH";

    /// <summary>422 (WP-A2 rule): a policy names a catalogue entry through a reference that does not match its catalogue type.</summary>
    public const string PolicyReferenceInvalid = "POLICY_REFERENCE_INVALID";

    /// <summary>422: an entry id is unknown, of another organization, or (FIELD_OPTION) of a form the caller may not read — one code for all (no existence signal).</summary>
    public const string CatalogEntryUnavailable = "CATALOG_ENTRY_UNAVAILABLE";

    /// <summary>
    /// 422 (BL-LANG-01, C-245): the language is not permitted for the organization by the platform (it cannot be enabled, be the organization's
    /// default language or be chosen); permitting is a platform-plane action, never an organization one.
    /// </summary>
    public const string LanguageNotPermittedForOrganization = "LANGUAGE_NOT_PERMITTED_FOR_ORGANIZATION";

    /// <summary>422: the request changes nothing (every entry already has the requested state).</summary>
    public const string CatalogNoChange = "CATALOG_NO_CHANGE";


    /// <summary>The HTTP status of each code.</summary>
    public static IReadOnlyDictionary<string, int> HttpStatusByCode { get; } = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        [CatalogIntegrityUnverified] = 503,
        [CatalogPolicyChanged] = 409,
        [CatalogWouldBeEmpty] = 422,
        [OrganizationDefaultDisabled] = 422,
        [DependencyCycle] = 422,
        [DependencyScopeInvalid] = 422,
        [RequiredFieldWouldHaveNoOption] = 422,
        [ListDisabledByOrganization] = 422,
        [CatalogPolicyPending] = 409,
        [LanguageDisabledByOrganization] = 422,
        [FallbackLanguageRequired] = 422,
        [DefaultRegionMismatch] = 422,
        [PolicyReferenceInvalid] = 422,
        [CatalogEntryUnavailable] = 422,
        [CatalogNoChange] = 422,
        [LanguageNotPermittedForOrganization] = 422,
    };
}
