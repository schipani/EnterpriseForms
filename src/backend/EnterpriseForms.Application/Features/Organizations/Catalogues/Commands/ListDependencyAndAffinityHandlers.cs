using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Lookups;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ordering;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.State;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Organizations;
using AuthorityKinds = EnterpriseForms.Application.Common.Authority.OrganizationCatalogCommandKinds;
using Codes = EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions.OrganizationCatalogErrorCodes;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Commands;

/// <summary>
/// Phase C14b (WP-0 §3.3, §3.5, §3.7; PG-045): organization list dependencies and geographic affinity overrides. OrganizationOwner only
/// (Authority <c>manage_organization_catalog</c>), Authority-anchored head commands (LIST_DEPENDENCY, OPTION_AFFINITY) through the
/// <see cref="CatalogueCommandExecutor"/>. Global (seeded) rows and canonical codes never change; items of other organizations, the same list,
/// lists outside the map and cycles are refused; stored record values are never touched. Removal is a lifecycle change (the superseded row
/// is kept as history), never a delete.
/// </summary>
public sealed class ListDependencyAndAffinityHandlers(
    IAuthorizationAuthorityClient authorityClient,
    OrganizationCatalogStateProvider stateProvider,
    CatalogueCommandExecutor executor,
    TimeProvider clock) : IGetListDependenciesHandler, IUpdateListDependenciesHandler, IGetOptionAffinitiesHandler, IUpdateOptionAffinitiesHandler
{
    public const int MaximumEntries = 5000;

    public async Task<ListDependenciesResponse> HandleAsync(RequestContext context, ListDependencyQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(query);
        await RequireCatalogPermissionAsync(context, cancellationToken).ConfigureAwait(false);
        var language = CatalogueLookupHandlers.ValidateLanguage(query.LanguageCode);
        string[] heads = [CatalogHeadKeys.ListDependency, CatalogTypeKeys.ListOption, CatalogHeadKeys.OrganizationDefaults];
        var state = await stateProvider.GetStateAsync(context.ToDelegatedUser(), context.OrganizationId, heads, context.LocalUserId, cancellationToken).ConfigureAwait(false);
        state.RequireVerified(heads);
        var reference = state.Reference!;
        language ??= CatalogueLookupHandlers.OrganizationContext(state).Defaults.DefaultLanguageCode;
        var edges = reference.GlobalDependencies.Select(d => (Row: d, Scope: CatalogRowScopes.Global)).Concat(state.Rows.Dependencies.Select(d => (Row: d, Scope: CatalogRowScopes.Organization))).ToList();
        var revision = state.HeadRevision(CatalogHeadKeys.ListDependency);
        if (query.ParentOptionListId is null || query.ChildOptionListId is null)
        {
            if (query.ParentOptionListId is not null || query.ChildOptionListId is not null)
            {
                throw new BusinessException("INVALID_REQUEST", 422, "both list ids or neither") { Reason = ErrorReason.Of("DEPENDENCY_MAP_REQUIRES_BOTH_LISTS") };
            }

            var maps = edges.GroupBy(e => (Parent: state.ListOf(e.Row.ParentOptionListItemId), Child: state.ListOf(e.Row.ChildOptionListItemId)))
                .Where(g => g.Key.Parent is not null && g.Key.Child is not null)
                .Select(g =>
                {
                    var parent = state.FindList(g.Key.Parent!.Value)!;
                    var child = state.FindList(g.Key.Child!.Value)!;
                    return new ListDependencyMapResponse(parent.OptionListId, parent.OptionListName, Scope(parent.TenantId), child.OptionListId, child.OptionListName, Scope(child.TenantId),
                        g.Count(e => e.Scope == CatalogRowScopes.Global), g.Count(e => e.Scope == CatalogRowScopes.Organization));
                })
                .OrderBy(m => m.ParentListName, StringComparer.Ordinal).ThenBy(m => m.ChildListName, StringComparer.Ordinal).ToList();
            return new ListDependenciesResponse(revision, maps, [], null);
        }

        var parentList = state.FindList(query.ParentOptionListId.Value) ?? throw new BusinessException("NOT_FOUND", 404, "option list not found");
        var childList = state.FindList(query.ChildOptionListId.Value) ?? throw new BusinessException("NOT_FOUND", 404, "option list not found");
        string LabelOf(Guid itemId)
        {
            var item = state.FindListItem(itemId);
            return item is null ? string.Empty
                : item.CountryId is { } c ? reference.Label(CatalogTypeKeys.Country, c, language, item.OptionDisplayText).Label
                : item.AdministrativeDivisionId is { } d ? reference.Label(CatalogTypeKeys.AdministrativeDivision, d, language, item.OptionDisplayText).Label
                : item.OptionDisplayText;
        }

        var rows = edges.Where(e => state.ListOf(e.Row.ParentOptionListItemId) == parentList.OptionListId && state.ListOf(e.Row.ChildOptionListItemId) == childList.OptionListId)
            .OrderBy(e => LabelOf(e.Row.ParentOptionListItemId), StringComparer.CurrentCulture).ThenBy(e => e.Row.DependencySortOrder).ThenBy(e => e.Row.ListOptionDependencyId)
            .Select(e => new ListOptionDependencyResponse(e.Row.ListOptionDependencyId, e.Row.ParentOptionListItemId, state.FindListItem(e.Row.ParentOptionListItemId)?.OptionKey ?? string.Empty, LabelOf(e.Row.ParentOptionListItemId),
                e.Row.ChildOptionListItemId, state.FindListItem(e.Row.ChildOptionListItemId)?.OptionKey ?? string.Empty, LabelOf(e.Row.ChildOptionListItemId), e.Row.DependencySortOrder, e.Scope,
                state.ResolveListItem(e.Row.ChildOptionListItemId).StatusCode ?? OptionAvailabilityStatuses.DisabledByOrganization))
            .ToList();
        var binding = CatalogCursor.Binding(context.LocalUserId, context.OrganizationId, CatalogHeadKeys.ListDependency, revision, parentList.OptionListId.ToString("N"), childList.OptionListId.ToString("N"), language);
        var size = CatalogCursor.PageSize(query.PageSize);
        var offset = CatalogCursor.Decode(query.Cursor, binding);
        return new ListDependenciesResponse(revision, [], [.. rows.Skip(offset).Take(size)], offset + size < rows.Count ? CatalogCursor.Encode(offset + size, binding) : null);
    }

    public Task<ListDependenciesResponse> HandleAsync(RequestContext context, UpdateListDependenciesRequest request, long expectedPolicyRevision, string idempotencyKey, CancellationToken cancellationToken) =>
        executor.AuditRefusalsAsync(context, AuditActions.OrganizationListDependencyUpdated, () => UpdateDependenciesCoreAsync(context, request, expectedPolicyRevision, idempotencyKey, cancellationToken));
    private async Task<ListDependenciesResponse> UpdateDependenciesCoreAsync(RequestContext context, UpdateListDependenciesRequest request, long expectedPolicyRevision, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var entries = (request.Dependencies ?? []).ToList();
        if (entries.Count > MaximumEntries || entries.Any(e => e is null || e.ParentOptionListItemId == Guid.Empty || e.ChildOptionListItemId == Guid.Empty || e.DependencySortOrder < 0)
            || entries.GroupBy(e => (e.ParentOptionListItemId, e.ChildOptionListItemId)).Any(g => g.Count() > 1))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "distinct dependencies with non-negative sort orders are required") { Reason = ErrorReason.Of("DEPENDENCIES_INVALID").Number("maxCount", MaximumEntries) };
        }

        var reason = CatalogueValidation.Reason(request.ReasonText, required: true);
        await RequireCatalogPermissionAsync(context, cancellationToken).ConfigureAwait(false);
        var expected = new Dictionary<string, long>(request.ExpectedHeadRevisions ?? new Dictionary<string, long>(), StringComparer.Ordinal) { [CatalogHeadKeys.ListDependency] = expectedPolicyRevision };
        string[] heads = [CatalogHeadKeys.ListDependency, CatalogTypeKeys.ListOption];
        var digest = CatalogueCommandExecutor.RequestDigest(new { request.ParentOptionListId, request.ChildOptionListId, entries = entries.OrderBy(e => e.ParentOptionListItemId).ThenBy(e => e.ChildOptionListItemId), reason, expected = expected.OrderBy(e => e.Key, StringComparer.Ordinal) });
        var outcome = await executor.ExecuteAsync(context, idempotencyKey, digest, heads, (state, changeId) => Task.FromResult(PlanDependencies(context, state, changeId, request, entries, reason, expected)), cancellationToken).ConfigureAwait(false);
        if (outcome.NoChange)
        {
            throw new BusinessException(Codes.CatalogNoChange, 422, "the change does not change anything");
        }

        return await HandleAsync(context, new ListDependencyQuery(request.ParentOptionListId, request.ChildOptionListId, null, null, null), cancellationToken).ConfigureAwait(false);
    }

    private CatalogueCommandPlan? PlanDependencies(RequestContext context, OrganizationCatalogState state, Guid changeId, UpdateListDependenciesRequest request, List<ListDependencyEntryRequest> entries, string? reason, IReadOnlyDictionary<string, long> expected)
    {
        var reference = state.Reference!;
        var parentList = state.FindList(request.ParentOptionListId);
        var childList = state.FindList(request.ChildOptionListId);
        if (parentList is null || childList is null)
        {
            throw new BusinessException("NOT_FOUND", 404, "option list not found");
        }

        if (parentList.OptionListId == childList.OptionListId)
        {
            throw new BusinessException(Codes.DependencyScopeInvalid, 422, "parent and child lists must differ") { Reason = ErrorReason.Of("PARENT_AND_CHILD_SAME_LIST") };
        }

        foreach (var e in entries)
        {
            if (state.ListOf(e.ParentOptionListItemId) != parentList.OptionListId || state.ListOf(e.ChildOptionListItemId) != childList.OptionListId)
            {
                throw new BusinessException(Codes.DependencyScopeInvalid, 422, "a dependency names an item outside the map's lists");
            }
        }

        if (reference.GlobalDependencies.Any(g => entries.Any(e => e.ParentOptionListItemId == g.ParentOptionListItemId && e.ChildOptionListItemId == g.ChildOptionListItemId)))
        {
            throw new BusinessException(Codes.DependencyScopeInvalid, 422, "global dependencies are read-only") { Reason = ErrorReason.Of("GLOBAL_DEPENDENCY_READ_ONLY") };
        }

        var inMap = state.Rows.Dependencies.Where(d => state.ListOf(d.ParentOptionListItemId) == parentList.OptionListId && state.ListOf(d.ChildOptionListItemId) == childList.OptionListId).ToList();
        var now = clock.GetUtcNow();
        var retired = new List<Guid>();
        var added = new List<ListOptionDependency>();
        int addedCount = 0, removedCount = 0, reorderedCount = 0;
        foreach (var existing in inMap)
        {
            var wanted = entries.FirstOrDefault(e => e.ParentOptionListItemId == existing.ParentOptionListItemId && e.ChildOptionListItemId == existing.ChildOptionListItemId);
            if (wanted is null)
            {
                retired.Add(existing.ListOptionDependencyId);
                removedCount++;
            }
            else if (wanted.DependencySortOrder != existing.DependencySortOrder)
            {
                retired.Add(existing.ListOptionDependencyId);
                added.Add(NewDependency(context, changeId, wanted, existing.DependencyRevision + 1, now));
                reorderedCount++;
            }
        }

        foreach (var e in entries.Where(e => !inMap.Any(d => d.ParentOptionListItemId == e.ParentOptionListItemId && d.ChildOptionListItemId == e.ChildOptionListItemId)))
        {
            added.Add(NewDependency(context, changeId, e, 1, now));
            addedCount++;
        }

        if (retired.Count == 0 && added.Count == 0)
        {
            return null;
        }

        var candidate = state.Rows.Dependencies.Where(d => !retired.Contains(d.ListOptionDependencyId)).Concat(added).ToList();
        var itemLists = new Dictionary<Guid, Guid>();
        var lists = new Dictionary<Guid, DependencyListScope>();
        foreach (var d in reference.GlobalDependencies.Concat(candidate))
        {
            foreach (var item in new[] { d.ParentOptionListItemId, d.ChildOptionListItemId })
            {
                if (state.ListOf(item) is { } list && state.FindList(list) is { } found)
                {
                    itemLists[item] = list;
                    lists[list] = new DependencyListScope(list, found.TenantId);
                }
            }
        }

        var violations = ListDependencyRules.Validate([.. reference.GlobalDependencies.Concat(candidate).Select(d => new DependencyEdge(d.ParentOptionListItemId, d.ChildOptionListItemId, d.TenantId))], itemLists, lists);
        if (violations.Count > 0)
        {
            throw CatalogueValidation.FromViolation(violations[0]);
        }

        var rows = state.Rows with { Dependencies = candidate };
        return new CatalogueCommandPlan(AuthorityKinds.ListDependencyUpdate, CatalogChangeKinds.ListDependencies, state.Heads.Keys.ToList(),
            new Dictionary<string, Integrity.Catalogs.OrganizationCatalogBodyV1>(StringComparer.Ordinal) { [CatalogHeadKeys.ListDependency] = OrganizationCatalogBodyBuilder.Build(CatalogHeadKeys.ListDependency, rows, reference) },
            new OrganizationCatalogStagedRows([], [], added, [], null, [], [], retired, []), reason, expected,
            [new CatalogueAuditEntry(AuditActions.OrganizationListDependencyUpdated, "organization list dependencies changed",
                new { parentOptionListId = parentList.OptionListId, childOptionListId = childList.OptionListId, addedDependencyCount = addedCount, removedDependencyCount = removedCount, reorderedDependencyCount = reorderedCount, catalogHeadRevision = state.HeadRevision(CatalogHeadKeys.ListDependency) + 1, authorityCommandId = changeId },
                "option_list", parentList.OptionListId)]);
    }

    public async Task<OptionAffinitiesResponse> HandleAsync(RequestContext context, OptionAffinityQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(query);
        if (!CatalogTypeKeys.AffinityEntries.Contains(query.CatalogTypeKey, StringComparer.Ordinal))
        {
            throw CatalogueErrors.TypeUnknown();
        }

        await RequireCatalogPermissionAsync(context, cancellationToken).ConfigureAwait(false);
        string[] heads = [CatalogHeadKeys.OptionAffinity, CatalogTypeKeys.ListOption];
        var state = await stateProvider.GetStateAsync(context.ToDelegatedUser(), context.OrganizationId, heads, context.LocalUserId, cancellationToken).ConfigureAwait(false);
        state.RequireVerified(heads);
        var reference = state.Reference!;
        var rows = reference.GlobalAffinities.Select(a => (Row: a, Scope: CatalogRowScopes.Global)).Concat(state.Rows.Affinities.Select(a => (Row: a, Scope: CatalogRowScopes.Organization)))
            .Where(a => a.Row.CatalogTypeKey == query.CatalogTypeKey)
            .Select(a =>
            {
                var id = CatalogTypedReferences.Read(a.Row)?.EntryId ?? Guid.Empty;
                var key = query.CatalogTypeKey == CatalogTypeKeys.ListOption ? state.FindListItem(id)?.OptionKey : reference.Find(query.CatalogTypeKey, id)?.Key;
                return new OptionAffinityResponse(a.Row.OptionGeographicAffinityId, a.Row.CatalogTypeKey, id, key ?? string.Empty,
                    a.Row.AffinityCountryId is { } c ? reference.Find(CatalogTypeKeys.Country, c)?.Key : null, a.Row.AffinityGeographicRegionId is { } r ? reference.Find(CatalogTypeKeys.Region, r)?.Key : null,
                    a.Row.AffinityPriority, a.Scope);
            })
            .OrderBy(a => a.AffinityScope, StringComparer.Ordinal).ThenBy(a => a.OptionKey, StringComparer.Ordinal).ThenBy(a => a.OptionGeographicAffinityId).ToList();
        var revision = state.HeadRevision(CatalogHeadKeys.OptionAffinity);
        var binding = CatalogCursor.Binding(context.LocalUserId, context.OrganizationId, CatalogHeadKeys.OptionAffinity, revision, query.CatalogTypeKey);
        var size = CatalogCursor.PageSize(query.PageSize);
        var offset = CatalogCursor.Decode(query.Cursor, binding);
        return new OptionAffinitiesResponse(query.CatalogTypeKey, revision, [.. rows.Skip(offset).Take(size)], offset + size < rows.Count ? CatalogCursor.Encode(offset + size, binding) : null);
    }

    public Task<OptionAffinitiesResponse> HandleAsync(RequestContext context, UpdateOptionAffinitiesRequest request, long expectedPolicyRevision, string idempotencyKey, CancellationToken cancellationToken) =>
        executor.AuditRefusalsAsync(context, AuditActions.OrganizationOptionAffinityUpdated, () => UpdateAffinitiesCoreAsync(context, request, expectedPolicyRevision, idempotencyKey, cancellationToken));
    private async Task<OptionAffinitiesResponse> UpdateAffinitiesCoreAsync(RequestContext context, UpdateOptionAffinitiesRequest request, long expectedPolicyRevision, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        if (!CatalogTypeKeys.AffinityEntries.Contains(request.CatalogTypeKey, StringComparer.Ordinal))
        {
            throw CatalogueErrors.TypeUnknown();
        }

        var entries = (request.Affinities ?? []).ToList();
        if (entries.Count > MaximumEntries || entries.Any(e => e is null || e.CatalogOptionId == Guid.Empty || (e.CountryCode is null) == (e.RegionCode is null) || e.AffinityPriority < 0)
            || entries.GroupBy(e => (e.CatalogOptionId, e.CountryCode, e.RegionCode)).Any(g => g.Count() > 1))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "distinct affinities, each with exactly one of a country or a region") { Reason = ErrorReason.Of("AFFINITIES_INVALID").Number("maxCount", MaximumEntries) };
        }

        var reason = CatalogueValidation.Reason(request.ReasonText, required: true);
        await RequireCatalogPermissionAsync(context, cancellationToken).ConfigureAwait(false);
        var expected = new Dictionary<string, long>(request.ExpectedHeadRevisions ?? new Dictionary<string, long>(), StringComparer.Ordinal) { [CatalogHeadKeys.OptionAffinity] = expectedPolicyRevision };
        string[] heads = [CatalogHeadKeys.OptionAffinity, CatalogTypeKeys.ListOption];
        var digest = CatalogueCommandExecutor.RequestDigest(new { request.CatalogTypeKey, entries = entries.OrderBy(e => e.CatalogOptionId).ThenBy(e => e.CountryCode, StringComparer.Ordinal).ThenBy(e => e.RegionCode, StringComparer.Ordinal), reason, expected = expected.OrderBy(e => e.Key, StringComparer.Ordinal) });
        var outcome = await executor.ExecuteAsync(context, idempotencyKey, digest, heads, (state, changeId) => Task.FromResult(PlanAffinities(context, state, changeId, request.CatalogTypeKey, entries, reason, expected)), cancellationToken).ConfigureAwait(false);
        if (outcome.NoChange)
        {
            throw new BusinessException(Codes.CatalogNoChange, 422, "the change does not change anything");
        }

        return await HandleAsync(context, new OptionAffinityQuery(request.CatalogTypeKey, null, null), cancellationToken).ConfigureAwait(false);
    }

    private CatalogueCommandPlan? PlanAffinities(RequestContext context, OrganizationCatalogState state, Guid changeId, string type, List<OptionAffinityEntryRequest> entries, string? reason, IReadOnlyDictionary<string, long> expected)
    {
        var reference = state.Reference!;
        var now = clock.GetUtcNow();
        var wanted = new List<(Guid Entry, Guid? Country, Guid? Region, int Priority)>();
        foreach (var e in entries)
        {
            var exists = type == CatalogTypeKeys.ListOption ? state.FindListItem(e.CatalogOptionId) is not null : reference.Find(type, e.CatalogOptionId) is not null;
            var country = e.CountryCode is null ? null : reference.FindByKey(CatalogTypeKeys.Country, e.CountryCode);
            var region = e.RegionCode is null ? null : reference.FindByKey(CatalogTypeKeys.Region, e.RegionCode);
            if (!exists || (e.CountryCode is not null && country is null) || (e.RegionCode is not null && region is null))
            {
                throw CatalogueErrors.EntryUnavailable();
            }

            wanted.Add((e.CatalogOptionId, country?.EntryId, region?.EntryId, e.AffinityPriority));
        }

        var current = state.Rows.Affinities.Where(a => a.CatalogTypeKey == type).ToList();
        var retired = new List<Guid>();
        var added = new List<OptionGeographicAffinity>();
        int addedCount = 0, removedCount = 0, changedCount = 0;
        foreach (var a in current)
        {
            var id = CatalogTypedReferences.Read(a)?.EntryId;
            var match = wanted.FirstOrDefault(w => w.Entry == id && w.Country == a.AffinityCountryId && w.Region == a.AffinityGeographicRegionId);
            if (match == default)
            {
                retired.Add(a.OptionGeographicAffinityId);
                removedCount++;
            }
            else if (match.Priority != a.AffinityPriority)
            {
                retired.Add(a.OptionGeographicAffinityId);
                added.Add(NewAffinity(context, changeId, type, match, a.AffinityRevision + 1));
                changedCount++;
            }
        }

        foreach (var w in wanted.Where(w => !current.Any(a => CatalogTypedReferences.Read(a)?.EntryId == w.Entry && a.AffinityCountryId == w.Country && a.AffinityGeographicRegionId == w.Region)))
        {
            added.Add(NewAffinity(context, changeId, type, w, 1));
            addedCount++;
        }

        if (retired.Count == 0 && added.Count == 0)
        {
            return null;
        }

        _ = now;
        var rows = state.Rows with { Affinities = [.. state.Rows.Affinities.Where(a => !retired.Contains(a.OptionGeographicAffinityId)), .. added] };
        return new CatalogueCommandPlan(AuthorityKinds.OptionAffinityUpdate, CatalogChangeKinds.OptionAffinities, state.Heads.Keys.ToList(),
            new Dictionary<string, Integrity.Catalogs.OrganizationCatalogBodyV1>(StringComparer.Ordinal) { [CatalogHeadKeys.OptionAffinity] = OrganizationCatalogBodyBuilder.Build(CatalogHeadKeys.OptionAffinity, rows, reference) },
            new OrganizationCatalogStagedRows([], [], [], added, null, [], [], [], retired), reason, expected,
            [new CatalogueAuditEntry(AuditActions.OrganizationOptionAffinityUpdated, "organization affinity overrides changed",
                new { catalogTypeKey = type, addedAffinityCount = addedCount, removedAffinityCount = removedCount, changedAffinityCount = changedCount, catalogHeadRevision = state.HeadRevision(CatalogHeadKeys.OptionAffinity) + 1, authorityCommandId = changeId })]);
    }

    private static ListOptionDependency NewDependency(RequestContext context, Guid changeId, ListDependencyEntryRequest entry, long revision, DateTimeOffset now) => new()
    {
        // Deterministic per change (review M-1): the id is in the canonical body, so a retried Prepare must be byte-identical.
        ListOptionDependencyId = CatalogueCommandExecutor.StagedRowId(changeId, "list_option_dependencies", entry.ParentOptionListItemId.ToString("N") + "/" + entry.ChildOptionListItemId.ToString("N")),
        ParentOptionListItemId = entry.ParentOptionListItemId,
        ChildOptionListItemId = entry.ChildOptionListItemId,
        TenantId = context.OrganizationId,
        DependencySortOrder = entry.DependencySortOrder,
        DependencyRevision = revision,
        CreatedOn = now,
        CreatedByUserId = context.LocalUserId,
        RowVersionStateName = CatalogRowVersionStates.Staged,
        StagedByOrganizationCatalogChangeId = changeId,
    };

    private static OptionGeographicAffinity NewAffinity(RequestContext context, Guid changeId, string type, (Guid Entry, Guid? Country, Guid? Region, int Priority) wanted, long revision)
    {
        var affinity = new OptionGeographicAffinity
        {
            OptionGeographicAffinityId = CatalogueCommandExecutor.StagedRowId(changeId, "option_geographic_affinities",
                string.Join("/", type, wanted.Entry.ToString("N"), wanted.Country?.ToString("N") ?? "-", wanted.Region?.ToString("N") ?? "-")),
            TenantId = context.OrganizationId,
            AffinityCountryId = wanted.Country,
            AffinityGeographicRegionId = wanted.Region,
            AffinityPriority = wanted.Priority,
            AffinityRevision = revision,
            RowVersionStateName = CatalogRowVersionStates.Staged,
            StagedByOrganizationCatalogChangeId = changeId,
        };
        CatalogTypedReferences.Write(affinity, new CatalogEntryReference(type, wanted.Entry));
        return affinity;
    }

    private static string Scope(Guid? tenantId) => tenantId is null ? CatalogRowScopes.Global : CatalogRowScopes.Organization;

    private async Task RequireCatalogPermissionAsync(RequestContext context, CancellationToken cancellationToken)
    {
        var decision = await authorityClient.CheckPermissionAsync(context.ToDelegatedUser(),
            new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.Organization, context.OrganizationId), ProtectedAction.ManageOrganizationCatalog), cancellationToken).ConfigureAwait(false);
        if (!decision.Allowed)
        {
            throw CatalogueErrors.Forbidden();
        }
    }
}
