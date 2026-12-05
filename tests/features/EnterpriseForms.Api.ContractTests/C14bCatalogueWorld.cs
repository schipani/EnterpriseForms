using System.Reflection;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Organizations;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Commands;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Lookups;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Recovery;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;
using EnterpriseForms.Application.Features.Organizations.Catalogues.State;
using EnterpriseForms.Application.Features.SecurityOperations.Incidents;
using EnterpriseForms.Application.Features.UserPreferences;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;
using EnterpriseForms.Domain.Features.UserPreferences;
using EnterpriseForms.Integrity.Catalogs;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C14b (lane L-BE-CAT) test world: the real catalogue handlers, state provider, executor and recovery service over an in-memory
/// business store (transactional: a scope works on a copy that replaces the state only on commit) and an in-memory Authority that follows the
/// head protocol with real <c>organization-catalog/v1</c> digests (single pending command per head, multi-head CAS, Committed → Finalized,
/// RecoveryBlocked, bootstrap). No Docker; not a substitute for the Authority tests or Stage B.
/// </summary>
internal sealed class C14bCatalogueWorld
{
    public static readonly Guid Organization = Guid.Parse("01a2340d-0c00-7000-8000-00000000c14b");
    public static readonly Guid OtherOrganization = Guid.Parse("01a2340d-0c00-7000-8000-00000000c14c");
    public static readonly Guid Owner = Guid.Parse("01a2340d-0c00-7000-8000-0000000000a1");
    public static readonly Guid Member = Guid.Parse("01a2340d-0c00-7000-8000-0000000000a2");

    public C14bCatalogueWorld(bool bootstrap = true)
    {
        Store = new MemoryCatalogueStore(this);
        Authority = new MemoryCatalogAuthority(this);
        Reference = new ReferenceCatalogSnapshotProvider(Store, Clock);
        StateProvider = new OrganizationCatalogStateProvider(Authority, Store, Reference, Incidents);
        Executor = new CatalogueCommandExecutor(Authority, Store, StateProvider, Incidents, Clock);
        Permissions = C14bStubs.Create<IAuthorizationAuthorityClient>(AuthorityClient);
        Readability = new FormReadability(Permissions);
        Lookups = new CatalogueLookupHandlers(StateProvider, Clock, Permissions);
        Policies = new CataloguePolicyHandlers(Permissions, Authority, Store, StateProvider, Executor, Readability, Clock);
        Lists = new ListConfigurationHandlers(Permissions, Store, StateProvider, Executor, Readability, Clock);
        Dependencies = new ListDependencyAndAffinityHandlers(Permissions, StateProvider, Executor, Clock);
        Recovery = new CatalogueRecoveryService(Authority, Store, Reference, Executor, Clock);
        BusinessStore = C14bStubs.Create<IBusinessStore>((m, a) => m.Name == nameof(IBusinessStore.BeginScopeAsync) ? Task.FromResult(BusinessScope()) : throw new NotSupportedException(m.Name));
        Settings = new RegionalSettingsHandlers(BusinessStore, Permissions, StateProvider, Executor, Clock);
        Preferences = new PreferenceHandlers(BusinessStore, StateProvider, Clock);
        if (bootstrap)
        {
            Recovery.RunOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
    }

    public TimeProvider Clock { get; } = TimeProvider.System;

    public CatalogueState State { get; set; } = new();

    public MemoryCatalogueStore Store { get; }

    public MemoryCatalogAuthority Authority { get; }

    public ReferenceCatalogSnapshotProvider Reference { get; }

    public OrganizationCatalogStateProvider StateProvider { get; }

    public CatalogueCommandExecutor Executor { get; }

    public IAuthorizationAuthorityClient Permissions { get; }

    public FormReadability Readability { get; }

    public CatalogueLookupHandlers Lookups { get; }

    public CataloguePolicyHandlers Policies { get; }

    public ListConfigurationHandlers Lists { get; }

    public ListDependencyAndAffinityHandlers Dependencies { get; }

    public CatalogueRecoveryService Recovery { get; }

    public IBusinessStore BusinessStore { get; }

    public RegionalSettingsHandlers Settings { get; }

    public PreferenceHandlers Preferences { get; }

    public List<SecurityIncidentObservation> IncidentLog { get; } = [];

    public ISecurityIncidentRecorder Incidents => new Recorder(IncidentLog);

    /// <summary>Owners (organization owner role) per organization.</summary>
    public HashSet<(Guid Organization, Guid User)> Owners { get; } = [(Organization, Owner), (OtherOrganization, Owner)];

    /// <summary>Direct grants on forms: (form, user, relation "designer" | "form_user"); team grants are recorded as SubjectKind Team.</summary>
    public List<(Guid Form, string SubjectKind, Guid Subject, string Relation)> FormGrants { get; } = [];

    public UserPreference? Preference { get; set; }

    public List<AuditEvent> BusinessAudit { get; } = [];

    public static RequestContext Context(Guid user, Guid? organization = null) =>
        new(organization ?? Organization, user, "https://issuer.test", "subject-" + user.ToString("N"), "Test user", "assertion", Guid.CreateVersion7());

    public static Guid ZoneId(string iana) => ReferenceCatalogSeed.TimeZones.Single(z => z.IanaTimeZoneId == iana).TimeZoneCatalogId;

    public static Guid LanguageId(string code) => ReferenceCatalogSeed.SupportedLanguages.Single(l => l.LanguageCode == code).SupportedLanguageId;

    public long Revision(string head, Guid? organization = null) => Authority.Heads(organization ?? Organization)[head].Revision;

    private object? AuthorityClient(MethodInfo method, object?[] args)
    {
        switch (method.Name)
        {
            case nameof(IAuthorizationAuthorityClient.CheckPermissionAsync):
            {
                var user = (DelegatedUserContext)args[0]!;
                var request = (PermissionCheckRequest)args[1]!;
                return Task.FromResult(Decide(user, request));
            }

            case nameof(IAuthorizationAuthorityClient.CheckPermissionsBatchAsync):
            {
                var user = (DelegatedUserContext)args[0]!;
                var requests = (IReadOnlyList<PermissionCheckRequest>)args[1]!;
                return Task.FromResult<IReadOnlyList<PermissionDecision>>([.. requests.Select(r => Decide(user, r))]);
            }

            case nameof(IAuthorizationAuthorityClient.GetFormAccessAsync):
            {
                var user = (DelegatedUserContext)args[0]!;
                var form = (Guid)args[2]!;
                if (!Owners.Contains((user.OrganizationId, UserOf(user))) || State.Forms.All(f => f.FormDefinitionId != form))
                {
                    throw new AuthorityClientException("NOT_REGISTERED", 404, false);
                }

                FormAccessSubjectState[] Subjects(string relation) => [.. FormGrants.Where(g => g.Form == form && g.Relation == relation).Select(g => new FormAccessSubjectState(g.SubjectKind, g.Subject))];
                return Task.FromResult(new FormAccessState(form, 1, 1, Subjects("designer"), Subjects("form_user")));
            }

            default:
                throw new NotSupportedException(method.Name);
        }
    }

    private PermissionDecision Decide(DelegatedUserContext user, PermissionCheckRequest request) =>
        new(Owners.Contains((user.OrganizationId, UserOf(user))) && request.OrganizationId == user.OrganizationId, null, 1, 1, null, Guid.CreateVersion7());

    public static Guid UserOf(DelegatedUserContext user) => new[] { Owner, Member }.First(u => user.SubjectIdentifier == "subject-" + u.ToString("N"));

    private IBusinessScope BusinessScope() => C14bStubs.Create<IBusinessScope>((m, a) => m.Name switch
    {
        nameof(IBusinessScope.FindOrganizationSettingAsync) => Task.FromResult(State.Settings.FirstOrDefault(s => s.TenantId == (Guid)a[0]!)),
        nameof(IBusinessScope.FindUserPreferenceAsync) => Task.FromResult(Preference),
        nameof(IBusinessScope.EnsureTenantAndUserProjectionAsync) => Task.CompletedTask,
        nameof(IBusinessScope.AddUserPreference) => Set(() => Preference = (UserPreference)a[0]!),
        nameof(IBusinessScope.AddAuditEvent) => Set(() => BusinessAudit.Add((AuditEvent)a[0]!)),
        nameof(IBusinessScope.CommitAsync) => Task.CompletedTask,
        nameof(IAsyncDisposable.DisposeAsync) => ValueTask.CompletedTask,
        _ => throw new NotSupportedException(m.Name),
    });

    private static object? Set(Action action)
    {
        action();
        return null;
    }

    private sealed class Recorder(List<SecurityIncidentObservation> log) : ISecurityIncidentRecorder
    {
        public Task RecordAsync(SecurityIncidentObservation observation, CancellationToken cancellationToken)
        {
            log.Add(observation);
            return Task.CompletedTask;
        }
    }
}

/// <summary>The in-memory business rows (deep-copied per scope).</summary>
internal sealed class CatalogueState
{
    public List<OrganizationCatalogOptionPolicy> Policies { get; set; } = [];

