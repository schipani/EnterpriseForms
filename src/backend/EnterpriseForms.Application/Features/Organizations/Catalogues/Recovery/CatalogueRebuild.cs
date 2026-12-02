using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Integrity.Catalogs;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Recovery;

/// <summary>
/// Phase C14b (WP-0 §3.7.4; AC-C14b-02 "reconciliation from the journaled bodies restores service"): the staged row versions that make the
/// business rows of one head reproduce an Authority-held body exactly. Built ONLY from the Authority's body (never from business data): every
/// current Effective row of the head that the body does not contain verbatim is retired, every body row is inserted as a new Staged version
/// (keyed rows whose id is in the digest keep the body's id; an identical Effective row with that id is kept). The caller stages them under a
/// business change record whose id is the Authority command id (the finalize marker), then switches and verifies against the committed digest.
/// </summary>
public static class CatalogueRebuild
{
    public const string ReconciliationCommandKind = "RECONCILIATION";

    /// <summary>The staged rows for the moved heads, or null when a body cannot be reproduced by row versions (then the head stays blocked).</summary>
    public static OrganizationCatalogStagedRows? Plan(Guid organizationId, Guid commandId, OrganizationCatalogRows current, IReadOnlyDictionary<string, OrganizationCatalogBodyV1> bodies, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(bodies);
        var policies = new List<OrganizationCatalogOptionPolicy>();
        var configurations = new List<OrganizationListConfiguration>();
        var dependencies = new List<ListOptionDependency>();
        var affinities = new List<OptionGeographicAffinity>();
        OrganizationSettingCandidate? candidate = null;
        var retiredPolicies = new List<Guid>();
        var retiredConfigurations = new List<Guid>();
        var retiredDependencies = new List<Guid>();
        var retiredAffinities = new List<Guid>();
        foreach (var (key, body) in bodies)
        {
            switch (key)
            {
                case CatalogHeadKeys.OrganizationDefaults:
                    if (body.OrganizationDefaults is not { } d)
                    {
                        // The organization has a settings row the body says should not exist: row versions cannot delete it.
                        if (current.Setting is not null)
                        {
                            return null;
                        }
                    }
                    else
                    {
                        candidate = new OrganizationSettingCandidate
                        {
                            OrganizationSettingCandidateId = Guid.CreateVersion7(), TenantId = organizationId, OrganizationCatalogChangeId = commandId,
                            DefaultCountryCode = d.DefaultCountryCode, DefaultRegionId = d.DefaultRegionId, DefaultIanaTimeZoneId = d.DefaultIanaTimeZoneId, DefaultLanguageCode = d.DefaultLanguageCode,
                            DefaultDateFormatPresetKey = d.DefaultDateFormatPresetKey, DefaultNumberFormatPresetKey = d.DefaultNumberFormatPresetKey,
                            ExpectedSettingRevision = current.Setting?.OrganizationSettingRevision ?? 0, CandidateStateName = OrganizationSettingCandidateStates.Staged,
                            CandidateStagedOn = now, CandidateStagedByUserId = Guid.Empty,
                        };
                    }

                    Keyed(current.ListConfigurations, body.ListConfigurations ?? [], c => c.OrganizationListConfigurationId, r => r.OrganizationListConfigurationId,
                        (c, r) => c.OptionListId == r.OptionListId && c.IsListEnabled == r.IsListEnabled && c.DefaultOptionListItemId == r.DefaultOptionListItemId,
                        r => new OrganizationListConfiguration
                        {
                            OrganizationListConfigurationId = r.OrganizationListConfigurationId, TenantId = organizationId, OptionListId = r.OptionListId, IsListEnabled = r.IsListEnabled,
                            DefaultOptionListItemId = r.DefaultOptionListItemId, CreatedOn = now, CreatedByUserId = Guid.Empty, RowVersionStateName = CatalogRowVersionStates.Staged,
                            StagedByOrganizationCatalogChangeId = commandId,
                        }, configurations, retiredConfigurations);
                    break;
                case CatalogHeadKeys.ListDependency:
                    Keyed(current.Dependencies, body.ListDependencies ?? [], d => d.ListOptionDependencyId, r => r.ListOptionDependencyId,
                        (d, r) => d.ParentOptionListItemId == r.ParentOptionListItemId && d.ChildOptionListItemId == r.ChildOptionListItemId && d.DependencySortOrder == r.DependencySortOrder,
                        r => new ListOptionDependency
                        {
                            ListOptionDependencyId = r.ListOptionDependencyId, TenantId = organizationId, ParentOptionListItemId = r.ParentOptionListItemId, ChildOptionListItemId = r.ChildOptionListItemId,
                            DependencySortOrder = r.DependencySortOrder, CreatedOn = now, CreatedByUserId = null, RowVersionStateName = CatalogRowVersionStates.Staged, StagedByOrganizationCatalogChangeId = commandId,
                        }, dependencies, retiredDependencies);
                    break;
                case CatalogHeadKeys.OptionAffinity:
                    Keyed(current.Affinities, body.OptionAffinities ?? [], a => a.OptionGeographicAffinityId, r => r.OptionGeographicAffinityId,
                        (a, r) => a.CatalogTypeKey == r.CatalogTypeKey && CatalogTypedReferences.Read(a)?.EntryId == r.CatalogOptionId && a.AffinityCountryId == r.CountryId
                            && a.AffinityGeographicRegionId == r.GeographicRegionId && a.AffinityPriority == r.AffinityPriority,
                        r =>
                        {
                            var affinity = new OptionGeographicAffinity
                            {
                                OptionGeographicAffinityId = r.OptionGeographicAffinityId, TenantId = organizationId, AffinityCountryId = r.CountryId, AffinityGeographicRegionId = r.GeographicRegionId,
                                AffinityPriority = r.AffinityPriority, RowVersionStateName = CatalogRowVersionStates.Staged, StagedByOrganizationCatalogChangeId = commandId,
                            };
                            CatalogTypedReferences.Write(affinity, new CatalogEntryReference(r.CatalogTypeKey, r.CatalogOptionId));
                            return affinity;
                        }, affinities, retiredAffinities);
                    break;
                default:
                    // A policy type: the digest does not cover row ids, so every current row of the type is replaced by fresh versions.
                    retiredPolicies.AddRange(current.Policies.Where(p => p.CatalogTypeKey == key).Select(p => p.OrganizationCatalogOptionPolicyId));
                    foreach (var row in body.OptionPolicies ?? [])
                    {
                        var policy = new OrganizationCatalogOptionPolicy
                        {
                            OrganizationCatalogOptionPolicyId = Guid.CreateVersion7(), TenantId = organizationId, IsOptionEnabled = row.IsOptionEnabled, PolicyModifiedOn = now,
                            PolicyModifiedByUserId = Guid.Empty, RowVersionStateName = CatalogRowVersionStates.Staged, StagedByOrganizationCatalogChangeId = commandId,
                        };
                        CatalogTypedReferences.Write(policy, new CatalogEntryReference(key, row.CatalogOptionId));
                        policies.Add(policy);
                    }

                    break;
            }
        }

        return new OrganizationCatalogStagedRows(policies, configurations, dependencies, affinities, candidate, retiredPolicies, retiredConfigurations, retiredDependencies, retiredAffinities);
    }

