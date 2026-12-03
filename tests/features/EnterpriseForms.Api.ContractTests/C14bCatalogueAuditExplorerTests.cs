using System.Reflection;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Audit.Explorer;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;
using EnterpriseForms.Domain.Features.Identity;
using Xunit;
using W = EnterpriseForms.Api.ContractTests.C14bCatalogueWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C14b AC-C14b-10 (WP-0 §3.8): the catalogue audit events written by the real catalogue commands (in the in-memory catalogue world)
/// are read back through the audit explorer's list and detail handlers: present, tenant-scoped, ordered, shown as ids/codes/counts
/// only, with the owner's reason text withheld, and Denied outcomes visible. The Authority, PostgreSQL and the browser are Stage B.
/// </summary>
public sealed class C14bCatalogueAuditExplorerTests
{
    private const string ReasonSentinel = "SENT-OWNER-REASON-TEXT";
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly CatalogLookupQuery Lookup = new(null, true, false, null, null);
    private static readonly Guid Auditor = Guid.CreateVersion7();

    private static RequestContext OwnerContext => W.Context(W.Owner);

    private static RequestContext MemberContext => W.Context(W.Member);

    [Fact]
    public async Task CatalogueAuditEventsAreReturnedByTheExplorerWithoutFreeTextAndTenantScoped()
    {
        var world = new W();

        // Successful: bulk disable, single disable, single re-enable, list default, regional settings.
        var zones = (await ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None)).EffectiveOptions!;
        var halifax = zones.Single(o => o.Key == "America/Halifax").Id;
        var winnipeg = zones.Single(o => o.Key == "America/Winnipeg").Id;
        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.TimeZone, new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(halifax, false), new CatalogOptionPolicyChange(winnipeg, false)], ReasonSentinel), world.Revision(CatalogTypeKeys.TimeZone), "a-1", None);
        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.TimeZone, new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(halifax, true)], ReasonSentinel), world.Revision(CatalogTypeKeys.TimeZone), "a-2", None);

        var countries = ReferenceCatalogSeed.GlobalLists.Single(l => l.GlobalListKey == "countries").OptionListId;
        var provinces = ReferenceCatalogSeed.GlobalLists.Single(l => l.GlobalListKey == "administrative_divisions_ca").OptionListId;
        var canada = ReferenceCatalogSeed.GlobalListItems.Single(i => i.OptionListId == countries && i.OptionKey == "ca").OptionListItemId;
        var children = await ((IGetListOptionsHandler)world.Lookups).HandleAsync(MemberContext, provinces, canada, Lookup, None);
        var ontario = children.EffectiveOptions.Single(o => o.Key.EndsWith("on", StringComparison.OrdinalIgnoreCase)).Id;
        var lists = await world.Lists.HandleAsync(OwnerContext, None);
        await world.Lists.HandleAsync(OwnerContext, new UpdateListConfigurationRequest(provinces, true, ontario, null, new Dictionary<string, long> { [CatalogTypeKeys.ListOption] = lists.ListOptionPolicyRevision }), lists.PolicyRevision, "a-3", None);
        await world.Settings.UpdateAsync(OwnerContext, new UpdateOrganizationSettingsRequest("CA", "America/Halifax", "en", "iso-24h", "en-ca"), world.Revision(CatalogHeadKeys.OrganizationDefaults), None);

        // Refused: forbidden policy change, stale head, forbidden settings, dependency with an invalid reason, forbidden affinity change.
        var germany = ReferenceCatalogSeed.Countries.Single(c => c.CountryCode == "DE").CountryId;
        var change = new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(germany, false)], ReasonSentinel);
        await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(MemberContext, CatalogTypeKeys.Country, change, world.Revision(CatalogTypeKeys.Country), "d-1", None));
        await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, change, world.Revision(CatalogTypeKeys.Country) + 3, "d-2", None));
        await Assert.ThrowsAsync<BusinessException>(() => world.Settings.UpdateAsync(MemberContext, new UpdateOrganizationSettingsRequest("CA", "America/Toronto", "en", "iso-24h", "en-ca"), 1, None));
        await Assert.ThrowsAsync<BusinessException>(() => world.Dependencies.HandleAsync(OwnerContext, new UpdateListDependenciesRequest(Guid.CreateVersion7(), Guid.CreateVersion7(), [], " "), 1, "d-3", None));
        await Assert.ThrowsAsync<BusinessException>(() => ((IUpdateOptionAffinitiesHandler)world.Dependencies).HandleAsync(MemberContext, new UpdateOptionAffinitiesRequest(CatalogTypeKeys.Country, [], ReasonSentinel), world.Revision(CatalogHeadKeys.OptionAffinity), "d-4", None));

        // The commands' events (this organization) plus an event of another organization that must never be served.
        var written = world.State.Audit.Where(a => a.TenantId == W.Organization).ToList();
        var sequence = 0L;
        var stamped = written.Select(a => Copy(a, ++sequence)).ToList();
        var foreign = Copy(written.First(), 99, W.OtherOrganization);
        var explorer = new ExplorerWorld([.. stamped, foreign]);
        var handlers = explorer.Handlers();
        var context = new RequestContext(W.Organization, Auditor, "https://issuer.test", "auditor", "Ada Auditor", "assertion", Guid.CreateVersion7());

        var items = new List<AuditExplorerEventResponse>();
        string? cursor = null;
        var raw = new List<string>();
        do
        {
            var page = await handlers.SearchAsync(context, AuditExplorerHandlers.Normalize(null, null, null, null, null, null, null, null, null, null, true, 5), cursor, None);
            items.AddRange(page.Items);
            raw.Add(JsonSerializer.Serialize(page));
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        // Every catalogue event is returned, recognised, tenant-scoped (the foreign event is absent) and ordered newest first.
        Assert.Equal(stamped.Count, items.Count);
        Assert.DoesNotContain(items, i => i.AuditEventId == foreign.AuditEventId);
        Assert.All(items, i => Assert.True(i.Recognized));
        Assert.Equal(items.OrderByDescending(i => i.OccurredOn).ThenByDescending(i => i.Sequence).Select(i => i.AuditEventId), items.Select(i => i.AuditEventId));
        string[] expected = ["ORGANIZATION_CATALOG_OPTION_DISABLED", "ORGANIZATION_CATALOG_OPTION_ENABLED", "ORGANIZATION_OPTION_POLICY_UPDATED", "ORGANIZATION_LIST_DEFAULT_CHANGED", "ORGANIZATION_SETTINGS_UPDATED", "ORGANIZATION_LIST_DEPENDENCY_UPDATED"];
        Assert.All(expected, action => Assert.Contains(items, i => i.Action == action && i.Outcome == "Success" || i.Action == action && i.Outcome == "Denied"));
        Assert.Contains(items, i => i.Outcome == "Denied" && i.Action == "ORGANIZATION_OPTION_POLICY_UPDATED");
        Assert.Contains(items, i => i.Outcome == "Denied" && i.Action == "ORGANIZATION_SETTINGS_UPDATED");
        Assert.Contains(items, i => i.Outcome == "Denied" && i.Action == "ORGANIZATION_LIST_DEPENDENCY_UPDATED");
        Assert.Contains(items, i => i.Outcome == "Success" && i.Action == "ORGANIZATION_CATALOG_OPTION_DISABLED");
        Assert.Contains(items, i => i.Outcome == "Success" && i.Action == "ORGANIZATION_CATALOG_OPTION_ENABLED");

        // The detail of each: the owner's reason is never served; metadata is allowlisted ids/codes/counts.
        foreach (var e in stamped)
        {
            var detail = await handlers.GetAsync(context, e.AuditEventId, None);
            raw.Add(JsonSerializer.Serialize(detail));
            Assert.True(detail.Event.Recognized);
        }

        var disabled = await handlers.GetAsync(context, stamped.First(e => e.EventAction == "ORGANIZATION_CATALOG_OPTION_DISABLED").AuditEventId, None);
        Assert.Contains(disabled.Metadata, m => m.Key == "catalogTypeKey" && m.Kind == "Code");
        Assert.Contains(disabled.Metadata, m => m.Key == "catalogHeadRevision" && m.Kind == "Count");
        var policy = await handlers.GetAsync(context, stamped.First(e => e.EventAction == "ORGANIZATION_OPTION_POLICY_UPDATED" && e.EventOutcome == "Success").AuditEventId, None);
        Assert.Contains(policy.Metadata, m => m.Key == "changedOptionCount");

        var all = string.Join('\n', raw);
        Assert.DoesNotContain(ReasonSentinel, all, StringComparison.Ordinal);
        Assert.DoesNotContain("Ontario", all, StringComparison.Ordinal);

        // Another organization's event is the same 404 as an unknown id.
        var other = await Assert.ThrowsAsync<BusinessException>(() => handlers.GetAsync(context, foreign.AuditEventId, None));
        Assert.Equal(404, other.HttpStatusCode);

        // The affinity action renders as a catalogued, recognised event with its counts (its writer needs a global affinity fixture; Stage B covers the call).
        var affinity = AuditEventCatalog.Render(Synthetic("ORGANIZATION_OPTION_AFFINITY_UPDATED", new { catalogTypeKey = "TIME_ZONE", addedAffinityCount = 2, removedAffinityCount = 0, changedAffinityCount = 1, catalogHeadRevision = 4, reason = ReasonSentinel }));
        Assert.True(affinity.Recognized);
        Assert.Contains(affinity.Metadata, m => m.Key == "addedAffinityCount");
        Assert.DoesNotContain(affinity.Metadata, m => m.Value.Contains(ReasonSentinel, StringComparison.Ordinal));
        Assert.Contains(affinity.Withheld, w => w.Key == "reason");
    }

    private static AuditEvent Synthetic(string action, object metadata) => new()
    {
        AuditEventId = Guid.CreateVersion7(), TenantId = W.Organization, AuditSequence = 1, EventOccurredOn = DateTimeOffset.UtcNow, EventCategory = "Organization", EventAction = action, EventOutcome = "Success",
        ActorType = "User", CorrelationIdentifier = Guid.CreateVersion7(), EventDescription = "x", EventMetadataJson = JsonSerializer.Serialize(metadata), EventSchemaVersion = 1,
    };

    private static AuditEvent Copy(AuditEvent a, long sequence, Guid? tenant = null) => new()
    {
        AuditEventId = Guid.CreateVersion7(), TenantId = tenant ?? a.TenantId, AuditSequence = sequence, EventOccurredOn = new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero).AddMinutes(sequence), EventCategory = a.EventCategory,
        EventAction = a.EventAction, EventOutcome = a.EventOutcome, ActorUserId = a.ActorUserId, ActorType = a.ActorType, TargetEntityType = a.TargetEntityType, TargetEntityId = a.TargetEntityId,
        CorrelationIdentifier = a.CorrelationIdentifier, EventDescription = a.EventDescription, EventMetadataJson = a.EventMetadataJson, EventSchemaVersion = a.EventSchemaVersion,
    };

    private sealed class ExplorerWorld(List<AuditEvent> events)
    {
        public AuditExplorerHandlers Handlers()
        {
            var authority = Stub.Create<IAuditAccessAuthority>((_, args) =>
                Task.FromResult(new AuthorityAuditAccessDecision(true, 41, 7, "not_attested", ((AuditAccessQuery)args[1]!).CorrelationId)));
            var store = Stub.Create<IBusinessStore>((method, _) => method.Name == nameof(IBusinessStore.BeginScopeAsync) ? Task.FromResult(NewScope()) : throw new NotSupportedException(method.Name));
            return new AuditExplorerHandlers(store, authority, new Protector(), TimeProvider.System);
        }

        private IBusinessScope NewScope() => Stub.Create<IBusinessScope>((method, args) => method.Name switch
        {
            nameof(IBusinessScope.QueryOrganizationAuditEventsAsync) => Task.FromResult(Query((Guid)args[0]!, (OrganizationAuditEventFilter)args[1]!, (AuditEventPosition?)args[2], (int)args[3]!)),
            nameof(IBusinessScope.FindOrganizationAuditEventAsync) => Task.FromResult(events.FirstOrDefault(e => e.TenantId == (Guid)args[0]! && e.AuditEventId == (Guid)args[1]!)),
            nameof(IBusinessScope.GetUsersAsync) => Task.FromResult(new List<User>()),
            nameof(IBusinessScope.GetFormDefinitionsAsync) => Task.FromResult(new List<EnterpriseForms.Domain.Features.FormDefinitions.FormDefinition>()),
            nameof(IBusinessScope.GetFormDefinitionTranslationsAsync) => Task.FromResult(new List<EnterpriseForms.Domain.Features.FormDefinitions.FormDefinitionTranslation>()),
            nameof(IBusinessScope.AddAuditEvent) => null,
            nameof(IBusinessScope.CommitAsync) => Task.CompletedTask,
            nameof(IAsyncDisposable.DisposeAsync) => ValueTask.CompletedTask,
            _ => throw new NotSupportedException(method.Name),
        });

        private List<AuditEvent> Query(Guid tenant, OrganizationAuditEventFilter filter, AuditEventPosition? after, int limit) =>
            [.. events.Where(e => e.TenantId == tenant && !filter.ExcludedActions.Contains(e.EventAction)
                    && (after is null || e.EventOccurredOn < after.OccurredOn || (e.EventOccurredOn == after.OccurredOn && e.AuditSequence < after.Sequence)))
                .OrderByDescending(e => e.EventOccurredOn).ThenByDescending(e => e.AuditSequence).Take(limit)];
    }

    private sealed class Protector : IOpaqueCursorProtector
    {
        public string Protect(string payload, TimeSpan lifetime) => "ok." + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(payload));

        public string? Unprotect(string token) => token.StartsWith("ok.", StringComparison.Ordinal) ? System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(token[3..])) : null;
    }

    public class Stub<T> : DispatchProxy
        where T : class
    {
        public Func<MethodInfo, object?[], object?> Handler { get; set; } = (method, _) => throw new NotSupportedException(method.Name);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args ?? []);
    }

    private static class Stub
    {
        public static T Create<T>(Func<MethodInfo, object?[], object?> handler)
            where T : class
        {
            var proxy = DispatchProxy.Create<T, Stub<T>>();
            ((Stub<T>)(object)proxy).Handler = handler;
            return proxy;
        }
    }
}
