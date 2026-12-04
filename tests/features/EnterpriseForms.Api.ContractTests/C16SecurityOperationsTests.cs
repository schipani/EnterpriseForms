using System.Reflection;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Paging;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.SecurityOperations.Incidents;
using EnterpriseForms.Application.Features.SecurityOperations.Operations;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Identity;
using EnterpriseForms.Domain.Features.SecurityOperations;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C16 (SD-1..SD-4, PG-059): permission gating per role (Security Administrator, Security Auditor, Organization Owner,
/// ordinary member), counts-only summaries without record identifiers, disposition journaling before the business commit (fail
/// closed), journal incidents with record identifiers only for discoverable records, and tenant-bound answers. The Authority side
/// (hash chaining, role mapping, schema) is covered by AuthorizationAuthority.Tests IntegrityIncidentServiceTests.
/// </summary>
public sealed class C16SecurityOperationsTests
{
    private static readonly Guid Org = Guid.CreateVersion7();
    private static readonly Guid Me = Guid.CreateVersion7();
    private static readonly RequestContext Context = new(Org, Me, "https://issuer.invalid", "subject", "Tester", "assertion", Guid.CreateVersion7());

    public enum Role
    {
        SecurityAdministrator,
        SecurityAuditor,
        OrganizationOwner,
        Member,
    }

    private static bool Holds(Role role, ProtectedAction action) => action switch
    {
        ProtectedAction.AdministerSecurity => role == Role.SecurityAdministrator,
        ProtectedAction.ViewSecurityIncidents => role is Role.SecurityAdministrator or Role.SecurityAuditor,
        ProtectedAction.ViewSecuritySummary => role is Role.SecurityAdministrator or Role.OrganizationOwner,
        _ => false,
    };

    private static SecurityIncident Incident(string status = SecurityIncidentStatuses.Open, string severity = SecurityIncidentSeverities.Critical) => new()
    {
        SecurityIncidentId = Guid.CreateVersion7(), TenantId = Org, FormRecordId = Guid.CreateVersion7(), IncidentTypeName = SecurityIncidentTypes.ConfirmedIntegrityMismatch, IncidentSeverityName = severity,
        IncidentStatusName = status, IncidentDeduplicationKey = "record:x", FirstDetectedOn = DateTimeOffset.UtcNow, LastDetectedOn = DateTimeOffset.UtcNow, FirstCorrelationIdentifier = Guid.CreateVersion7(),
    };

    private static SecurityIncidentHandlers Handlers(World world, Role role) =>
        new(world.Store, Authority(role, world.Discoverable), Roster(world), new Protector(), TimeProvider.System, world.Journal);

    // ---- SD-3: incident reading for auditors, changes for Security Administrators only ----

    [Theory]
    [InlineData(Role.SecurityAdministrator, true)]
    [InlineData(Role.SecurityAuditor, true)]
    [InlineData(Role.OrganizationOwner, false)]
    [InlineData(Role.Member, false)]
    public async Task IncidentReadsNeedViewSecurityIncidents(Role role, bool allowed)
    {
        var world = new World([Incident()]);
        var handlers = Handlers(world, role);
        var list = () => handlers.ListAsync(Context, SecurityIncidentHandlers.Normalize(null, null, null, null, null, null, null), null, CancellationToken.None);
        var detail = () => handlers.GetAsync(Context, world.Incidents[0].SecurityIncidentId, CancellationToken.None);
        if (allowed)
        {
            Assert.Equal(1, (await list()).TotalCount);
            var read = await detail();
            Assert.Equal(role == Role.SecurityAdministrator, read.CanManageIncident);
            Assert.True(read.DispositionHistoryAvailable);
            // Security Auditors never get the Security Administrator roster as assignable investigators.
            Assert.Equal(role == Role.SecurityAdministrator ? 1 : 0, read.AssignableInvestigators.Count);
            Assert.Equal(role == Role.SecurityAdministrator ? 1 : 0, world.RosterReads);
        }
        else
        {
            Assert.Equal(403, (await Assert.ThrowsAsync<BusinessException>(list)).HttpStatusCode);
            Assert.Equal(403, (await Assert.ThrowsAsync<BusinessException>(detail)).HttpStatusCode);
        }
    }

    [Theory]
    [InlineData(Role.SecurityAuditor)]
    [InlineData(Role.OrganizationOwner)]
    [InlineData(Role.Member)]
    public async Task OnlySecurityAdministratorsChangeIncidentsOrAddNotes(Role role)
    {
        var world = new World([Incident()]);
        var handlers = Handlers(world, role);
        var id = world.Incidents[0].SecurityIncidentId;
        Assert.Equal(403, (await Assert.ThrowsAsync<BusinessException>(() => handlers.UpdateAsync(Context, id, new UpdateSecurityIncidentRequest(1, SecurityIncidentStatuses.Investigating), CancellationToken.None))).HttpStatusCode);
        Assert.Equal(403, (await Assert.ThrowsAsync<BusinessException>(() => handlers.AddNoteAsync(Context, id, new AddSecurityIncidentNoteRequest("note"), CancellationToken.None))).HttpStatusCode);
        Assert.Empty(world.Journal.Recorded);
        Assert.Equal(0, world.Commits);
    }

    // ---- SD-1: dispositions are journaled before the business commit ----

    [Fact]
    public async Task AStatusChangeIsJournaledWithTheResolutionDigestBeforeItCommits()
    {
        var world = new World([Incident()]);
        var id = world.Incidents[0].SecurityIncidentId;
        await Handlers(world, Role.SecurityAdministrator).UpdateAsync(Context, id, new UpdateSecurityIncidentRequest(1, SecurityIncidentStatuses.Resolved, ResolutionExplanation: "Restored from backup"), CancellationToken.None);

        var command = Assert.Single(world.Journal.Recorded);
        Assert.Equal(SecurityIncidentStatuses.Resolved, command.IncidentStatusName);
        Assert.Equal(2, command.IncidentRevision);
        Assert.Equal(SecurityIncidentHandlers.ResolutionDigest("Restored from backup"), command.ResolutionExplanationDigestHex);
        Assert.Equal(["journal", "commit"], world.Events.Take(2)); // the later commit is the detail read's SECURITY_INCIDENT_VIEWED audit
    }

    [Fact]
    public async Task WhenTheAuthorityCannotJournalTheDispositionNothingChanges()
    {
        var world = new World([Incident()]);
        world.Journal.Failure = new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true);
        var ex = await Assert.ThrowsAsync<BusinessException>(() => Handlers(world, Role.SecurityAdministrator).UpdateAsync(Context, world.Incidents[0].SecurityIncidentId, new UpdateSecurityIncidentRequest(1, SecurityIncidentStatuses.Investigating), CancellationToken.None));
        Assert.Equal(503, ex.HttpStatusCode);
        Assert.Equal(0, world.Commits);
    }

    [Fact]
    public async Task JournaledDispositionsAreComparedWithTheCurrentResolutionByDigestOnly()
    {
        var incident = Incident(SecurityIncidentStatuses.Resolved);
        incident.ResolutionExplanationText = "Current text";
        var world = new World([incident]);
        world.Journal.History =
        [
            new AuthorityIncidentDisposition(4, DateTimeOffset.UtcNow, SecurityIncidentStatuses.Resolved, Me, true, SecurityIncidentHandlers.ResolutionDigest("Current text"), 3, Me, new string('a', 64), "Anchored"),
            new AuthorityIncidentDisposition(3, DateTimeOffset.UtcNow, SecurityIncidentStatuses.Resolved, null, true, SecurityIncidentHandlers.ResolutionDigest("Edited in the database"), 2, Me, new string('b', 64), "Pending"),
        ];
        var detail = await Handlers(world, Role.SecurityAuditor).GetAsync(Context, incident.SecurityIncidentId, CancellationToken.None);
        Assert.Equal([true, false], detail.JournaledDispositions!.Select(d => d.ResolutionDigestMatchesCurrent));

        // An answer about another incident is never shown (fail closed).
        world.Journal.AnswerForIncident = Guid.CreateVersion7();
        var other = await Handlers(world, Role.SecurityAuditor).GetAsync(Context, incident.SecurityIncidentId, CancellationToken.None);
        Assert.False(other.DispositionHistoryAvailable);
        Assert.Empty(other.JournaledDispositions!);
    }

    [Fact]
    public async Task ANoteIsJournaledAsItsIdAndTextDigestBeforeItCommitsAndCheckedOnRead()
    {
        // C16-AIR-13 (SD-1): the note text never reaches the Authority; its SHA-256 does, before the business commit.
        var world = new World([Incident()]);
        var id = world.Incidents[0].SecurityIncidentId;
        await Handlers(world, Role.SecurityAdministrator).AddNoteAsync(Context, id, new AddSecurityIncidentNoteRequest("Checked the archive receipts"), CancellationToken.None);
        var command = Assert.Single(world.Journal.Recorded);
        Assert.NotNull(command.SecurityIncidentNoteId);
        Assert.Equal(SecurityIncidentHandlers.ResolutionDigest("Checked the archive receipts"), command.InvestigationNoteDigestHex);
        Assert.Equal(["journal", "commit"], world.Events.Take(2));

        // On read: a note whose text matches its journaled digest is marked journaled; the note entry is not shown as a disposition.
        world.Journal.History = [new AuthorityIncidentDisposition(5, DateTimeOffset.UtcNow, SecurityIncidentStatuses.Open, null, false, null, 1, Me, new string('c', 64), "Anchored", command.SecurityIncidentNoteId, command.InvestigationNoteDigestHex)];
        var detail = await Handlers(world, Role.SecurityAuditor).GetAsync(Context, id, CancellationToken.None);
        Assert.True(Assert.Single(detail.Notes).NoteJournaled);
        Assert.Empty(detail.JournaledDispositions!);

        // A note edited in the application database no longer matches its journal entry.
        world.Notes.Single().InvestigationNoteText = "Nothing to see";
        Assert.False(Assert.Single((await Handlers(world, Role.SecurityAuditor).GetAsync(Context, id, CancellationToken.None)).Notes).NoteJournaled);
    }

    [Fact]
    public async Task WhenTheAuthorityCannotJournalTheNoteNoNoteIsStored()
    {
        var world = new World([Incident()]);
        world.Journal.Failure = new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true);
        var ex = await Assert.ThrowsAsync<BusinessException>(() => Handlers(world, Role.SecurityAdministrator).AddNoteAsync(Context, world.Incidents[0].SecurityIncidentId, new AddSecurityIncidentNoteRequest("note"), CancellationToken.None));
        Assert.Equal(503, ex.HttpStatusCode);
        Assert.Equal(0, world.Commits);
    }

    // ---- SD-1: journal incidents ----

    [Fact]
    public async Task JournalIncidentsDiscloseRecordsOnlyWhenDiscoverableAndLinkTriageByCorrelation()
    {
        var visible = Guid.CreateVersion7();
        var hidden = Guid.CreateVersion7();
        var correlation = Guid.CreateVersion7();
        var triage = Guid.CreateVersion7();
        var world = new World([]) { Discoverable = id => id == visible };
        world.Links.Add((correlation, triage));
        world.Journal.Page = new AuthorityIntegrityIncidentPage(Org,
        [
            new AuthorityIntegrityIncident(visible, 3, "ROW_SIGNATURE_MISMATCH", "user", Me, null, correlation, "content", 9, new string('c', 64), "Anchored", DateTimeOffset.UtcNow),
            new AuthorityIntegrityIncident(hidden, 5, "MANIFEST_LEAF_MISSING", "workload", null, "protection-verifier", Guid.CreateVersion7(), "content", 8, new string('d', 64), "Pending", DateTimeOffset.UtcNow),
        ], null, 2, 12, Guid.Empty);

        var page = await Handlers(world, Role.SecurityAuditor).JournalIncidentsAsync(Context, null, null, CancellationToken.None);
        var shown = page.Items[0];
        Assert.Equal(visible, shown.FormRecordId);
        Assert.False(shown.RecordWithheld);
        Assert.Equal(triage, shown.TriageIncidentId);
        Assert.Equal(SecurityIncidentHandlers.ReferenceFor(triage), shown.TriageIncidentReference);
        var withheld = page.Items[1];
        Assert.True(withheld.RecordWithheld);
        Assert.Null(withheld.FormRecordId);
        Assert.Null(withheld.RecordReference);
        Assert.Null(withheld.TriageIncidentId);
        Assert.Equal("protection-verifier", withheld.ObservedByWorkloadName);

        Assert.Equal(403, (await Assert.ThrowsAsync<BusinessException>(() => Handlers(world, Role.OrganizationOwner).JournalIncidentsAsync(Context, null, null, CancellationToken.None))).HttpStatusCode);

        // Another organization's answer is refused (fail closed).
        world.Journal.Page = world.Journal.Page with { OrganizationId = Guid.CreateVersion7() };
        Assert.Equal(503, (await Assert.ThrowsAsync<BusinessException>(() => Handlers(world, Role.SecurityAdministrator).JournalIncidentsAsync(Context, null, null, CancellationToken.None))).HttpStatusCode);
    }

    // ---- SD-2: counts-only summary ----

    [Theory]
    [InlineData(Role.OrganizationOwner, true)]
    [InlineData(Role.SecurityAdministrator, true)]
    [InlineData(Role.SecurityAuditor, false)]
    [InlineData(Role.Member, false)]
    public async Task TheSecuritySummaryIsCountsOnlyForOwnersAndSecurityAdministrators(Role role, bool allowed)
    {
        var world = new World([Incident(), Incident(SecurityIncidentStatuses.Investigating, SecurityIncidentSeverities.High), Incident(SecurityIncidentStatuses.Resolved), Incident(SecurityIncidentStatuses.FalsePositive, SecurityIncidentSeverities.Low)]);
        var handlers = Handlers(world, role);
        if (!allowed)
        {
            Assert.Equal(403, (await Assert.ThrowsAsync<BusinessException>(() => handlers.OrganizationSummaryAsync(Context, CancellationToken.None))).HttpStatusCode);
            return;
        }

        var summary = await handlers.OrganizationSummaryAsync(Context, CancellationToken.None);
        Assert.Equal((1, 1, 1, 1, 4, 2), (summary.OpenIncidentCount, summary.InvestigatingIncidentCount, summary.ActiveCriticalIncidentCount, summary.ActiveHighIncidentCount, summary.ConfirmedIntegrityFailureCount, summary.ClosedIncidentCount));
        // Counts only: the response shape has no identifier, list or name members.
        Assert.All(typeof(SecuritySummaryResponse).GetProperties(), p => Assert.True(p.PropertyType == typeof(int) || p.PropertyType == typeof(DateTimeOffset) || p.PropertyType == typeof(string), p.Name));
        Assert.DoesNotContain(typeof(SecuritySummaryResponse).GetProperties(), p => p.Name.EndsWith("Id", StringComparison.Ordinal));
    }

    // ---- PG-059: job queues ----

    [Theory]
    [InlineData(Role.SecurityAuditor)]
    [InlineData(Role.OrganizationOwner)]
    [InlineData(Role.Member)]
    public async Task JobQueuesAreForSecurityAdministratorsOnly(Role role)
    {
        var world = new World([]);
        var ex = await Assert.ThrowsAsync<BusinessException>(() => new SecurityJobQueueHandlers(world.Store, Authority(role, _ => true), TimeProvider.System).ReadAsync(Context, JobQueueNames.Documents, CancellationToken.None));
        Assert.Equal(403, ex.HttpStatusCode);
        Assert.Equal(0, world.QueueReads);
    }

    [Fact]
    public async Task AJobQueueIsPerStateCountsAndAnUnknownQueueIsNotFound()
    {
        var world = new World([]);
        world.Tallies.Add(new JobQueueTally("Queued", 3, DateTimeOffset.UtcNow.AddMinutes(-5), 1));
        world.Tallies.Add(new JobQueueTally("Failed", 1, DateTimeOffset.UtcNow.AddHours(-1), 1));
        var handlers = new SecurityJobQueueHandlers(world.Store, Authority(Role.SecurityAdministrator, _ => true), TimeProvider.System);
        var queue = await handlers.ReadAsync(Context, JobQueueNames.Documents, CancellationToken.None);
        Assert.Equal(4, queue.TotalJobCount);
        Assert.Equal(["Failed", "Queued"], queue.States.Select(s => s.JobStateName));
        Assert.True(queue.States[0].OldestAgeSeconds >= 3600);
        Assert.Equal(Org, world.LastQueueTenant); // tenant-scoped: the session's organization only
        Assert.Equal(404, Assert.Throws<BusinessException>(() => SecurityJobQueueHandlers.Normalize("payloads")).HttpStatusCode);
    }

    // ---- stand-ins ----

    private static IAuthorizationAuthorityClient Authority(Role role, Func<Guid, bool> discoverable) => Stubs.Create<IAuthorizationAuthorityClient>((method, args) => method.Name switch
    {
        nameof(IAuthorizationAuthorityClient.CheckPermissionAsync) => Task.FromResult(new PermissionDecision(Holds(role, ((PermissionCheckRequest)args[1]!).RequestedAction), null, 9, 9, null, Guid.Empty)),
        nameof(IAuthorizationAuthorityClient.CheckPermissionsBatchAsync) => Task.FromResult<IReadOnlyList<PermissionDecision>>(((IReadOnlyList<PermissionCheckRequest>)args[1]!)
            .Select(r => new PermissionDecision(r.RequestedAction == ProtectedAction.Discover && discoverable(r.Resource.ResourceId), null, 9, 9, null, Guid.Empty)).ToList()),
        _ => throw new NotSupportedException(method.Name),
    });

    private static ISecurityAdministratorAuthority Roster(World world) => Stubs.Create<ISecurityAdministratorAuthority>((_, _) =>
    {
        world.RosterReads++;
        return Task.FromResult(new AuthoritySecurityAdministratorRoster(true, true, string.Empty, [new AuthoritySecurityAdministrator(Me, "https://issuer.invalid", "subject", DateTimeOffset.UtcNow, Guid.CreateVersion7())], [], 9, Guid.Empty));
    });

    private sealed class Protector : IOpaqueCursorProtector
    {
        public string Protect(string payload, TimeSpan lifetime) => "ok." + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(payload));

        public string? Unprotect(string token) => token.StartsWith("ok.", StringComparison.Ordinal) ? System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(token[3..])) : null;
    }

    private sealed class World
    {
        public World(List<SecurityIncident> incidents)
        {
            Incidents = incidents;
            Journal = new RecordingJournal(this);
            Store = Stubs.Create<IBusinessStore>((method, _) => method.Name == nameof(IBusinessStore.BeginScopeAsync) ? Task.FromResult(NewScope()) : throw new NotSupportedException(method.Name));
        }

        public List<SecurityIncident> Incidents { get; }

        public IBusinessStore Store { get; }

        public RecordingJournal Journal { get; }

        public Func<Guid, bool> Discoverable { get; init; } = _ => true;

        public List<string> Events { get; } = [];

        public List<(Guid, Guid)> Links { get; } = [];

        /// <summary>Notes as the business database holds them (an added note lands here only when the scope commits).</summary>
        public List<SecurityIncidentNote> Notes { get; } = [];

        private readonly List<SecurityIncidentNote> stagedNotes = [];

        public List<JobQueueTally> Tallies { get; } = [];

        public int Commits { get; private set; }

        public int RosterReads { get; set; }

        public int QueueReads { get; private set; }

        public Guid LastQueueTenant { get; private set; }

        private IBusinessScope NewScope() => Stubs.Create<IBusinessScope>((method, args) =>
        {
            switch (method.Name)
            {
                case nameof(IBusinessScope.QuerySecurityIncidentsAsync):
                    return Task.FromResult(new StorePage<SecurityIncident>([.. Incidents], Incidents.Count));
                case nameof(IBusinessScope.FindSecurityIncidentAsync):
                case nameof(IBusinessScope.LockLatestSecurityIncidentAsync):
                    return Task.FromResult(method.Name == nameof(IBusinessScope.FindSecurityIncidentAsync) ? Incidents.FirstOrDefault(i => i.SecurityIncidentId == (Guid)args[1]!) : Incidents.FirstOrDefault());
                case nameof(IBusinessScope.GetSecurityIncidentStatisticsAsync):
                    return Task.FromResult(Incidents.Select(i => new SecurityIncidentStatistic(i.IncidentStatusName, i.IncidentSeverityName, i.IncidentTypeName, i.FirstDetectedOn, i.LastDetectedOn)).ToList());
                case nameof(IBusinessScope.GetSecurityIncidentOccurrencesAsync):
                    return Task.FromResult(new List<SecurityIncidentOccurrence>());
                case nameof(IBusinessScope.GetSecurityIncidentNotesAsync):
                    return Task.FromResult(Notes.ToList());
                case nameof(IBusinessScope.GetTargetAuditEventsAsync):
                    return Task.FromResult(new List<AuditEvent>());
                case nameof(IBusinessScope.GetUsersAsync):
                    return Task.FromResult(new List<User> { new() { UserId = Me, TenantId = Org, DisplayName = "Tester" } });
                case nameof(IBusinessScope.FindSecurityIncidentsByCorrelationAsync):
                    var ids = (IReadOnlyCollection<Guid>)args[1]!;
                    return Task.FromResult(Links.Where(l => ids.Contains(l.Item1)).Select(l => (CorrelationIdentifier: l.Item1, SecurityIncidentId: l.Item2)).ToList());
                case nameof(IBusinessScope.GetJobQueueTalliesAsync):
                    QueueReads++;
                    LastQueueTenant = (Guid)args[0]!;
                    return Task.FromResult(Tallies.ToList());
                case nameof(IBusinessScope.AddAuditEvent):
                    return null;
                case nameof(IBusinessScope.AddSecurityIncidentNote):
                    stagedNotes.Add((SecurityIncidentNote)args[0]!);
                    return null;
                case nameof(IBusinessScope.CommitAsync):
                    Notes.AddRange(stagedNotes);
                    stagedNotes.Clear();
                    Commits++;
                    Events.Add("commit");
                    return Task.CompletedTask;
                case nameof(IAsyncDisposable.DisposeAsync):
                    return ValueTask.CompletedTask;
                default:
                    throw new NotSupportedException(method.Name);
            }
        });
    }

    private sealed class RecordingJournal(World world) : IIntegrityIncidentAuthority
    {
        public List<IncidentDispositionCommand> Recorded { get; } = [];

        public AuthorityClientException? Failure { get; set; }

        public List<AuthorityIncidentDisposition> History { get; set; } = [];

        public Guid? AnswerForIncident { get; set; }

        public AuthorityIntegrityIncidentPage Page { get; set; } = new(Org, [], null, 0, 0, Guid.Empty);

        public Task<AuthorityIntegrityIncidentPage> QueryIntegrityIncidentsAsync(DelegatedUserContext user, IntegrityIncidentQuery query, CancellationToken cancellationToken) => Task.FromResult(Page);

        public Task<AuthorityIncidentDispositionRecorded> RecordIncidentDispositionAsync(DelegatedUserContext user, IncidentDispositionCommand command, CancellationToken cancellationToken)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Recorded.Add(command);
            world.Events.Add("journal");
            return Task.FromResult(new AuthorityIncidentDispositionRecorded(command.OrganizationId, command.SecurityIncidentId, Recorded.Count, new string('e', 64), command.CorrelationId));
        }

        public Task<AuthorityIncidentDispositionHistory> QueryIncidentDispositionsAsync(DelegatedUserContext user, IncidentDispositionQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(new AuthorityIncidentDispositionHistory(query.OrganizationId, AnswerForIncident ?? query.SecurityIncidentId, History, query.CorrelationId));
    }

    public class Stub<T> : DispatchProxy
        where T : class
    {
        public Func<MethodInfo, object?[], object?> Handler { get; set; } = (method, _) => throw new NotSupportedException(method.Name);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args ?? []);
    }

    private static class Stubs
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

