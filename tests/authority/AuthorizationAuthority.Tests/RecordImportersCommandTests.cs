using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Imports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using AuthorizationAuthority.Infrastructure.Faults;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C13 WP1 (OD-C13-2 A, C-215; AC-C13-13): <c>UpdateRecordImporters</c> — administer_security only, step-up, users only, no
/// direct or indirect (team) self-grant; the schema relation it writes; and the read of a form's importers.
/// </summary>
public sealed class RecordImportersCommandTests
{
    private static readonly Guid Org = Guid.CreateVersion7();
    private static readonly Guid Form = Guid.CreateVersion7();
    private static readonly Guid Administrator = Guid.CreateVersion7();
    private static readonly Guid Owner = Guid.CreateVersion7();
    private static readonly Guid Designer = Guid.CreateVersion7();
    private static readonly Guid Importer = Guid.CreateVersion7();
    private static readonly Guid Team = Guid.CreateVersion7();

    private static readonly HumanCommandStepUpGate Synthetic = HumanCommandStepUpGate.Create(HumanCommandStepUpGate.SyntheticMode, "Testing", "TestIdentityProvider");

    private readonly InMemoryAuthorityStore store = new();

    public RecordImportersCommandTests()
    {
        store.Organizations.Add(new OrganizationAuthorizationState { OrganizationId = Org, AuthorizationRevision = 3, ProjectionAppliedRevision = 3, ProjectionZedToken = "zed-3", CheckpointEnforcementModeName = CheckpointEnforcementModes.Asynchronous }.WithJournalDigest());
        foreach (var user in new[] { Administrator, Owner, Designer, Importer })
        {
            store.Bindings.Add(new IdentityBinding { IdentityBindingId = Guid.CreateVersion7(), OrganizationId = Org, AuthorityUserId = user, IdentityIssuerUri = "https://idp", IdentitySubjectIdentifier = user.ToString("N"), IdentityBindingEnabled = true });
        }

        store.Resources.Add(new AuthorityResource { AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = Org, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = Form, ResourceLifecycleState = ResourceLifecycleStates.Active });
        store.Resources.Add(new AuthorityResource { AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = Org, ResourceTypeName = ResourceTypeNames.Team, ResourceEntityId = Team, ResourceLifecycleState = ResourceLifecycleStates.Active });
        store.Edges.Add(Edge(ResourceTypeNames.Organization, Org, OrganizationRoleNames.SystemAdministrator, Administrator));
        store.Edges.Add(Edge(ResourceTypeNames.Organization, Org, OrganizationRoleNames.OrganizationOwner, Owner));
        store.Edges.Add(Edge(ResourceTypeNames.FormDefinition, Form, "designer", Designer));
        store.Edges.Add(Edge(ResourceTypeNames.Team, Team, "member", Administrator));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AuthorityRelationshipEdge Edge(string type, Guid id, string relation, Guid user) => new()
    {
        AuthorityRelationshipEdgeId = Guid.CreateVersion7(),
        OrganizationId = Org,
        ResourceTypeName = type,
        ResourceEntityId = id,
        RelationshipName = relation,
        SubjectTypeName = ResourceTypeNames.User,
        SubjectEntityId = user,
        SubjectRelationName = string.Empty,
    };

    private BoundActor Actor(Guid user) => new(new VerifiedActor("https://idp", user.ToString("N"), "test"), store.Bindings.Single(b => b.AuthorityUserId == user));

    private async Task<CommandPlan> PlanAsync(Guid user, object payload, HumanCommandStepUpGate? gate = null)
    {
        await using var scope = await store.BeginScopeAsync(Ct);
        var graph = new DesiredStateGraph(store.Edges.Where(e => e.RemovedBySecurityCommandId is null).ToList());
        var request = new SecurityCommandRequest(Org, SecurityCommandKind.UpdateRecordImporters, new ResourceRef(ResourceKind.FormDefinition, Form), 3, JsonSerializer.SerializeToElement(payload, CanonicalJson.Options));
        return await CommandPlanner.PlanAsync(scope, Org, Actor(user), request, graph, Ct, humanCommandGate: gate ?? Synthetic);
    }

    private static UpdateRecordImportersPayload Grant(params Guid[] users) => new(Form, users, [], HumanCommandStepUpGate.SyntheticStepUpEvidence);

    private static async Task<AuthorityException> RejectedAsync(Func<Task> action, string code)
    {
        var ex = await Assert.ThrowsAsync<AuthorityException>(action);
        Assert.Equal(code, ex.ErrorCode);
        return ex;
    }

    [Fact]
    public async Task OnlySecurityAdministratorsGrantImportPermission()
    {
        // An Organization Owner, a Designer of the form and the importer themselves cannot grant it.
        await RejectedAsync(() => PlanAsync(Owner, Grant(Importer)), AuthorityErrorCodes.Forbidden);
        await RejectedAsync(() => PlanAsync(Designer, Grant(Importer)), AuthorityErrorCodes.Forbidden);
        await RejectedAsync(() => PlanAsync(Importer, Grant(Owner)), AuthorityErrorCodes.Forbidden);

        var plan = await PlanAsync(Administrator, Grant(Importer));
        Assert.Equal((ResourceTypeNames.FormDefinition, Form, CommandPlanner.RecordImporterRelation, ResourceTypeNames.User, Importer, string.Empty), Assert.Single(plan.AddEdges));
        Assert.DoesNotContain(HumanCommandStepUpGate.SyntheticStepUpEvidence, plan.NormalizedPayloadJson, StringComparison.Ordinal);

        store.Edges.Add(Edge(ResourceTypeNames.FormDefinition, Form, CommandPlanner.RecordImporterRelation, Importer));
        var revoke = await PlanAsync(Administrator, new UpdateRecordImportersPayload(Form, [], [Importer], HumanCommandStepUpGate.SyntheticStepUpEvidence));
        Assert.Single(revoke.RemoveEdges);
        await RejectedAsync(() => PlanAsync(Administrator, Grant(Importer)), AuthorityErrorCodes.InvalidCommand); // already granted: nothing to change
    }

    [Fact]
    public async Task DirectAndIndirectSelfGrantAreRefused()
    {
        var ex = await RejectedAsync(() => PlanAsync(Administrator, Grant(Administrator)), ImportErrorCodes.SelfGrantRefused);
        Assert.Equal(403, ex.HttpStatusCode);
        await RejectedAsync(() => PlanAsync(Administrator, Grant(Importer, Administrator)), ImportErrorCodes.SelfGrantRefused);

        // Indirect: the administrator is a member of Team, but no team can be a subject (no team lists; a team id is not a user binding).
        await RejectedAsync(() => PlanAsync(Administrator, new { form_definition_id = Form, grant_user_ids = Array.Empty<Guid>(), grant_team_ids = new[] { Team }, revoke_user_ids = Array.Empty<Guid>(), step_up_evidence = HumanCommandStepUpGate.SyntheticStepUpEvidence }), AuthorityErrorCodes.InvalidCommand);
        await RejectedAsync(() => PlanAsync(Administrator, Grant(Team)), AuthorityErrorCodes.InvalidCommand);

        // Revoking one's own import permission reduces privilege and is allowed.
        store.Edges.Add(Edge(ResourceTypeNames.FormDefinition, Form, CommandPlanner.RecordImporterRelation, Administrator));
        Assert.Single((await PlanAsync(Administrator, new UpdateRecordImportersPayload(Form, [], [Administrator], HumanCommandStepUpGate.SyntheticStepUpEvidence))).RemoveEdges);
    }

    [Fact]
    public async Task StepUpIsRequired()
    {
        await RejectedAsync(() => PlanAsync(Administrator, new UpdateRecordImportersPayload(Form, [Importer], [], null)), AuthorityErrorCodes.StepUpRequired);
        await RejectedAsync(() => PlanAsync(Administrator, new UpdateRecordImportersPayload(Form, [Importer], [], "forged")), AuthorityErrorCodes.StepUpRequired);
        await RejectedAsync(() => PlanAsync(Administrator, Grant(Importer), HumanCommandStepUpGate.Unavailable), HumanCommandStepUpGate.UnavailableReasonCode);
    }

    [Fact]
    public async Task RejectedCommandKeepsNoStepUpEvidenceAndAcceptedCommandAdvancesTheRevisionAndProjectsTheEdge()
    {
        var service = new SecurityCommandService(store, new NoOpFaultInjector(), TimeProvider.System, FieldSearchApprovalGate.Unavailable, humanCommandGate: Synthetic);
        var actor = new VerifiedActor("https://idp", Administrator.ToString("N"), "test");
        await RejectedAsync(() => service.SubmitAsync(actor, Request(Grant(Administrator)), "self-grant-import", Guid.CreateVersion7(), Ct), ImportErrorCodes.SelfGrantRefused);
        var rejected = store.Commands.Single(c => c.CommandIdempotencyKey == "self-grant-import");
        Assert.Equal(SecurityCommandStates.Rejected, rejected.CommandStateName);
        Assert.Equal("{}", rejected.CommandPayloadJson);
        Assert.Equal(3, store.Organizations.Single().AuthorizationRevision);

        await service.SubmitAsync(actor, Request(Grant(Importer)), "grant-importer", Guid.CreateVersion7(), Ct);
        Assert.Equal(4, store.Organizations.Single().AuthorizationRevision);
        Assert.Contains(store.Edges, e => e.RelationshipName == CommandPlanner.RecordImporterRelation && e.SubjectEntityId == Importer && e.SubjectTypeName == ResourceTypeNames.User);
        Assert.DoesNotContain(store.Commands.Single(c => c.CommandIdempotencyKey == "grant-importer").CommandPayloadJson, "synthetic", StringComparison.Ordinal);
        var outbox = Assert.Single(store.Outbox);
        Assert.Contains("record_importer", outbox.RelationshipDeltaJson, StringComparison.Ordinal);
        Assert.Contains(Importer.ToString("D"), outbox.RelationshipDeltaJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ImportersAreListedForSecurityAdministratorsOnly()
    {
        store.Edges.Add(Edge(ResourceTypeNames.FormDefinition, Form, CommandPlanner.RecordImporterRelation, Importer));
        var service = new ImportAuthorizationService(store, TimeProvider.System, new ImportAuthorizationOptions(), Synthetic);
        var listed = await service.GetRecordImportersAsync(new VerifiedActor("https://idp", Administrator.ToString("N"), "test"), new RecordImportersRequest(Org, Form), Guid.CreateVersion7(), Ct);
        Assert.Equal([Importer], listed.UserIds);
        Assert.Equal(3, listed.AuthorizationRevision);

        await RejectedAsync(() => service.GetRecordImportersAsync(new VerifiedActor("https://idp", Owner.ToString("N"), "test"), new RecordImportersRequest(Org, Form), Guid.CreateVersion7(), Ct), AuthorityErrorCodes.Forbidden);
        await RejectedAsync(() => service.GetRecordImportersAsync(new VerifiedActor("https://idp", Administrator.ToString("N"), "test"), new RecordImportersRequest(Org, Guid.CreateVersion7()), Guid.CreateVersion7(), Ct), AuthorityErrorCodes.NotFound);
        Assert.Equal(3, store.Organizations.Single().AuthorizationRevision);
    }

    private static SecurityCommandRequest Request(UpdateRecordImportersPayload payload) =>
        new(Org, SecurityCommandKind.UpdateRecordImporters, new ResourceRef(ResourceKind.FormDefinition, Form), 3, JsonSerializer.SerializeToElement(payload, CanonicalJson.Options));

    [Fact]
    public void SchemaDefinesUserOnlyImportPermissionThatNothingElseConfers()
    {
        foreach (var path in new[] { Path.Combine("src", "authority", "AuthorizationAuthority.Infrastructure", "SpiceDb", "authority.schema.zed"), Path.Combine("trust_authority", "spicedb.schema.zed") })
        {
            var schema = File.ReadAllText(Path.Combine(RepositoryRoot(), path)).Replace("\r\n", "\n", StringComparison.Ordinal);
            var form = schema[schema.IndexOf("definition form_definition {", StringComparison.Ordinal)..];
            form = form[..(form.IndexOf("\n}", StringComparison.Ordinal) + 2)];
            Assert.Contains("    relation record_importer: user\n", form, StringComparison.Ordinal);
            Assert.Contains("    permission import_records = record_importer\n", form, StringComparison.Ordinal);
            var lines = schema.Split('\n').Where(l => (l.Contains("record_importer", StringComparison.Ordinal) || l.Contains("import_records", StringComparison.Ordinal)) && !l.TrimStart().StartsWith("//", StringComparison.Ordinal))
                .Select(l => l.Trim()).ToList();
            // Users only, and no other permission (organization roles, designer, form_user, record permissions) refers to it.
            Assert.Equal(["relation record_importer: user", "permission import_records = record_importer"], lines);
        }

        // The Tier 2 coupling pin follows the schema text (IX-39).
        var embedded = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "authority", "AuthorizationAuthority.Infrastructure", "SpiceDb", "authority.schema.zed"));
        Assert.True(Application.Features.SearchAccess.SearchAccessSchemaCoupling.Coupled(embedded));
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "EnterpriseForms.All.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repository root not found");
    }
}