    public List<OrganizationListConfiguration> Configurations { get; set; } = [];

    public List<ListOptionDependency> Dependencies { get; set; } = [];

    public List<OptionGeographicAffinity> Affinities { get; set; } = [];

    public List<OrganizationSetting> Settings { get; set; } = [];

    public List<OrganizationCatalogChange> Changes { get; set; } = [];

    public List<OrganizationSettingCandidate> Candidates { get; set; } = [];

    public List<OptionList> Lists { get; set; } = [];

    public List<OptionListItem> Items { get; set; } = [];

    public List<FormDefinition> Forms { get; set; } = [];

    public List<FormVersion> Versions { get; set; } = [];

    public List<CatalogFieldOptionFact> FieldOptions { get; set; } = [];

    public Dictionary<Guid, string> FieldKeys { get; set; } = [];

    public List<AuditEvent> Audit { get; set; } = [];

    public CatalogueState Clone() => JsonSerializer.Deserialize<CatalogueState>(JsonSerializer.Serialize(this))!;
}

internal sealed class MemoryCatalogueStore(C14bCatalogueWorld world) : IOrganizationCatalogueStore
{
    /// <summary>A mutation applied to the loaded reference data (simulates a hostile BusinessDb edit of global rows).</summary>
    public Func<ReferenceCatalogData, ReferenceCatalogData>? ReferenceTamper { get; set; }

    /// <summary>
    /// Throws once at the switch (simulates a crash after the Authority commit and before the business switch). A lost connection is a
    /// retryable store failure (PD-1: the store translates it), so it surfaces as the committed change still being applied.
    /// </summary>
    public bool CrashAtNextSwitch { get; set; }

    /// <summary>PD-1: the next N switches fail with a deterministic (non-retryable) store error, as a constraint violation would.</summary>
    public int FailNextSwitches { get; set; }

    /// <summary>PD-1 follow-up: the change ids whose rows were released after a confirmed block.</summary>
    public List<Guid> ReleasedChanges { get; } = [];

    /// <summary>PD-1: the next staging throws this exception (once).</summary>
    public Exception? FailNextStagingWith { get; set; }

    /// <summary>When set, staging for this organization throws (simulates a missing tenant row / foreign key failure).</summary>
    public Guid? FailStagingFor { get; set; }

    /// <summary>When set, reading the rows of this organization throws (simulates a database failure for one organization).</summary>
    public Guid? FailRowsFor { get; set; }

    /// <summary>How many full organization row reads were made (verified-state cache tests).</summary>
    public int RowReads { get; set; }

    /// <summary>
    /// Re-review N-1: runs once right after the next organization row read that asks for change markers (the recovery reconciler's snapshot),
    /// after that snapshot was taken — models another transaction (the request's own switch, another worker replica) committing in between.
    /// </summary>
    public Func<Task>? AfterNextMarkedRowsRead { get; set; }

    /// <summary>Re-review m-A: runs once at the start of the next staging, before its writes — models an identical concurrent request winning.</summary>
    public Func<Task>? BeforeNextStage { get; set; }

    /// <summary>Re-review m-C: the next N switches fail with a transient (retryable, non-conflict) store failure, as an administrator shutdown would.</summary>
    public int TransientSwitchFailures { get; set; }

    /// <summary>Re-review m-D: while set, opening a business transaction fails with this exception (a store outage).</summary>
    public Exception? FailScopesWith { get; set; }

    public Task<ReferenceCatalogData> LoadReferenceCatalogAsync(CancellationToken cancellationToken)
    {
        var data = new ReferenceCatalogData(ReferenceCatalogSeed.GeographicRegions, ReferenceCatalogSeed.Countries, ReferenceCatalogSeed.AdministrativeDivisions, ReferenceCatalogSeed.SupportedLanguages,
            ReferenceCatalogSeed.TimeZones, ReferenceCatalogSeed.TimeZoneGeographicMappings, ReferenceCatalogSeed.DateFormatPresets, ReferenceCatalogSeed.NumberFormatPresets, ReferenceCatalogSeed.Names,
            ReferenceCatalogSeed.GlobalAffinities, ReferenceCatalogSeed.GlobalLists, ReferenceCatalogSeed.GlobalListItems, ReferenceCatalogSeed.GlobalDependencies);
        return Task.FromResult(ReferenceTamper?.Invoke(data) ?? data);
    }

    public async Task<OrganizationCatalogRows> LoadOrganizationRowsAsync(Guid organizationId, IReadOnlyCollection<Guid> markerChangeIds, CancellationToken cancellationToken)
    {
        if (FailRowsFor == organizationId)
        {
            throw new TimeoutException("simulated database failure");
        }

        RowReads++;
        var state = world.State.Clone();
        var rows = Rows(state, organizationId, markerChangeIds) with { RowSetStamp = Stamp(state, organizationId) };
        if (markerChangeIds.Count > 0 && AfterNextMarkedRowsRead is { } interleave)
        {
            AfterNextMarkedRowsRead = null;
            await interleave();
        }

        return rows;
    }

    /// <summary>How many row-set stamps were read (verified-state cache tests).</summary>
    public int StampReads { get; set; }

