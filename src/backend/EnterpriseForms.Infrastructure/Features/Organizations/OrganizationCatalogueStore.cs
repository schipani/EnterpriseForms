using System.Data;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Identity;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace EnterpriseForms.Infrastructure.Features.Organizations;

/// <summary>
/// Phase C14b: the business PostgreSQL adapter of the Organizations catalogue feature. Reads are untrusted inputs to verification (the
/// Application verifies them against the compiled reference digests and the Authority heads); writes insert row versions and move only the
/// row-version state columns the schema guard admits (never DELETE, never an edit of a written version). Organization reads take one
/// REPEATABLE READ snapshot so rows and finalize markers are mutually consistent (CM-1).
/// </summary>
public sealed class OrganizationCatalogueStore(IDbContextFactory<BusinessDbContext> contextFactory) : IOrganizationCatalogueStore
{
    public async Task<ReferenceCatalogData> LoadReferenceCatalogAsync(CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        var globalLists = await context.Set<OptionList>().AsNoTracking().Where(l => l.TenantId == null && l.ListScopeName == OptionListScopes.Global).ToListAsync(cancellationToken).ConfigureAwait(false);
        var globalListIds = globalLists.Select(l => l.OptionListId).ToList();
        var data = new ReferenceCatalogData(
            await context.Set<GeographicRegion>().AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false),
            await context.Set<Country>().AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false),
            await context.Set<AdministrativeDivision>().AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false),
            await context.Set<SupportedLanguage>().AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false),
            await context.Set<CatalogTimeZone>().AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false),
            await context.Set<TimeZoneGeographicMapping>().AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false),
            await context.Set<DateFormatPreset>().AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false),
            await context.Set<NumberFormatPreset>().AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false),
            await context.Set<ReferenceCatalogName>().AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false),
            await context.Set<OptionGeographicAffinity>().AsNoTracking().Where(a => a.TenantId == null).ToListAsync(cancellationToken).ConfigureAwait(false),
            globalLists,
            await context.Set<OptionListItem>().AsNoTracking().Where(i => globalListIds.Contains(i.OptionListId)).ToListAsync(cancellationToken).ConfigureAwait(false),
            await context.Set<ListOptionDependency>().AsNoTracking().Where(d => d.TenantId == null).ToListAsync(cancellationToken).ConfigureAwait(false));
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return data;
    }

    public async Task<OrganizationCatalogRows> LoadOrganizationRowsAsync(Guid organizationId, IReadOnlyCollection<Guid> markerChangeIds, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        var rows = await ReadRowsAsync(context, organizationId, markerChangeIds, tracking: false, cancellationToken).ConfigureAwait(false);
        // The stamp is read in the same snapshot as the rows, so a cached verification is bound to exactly the rows it verified.
        var stamp = await StampAsync(context, organizationId, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return rows with { RowSetStamp = stamp };
    }

    /// <inheritdoc/>
    public async Task<string?> LoadRowSetStampAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await StampAsync(context, organizationId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Every row version of the organization's headed tables, in any state, identified by its primary key and its PostgreSQL row version
    /// (<c>xmin</c>: any UPDATE writes a new tuple with a new value; an INSERT or DELETE changes the set). Parameterized; one round trip.
    /// </summary>
    private static async Task<string> StampAsync(BusinessDbContext context, Guid organizationId, CancellationToken cancellationToken) =>
        await context.Database.SqlQuery<string>($"""
            SELECT md5(coalesce(string_agg(row_stamp_text, '|' ORDER BY row_stamp_text), '')) AS "Value" FROM (
              SELECT 'p:' || organization_catalog_option_policy_id::text || ':' || xmin::text AS row_stamp_text FROM organization_catalog_option_policies WHERE tenant_id = {organizationId}
              UNION ALL SELECT 'c:' || organization_list_configuration_id::text || ':' || xmin::text FROM organization_list_configurations WHERE tenant_id = {organizationId}
              UNION ALL SELECT 'd:' || list_option_dependency_id::text || ':' || xmin::text FROM list_option_dependencies WHERE tenant_id = {organizationId}
              UNION ALL SELECT 'a:' || option_geographic_affinity_id::text || ':' || xmin::text FROM option_geographic_affinities WHERE tenant_id = {organizationId}
              UNION ALL SELECT 's:' || organization_setting_id::text || ':' || xmin::text FROM organization_settings WHERE tenant_id = {organizationId}
              UNION ALL SELECT 'g:' || organization_catalog_change_id::text || ':' || xmin::text FROM organization_catalog_changes WHERE tenant_id = {organizationId}
            ) organization_row_versions
            """).SingleAsync(cancellationToken).ConfigureAwait(false);

    public async Task<(IReadOnlyList<OptionList> Lists, IReadOnlyList<OptionListItem> Items)> LoadOrganizationListsAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        var lists = await context.Set<OptionList>().AsNoTracking().Where(l => l.TenantId == organizationId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var listIds = lists.Select(l => l.OptionListId).ToList();
        var items = listIds.Count == 0 ? [] : await context.Set<OptionListItem>().AsNoTracking().Where(i => listIds.Contains(i.OptionListId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return (lists, items);
    }

    public async Task<IReadOnlyDictionary<Guid, CatalogFieldOptionFact>> FindFieldOptionsAsync(Guid organizationId, IReadOnlyCollection<Guid> fieldOptionIds, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await FieldOptionFactsAsync(context, organizationId, fieldOptionIds, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyDictionary<string, int>?> CountExplicitPreferencesAsync(Guid organizationId, string catalogTypeKey, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var preferences = context.Set<Domain.Features.UserPreferences.UserPreference>().AsNoTracking().Where(p => p.TenantId == organizationId);
        const string Explicit = "Explicit";
        var keys = catalogTypeKey switch
        {
            Domain.Features.Organizations.CatalogTypeKeys.TimeZone => preferences.Where(p => p.TimeZonePreferenceMode == Explicit).Select(p => p.IanaTimeZoneId),
            Domain.Features.Organizations.CatalogTypeKeys.DateFormat => preferences.Where(p => p.DateFormatPreferenceMode == Explicit).Select(p => p.DateFormatPresetKey),
            Domain.Features.Organizations.CatalogTypeKeys.NumberFormat => preferences.Where(p => p.NumberFormatPreferenceMode == Explicit).Select(p => p.NumberFormatPresetKey),
            Domain.Features.Organizations.CatalogTypeKeys.Language => preferences.Where(p => p.LanguagePreferenceMode == Explicit).Select(p => p.LanguageCode),
            _ => null,
        };
        if (keys is null)
        {
            return null;
        }

        var counts = await keys.Where(k => k != null).GroupBy(k => k!).Select(g => new { Key = g.Key, Count = g.Count() }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return counts.ToDictionary(c => c.Key, c => c.Count, StringComparer.Ordinal);
    }

    public async Task<IReadOnlyList<PublishedOptionForm>> LoadPublishedOptionFormsAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var forms = await context.Set<FormDefinition>().AsNoTracking()
            .Where(f => f.TenantId == organizationId && f.CurrentFormVersionId != null && f.LifecycleStatus != "Deleted")
            .Select(f => new { f.FormDefinitionId, f.FormDefinitionName, VersionId = f.CurrentFormVersionId!.Value })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var versionIds = forms.Select(f => f.VersionId).ToList();
        var layouts = await context.Set<FormVersion>().AsNoTracking().Where(v => versionIds.Contains(v.FormVersionId))
            .Select(v => new { v.FormVersionId, v.FormDefinitionId, v.LayoutJson }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var formIds = forms.Select(f => f.FormDefinitionId).ToList();
        var options = await (from o in context.Set<FieldOption>().AsNoTracking()
                             join d in context.Set<FieldDefinition>().AsNoTracking() on o.FieldDefinitionId equals d.FieldDefinitionId
                             where formIds.Contains(d.FormDefinitionId)
                             select new CatalogFieldOptionFact(o.FieldOptionId, o.FieldDefinitionId, d.FormDefinitionId, o.OptionKey, o.OptionDisplayText, o.OptionSortOrder, o.IsActive, o.OptionListItemId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var byForm = options.ToLookup(o => o.FormDefinitionId);
        var keys = await context.Set<FieldDefinition>().AsNoTracking().Where(d => formIds.Contains(d.FormDefinitionId))
            .Select(d => new { d.FormDefinitionId, d.FieldDefinitionId, d.FieldKey }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var keysByForm = keys.ToLookup(k => k.FormDefinitionId);
        return [.. forms.Join(layouts, f => f.VersionId, v => v.FormVersionId, (f, v) => (f, v))
            .Where(x => x.v.FormDefinitionId == x.f.FormDefinitionId)
            .Select(x => new PublishedOptionForm(x.f.FormDefinitionId, x.f.FormDefinitionName, x.v.FormVersionId, x.v.LayoutJson, [.. byForm[x.f.FormDefinitionId]], keysByForm[x.f.FormDefinitionId].ToDictionary(k => k.FieldDefinitionId, k => k.FieldKey)))];
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> LoadPublishedLayoutHistoryAsync(Guid organizationId, IReadOnlyCollection<Guid> formDefinitionIds, CancellationToken cancellationToken)
    {
        var ids = formDefinitionIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<string>>();
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        // Tenant ownership through the form definition; only versions up to the current published one (never a newer, not yet current row).
        var layouts = await (from f in context.Set<FormDefinition>().AsNoTracking()
                             join current in context.Set<FormVersion>().AsNoTracking() on f.CurrentFormVersionId equals current.FormVersionId
                             join v in context.Set<FormVersion>().AsNoTracking() on f.FormDefinitionId equals v.FormDefinitionId
                             where f.TenantId == organizationId && ids.Contains(f.FormDefinitionId) && f.LifecycleStatus != "Deleted"
                                 && current.FormDefinitionId == f.FormDefinitionId && v.VersionNumber <= current.VersionNumber
                             orderby v.VersionNumber
                             select new { f.FormDefinitionId, v.LayoutJson })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return layouts.GroupBy(l => l.FormDefinitionId).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Select(l => l.LayoutJson)]);
    }

    public async Task<IReadOnlyList<OrganizationCatalogChange>> FindStagedChangesAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.Set<OrganizationCatalogChange>().AsNoTracking()
            .Where(c => c.TenantId == organizationId && c.ChangeStateName == CatalogChangeStates.Staged)
            .OrderBy(c => c.ChangeStagedOn).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<OrganizationCatalogChange>> FindUnreleasedBlockedChangesAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        const string Staged = CatalogRowVersionStates.Staged;
        const string Effective = CatalogRowVersionStates.Effective;
        return await context.Set<OrganizationCatalogChange>().AsNoTracking()
            .Where(c => c.TenantId == organizationId && c.ChangeStateName == CatalogChangeStates.RecoveryBlocked
                && (context.Set<OrganizationCatalogOptionPolicy>().Any(r => r.TenantId == organizationId
                        && ((r.StagedByOrganizationCatalogChangeId == c.OrganizationCatalogChangeId && r.RowVersionStateName == Staged) || (r.RetiredByOrganizationCatalogChangeId == c.OrganizationCatalogChangeId && r.RowVersionStateName == Effective)))
                    || context.Set<OrganizationListConfiguration>().Any(r => r.TenantId == organizationId
                        && ((r.StagedByOrganizationCatalogChangeId == c.OrganizationCatalogChangeId && r.RowVersionStateName == Staged) || (r.RetiredByOrganizationCatalogChangeId == c.OrganizationCatalogChangeId && r.RowVersionStateName == Effective)))
                    || context.Set<ListOptionDependency>().Any(r => r.TenantId == organizationId
                        && ((r.StagedByOrganizationCatalogChangeId == c.OrganizationCatalogChangeId && r.RowVersionStateName == Staged) || (r.RetiredByOrganizationCatalogChangeId == c.OrganizationCatalogChangeId && r.RowVersionStateName == Effective)))
                    || context.Set<OptionGeographicAffinity>().Any(r => r.TenantId == organizationId
                        && ((r.StagedByOrganizationCatalogChangeId == c.OrganizationCatalogChangeId && r.RowVersionStateName == Staged) || (r.RetiredByOrganizationCatalogChangeId == c.OrganizationCatalogChangeId && r.RowVersionStateName == Effective)))
                    || context.Set<OrganizationSettingCandidate>().Any(k => k.TenantId == organizationId && k.OrganizationCatalogChangeId == c.OrganizationCatalogChangeId && k.CandidateStateName == OrganizationSettingCandidateStates.Staged)))
            .OrderBy(c => c.ChangeStagedOn).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Guid>> ListOrganizationIdsAsync(CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.Set<Tenant>().AsNoTracking().OrderBy(t => t.TenantId).Select(t => t.TenantId).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IOrganizationCatalogueScope> BeginScopeAsync(CancellationToken cancellationToken)
    {
        var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
            return new Scope(context, transaction);
        }
        catch (Exception ex) when (Retryable(ex) is { } retryable)
        {
            await context.DisposeAsync().ConfigureAwait(false);
            throw retryable;
        }
        catch
        {
            await context.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// PD-1: the store failures that are expected to pass on a retry, translated for the Application (which cannot see Npgsql): serialization
    /// failure, deadlock and lock timeout (a concurrent writer on the same rows; the worker's recovery switching the same change) and transient
    /// connection failures. Review m-C: server-side transient states reported as a <c>PostgresException</c> are transient too (never counted
    /// toward the recovery SWITCH_FAILED block, never an incident): class 08 connection exceptions, class 53 insufficient resources (53300 too
    /// many connections), 57P01 administrator shutdown, 57P02 crash shutdown, 57P03 cannot connect now and 57P05 idle session timeout.
    /// Everything else — a unique, check or foreign key violation, a guard trigger refusal — is returned as null and propagates unchanged: a
    /// deterministic failure the caller must surface as a server failure, never as a pending change.
    /// </summary>
    internal static CatalogueStoreRetryableException? Retryable(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case CatalogueStoreRetryableException:
                    return null;
                case DbUpdateConcurrencyException:
                    return new CatalogueStoreRetryableException("CONCURRENT_UPDATE", true, exception);
                case Npgsql.PostgresException postgres when postgres.SqlState is "40001" or "40P01" or "55P03":
                    return new CatalogueStoreRetryableException("CONCURRENT_UPDATE", true, exception);
                case Npgsql.PostgresException postgres when IsTransientServerState(postgres.SqlState):
                    return new CatalogueStoreRetryableException("STORE_TRANSIENT", false, exception);
                case Npgsql.PostgresException:
                    return null;
                case Npgsql.NpgsqlException { IsTransient: true }:
                    return new CatalogueStoreRetryableException("STORE_TRANSIENT", false, exception);
            }
        }

        return null;
    }

    /// <summary>Review m-C: the SQLSTATEs of transient server-side conditions (see <see cref="Retryable"/>).</summary>
    internal static bool IsTransientServerState(string? sqlState) =>
        sqlState is { Length: 5 } && (sqlState.StartsWith("08", StringComparison.Ordinal) || sqlState.StartsWith("53", StringComparison.Ordinal) || sqlState is "57P01" or "57P02" or "57P03" or "57P05");

    private static async Task<T> TranslateAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (Retryable(ex) is { } retryable)
        {
            throw retryable;
        }
    }

    private static async Task TranslateAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (Retryable(ex) is { } retryable)
        {
            throw retryable;
        }
    }

    private static async Task<OrganizationCatalogRows> ReadRowsAsync(BusinessDbContext context, Guid organizationId, IReadOnlyCollection<Guid> markerChangeIds, bool tracking, CancellationToken cancellationToken)
    {
        IQueryable<T> Q<T>() where T : class => tracking ? context.Set<T>() : context.Set<T>().AsNoTracking();
        var policies = await Q<OrganizationCatalogOptionPolicy>().Where(p => p.TenantId == organizationId && p.RowVersionStateName == CatalogRowVersionStates.Effective).ToListAsync(cancellationToken).ConfigureAwait(false);
        var configurations = await Q<OrganizationListConfiguration>().Where(c => c.TenantId == organizationId && c.RowVersionStateName == CatalogRowVersionStates.Effective).ToListAsync(cancellationToken).ConfigureAwait(false);
        var dependencies = await Q<ListOptionDependency>().Where(d => d.TenantId == organizationId && d.RowVersionStateName == CatalogRowVersionStates.Effective).ToListAsync(cancellationToken).ConfigureAwait(false);
        var affinities = await Q<OptionGeographicAffinity>().Where(a => a.TenantId == organizationId && a.RowVersionStateName == CatalogRowVersionStates.Effective).ToListAsync(cancellationToken).ConfigureAwait(false);
        var setting = await Q<OrganizationSetting>().FirstOrDefaultAsync(s => s.TenantId == organizationId, cancellationToken).ConfigureAwait(false);
        var lists = await Q<OptionList>().Where(l => l.TenantId == organizationId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var listIds = lists.Select(l => l.OptionListId).ToList();
        var items = await Q<OptionListItem>().Where(i => listIds.Contains(i.OptionListId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var fieldOptionIds = policies.Where(p => p.FieldOptionId != null).Select(p => p.FieldOptionId!.Value).ToList();
        var fieldOptions = await FieldOptionFactsAsync(context, organizationId, fieldOptionIds, cancellationToken).ConfigureAwait(false);
        var markerIds = markerChangeIds.ToList();
        var changes = markerIds.Count == 0 ? [] : await context.Set<OrganizationCatalogChange>().AsNoTracking()
            .Where(c => c.TenantId == organizationId && markerIds.Contains(c.OrganizationCatalogChangeId))
            .Select(c => new { c.OrganizationCatalogChangeId, c.ChangeStateName }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new OrganizationCatalogRows(organizationId, policies, configurations, dependencies, affinities, setting, fieldOptions, lists, items,
            changes.Where(c => c.ChangeStateName == CatalogChangeStates.Registered).Select(c => c.OrganizationCatalogChangeId).ToHashSet(),
            changes.ToDictionary(c => c.OrganizationCatalogChangeId, c => c.ChangeStateName));
    }

    private static async Task<IReadOnlyDictionary<Guid, CatalogFieldOptionFact>> FieldOptionFactsAsync(BusinessDbContext context, Guid organizationId, IReadOnlyCollection<Guid> fieldOptionIds, CancellationToken cancellationToken)
    {
        if (fieldOptionIds.Count == 0)
        {
            return new Dictionary<Guid, CatalogFieldOptionFact>();
        }

        var ids = fieldOptionIds.Distinct().ToList();
        var facts = await (from o in context.Set<FieldOption>().AsNoTracking()
                           join d in context.Set<FieldDefinition>().AsNoTracking() on o.FieldDefinitionId equals d.FieldDefinitionId
                           join f in context.Set<FormDefinition>().AsNoTracking() on d.FormDefinitionId equals f.FormDefinitionId
                           where ids.Contains(o.FieldOptionId) && f.TenantId == organizationId
                           select new CatalogFieldOptionFact(o.FieldOptionId, o.FieldDefinitionId, d.FormDefinitionId, o.OptionKey, o.OptionDisplayText, o.OptionSortOrder, o.IsActive, o.OptionListItemId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return facts.ToDictionary(f => f.FieldOptionId);
    }

    private sealed class Scope(BusinessDbContext context, IDbContextTransaction transaction) : IOrganizationCatalogueScope
    {
        private bool committed;

        // Review m-C: every read of a scope translates transient store failures too (a dropped connection during the switch's verification read
        // is retryable, never counted as a deterministic switch failure).
        public Task<OrganizationCatalogChange?> FindChangeByIdempotencyAsync(Guid organizationId, string idempotencyKeyDigest, CancellationToken cancellationToken) =>
            TranslateAsync(() => context.Set<OrganizationCatalogChange>().FirstOrDefaultAsync(c => c.TenantId == organizationId && c.IdempotencyKeyDigest == idempotencyKeyDigest, cancellationToken));

        public Task<OrganizationCatalogChange?> FindChangeAsync(Guid organizationId, Guid organizationCatalogChangeId, CancellationToken cancellationToken) =>
            TranslateAsync(() => context.Set<OrganizationCatalogChange>().FirstOrDefaultAsync(c => c.TenantId == organizationId && c.OrganizationCatalogChangeId == organizationCatalogChangeId, cancellationToken));

        public Task<OrganizationCatalogChangeRows?> LoadChangeRowsAsync(Guid organizationId, Guid organizationCatalogChangeId, CancellationToken cancellationToken) =>
            TranslateAsync(() => LoadChangeRowsCoreAsync(organizationId, organizationCatalogChangeId, cancellationToken));

        private async Task<OrganizationCatalogChangeRows?> LoadChangeRowsCoreAsync(Guid organizationId, Guid organizationCatalogChangeId, CancellationToken cancellationToken)
        {
            var change = await FindChangeAsync(organizationId, organizationCatalogChangeId, cancellationToken).ConfigureAwait(false);
            if (change is null)
            {
                return null;
            }

            var id = (Guid?)organizationCatalogChangeId;
            return new OrganizationCatalogChangeRows(change,
                await context.Set<OrganizationCatalogOptionPolicy>().Where(p => p.TenantId == organizationId && p.StagedByOrganizationCatalogChangeId == id).ToListAsync(cancellationToken).ConfigureAwait(false),
                await context.Set<OrganizationListConfiguration>().Where(c => c.TenantId == organizationId && c.StagedByOrganizationCatalogChangeId == id).ToListAsync(cancellationToken).ConfigureAwait(false),
                await context.Set<ListOptionDependency>().Where(d => d.TenantId == organizationId && d.StagedByOrganizationCatalogChangeId == id).ToListAsync(cancellationToken).ConfigureAwait(false),
                await context.Set<OptionGeographicAffinity>().Where(a => a.TenantId == organizationId && a.StagedByOrganizationCatalogChangeId == id).ToListAsync(cancellationToken).ConfigureAwait(false),
                await context.Set<OrganizationSettingCandidate>().FirstOrDefaultAsync(c => c.TenantId == organizationId && c.OrganizationCatalogChangeId == organizationCatalogChangeId, cancellationToken).ConfigureAwait(false));
        }

        public Task<OrganizationCatalogRows> LoadOrganizationRowsAsync(Guid organizationId, CancellationToken cancellationToken) =>
            TranslateAsync(() => ReadRowsAsync(context, organizationId, [], tracking: true, cancellationToken));

        public Task StageAsync(OrganizationCatalogChange change, OrganizationCatalogStagedRows rows, CancellationToken cancellationToken) =>
            TranslateAsync(() => StageCoreAsync(change, rows, cancellationToken));

        private async Task StageCoreAsync(OrganizationCatalogChange change, OrganizationCatalogStagedRows rows, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(change);
            ArgumentNullException.ThrowIfNull(rows);
            context.Add(change);
            context.AddRange(rows.Policies);
            context.AddRange(rows.ListConfigurations);
            context.AddRange(rows.Dependencies);
            context.AddRange(rows.Affinities);
            if (rows.SettingCandidate is not null)
            {
                context.Add(rows.SettingCandidate);
            }

            // Retirement marks (the guard admits setting retired_by on an Effective row; Superseded happens only at the switch).
            await RetireAsync(context.Set<OrganizationCatalogOptionPolicy>(), change.TenantId, rows.RetiredPolicyIds, p => p.OrganizationCatalogOptionPolicyId, change.OrganizationCatalogChangeId, cancellationToken).ConfigureAwait(false);
            await RetireAsync(context.Set<OrganizationListConfiguration>(), change.TenantId, rows.RetiredListConfigurationIds, c => c.OrganizationListConfigurationId, change.OrganizationCatalogChangeId, cancellationToken).ConfigureAwait(false);
            await RetireAsync(context.Set<ListOptionDependency>(), change.TenantId, rows.RetiredDependencyIds, d => d.ListOptionDependencyId, change.OrganizationCatalogChangeId, cancellationToken).ConfigureAwait(false);
            await RetireAsync(context.Set<OptionGeographicAffinity>(), change.TenantId, rows.RetiredAffinityIds, a => a.OptionGeographicAffinityId, change.OrganizationCatalogChangeId, cancellationToken).ConfigureAwait(false);
        }

        public Task SwitchAsync(Guid organizationId, Guid organizationCatalogChangeId, Guid? resolvedByUserId, DateTimeOffset now, CancellationToken cancellationToken) =>
            TranslateAsync(() => SwitchCoreAsync(organizationId, organizationCatalogChangeId, resolvedByUserId, now, cancellationToken));

        private async Task SwitchCoreAsync(Guid organizationId, Guid organizationCatalogChangeId, Guid? resolvedByUserId, DateTimeOffset now, CancellationToken cancellationToken)
        {
            // No change record (hostile removal): nothing is switched; the caller's verification then fails and blocks (never throws, never loops).
            var change = await FindChangeAsync(organizationId, organizationCatalogChangeId, cancellationToken).ConfigureAwait(false);
            if (change is null)
            {
                return;
            }

            // PD-1: two phases, flushed in order inside the transaction. The rows the change retires are superseded and WRITTEN first; only then
            // do its staged rows become Effective. The partial unique indexes on the Effective natural key (uq_*_effective) are checked per
            // statement and EF orders the UPDATEs of one SaveChanges arbitrarily (it ignores filtered indexes when ordering), so a replacement
            // with the same natural key (a reordered dependency, a re-toggled policy, a re-saved list configuration or affinity) collided with
            // the row it replaces whenever its activation ran first, and the head stayed Committed forever.
            var rows = new List<ICatalogRowVersion>();
            rows.AddRange(await RowsOfChangeAsync(context.Set<OrganizationCatalogOptionPolicy>(), organizationId, organizationCatalogChangeId, cancellationToken).ConfigureAwait(false));
            rows.AddRange(await RowsOfChangeAsync(context.Set<OrganizationListConfiguration>(), organizationId, organizationCatalogChangeId, cancellationToken).ConfigureAwait(false));
            rows.AddRange(await RowsOfChangeAsync(context.Set<ListOptionDependency>(), organizationId, organizationCatalogChangeId, cancellationToken).ConfigureAwait(false));
            rows.AddRange(await RowsOfChangeAsync(context.Set<OptionGeographicAffinity>(), organizationId, organizationCatalogChangeId, cancellationToken).ConfigureAwait(false));
            if (CatalogRowVersions.SupersedeRetired(rows, organizationCatalogChangeId) > 0)
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            CatalogRowVersions.ActivateStaged(rows, organizationCatalogChangeId, now);
            var candidate = await context.Set<OrganizationSettingCandidate>().FirstOrDefaultAsync(c => c.TenantId == organizationId && c.OrganizationCatalogChangeId == organizationCatalogChangeId, cancellationToken).ConfigureAwait(false);
            if (candidate is not null && candidate.CandidateStateName == OrganizationSettingCandidateStates.Staged)
            {
                var setting = await context.Set<OrganizationSetting>().FirstOrDefaultAsync(s => s.TenantId == organizationId, cancellationToken).ConfigureAwait(false);
                if (setting is null)
                {
                    setting = new OrganizationSetting { OrganizationSettingId = Guid.CreateVersion7(), TenantId = organizationId, OrganizationSettingRevision = 0, SettingCreatedOn = now, SettingCreatedByUserId = candidate.CandidateStagedByUserId };
                    context.Add(setting);
                }

                setting.DefaultCountryCode = candidate.DefaultCountryCode;
                setting.DefaultRegionId = candidate.DefaultRegionId;
                setting.DefaultIanaTimeZoneId = candidate.DefaultIanaTimeZoneId;
                setting.DefaultLanguageCode = candidate.DefaultLanguageCode;
                setting.DefaultDateFormatPresetKey = candidate.DefaultDateFormatPresetKey;
                setting.DefaultNumberFormatPresetKey = candidate.DefaultNumberFormatPresetKey;
                setting.OrganizationSettingRevision++;
                setting.EffectiveOrganizationCatalogChangeId = organizationCatalogChangeId;
                setting.SettingModifiedOn = now;
                setting.SettingModifiedByUserId = candidate.CandidateStagedByUserId;
                candidate.CandidateStateName = OrganizationSettingCandidateStates.Registered;
                candidate.CandidateResolvedOn = now;
            }

            if (change.ChangeStateName == CatalogChangeStates.Staged)
            {
                change.ChangeStateName = CatalogChangeStates.Registered;
                change.ChangeResolvedOn = now;
                change.ChangeResolvedByUserId = resolvedByUserId;
                change.AuthoritySecurityCommandId ??= organizationCatalogChangeId;
            }

            // Flush inside the (uncommitted) transaction so the caller's verification read sees exactly what readers will see.
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        public Task AbandonAsync(Guid organizationId, Guid organizationCatalogChangeId, Guid? resolvedByUserId, DateTimeOffset now, CancellationToken cancellationToken) =>
            TranslateAsync(() => AbandonCoreAsync(organizationId, organizationCatalogChangeId, resolvedByUserId, now, cancellationToken));

        private async Task AbandonCoreAsync(Guid organizationId, Guid organizationCatalogChangeId, Guid? resolvedByUserId, DateTimeOffset now, CancellationToken cancellationToken)
        {
            var change = await FindChangeAsync(organizationId, organizationCatalogChangeId, cancellationToken).ConfigureAwait(false);
            if (change is null || change.ChangeStateName != CatalogChangeStates.Staged)
            {
                return;
            }

            var id = (Guid?)organizationCatalogChangeId;
            await AbandonRowsAsync(context.Set<OrganizationCatalogOptionPolicy>(), organizationId, id, now, cancellationToken).ConfigureAwait(false);
            await AbandonRowsAsync(context.Set<OrganizationListConfiguration>(), organizationId, id, now, cancellationToken).ConfigureAwait(false);
            await AbandonRowsAsync(context.Set<ListOptionDependency>(), organizationId, id, now, cancellationToken).ConfigureAwait(false);
            await AbandonRowsAsync(context.Set<OptionGeographicAffinity>(), organizationId, id, now, cancellationToken).ConfigureAwait(false);
            var candidate = await context.Set<OrganizationSettingCandidate>().FirstOrDefaultAsync(c => c.TenantId == organizationId && c.OrganizationCatalogChangeId == organizationCatalogChangeId, cancellationToken).ConfigureAwait(false);
            if (candidate is not null && candidate.CandidateStateName == OrganizationSettingCandidateStates.Staged)
            {
                candidate.CandidateStateName = OrganizationSettingCandidateStates.Abandoned;
                candidate.CandidateResolvedOn = now;
            }

            change.ChangeStateName = CatalogChangeStates.Abandoned;
            change.ChangeResolvedOn = now;
            change.ChangeResolvedByUserId = resolvedByUserId;
        }

        public async Task MarkRecoveryBlockedAsync(Guid organizationId, Guid organizationCatalogChangeId, DateTimeOffset now, CancellationToken cancellationToken)
        {
            var change = await FindChangeAsync(organizationId, organizationCatalogChangeId, cancellationToken).ConfigureAwait(false);
            if (change is not null && change.ChangeStateName == CatalogChangeStates.Staged)
            {
                change.ChangeStateName = CatalogChangeStates.RecoveryBlocked;
                change.ChangeResolvedOn = now;
            }
        }

        public Task ReleaseBlockedChangeRowsAsync(Guid organizationId, Guid organizationCatalogChangeId, DateTimeOffset now, CancellationToken cancellationToken) =>
            TranslateAsync(async () =>
            {
                var id = (Guid?)organizationCatalogChangeId;
                await AbandonRowsAsync(context.Set<OrganizationCatalogOptionPolicy>(), organizationId, id, now, cancellationToken).ConfigureAwait(false);
                await AbandonRowsAsync(context.Set<OrganizationListConfiguration>(), organizationId, id, now, cancellationToken).ConfigureAwait(false);
                await AbandonRowsAsync(context.Set<ListOptionDependency>(), organizationId, id, now, cancellationToken).ConfigureAwait(false);
                await AbandonRowsAsync(context.Set<OptionGeographicAffinity>(), organizationId, id, now, cancellationToken).ConfigureAwait(false);
                var candidate = await context.Set<OrganizationSettingCandidate>().FirstOrDefaultAsync(c => c.TenantId == organizationId && c.OrganizationCatalogChangeId == organizationCatalogChangeId, cancellationToken).ConfigureAwait(false);
                if (candidate is not null && candidate.CandidateStateName == OrganizationSettingCandidateStates.Staged)
                {
                    candidate.CandidateStateName = OrganizationSettingCandidateStates.Abandoned;
                    candidate.CandidateResolvedOn = now;
                }
            });

        public async Task<bool> InsertOrganizationSettingIfAbsentAsync(Guid organizationId, string defaultCountryCode, Guid? defaultRegionId, string defaultIanaTimeZoneId, string defaultLanguageCode, string defaultDateFormatPresetKey, string defaultNumberFormatPresetKey, DateTimeOffset now, CancellationToken cancellationToken)
        {
            if (await context.Set<OrganizationSetting>().AnyAsync(s => s.TenantId == organizationId, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            context.Add(new OrganizationSetting
            {
                OrganizationSettingId = Guid.CreateVersion7(),
                TenantId = organizationId,
                DefaultCountryCode = defaultCountryCode,
                DefaultRegionId = defaultRegionId,
                DefaultIanaTimeZoneId = defaultIanaTimeZoneId,
                DefaultLanguageCode = defaultLanguageCode,
                DefaultDateFormatPresetKey = defaultDateFormatPresetKey,
                DefaultNumberFormatPresetKey = defaultNumberFormatPresetKey,
                OrganizationSettingRevision = 1,
                SettingCreatedOn = now,
                SettingCreatedByUserId = Guid.Empty,
                SettingModifiedOn = now,
                SettingModifiedByUserId = Guid.Empty,
            });
            return true;
        }

        public void AddAuditEvent(AuditEvent auditEvent) => context.Add(auditEvent);

        public Task CommitAsync(CancellationToken cancellationToken) => TranslateAsync(async () =>
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            committed = true;
        });

        public Task FlushAsync(CancellationToken cancellationToken) => TranslateAsync(() => context.SaveChangesAsync(cancellationToken));

        /// <summary>
        /// Review M-2 (the PX-C14-1 pattern of <c>BusinessStore</c>): the transaction and the context — and so the pooled connection — are
        /// disposed even when the rollback throws (for example on a broken connection); the rollback failure itself is not masked.
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            try
            {
                if (!committed)
                {
                    await transaction.RollbackAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                try
                {
                    await transaction.DisposeAsync().ConfigureAwait(false);
                }
                finally
                {
                    await context.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        private static async Task RetireAsync<T>(DbSet<T> set, Guid organizationId, IReadOnlyCollection<Guid> ids, Func<T, Guid> key, Guid changeId, CancellationToken cancellationToken)
            where T : class, ICatalogRowVersion
        {
            if (ids.Count == 0)
            {
                return;
            }

            var rows = await set.Where(r => r.TenantId == organizationId && r.RowVersionStateName == CatalogRowVersionStates.Effective).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var row in rows.Where(r => ids.Contains(key(r))))
            {
                if (row.RetiredByOrganizationCatalogChangeId is not null && row.RetiredByOrganizationCatalogChangeId != changeId)
                {
                    // Another pending change holds this row: a genuine pending condition (retryable), never a server failure.
                    throw new CatalogueStoreRetryableException("ROW_RETIRED_BY_PENDING_CHANGE", true);
                }

                row.RetiredByOrganizationCatalogChangeId = changeId;
            }
        }

        private static async Task<List<T>> RowsOfChangeAsync<T>(DbSet<T> set, Guid organizationId, Guid changeId, CancellationToken cancellationToken)
            where T : class, ICatalogRowVersion
        {
            var id = (Guid?)changeId;
            return await set.Where(r => r.TenantId == organizationId && (r.StagedByOrganizationCatalogChangeId == id || r.RetiredByOrganizationCatalogChangeId == id)).ToListAsync(cancellationToken).ConfigureAwait(false);
        }

        private static async Task AbandonRowsAsync<T>(DbSet<T> set, Guid organizationId, Guid? changeId, DateTimeOffset now, CancellationToken cancellationToken)
            where T : class, ICatalogRowVersion
        {
            foreach (var row in await set.Where(r => r.TenantId == organizationId && (r.StagedByOrganizationCatalogChangeId == changeId || r.RetiredByOrganizationCatalogChangeId == changeId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                if (row.RowVersionStateName == CatalogRowVersionStates.Staged && row.StagedByOrganizationCatalogChangeId == changeId)
                {
                    row.RowVersionStateName = CatalogRowVersionStates.Abandoned;
                    row.RowVersionResolvedOn = now;
                }
                else if (row.RowVersionStateName == CatalogRowVersionStates.Effective && row.RetiredByOrganizationCatalogChangeId == changeId)
                {
                    row.RetiredByOrganizationCatalogChangeId = null;
                }
            }
        }
    }
}
