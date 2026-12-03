using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;
using EnterpriseForms.Application.Features.Organizations.Catalogues.State;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Integrity.Catalogs;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Recovery;

/// <summary>The outcome of one rebuild: whether the rebuilt rows reproduced every expected digest (and were committed), and the observed digests.</summary>
public sealed record CatalogueRebuildOutcome(bool Switched, IReadOnlyList<CatalogPolicyDigestEntry> ObservedDigests)
{
    /// <summary>
    /// Review N-1: a change record with the rebuild's id already existed in the rebuild's snapshot (another worker replica rebuilt and committed
    /// the same reconciliation): nothing was written; the caller decides from that record.
    /// </summary>
    public bool ChangeRecordExisted { get; init; }
}

/// <summary>
/// Phase C14b (WP-0 §3.7.4; AC-C14b-02 "reconciliation from the journaled bodies restores service"; review B-1, B-3): the staged row versions
/// that make the business rows of one or more heads reproduce Authority-held bodies exactly. Built ONLY from the Authority's bodies (never from
/// business data):
/// <list type="bullet">
/// <item>every current Effective row of the head that the body does not contain verbatim is retired;</item>
/// <item>every body row the current rows do not hold verbatim is inserted as a NEW row version with a FRESH id (UUID v7); keyed rows (list
/// configurations, dependencies, affinities) whose identifier the digest covers carry the body's identifier as their canonical id (review
/// B-3: a tampered or superseded version holding that identifier as its primary key no longer collides);</item>
/// <item>the organization defaults are staged as a settings candidate (a missing settings row is created by the switch).</item>
/// </list>
/// <see cref="RebuildAndSwitchAsync"/> stages, switches and verifies in ONE business transaction: the rows are committed only when every moved
/// head reproduces its expected (Authority) digest; otherwise nothing is written.
/// </summary>
public static class CatalogueRebuild
{
    /// <summary>The Authority's reconciliation command kind (re-exported from the business Authority contract).</summary>
    public const string ReconciliationCommandKind = OrganizationCatalogCommandKinds.Reconciliation;