    /// <summary>The business change record of a rebuild: its id is the Authority command id (so the switch writes the finalize marker).</summary>
    public static OrganizationCatalogChange Change(Guid organizationId, Guid commandId, IReadOnlyCollection<string> headKeys, IReadOnlyList<(string Key, long Revision, string Digest)> heads, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(headKeys);
        var kind = headKeys.Contains(CatalogHeadKeys.OrganizationDefaults) ? CatalogChangeKinds.OrganizationDefaults
            : headKeys.Contains(CatalogHeadKeys.ListDependency) ? CatalogChangeKinds.ListDependencies
            : headKeys.Contains(CatalogHeadKeys.OptionAffinity) ? CatalogChangeKinds.OptionAffinities
            : CatalogChangeKinds.OptionPolicies;
        return new OrganizationCatalogChange
        {
            OrganizationCatalogChangeId = commandId,
            TenantId = organizationId,
            CatalogChangeKindName = kind,
            CandidateHeadEntriesJson = JsonSerializer.Serialize(heads.OrderBy(h => h.Key, StringComparer.Ordinal).Select(h => new { headKey = h.Key, expectedHeadRevision = h.Revision, candidateDigestHex = h.Digest })),
            IdempotencyKeyDigest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("catalog-rebuild/v1\u001f" + organizationId.ToString("N") + "\u001f" + commandId.ToString("N")))),
            ChangeStateName = CatalogChangeStates.Staged,
            ChangeStagedOn = now,
            ChangeStagedByUserId = Guid.Empty,
        };
    }

    private static void Keyed<TRow, TBody>(IEnumerable<TRow> current, IEnumerable<TBody> body, Func<TRow, Guid> rowId, Func<TBody, Guid> bodyId, Func<TRow, TBody, bool> same, Func<TBody, TRow> create, List<TRow> added, List<Guid> retired)
    {
        var currentById = current.ToDictionary(rowId);
        var bodyRows = body.ToList();
        foreach (var row in bodyRows)
        {
            if (currentById.TryGetValue(bodyId(row), out var existing) && same(existing, row))
            {
                continue;
            }

            if (currentById.ContainsKey(bodyId(row)))
            {
                retired.Add(bodyId(row));
            }

            added.Add(create(row));
        }

        var kept = bodyRows.Select(bodyId).ToHashSet();
        retired.AddRange(currentById.Keys.Where(id => !kept.Contains(id)));
    }
}