/// <summary>Phase C16: the journal stand-in of the older incident tests (no dispositions, nothing journaled is read).</summary>
internal sealed class FakeJournal : IIntegrityIncidentAuthority
{
    public FakeJournal Proxy => this;

    public Task<AuthorityIntegrityIncidentPage> QueryIntegrityIncidentsAsync(DelegatedUserContext user, IntegrityIncidentQuery query, CancellationToken cancellationToken) =>
        Task.FromResult(new AuthorityIntegrityIncidentPage(query.OrganizationId, [], null, 0, 0, query.CorrelationId));

    public Task<AuthorityIncidentDispositionRecorded> RecordIncidentDispositionAsync(DelegatedUserContext user, IncidentDispositionCommand command, CancellationToken cancellationToken) =>
        Task.FromResult(new AuthorityIncidentDispositionRecorded(command.OrganizationId, command.SecurityIncidentId, 1, new string('0', 64), command.CorrelationId));

    public Task<AuthorityIncidentDispositionHistory> QueryIncidentDispositionsAsync(DelegatedUserContext user, IncidentDispositionQuery query, CancellationToken cancellationToken) =>
        Task.FromResult(new AuthorityIncidentDispositionHistory(query.OrganizationId, query.SecurityIncidentId, [], query.CorrelationId));
}