    /// <summary>
    /// Stages the rebuilt rows of <paramref name="bodies"/> under a change record <paramref name="changeId"/> (the finalize marker when it is the
    /// Authority command id), switches them and verifies every head against <paramref name="expectedDigests"/>, all in one transaction. A body
    /// that cannot be reproduced by row versions, a write the schema refuses, or a digest that does not match leaves the business rows unchanged.
    /// </summary>
    public static async Task<CatalogueRebuildOutcome> RebuildAndSwitchAsync(IOrganizationCatalogueStore store, Guid organizationId, Guid changeId, string changeKindName,
        IReadOnlyDictionary<string, OrganizationCatalogBodyV1> bodies, IReadOnlyDictionary<string, string> expectedDigests, ReferenceCatalogSnapshot reference, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(bodies);
        ArgumentNullException.ThrowIfNull(expectedDigests);
        ArgumentNullException.ThrowIfNull(reference);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var current = await scope.LoadOrganizationRowsAsync(organizationId, cancellationToken).ConfigureAwait(false);
        if (await scope.FindChangeAsync(organizationId, changeId, cancellationToken).ConfigureAwait(false) is not null)
        {
            // Review N-1: the same rebuild was already recorded (another replica): never a second insert of the same id.
            return new CatalogueRebuildOutcome(false, Observe(current, expectedDigests.Keys, reference)) { ChangeRecordExisted = true };
        }

        var staged = Plan(organizationId, changeId, current, bodies, now);
        if (staged is null)
        {
            return new CatalogueRebuildOutcome(false, Observe(current, expectedDigests.Keys, reference));
        }

        await scope.StageAsync(Change(organizationId, changeId, changeKindName, [.. expectedDigests.Select(e => (e.Key, 0L, e.Value))], now), staged, cancellationToken).ConfigureAwait(false);
        await scope.FlushAsync(cancellationToken).ConfigureAwait(false);
        await scope.SwitchAsync(organizationId, changeId, null, now, cancellationToken).ConfigureAwait(false);
        var after = await scope.LoadOrganizationRowsAsync(organizationId, cancellationToken).ConfigureAwait(false);
        var observed = Observe(after, expectedDigests.Keys, reference);
        if (!expectedDigests.All(e => string.Equals(observed.Single(o => o.CatalogTypeKey == e.Key).PolicyDigestHex, e.Value, StringComparison.OrdinalIgnoreCase)))
        {
            // Disposing the uncommitted scope rolls everything back.
            return new CatalogueRebuildOutcome(false, observed);
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new CatalogueRebuildOutcome(true, observed);
    }

    private static List<CatalogPolicyDigestEntry> Observe(OrganizationCatalogRows rows, IEnumerable<string> keys, ReferenceCatalogSnapshot reference) =>
        [.. keys.Order(StringComparer.Ordinal).Select(k => new CatalogPolicyDigestEntry(k, OrganizationCatalogBodyBuilder.TryDigestHex(k, rows, reference) ?? OrganizationCatalogStateProvider.UnencodableDigest))];

    /// <summary>The staged rows for the moved heads, or null when a body cannot be reproduced by row versions (then the head stays blocked).</summary>
    public static OrganizationCatalogStagedRows? Plan(Guid organizationId, Guid changeId, OrganizationCatalogRows current, IReadOnlyDictionary<string, OrganizationCatalogBodyV1> bodies, DateTimeOffset now)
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
                    else if (current.Setting is not { } s || s.DefaultCountryCode != d.DefaultCountryCode || s.DefaultRegionId != d.DefaultRegionId || s.DefaultIanaTimeZoneId != d.DefaultIanaTimeZoneId
                             || s.DefaultLanguageCode != d.DefaultLanguageCode || s.DefaultDateFormatPresetKey != d.DefaultDateFormatPresetKey || s.DefaultNumberFormatPresetKey != d.DefaultNumberFormatPresetKey)
                    {
                        candidate = new OrganizationSettingCandidate
                        {
                            OrganizationSettingCandidateId = Guid.CreateVersion7(), TenantId = organizationId, OrganizationCatalogChangeId = changeId,
                            DefaultCountryCode = d.DefaultCountryCode, DefaultRegionId = d.DefaultRegionId, DefaultIanaTimeZoneId = d.DefaultIanaTimeZoneId, DefaultLanguageCode = d.DefaultLanguageCode,
                            DefaultDateFormatPresetKey = d.DefaultDateFormatPresetKey, DefaultNumberFormatPresetKey = d.DefaultNumberFormatPresetKey,
                            ExpectedSettingRevision = current.Setting?.OrganizationSettingRevision ?? 0, CandidateStateName = OrganizationSettingCandidateStates.Staged,
                            CandidateStagedOn = now, CandidateStagedByUserId = Guid.Empty,
                        };
                    }

                    Keyed(current.ListConfigurations, body.ListConfigurations ?? [], c => c.OrganizationListConfigurationId, c => c.DigestOrganizationListConfigurationId, r => r.OrganizationListConfigurationId,
                        (c, r) => c.OptionListId == r.OptionListId && c.IsListEnabled == r.IsListEnabled && c.DefaultOptionListItemId == r.DefaultOptionListItemId,
                        r => new OrganizationListConfiguration
                        {
                            OrganizationListConfigurationId = Guid.CreateVersion7(), CanonicalOrganizationListConfigurationId = r.OrganizationListConfigurationId, TenantId = organizationId,
                            OptionListId = r.OptionListId, IsListEnabled = r.IsListEnabled, DefaultOptionListItemId = r.DefaultOptionListItemId,
                            ListConfigurationRevision = (current.ListConfigurations.Where(c => c.OptionListId == r.OptionListId).Select(c => (long?)c.ListConfigurationRevision).Max() ?? 0) + 1,
                            CreatedOn = now, CreatedByUserId = Guid.Empty, RowVersionStateName = CatalogRowVersionStates.Staged, StagedByOrganizationCatalogChangeId = changeId,
                        }, configurations, retiredConfigurations);
                    break;
                case CatalogHeadKeys.ListDependency:
                    Keyed(current.Dependencies, body.ListDependencies ?? [], d => d.ListOptionDependencyId, d => d.DigestListOptionDependencyId, r => r.ListOptionDependencyId,
                        (d, r) => d.ParentOptionListItemId == r.ParentOptionListItemId && d.ChildOptionListItemId == r.ChildOptionListItemId && d.DependencySortOrder == r.DependencySortOrder,
                        r => new ListOptionDependency
                        {
                            ListOptionDependencyId = Guid.CreateVersion7(), CanonicalListOptionDependencyId = r.ListOptionDependencyId, TenantId = organizationId,
                            ParentOptionListItemId = r.ParentOptionListItemId, ChildOptionListItemId = r.ChildOptionListItemId, DependencySortOrder = r.DependencySortOrder,
                            CreatedOn = now, CreatedByUserId = Guid.Empty, RowVersionStateName = CatalogRowVersionStates.Staged, StagedByOrganizationCatalogChangeId = changeId,
                        }, dependencies, retiredDependencies);
                    break;
                case CatalogHeadKeys.OptionAffinity:
                    Keyed(current.Affinities, body.OptionAffinities ?? [], a => a.OptionGeographicAffinityId, a => a.DigestOptionGeographicAffinityId, r => r.OptionGeographicAffinityId,
                        (a, r) => a.CatalogTypeKey == r.CatalogTypeKey && CatalogTypedReferences.Read(a)?.EntryId == r.CatalogOptionId && a.AffinityCountryId == r.CountryId
                            && a.AffinityGeographicRegionId == r.GeographicRegionId && a.AffinityPriority == r.AffinityPriority,
                        r =>
                        {
                            var affinity = new OptionGeographicAffinity
                            {
                                OptionGeographicAffinityId = Guid.CreateVersion7(), CanonicalOptionGeographicAffinityId = r.OptionGeographicAffinityId, TenantId = organizationId,
                                AffinityCountryId = r.CountryId, AffinityGeographicRegionId = r.GeographicRegionId, AffinityPriority = r.AffinityPriority,
                                RowVersionStateName = CatalogRowVersionStates.Staged, StagedByOrganizationCatalogChangeId = changeId,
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
                            PolicyModifiedByUserId = Guid.Empty, RowVersionStateName = CatalogRowVersionStates.Staged, StagedByOrganizationCatalogChangeId = changeId,
                        };
                        CatalogTypedReferences.Write(policy, new CatalogEntryReference(key, row.CatalogOptionId));
                        policy.PolicyRevision = (current.Policies.Where(p => p.CatalogTypeKey == key && CatalogTypedReferences.Read(p)?.EntryId == row.CatalogOptionId).Select(p => (long?)p.PolicyRevision).Max() ?? 0) + 1;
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
        return Change(organizationId, commandId, kind, heads, now);
    }

    /// <summary>The change kind of a rebuild of these heads.</summary>
    public static string KindOf(IReadOnlyCollection<string> headKeys)
    {
        ArgumentNullException.ThrowIfNull(headKeys);
        return headKeys.Contains(CatalogHeadKeys.OrganizationDefaults) ? CatalogChangeKinds.OrganizationDefaults
            : headKeys.Contains(CatalogHeadKeys.ListDependency) ? CatalogChangeKinds.ListDependencies
            : headKeys.Contains(CatalogHeadKeys.OptionAffinity) ? CatalogChangeKinds.OptionAffinities
            : CatalogChangeKinds.OptionPolicies;
    }

    private static OrganizationCatalogChange Change(Guid organizationId, Guid commandId, string kind, IReadOnlyList<(string Key, long Revision, string Digest)> heads, DateTimeOffset now) => new()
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

    /// <summary>
    /// Keyed rows: a current row whose CANONICAL identifier and values equal a body row is kept; every other current row is retired (by its
    /// own row id) and every body row not kept is created as a fresh row version carrying the body identifier as its canonical id.
    /// </summary>
    private static void Keyed<TRow, TBody>(IEnumerable<TRow> current, IEnumerable<TBody> body, Func<TRow, Guid> rowId, Func<TRow, Guid> canonicalId, Func<TBody, Guid> bodyId,
        Func<TRow, TBody, bool> same, Func<TBody, TRow> create, List<TRow> added, List<Guid> retired)
    {
        var currentRows = current.ToList();
        var kept = new HashSet<Guid>();
        foreach (var row in body)
        {
            var match = currentRows.FirstOrDefault(c => canonicalId(c) == bodyId(row) && !kept.Contains(rowId(c)) && same(c, row));
            if (match is not null)
            {
                kept.Add(rowId(match));
                continue;
            }

            added.Add(create(row));
        }

        retired.AddRange(currentRows.Select(rowId).Where(id => !kept.Contains(id)));
    }
}
