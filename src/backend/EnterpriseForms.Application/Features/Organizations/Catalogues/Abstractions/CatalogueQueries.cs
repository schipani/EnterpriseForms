namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;

// Phase C14b (WP-0 §3.5, §5): query inputs of the catalogue use cases, bound by the Api from the route and query string. Every value is
// untrusted input: implementations validate it (language among the ten form languages, page size bounds, cursor binding to the caller,
// organization, type, filters and head revision) and never trust a client-supplied organization, revision or ordering.

/// <summary>
/// A picker lookup. <see cref="LanguageCode"/> selects the label language (§4F fallback chain; null = the caller's resolved language).
/// <see cref="OrganizationContext"/> applies the organization's context tiers (kept for the legacy <c>time-zones?organizationContext=</c>
/// flag; the effective options are always the organization's). <see cref="IncludeUnavailable"/> adds the organization-disabled entries as
/// a separate "No longer available" group (OD-C14b-5: record search pickers only; never offered for a new value).
/// </summary>
public sealed record CatalogLookupQuery(string? LanguageCode, bool OrganizationContext, bool IncludeUnavailable, string? Cursor, int? PageSize);

/// <summary>
/// The OrganizationOwner's policy listing of one catalogue type (PG-044). <see cref="Search"/> matches key or label; <see cref="ParentKey"/>
/// filters by region or country; <see cref="OptionListId"/> is required for <c>LIST_OPTION</c>; <see cref="FormDefinitionId"/> narrows
/// <c>FIELD_OPTION</c> to one form the caller may already read (OD-C14b-9 C); <see cref="Status"/> is Enabled, Disabled or null (all).
/// </summary>
public sealed record CatalogPolicyQuery(string? Search, string? ParentKey, Guid? OptionListId, Guid? FormDefinitionId, string? Status, string? LanguageCode, string? Cursor, int? PageSize);

/// <summary>PG-045 dependency listing: the maps when both list ids are absent, else that map's associations.</summary>
public sealed record ListDependencyQuery(Guid? ParentOptionListId, Guid? ChildOptionListId, string? LanguageCode, string? Cursor, int? PageSize);

/// <summary>Affinity listing of one catalogue type: global (seeded, read-only) and the organization's overrides.</summary>
public sealed record OptionAffinityQuery(string CatalogTypeKey, string? Cursor, int? PageSize);