    public Task<string?> LoadRowSetStampAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        StampReads++;
        return Task.FromResult<string?>(Stamp(world.State, organizationId));
    }

    /// <summary>Every row version of the organization's headed tables in any state (the PostgreSQL adapter uses primary keys and xmin).</summary>
    private static string Stamp(CatalogueState s, Guid organizationId) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        Policies = s.Policies.Where(r => r.TenantId == organizationId),
        Configurations = s.Configurations.Where(r => r.TenantId == organizationId),
        Dependencies = s.Dependencies.Where(r => r.TenantId == organizationId),
        Affinities = s.Affinities.Where(r => r.TenantId == organizationId),
        Settings = s.Settings.Where(r => r.TenantId == organizationId),
        Changes = s.Changes.Where(r => r.TenantId == organizationId),
    })));

    public Task<(IReadOnlyList<OptionList> Lists, IReadOnlyList<OptionListItem> Items)> LoadOrganizationListsAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var rows = Rows(world.State.Clone(), organizationId, []);
        return Task.FromResult((rows.OrganizationLists, rows.OrganizationListItems));
    }

    public Task<IReadOnlyDictionary<Guid, CatalogFieldOptionFact>> FindFieldOptionsAsync(Guid organizationId, IReadOnlyCollection<Guid> fieldOptionIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, CatalogFieldOptionFact>>(Facts(world.State, organizationId, fieldOptionIds));

    public Task<IReadOnlyList<PublishedOptionForm>> LoadPublishedOptionFormsAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var state = world.State;
        return Task.FromResult<IReadOnlyList<PublishedOptionForm>>([.. state.Forms.Where(f => f.TenantId == organizationId && f.CurrentFormVersionId is not null)
            .Select(f => new PublishedOptionForm(f.FormDefinitionId, f.FormDefinitionName, f.CurrentFormVersionId!.Value, state.Versions.Single(v => v.FormVersionId == f.CurrentFormVersionId).LayoutJson,
                [.. state.FieldOptions.Where(o => o.FormDefinitionId == f.FormDefinitionId)], state.FieldKeys))]);
    }

    public Task<IReadOnlyList<OrganizationCatalogChange>> FindStagedChangesAsync(Guid organizationId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<OrganizationCatalogChange>>([.. world.State.Changes.Where(c => c.TenantId == organizationId && c.ChangeStateName == CatalogChangeStates.Staged)]);

    public Task<IReadOnlyList<OrganizationCatalogChange>> FindUnreleasedBlockedChangesAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var s = world.State;
        bool Holds(ICatalogRowVersion r, Guid id) => r.TenantId == organizationId
            && ((r.StagedByOrganizationCatalogChangeId == id && r.RowVersionStateName == CatalogRowVersionStates.Staged) || (r.RetiredByOrganizationCatalogChangeId == id && r.RowVersionStateName == CatalogRowVersionStates.Effective));
        return Task.FromResult<IReadOnlyList<OrganizationCatalogChange>>([.. s.Changes.Where(c => c.TenantId == organizationId && c.ChangeStateName == CatalogChangeStates.RecoveryBlocked
            && (s.Policies.Cast<ICatalogRowVersion>().Concat(s.Configurations).Concat(s.Dependencies).Concat(s.Affinities).Any(r => Holds(r, c.OrganizationCatalogChangeId))
                || s.Candidates.Any(k => k.OrganizationCatalogChangeId == c.OrganizationCatalogChangeId && k.CandidateStateName == OrganizationSettingCandidateStates.Staged)))]);
    }

    public Task<IReadOnlyList<Guid>> ListOrganizationIdsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Guid>>([C14bCatalogueWorld.Organization, C14bCatalogueWorld.OtherOrganization]);

    public Task<IOrganizationCatalogueScope> BeginScopeAsync(CancellationToken cancellationToken) =>
        FailScopesWith is { } failure ? Task.FromException<IOrganizationCatalogueScope>(failure) : Task.FromResult<IOrganizationCatalogueScope>(new Scope(this, world));

    private static Dictionary<Guid, CatalogFieldOptionFact> Facts(CatalogueState state, Guid organizationId, IEnumerable<Guid> ids) =>
        state.FieldOptions.Where(o => ids.Contains(o.FieldOptionId) && state.Forms.Any(f => f.FormDefinitionId == o.FormDefinitionId && f.TenantId == organizationId)).ToDictionary(o => o.FieldOptionId);

    private static OrganizationCatalogRows Rows(CatalogueState s, Guid organizationId, IReadOnlyCollection<Guid> markers)
    {
        bool Effective(ICatalogRowVersion r) => r.TenantId == organizationId && r.RowVersionStateName == CatalogRowVersionStates.Effective;
        var policies = s.Policies.Where(Effective).ToList();
        var lists = s.Lists.Where(l => l.TenantId == organizationId).ToList();
        return new OrganizationCatalogRows(organizationId, policies, [.. s.Configurations.Where(Effective)], [.. s.Dependencies.Where(Effective)], [.. s.Affinities.Where(Effective)],
            s.Settings.FirstOrDefault(x => x.TenantId == organizationId), Facts(s, organizationId, policies.Where(p => p.FieldOptionId is not null).Select(p => p.FieldOptionId!.Value)),
            lists, [.. s.Items.Where(i => lists.Any(l => l.OptionListId == i.OptionListId))],
            s.Changes.Where(c => c.TenantId == organizationId && markers.Contains(c.OrganizationCatalogChangeId) && c.ChangeStateName == CatalogChangeStates.Registered).Select(c => c.OrganizationCatalogChangeId).ToHashSet(),
            s.Changes.Where(c => c.TenantId == organizationId && markers.Contains(c.OrganizationCatalogChangeId)).ToDictionary(c => c.OrganizationCatalogChangeId, c => c.ChangeStateName));
    }

    private sealed class Scope(MemoryCatalogueStore store, C14bCatalogueWorld world) : IOrganizationCatalogueScope
    {
        private readonly CatalogueState work = world.State.Clone();

        public Task<OrganizationCatalogChange?> FindChangeByIdempotencyAsync(Guid organizationId, string idempotencyKeyDigest, CancellationToken cancellationToken) =>
            Task.FromResult(work.Changes.FirstOrDefault(c => c.TenantId == organizationId && c.IdempotencyKeyDigest == idempotencyKeyDigest));

        public Task<OrganizationCatalogChange?> FindChangeAsync(Guid organizationId, Guid organizationCatalogChangeId, CancellationToken cancellationToken) =>
            Task.FromResult(work.Changes.FirstOrDefault(c => c.TenantId == organizationId && c.OrganizationCatalogChangeId == organizationCatalogChangeId));

        public Task<OrganizationCatalogChangeRows?> LoadChangeRowsAsync(Guid organizationId, Guid id, CancellationToken cancellationToken)
        {
            var change = work.Changes.FirstOrDefault(c => c.TenantId == organizationId && c.OrganizationCatalogChangeId == id);
            return Task.FromResult(change is null ? null : new OrganizationCatalogChangeRows(change,
                [.. work.Policies.Where(p => p.StagedByOrganizationCatalogChangeId == id)], [.. work.Configurations.Where(p => p.StagedByOrganizationCatalogChangeId == id)],
                [.. work.Dependencies.Where(p => p.StagedByOrganizationCatalogChangeId == id)], [.. work.Affinities.Where(p => p.StagedByOrganizationCatalogChangeId == id)],
                work.Candidates.FirstOrDefault(c => c.OrganizationCatalogChangeId == id)));
        }

        public Task<OrganizationCatalogRows> LoadOrganizationRowsAsync(Guid organizationId, CancellationToken cancellationToken) => Task.FromResult(Rows(work, organizationId, []));

        public async Task StageAsync(OrganizationCatalogChange change, OrganizationCatalogStagedRows rows, CancellationToken cancellationToken)
        {
            if (store.BeforeNextStage is { } concurrent)
            {
                store.BeforeNextStage = null;
                await concurrent();
            }

            StageCore(change, rows);
        }

        private void StageCore(OrganizationCatalogChange change, OrganizationCatalogStagedRows rows)
        {
            if (store.FailStagingFor == change.TenantId)
            {
                throw new InvalidOperationException("simulated foreign key failure (tenant row not projected)");
            }

            if (store.FailNextStagingWith is { } failure)
            {
                store.FailNextStagingWith = null;
                throw failure;
            }

            // A primary key and the (tenant, idempotency digest) unique index are checked against every committed row, including rows a
            // concurrent transaction committed after this one's snapshot (as PostgreSQL does).
            if (work.Changes.Concat(world.State.Changes).Any(c => c.OrganizationCatalogChangeId == change.OrganizationCatalogChangeId
                    || (c.TenantId == change.TenantId && c.IdempotencyKeyDigest == change.IdempotencyKeyDigest))
                || work.Configurations.Any(c => rows.ListConfigurations.Any(r => r.OrganizationListConfigurationId == c.OrganizationListConfigurationId))
                || work.Dependencies.Any(c => rows.Dependencies.Any(r => r.ListOptionDependencyId == c.ListOptionDependencyId))
                || work.Affinities.Any(c => rows.Affinities.Any(r => r.OptionGeographicAffinityId == c.OptionGeographicAffinityId)))
            {
                throw new InvalidOperationException("simulated primary key violation");
            }

            work.Changes.Add(change);
            work.Policies.AddRange(rows.Policies);
            work.Configurations.AddRange(rows.ListConfigurations);
            work.Dependencies.AddRange(rows.Dependencies);
            work.Affinities.AddRange(rows.Affinities);
            if (rows.SettingCandidate is not null)
            {
                work.Candidates.Add(rows.SettingCandidate);
            }

            // As the PostgreSQL adapter: an Effective row already retired by another change is refused (a genuine pending condition).
            foreach (var r in work.Policies.Where(p => rows.RetiredPolicyIds.Contains(p.OrganizationCatalogOptionPolicyId)).Cast<ICatalogRowVersion>()
                         .Concat(work.Configurations.Where(c => rows.RetiredListConfigurationIds.Contains(c.OrganizationListConfigurationId)))
                         .Concat(work.Dependencies.Where(d => rows.RetiredDependencyIds.Contains(d.ListOptionDependencyId)))
                         .Concat(work.Affinities.Where(a => rows.RetiredAffinityIds.Contains(a.OptionGeographicAffinityId))))
            {
                if (r.RowVersionStateName == CatalogRowVersionStates.Effective && r.RetiredByOrganizationCatalogChangeId is { } holder && holder != change.OrganizationCatalogChangeId)
                {
                    throw new CatalogueStoreRetryableException("ROW_RETIRED_BY_PENDING_CHANGE", true);
                }
            }

            foreach (var p in work.Policies.Where(p => rows.RetiredPolicyIds.Contains(p.OrganizationCatalogOptionPolicyId)))
            {
                p.RetiredByOrganizationCatalogChangeId = change.OrganizationCatalogChangeId;
            }

            foreach (var c in work.Configurations.Where(c => rows.RetiredListConfigurationIds.Contains(c.OrganizationListConfigurationId)))
            {
                c.RetiredByOrganizationCatalogChangeId = change.OrganizationCatalogChangeId;
            }

            foreach (var d in work.Dependencies.Where(d => rows.RetiredDependencyIds.Contains(d.ListOptionDependencyId)))
            {
                d.RetiredByOrganizationCatalogChangeId = change.OrganizationCatalogChangeId;
            }

            foreach (var a in work.Affinities.Where(a => rows.RetiredAffinityIds.Contains(a.OptionGeographicAffinityId)))
            {
                a.RetiredByOrganizationCatalogChangeId = change.OrganizationCatalogChangeId;
            }
        }

        public Task SwitchAsync(Guid organizationId, Guid id, Guid? resolvedByUserId, DateTimeOffset now, CancellationToken cancellationToken)
        {
            if (store.CrashAtNextSwitch)
            {
                store.CrashAtNextSwitch = false;
                throw new CatalogueStoreRetryableException("SIMULATED_CRASH", false);
            }

            if (store.FailNextSwitches > 0)
            {
                store.FailNextSwitches--;
                throw new InvalidOperationException("simulated deterministic store failure at the switch");
            }

            if (store.TransientSwitchFailures > 0)
            {
                store.TransientSwitchFailures--;
                throw new CatalogueStoreRetryableException("STORE_TRANSIENT", false);
            }

            // PD-1: as the PostgreSQL adapter — supersede and flush first, then activate.
            var rows = work.Policies.Cast<ICatalogRowVersion>().Concat(work.Configurations).Concat(work.Dependencies).Concat(work.Affinities).ToList();
            if (CatalogRowVersions.SupersedeRetired(rows, id) > 0)
            {
                CheckUniqueness();
            }

            CatalogRowVersions.ActivateStaged(rows, id, now);

            if (work.Candidates.FirstOrDefault(c => c.OrganizationCatalogChangeId == id && c.CandidateStateName == OrganizationSettingCandidateStates.Staged) is { } candidate)
            {
                var setting = work.Settings.FirstOrDefault(s => s.TenantId == organizationId);
                if (setting is null)
                {
                    setting = new OrganizationSetting { OrganizationSettingId = Guid.CreateVersion7(), TenantId = organizationId, OrganizationSettingRevision = 0 };
                    work.Settings.Add(setting);
                }

                setting.DefaultCountryCode = candidate.DefaultCountryCode;
                setting.DefaultRegionId = candidate.DefaultRegionId;
                setting.DefaultIanaTimeZoneId = candidate.DefaultIanaTimeZoneId;
                setting.DefaultLanguageCode = candidate.DefaultLanguageCode;
                setting.DefaultDateFormatPresetKey = candidate.DefaultDateFormatPresetKey;
                setting.DefaultNumberFormatPresetKey = candidate.DefaultNumberFormatPresetKey;
                setting.OrganizationSettingRevision++;
                candidate.CandidateStateName = OrganizationSettingCandidateStates.Registered;
            }

            if (work.Changes.FirstOrDefault(c => c.OrganizationCatalogChangeId == id) is { ChangeStateName: CatalogChangeStates.Staged } change)
            {
                change.ChangeStateName = CatalogChangeStates.Registered;
            }

            return Task.CompletedTask;
        }

        public Task AbandonAsync(Guid organizationId, Guid id, Guid? resolvedByUserId, DateTimeOffset now, CancellationToken cancellationToken)
        {
            var change = work.Changes.FirstOrDefault(c => c.OrganizationCatalogChangeId == id);
            if (change is null || change.ChangeStateName != CatalogChangeStates.Staged)
            {
                return Task.CompletedTask;
            }

            foreach (var r in work.Policies.Cast<ICatalogRowVersion>().Concat(work.Configurations).Concat(work.Dependencies).Concat(work.Affinities))
            {
                if (r.RowVersionStateName == CatalogRowVersionStates.Staged && r.StagedByOrganizationCatalogChangeId == id)
                {
                    r.RowVersionStateName = CatalogRowVersionStates.Abandoned;
                }
                else if (r.RetiredByOrganizationCatalogChangeId == id)
                {
                    r.RetiredByOrganizationCatalogChangeId = null;
                }
            }

            change.ChangeStateName = CatalogChangeStates.Abandoned;
            return Task.CompletedTask;
        }

        public Task MarkRecoveryBlockedAsync(Guid organizationId, Guid id, DateTimeOffset now, CancellationToken cancellationToken)
        {
            if (work.Changes.FirstOrDefault(c => c.OrganizationCatalogChangeId == id) is { ChangeStateName: CatalogChangeStates.Staged } change)
            {
                change.ChangeStateName = CatalogChangeStates.RecoveryBlocked;
            }

            return Task.CompletedTask;
        }

        public Task ReleaseBlockedChangeRowsAsync(Guid organizationId, Guid id, DateTimeOffset now, CancellationToken cancellationToken)
        {
            store.ReleasedChanges.Add(id);
            foreach (var r in work.Policies.Cast<ICatalogRowVersion>().Concat(work.Configurations).Concat(work.Dependencies).Concat(work.Affinities).Where(r => r.TenantId == organizationId))
            {
                if (r.RowVersionStateName == CatalogRowVersionStates.Staged && r.StagedByOrganizationCatalogChangeId == id)
                {
                    r.RowVersionStateName = CatalogRowVersionStates.Abandoned;
                    r.RowVersionResolvedOn = now;
                }
                else if (r.RowVersionStateName == CatalogRowVersionStates.Effective && r.RetiredByOrganizationCatalogChangeId == id)
                {
                    r.RetiredByOrganizationCatalogChangeId = null;
                }
            }

            if (work.Candidates.FirstOrDefault(c => c.OrganizationCatalogChangeId == id && c.CandidateStateName == OrganizationSettingCandidateStates.Staged) is { } candidate)
            {
                candidate.CandidateStateName = OrganizationSettingCandidateStates.Abandoned;
            }

            return Task.CompletedTask;
        }

        public Task<bool> InsertOrganizationSettingIfAbsentAsync(Guid organizationId, string defaultCountryCode, Guid? defaultRegionId, string defaultIanaTimeZoneId, string defaultLanguageCode, string defaultDateFormatPresetKey, string defaultNumberFormatPresetKey, DateTimeOffset now, CancellationToken cancellationToken)
        {
            if (work.Settings.Any(s => s.TenantId == organizationId))
            {
                return Task.FromResult(false);
            }

            work.Settings.Add(new OrganizationSetting { OrganizationSettingId = Guid.CreateVersion7(), TenantId = organizationId, DefaultCountryCode = defaultCountryCode, DefaultRegionId = defaultRegionId, DefaultIanaTimeZoneId = defaultIanaTimeZoneId, DefaultLanguageCode = defaultLanguageCode, DefaultDateFormatPresetKey = defaultDateFormatPresetKey, DefaultNumberFormatPresetKey = defaultNumberFormatPresetKey, OrganizationSettingRevision = 1 });
            return Task.FromResult(true);
        }

        public void AddAuditEvent(AuditEvent auditEvent) => work.Audit.Add(auditEvent);

        public Task FlushAsync(CancellationToken cancellationToken)
        {
            CheckUniqueness();
            return Task.CompletedTask;
        }

        public Task CommitAsync(CancellationToken cancellationToken)
        {
            CheckUniqueness();
            world.State = work;
            return Task.CompletedTask;
        }

        /// <summary>
        /// PD-1: the partial unique indexes <c>uq_*_effective</c> and <c>uq_*_staged</c> on the natural key, checked per statement as PostgreSQL
        /// does. Within one flush the statement order is arbitrary (EF ignores filtered indexes when ordering its UPDATEs), so a row entering
        /// Effective (or Staged) collides with another row of the same natural key that holds that state now OR held it at the previous flush —
        /// the worst-case order. A switch that activates a replacement in the same flush as it supersedes the row it replaces fails here.
        /// </summary>
        private void CheckUniqueness()
        {
            var rows = NaturalRows(work).ToList();
            foreach (var entered in rows.Where(r => r.Row.RowVersionStateName is CatalogRowVersionStates.Effective or CatalogRowVersionStates.Staged
                         && (!flushed.TryGetValue((r.Table, r.Id), out var before) || before != r.Row.RowVersionStateName)))
            {
                var state = entered.Row.RowVersionStateName;
                if (rows.Any(o => o.Id != entered.Id && o.Table == entered.Table && o.Key == entered.Key
                        && (o.Row.RowVersionStateName == state || (flushed.TryGetValue((o.Table, o.Id), out var held) && held == state))))
                {
                    throw new InvalidOperationException($"simulated unique violation uq_{entered.Table}_{state.ToLowerInvariant()}");
                }
            }

            flushed = Snapshot(work);
        }

        /// <summary>The row states at the previous flush (scope start: the committed state), by table and row id.</summary>
        private Dictionary<(string Table, Guid Id), string> flushed = Snapshot(world.State);

        private static Dictionary<(string Table, Guid Id), string> Snapshot(CatalogueState state) =>
            NaturalRows(state).GroupBy(r => (r.Table, r.Id)).ToDictionary(g => g.Key, g => g.First().Row.RowVersionStateName);

        private static string Reference(ICatalogTypedReference r) =>
            $"{r.CatalogTypeKey}|{r.GeographicRegionId}|{r.CountryId}|{r.AdministrativeDivisionId}|{r.TimeZoneCatalogId}|{r.SupportedLanguageId}|{r.DateFormatPresetId}|{r.NumberFormatPresetId}|{r.OptionListItemId}|{r.FieldOptionId}";

        private static IEnumerable<(string Table, Guid Id, string Key, ICatalogRowVersion Row)> NaturalRows(CatalogueState state) =>
            state.Policies.Select(p => ("organization_catalog_option_policies", p.OrganizationCatalogOptionPolicyId, $"{p.TenantId}|{Reference(p)}", (ICatalogRowVersion)p))
                .Concat(state.Configurations.Select(c => ("organization_list_configurations", c.OrganizationListConfigurationId, $"{c.TenantId}|{c.OptionListId}", (ICatalogRowVersion)c)))
                .Concat(state.Dependencies.Select(d => ("list_option_dependencies", d.ListOptionDependencyId, $"{d.TenantId}|{d.ParentOptionListItemId}|{d.ChildOptionListItemId}", (ICatalogRowVersion)d)))
                .Concat(state.Affinities.Select(a => ("option_geographic_affinities", a.OptionGeographicAffinityId, $"{a.TenantId}|{Reference(a)}|{a.AffinityCountryId}|{a.AffinityGeographicRegionId}", (ICatalogRowVersion)a)));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>An in-memory Authority following the C14b head protocol with real organization-catalog/v1 digests.</summary>
internal sealed class MemoryCatalogAuthority(C14bCatalogueWorld world) : IOrganizationCatalogAuthority
{
    public sealed class Head
    {
        public long Revision { get; set; } = 1;

        public string State { get; set; } = OrganizationCatalogHeadStates.Finalized;

        public string CommittedDigest { get; set; } = string.Empty;

        public string? PreviousDigest { get; set; }

        public Guid? CommittedCommand { get; set; }

        public OrganizationCatalogBodyV1 Body { get; set; } = new(OrganizationCatalogTypeKeys.Region);

        public Command? Pending { get; set; }
    }

    public sealed class Command
    {
        public required AuthorityCatalogCommand View { get; set; }

        public required Dictionary<string, OrganizationCatalogBodyV1> Bodies { get; init; }
    }

    private readonly Dictionary<Guid, Dictionary<string, Head>> heads = [];
    private readonly Dictionary<Guid, Command> commands = [];

    public bool BootstrapPermitted { get; set; } = true;

    public bool FailNextFinalize { get; set; }

    /// <summary>The Authority is unreachable for head reads (outage).</summary>
    public bool Unavailable { get; set; }

    /// <summary>The next Prepare takes effect but its response is lost (AUTHORITY_UNAVAILABLE).</summary>
    public bool LoseNextPrepareResponse { get; set; }

    /// <summary>The next Commit takes effect but its response is lost (AUTHORITY_UNAVAILABLE).</summary>
    public bool LoseNextCommitResponse { get; set; }

    /// <summary>The next Commit never reaches the Authority (AUTHORITY_UNAVAILABLE; the command stays Prepared).</summary>
    public bool DropNextCommit { get; set; }

    /// <summary>The next Commit is refused: the command is abandoned (CATALOG_POLICY_CHANGED).</summary>
    public bool RefuseNextCommit { get; set; }

    /// <summary>Command reads fail this many times (the command state cannot be read back).</summary>
    public int FailCommandReads { get; set; }

    /// <summary>Abandon calls fail (unknown outcome).</summary>
    public bool FailAbandon { get; set; }

    /// <summary>Block calls never reach the Authority (the block does not arrive; the command keeps its state).</summary>
    public bool FailBlock { get; set; }

    public int Prepares { get; private set; }

    /// <summary>BL-LANG-01: the language entitlement per organization (absent = no entitlement row = unrestricted).</summary>
    public Dictionary<Guid, AuthorityLanguageEntitlement> LanguageEntitlements { get; } = [];

    /// <summary>The language codes of every accepted (enable) call, in order.</summary>
    public List<IReadOnlyList<string>> EnabledLanguageCalls { get; } = [];

    /// <summary>The next enable call fails with this refusal (null: succeeds).</summary>
    public AuthorityClientException? FailNextLanguageEnable { get; set; }

    private readonly Dictionary<string, (string Request, Guid Command)> idempotency = [];

    /// <summary>Platform Console onboarding: every head registered, ORGANIZATION_DEFAULTS from <paramref name="defaults"/> (Finalized).</summary>
    public Guid Onboard(Guid organizationId, OrganizationCatalogBodyV1 defaults)
    {
        var command = Guid.CreateVersion7();
        var map = new Dictionary<string, Head>(StringComparer.Ordinal);
        foreach (var key in OrganizationCatalogTypeKeys.All)
        {
            var body = key == OrganizationCatalogTypeKeys.OrganizationDefaults ? defaults : new OrganizationCatalogBodyV1(key);
            map[key] = new Head { Body = body, CommittedDigest = OrganizationCatalogDigestV1.DigestHex(organizationId, body), CommittedCommand = key == OrganizationCatalogTypeKeys.OrganizationDefaults ? command : null };
        }

        heads[organizationId] = map;
        return command;
    }

    public List<ReportOrganizationCatalogMismatchRequest> Reports { get; } = [];

    public List<string> Calls { get; } = [];

    /// <summary>The reason code of every block request, in order.</summary>
    public List<string> BlockReasons { get; } = [];

    public Dictionary<string, Head> Heads(Guid organizationId) => heads[organizationId];

    public bool IsBootstrapped(Guid organizationId) => heads.ContainsKey(organizationId);

    /// <summary>Simulates the Authority operator reconciliation: re-registers a head's committed body as a new Committed RECONCILIATION command.</summary>
    /// <summary>
    /// The operator reconciliation of a blocked head (the real Authority records the committed digest as the previous one); a test may name
    /// another <paramref name="previousDigest"/> (for example the pre-reconciliation rows' digest) to exercise the block rule on it.
    /// </summary>
    public Guid Reconcile(Guid organizationId, string key, string? previousDigest = null)
    {
        var head = heads[organizationId][key];
        var id = Guid.CreateVersion7();
        var now = world.Clock.GetUtcNow();
        commands[id] = new Command
        {
            View = new AuthorityCatalogCommand(id, organizationId, "RECONCILIATION", OrganizationCatalogCommandStates.Committed,
                [new AuthorityCatalogCommandHead(key, head.Revision, head.Revision + 1, previousDigest ?? head.CommittedDigest, head.CommittedDigest)], [], now, now, now, null, null, Guid.CreateVersion7()),
            Bodies = new Dictionary<string, OrganizationCatalogBodyV1> { [key] = head.Body },
        };
        head.PreviousDigest = previousDigest ?? head.CommittedDigest;
        head.Revision++;
        head.State = OrganizationCatalogHeadStates.Committed;
        head.CommittedCommand = id;
        return id;
    }

    public Task<AuthorityCatalogHeads> GetHeadsAsync(DelegatedUserContext? user, OrganizationCatalogHeadsQuery query, CancellationToken cancellationToken)
    {
        if (Unavailable)
        {
            throw new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true);
        }

        if (user is not null && user.OrganizationId != query.OrganizationId)
        {
            throw new AuthorityClientException("PERMISSION_REQUIRED", 403, false);
        }

        if (!heads.TryGetValue(query.OrganizationId, out var map))
        {
            return Task.FromResult(new AuthorityCatalogHeads(query.OrganizationId, OrganizationCatalogDigestV1.SchemeName, false, [], Guid.CreateVersion7()));
        }

        var keys = query.CatalogTypeKeys ?? OrganizationCatalogTypeKeys.All;
        return Task.FromResult(new AuthorityCatalogHeads(query.OrganizationId, OrganizationCatalogDigestV1.SchemeName, true, [.. keys.Select(k => View(k, map[k]))], Guid.CreateVersion7(), LanguageEntitlements.GetValueOrDefault(query.OrganizationId)));
    }

    public Task<AuthorityLanguageEntitlementResult> EnableLanguagesAsync(DelegatedUserContext user, EnableOrganizationLanguagesRequest request, CancellationToken cancellationToken)
    {
        Calls.Add("enable-languages");
        if (FailNextLanguageEnable is { } failure)
        {
            FailNextLanguageEnable = null;
            throw failure;
        }

        var current = LanguageEntitlements.GetValueOrDefault(request.OrganizationId);
        if (current is null)
        {
            return Task.FromResult(new AuthorityLanguageEntitlementResult(null, Guid.CreateVersion7()));
        }

        if (request.ExpectedEntitlementRevision != current.EntitlementRevision)
        {
            throw new AuthorityClientException(OrganizationCatalogErrorCodes.LanguageEntitlementRevisionStale, 409, false);
        }

        if (request.LanguageCodes.Any(c => !current.PermittedLanguageCodes.Contains(c)))
        {
            throw new AuthorityClientException(OrganizationCatalogErrorCodes.LanguageNotPermitted, 422, false);
        }

        EnabledLanguageCalls.Add(request.LanguageCodes);
        var updated = current with { AwaitingEnablementLanguageCodes = [.. current.AwaitingEnablementLanguageCodes.Except(request.LanguageCodes)], EntitlementRevision = current.EntitlementRevision + 1 };
        LanguageEntitlements[request.OrganizationId] = updated;
        return Task.FromResult(new AuthorityLanguageEntitlementResult(updated, Guid.CreateVersion7()));
    }

    public Task<AuthorityCatalogHeadBody> GetHeadBodyAsync(DelegatedUserContext? user, OrganizationCatalogHeadBodyQuery query, CancellationToken cancellationToken)
    {
        var head = heads[query.OrganizationId][query.CatalogTypeKey];
        return Task.FromResult(new AuthorityCatalogHeadBody(query.CatalogTypeKey, head.Revision, head.CommittedDigest, head.Body, head.CommittedCommand ?? Guid.Empty, OrganizationCatalogCommandStates.Finalized, Guid.CreateVersion7()));
    }

    public Task<AuthorityCatalogCommand> PrepareCommandAsync(DelegatedUserContext user, PrepareOrganizationCatalogCommandRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        Calls.Add("prepare");
        var canonical = JsonSerializer.Serialize(request);
        if (idempotency.TryGetValue(idempotencyKey, out var earlier))
        {
            return earlier.Request == canonical
                ? Task.FromResult(commands[earlier.Command].View)
                : throw new AuthorityClientException("IDEMPOTENCY_CONFLICT", 409, false);
        }

        if (!world.Owners.Contains((request.OrganizationId, C14bCatalogueWorld.UserOf(user))))
        {
            throw new AuthorityClientException(OrganizationCatalogErrorCodes.PermissionRequired, 403, false);
        }

        var map = heads.TryGetValue(request.OrganizationId, out var m) ? m : throw new AuthorityClientException(OrganizationCatalogErrorCodes.HeadMissing, 409, false);
        foreach (var expected in request.ExpectedHeadRevisions)
        {
            var head = map[expected.CatalogTypeKey];
            if (head.Pending is not null || head.State == OrganizationCatalogHeadStates.Committed)
            {
                throw new AuthorityClientException(OrganizationCatalogErrorCodes.CommandPending, 409, true);
            }

            if (head.Revision != expected.HeadRevision)
            {
                throw new AuthorityClientException(OrganizationCatalogErrorCodes.HeadRevisionStale, 412, true);
            }
        }

        var moved = request.CandidateBodies.Select(b => new AuthorityCatalogCommandHead(b.CatalogTypeKey, map[b.CatalogTypeKey].Revision, map[b.CatalogTypeKey].Revision + 1, map[b.CatalogTypeKey].CommittedDigest,
            OrganizationCatalogDigestV1.DigestHex(request.OrganizationId, b))).ToList();
        var command = new Command
        {
            View = new AuthorityCatalogCommand(request.OrganizationCatalogCommandId, request.OrganizationId, request.CommandKindName, OrganizationCatalogCommandStates.Prepared, moved, request.ExpectedHeadRevisions,
                world.Clock.GetUtcNow(), world.Clock.GetUtcNow().AddMinutes(15), null, null, null, Guid.CreateVersion7()),
            Bodies = request.CandidateBodies.ToDictionary(b => b.CatalogTypeKey),
        };
        commands[request.OrganizationCatalogCommandId] = command;
        foreach (var h in moved)
        {
            map[h.CatalogTypeKey].Pending = command;
        }

        Prepares++;
        idempotency[idempotencyKey] = (canonical, request.OrganizationCatalogCommandId);
        if (LoseNextPrepareResponse)
        {
            LoseNextPrepareResponse = false;
            throw new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true);
        }

        return Task.FromResult(command.View);
    }

    public Task<AuthorityCatalogCommand> CommitCommandAsync(DelegatedUserContext? user, Guid organizationId, Guid commandId, CancellationToken cancellationToken)
    {
        Calls.Add("commit");
        var command = commands[commandId];
        if (DropNextCommit)
        {
            DropNextCommit = false;
            throw new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true);
        }

        if (RefuseNextCommit && command.View.CommandStateName == OrganizationCatalogCommandStates.Prepared)
        {
            RefuseNextCommit = false;
            foreach (var moved in command.View.MovedHeads)
            {
                heads[organizationId][moved.CatalogTypeKey].Pending = null;
            }

            command.View = command.View with { CommandStateName = OrganizationCatalogCommandStates.Abandoned };
            throw new AuthorityClientException(OrganizationCatalogErrorCodes.PolicyChanged, 409, true);
        }

        if (command.View.CommandStateName == OrganizationCatalogCommandStates.Prepared)
        {
            foreach (var moved in command.View.MovedHeads)
            {
                var head = heads[organizationId][moved.CatalogTypeKey];
                head.PreviousDigest = head.CommittedDigest;
                head.CommittedDigest = moved.CandidatePolicyDigestHex;
                head.Revision = moved.CandidateHeadRevision;
                head.State = OrganizationCatalogHeadStates.Committed;
                head.CommittedCommand = commandId;
                head.Body = command.Bodies[moved.CatalogTypeKey];
                head.Pending = null;
            }

            command.View = command.View with { CommandStateName = OrganizationCatalogCommandStates.Committed, CommittedOn = world.Clock.GetUtcNow() };
        }

        if (LoseNextCommitResponse)
        {
            LoseNextCommitResponse = false;
            throw new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true);
        }

        return Task.FromResult(command.View);
    }

    public Task<AuthorityCatalogCommand> FinalizeCommandAsync(Guid commandId, FinalizeOrganizationCatalogCommandRequest request, CancellationToken cancellationToken)
    {
        Calls.Add("finalize:workload");
        Assert.Equal(commandId, request.FinalizeMarkerCommandId);
        if (FailNextFinalize)
        {
            FailNextFinalize = false;
            throw new HttpRequestException("simulated lost finalize");
        }

        var command = commands[commandId];
        foreach (var moved in command.View.MovedHeads)
        {
            var head = heads[request.OrganizationId][moved.CatalogTypeKey];
            if (request.ObservedDigests.Single(d => d.CatalogTypeKey == moved.CatalogTypeKey).PolicyDigestHex != moved.CandidatePolicyDigestHex)
            {
                throw new AuthorityClientException(OrganizationCatalogErrorCodes.SwitchUnverified, 409, false);
            }

            head.State = OrganizationCatalogHeadStates.Finalized;
            head.PreviousDigest = null;
        }

        command.View = command.View with { CommandStateName = OrganizationCatalogCommandStates.Finalized };
        return Task.FromResult(command.View);
    }

    public Task<AuthorityCatalogCommand> AbandonCommandAsync(Guid commandId, AbandonOrganizationCatalogCommandRequest request, CancellationToken cancellationToken)
    {
        Calls.Add("abandon");
        if (FailAbandon)
        {
            throw new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true);
        }

        var command = commands[commandId];
        if (command.View.CommandStateName == OrganizationCatalogCommandStates.Prepared)
        {
            foreach (var moved in command.View.MovedHeads)
            {
                heads[request.OrganizationId][moved.CatalogTypeKey].Pending = null;
            }

            command.View = command.View with { CommandStateName = OrganizationCatalogCommandStates.Abandoned };
        }

        return Task.FromResult(command.View);
    }

    public Task<AuthorityCatalogCommand> BlockCommandAsync(Guid commandId, BlockOrganizationCatalogCommandRequest request, CancellationToken cancellationToken)
    {
        Calls.Add("block");
        if (FailBlock)
        {
            throw new HttpRequestException("simulated lost block");
        }

        BlockReasons.Add(request.ReasonCode);
        var command = commands[commandId];
        if (command.View.CommandStateName == OrganizationCatalogCommandStates.RecoveryBlocked)
        {
            return Task.FromResult(command.View);
        }

        // As the Authority (review M-2 b, c): observed digests equal to the committed or previous digest change nothing — except that with
        // reason CHANGE_RECORD_MISSING (the command can never be switched) or RECONCILIATION_UNVERIFIED (a failed operator reconciliation
        // rebuild) only the committed digest does.
        var previousAcceptable = request.ReasonCode is not ("CHANGE_RECORD_MISSING" or "RECONCILIATION_UNVERIFIED" or "SWITCH_FAILED");
        if (command.View.MovedHeads.All(m => request.ObservedDigests.Single(o => o.CatalogTypeKey == m.CatalogTypeKey).PolicyDigestHex is var d
                && (d == m.CandidatePolicyDigestHex || (previousAcceptable && d == m.PreviousPolicyDigestHex))))
        {
            return Task.FromResult(command.View);
        }

        foreach (var moved in command.View.MovedHeads)
        {
            heads[request.OrganizationId][moved.CatalogTypeKey].State = OrganizationCatalogHeadStates.RecoveryBlocked;
        }

        command.View = command.View with { CommandStateName = OrganizationCatalogCommandStates.RecoveryBlocked };
        return Task.FromResult(command.View);
    }

    public Task<AuthorityCatalogCommand> GetCommandAsync(DelegatedUserContext? user, Guid organizationId, Guid commandId, CancellationToken cancellationToken)
    {
        if (FailCommandReads > 0)
        {
            FailCommandReads--;
            throw new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true);
        }

        return commands.TryGetValue(commandId, out var c) ? Task.FromResult(c.View) : throw new AuthorityClientException("NOT_REGISTERED", 404, false);
    }

    public Task<AuthorityCatalogHead> ReportIntegrityMismatchAsync(ReportOrganizationCatalogMismatchRequest request, CancellationToken cancellationToken)
    {
        Reports.Add(request);
        var head = heads[request.OrganizationId][request.CatalogTypeKey];
        // As the Authority (ReportMismatchAsync): a Committed head's Committed command is blocked too, with every head it moved.
        if (head.State == OrganizationCatalogHeadStates.Committed && head.CommittedCommand is { } committedId && commands.TryGetValue(committedId, out var committed)
            && committed.View.CommandStateName == OrganizationCatalogCommandStates.Committed)
        {
            foreach (var moved in committed.View.MovedHeads)
            {
                heads[request.OrganizationId][moved.CatalogTypeKey].State = OrganizationCatalogHeadStates.RecoveryBlocked;
            }

            committed.View = committed.View with { CommandStateName = OrganizationCatalogCommandStates.RecoveryBlocked };
        }

        head.State = OrganizationCatalogHeadStates.RecoveryBlocked;
        return Task.FromResult(View(request.CatalogTypeKey, head));
    }

    public Task<AuthorityCatalogHeads> BootstrapHeadsAsync(BootstrapOrganizationCatalogueHeadsRequest request, CancellationToken cancellationToken)
    {
        if (!BootstrapPermitted)
        {
            throw new AuthorityClientException(OrganizationCatalogErrorCodes.BootstrapNotPermitted, 403, false);
        }

        if (heads.ContainsKey(request.OrganizationId))
        {
            throw new AuthorityClientException(OrganizationCatalogErrorCodes.AlreadyBootstrapped, 409, false);
        }

        var map = new Dictionary<string, Head>(StringComparer.Ordinal);
        foreach (var key in OrganizationCatalogTypeKeys.All)
        {
            var body = key switch
            {
                OrganizationCatalogTypeKeys.OrganizationDefaults => request.OrganizationDefaultsBody,
                OrganizationCatalogTypeKeys.ListDependency when request.ListDependencyBody is not null => request.ListDependencyBody,
                OrganizationCatalogTypeKeys.OptionAffinity when request.OptionAffinityBody is not null => request.OptionAffinityBody,
                _ => new OrganizationCatalogBodyV1(key),
            };
            map[key] = new Head { Body = body, CommittedDigest = OrganizationCatalogDigestV1.DigestHex(request.OrganizationId, body) };
        }

        heads[request.OrganizationId] = map;
        return GetHeadsAsync(null, new OrganizationCatalogHeadsQuery(request.OrganizationId), cancellationToken);
    }

    private static AuthorityCatalogHead View(string key, Head head) => new(key, head.State, head.Revision, head.CommittedDigest, head.CommittedCommand, head.PreviousDigest,
        OrganizationCatalogHeadProvenances.Command, null,
        head.Pending is { } p && p.View.CommandStateName == OrganizationCatalogCommandStates.Prepared ? new AuthorityPendingCatalogCommand(p.View.OrganizationCatalogCommandId, p.View.CommandStateName, head.Revision + 1, string.Empty, p.View.PreparedOn, p.View.ExpiresOn) : null);
}

/// <summary>A DispatchProxy stub (only the members a test uses).</summary>
public class C14bStub<T> : DispatchProxy
    where T : class
{
    public Func<MethodInfo, object?[], object?> Handler { get; set; } = (method, _) => throw new NotSupportedException(method.Name);

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args ?? []);
}

internal static class C14bStubs
{
    public static T Create<T>(Func<MethodInfo, object?[], object?> handler)
        where T : class
    {
        var proxy = DispatchProxy.Create<T, C14bStub<T>>();
        ((C14bStub<T>)(object)proxy).Handler = handler;
        return proxy;
    }
}
