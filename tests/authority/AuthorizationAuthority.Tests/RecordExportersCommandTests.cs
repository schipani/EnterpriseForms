using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Exports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using AuthorizationAuthority.Infrastructure.Faults;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C12 WP1 (OD-C12-3 A, C-209; AC-C12-09, AC-C12-17): <c>UpdateRecordExporters</c> — administer_security only, step-up, users only,
/// no self-grant; and the schema relation it writes.
/// </summary>
public sealed class RecordExportersCommandTests
{
    private static readonly Guid Org = Guid.CreateVersion7();
    private static readonly Guid Form = Guid.CreateVersion7();
    private static readonly Guid Administrator = Guid.CreateVersion7();
    private static readonly Guid Owner = Guid.CreateVersion7();
    private static readonly Guid Designer = Guid.CreateVersion7();
    private static readonly Guid Exporter = Guid.CreateVersion7();
    private static readonly Guid Team = Guid.CreateVersion7();

    private static readonly HumanCommandStepUpGate Synthetic = HumanCommandStepUpGate.Create(HumanCommandStepUpGate.SyntheticMode, "Testing", "TestIdentityProvider");

    private readonly InMemoryAuthorityStore store = new();

    public RecordExportersCommandTests()
    {
        store.Organizations.Add(new OrganizationAuthorizationState { OrganizationId = Org, AuthorizationRevision = 3, ProjectionAppliedRevision = 3 });
        foreach (var user in new[] { Administrator, Owner, Designer, Exporter })
        {
            store.Bindings.Add(new IdentityBinding { IdentityBindingId = Guid.CreateVersion7(), OrganizationId = Org, AuthorityUserId = user, IdentityIssuerUri = "https://idp", IdentitySubjectIdentifier = user.ToString("N"), IdentityBindingEnabled = true });
        }

        store.Resources.Add(new AuthorityResource { AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = Org, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = Form, ResourceLifecycleState = ResourceLifecycleStates.Active });
        store.Resources.Add(new AuthorityResource { AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = Org, ResourceTypeName = ResourceTypeNames.Team, ResourceEntityId = Team, ResourceLifecycleState = ResourceLifecycleStates.Active });
        store.Edges.Add(Edge(ResourceTypeNames.Organization, Org, OrganizationRoleNames.SystemAdministrator, Administrator));
        store.Edges.Add(Edge(ResourceTypeNames.Organization, Org, OrganizationRoleNames.OrganizationOwner, Owner));
        store.Edges.Add(Edge(ResourceTypeNames.FormDefinition, Form, "designer", Designer));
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
        var request = new SecurityCommandRequest(Org, SecurityCommandKind.UpdateRecordExporters, new ResourceRef(ResourceKind.FormDefinition, Form), 3, JsonSerializer.SerializeToElement(payload, CanonicalJson.Options));
        return await CommandPlanner.PlanAsync(scope, Org, Actor(user), request, graph, Ct, humanCommandGate: gate ?? Synthetic);
    }

    private static UpdateRecordExportersPayload Grant(params Guid[] users) => new(Form, users, [], HumanCommandStepUpGate.SyntheticStepUpEvidence);

    private static async Task<AuthorityException> RejectedAsync(Func<Task> action, string code)
    {
        var ex = await Assert.ThrowsAsync<AuthorityException>(action);
        Assert.Equal(code, ex.ErrorCode);
        return ex;
    }

    [Fact]
    public async Task OnlySecurityAdministratorsGrantExportPermission()
    {
        await RejectedAsync(() => PlanAsync(Owner, Grant(Exporter)), AuthorityErrorCodes.Forbidden);
        await RejectedAsync(() => PlanAsync(Designer, Grant(Exporter)), AuthorityErrorCodes.Forbidden);
        await RejectedAsync(() => PlanAsync(Exporter, Grant(Owner)), AuthorityErrorCodes.Forbidden);

        var plan = await PlanAsync(Administrator, Grant(Exporter));
        Assert.Equal((ResourceTypeNames.FormDefinition, Form, CommandPlanner.RecordExporterRelation, ResourceTypeNames.User, Exporter, string.Empty), Assert.Single(plan.AddEdges));
        Assert.DoesNotContain(HumanCommandStepUpGate.SyntheticStepUpEvidence, plan.NormalizedPayloadJson, StringComparison.Ordinal);

        store.Edges.Add(new AuthorityRelationshipEdge { AuthorityRelationshipEdgeId = Guid.CreateVersion7(), OrganizationId = Org, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = Form, RelationshipName = CommandPlanner.RecordExporterRelation, SubjectTypeName = ResourceTypeNames.User, SubjectEntityId = Exporter });
        var revoke = await PlanAsync(Administrator, new UpdateRecordExportersPayload(Form, [], [Exporter], HumanCommandStepUpGate.SyntheticStepUpEvidence));
        Assert.Single(revoke.RemoveEdges);
    }

    [Fact]
    public async Task SelfGrantIsRefusedWithItsOwnCode()
    {
        var ex = await RejectedAsync(() => PlanAsync(Administrator, Grant(Administrator)), ExportErrorCodes.SelfGrantRefused);
        Assert.Equal(403, ex.HttpStatusCode);
        await RejectedAsync(() => PlanAsync(Administrator, Grant(Exporter, Administrator)), ExportErrorCodes.SelfGrantRefused);

        // Revoking one's own export permission reduces privilege and is allowed.
        store.Edges.Add(new AuthorityRelationshipEdge { AuthorityRelationshipEdgeId = Guid.CreateVersion7(), OrganizationId = Org, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = Form, RelationshipName = CommandPlanner.RecordExporterRelation, SubjectTypeName = ResourceTypeNames.User, SubjectEntityId = Administrator });
        Assert.Single((await PlanAsync(Administrator, new UpdateRecordExportersPayload(Form, [], [Administrator], HumanCommandStepUpGate.SyntheticStepUpEvidence))).RemoveEdges);
    }

    [Fact]
    public async Task TeamSubjectsAreRefused()
    {
        // The payload has no team lists: a team list is an unknown member (strict binding).
        await RejectedAsync(() => PlanAsync(Administrator, new { form_definition_id = Form, grant_user_ids = Array.Empty<Guid>(), grant_team_ids = new[] { Team }, revoke_user_ids = Array.Empty<Guid>(), step_up_evidence = HumanCommandStepUpGate.SyntheticStepUpEvidence }), AuthorityErrorCodes.InvalidCommand);

        // A team id passed as a user id is not an enabled user binding.
        await RejectedAsync(() => PlanAsync(Administrator, Grant(Team)), AuthorityErrorCodes.InvalidCommand);
    }

    [Fact]
    public async Task StepUpIsRequired()
    {
        await RejectedAsync(() => PlanAsync(Administrator, new UpdateRecordExportersPayload(Form, [Exporter], [], null)), AuthorityErrorCodes.StepUpRequired);
        await RejectedAsync(() => PlanAsync(Administrator, new UpdateRecordExportersPayload(Form, [Exporter], [], "forged")), AuthorityErrorCodes.StepUpRequired);
        await RejectedAsync(() => PlanAsync(Administrator, Grant(Exporter), HumanCommandStepUpGate.Unavailable), HumanCommandStepUpGate.UnavailableReasonCode);
    }

    [Fact]
    public async Task RejectedCommandKeepsNoStepUpEvidenceAndAcceptedCommandAdvancesTheRevision()
    {
        var service = new SecurityCommandService(store, new NoOpFaultInjector(), TimeProvider.System, FieldSearchApprovalGate.Unavailable, humanCommandGate: Synthetic);
        var actor = new VerifiedActor("https://idp", Administrator.ToString("N"), "test");
        await RejectedAsync(() => service.SubmitAsync(actor, Request(Grant(Administrator)), "self-grant", Guid.CreateVersion7(), Ct), ExportErrorCodes.SelfGrantRefused);
        var rejected = store.Commands.Single(c => c.CommandIdempotencyKey == "self-grant");
        Assert.Equal(SecurityCommandStates.Rejected, rejected.CommandStateName);
        Assert.Equal("{}", rejected.CommandPayloadJson);
        Assert.Equal(3, store.Organizations.Single().AuthorizationRevision);

        await service.SubmitAsync(actor, Request(Grant(Exporter)), "grant-exporter", Guid.CreateVersion7(), Ct);
        Assert.Equal(4, store.Organizations.Single().AuthorizationRevision);
        Assert.Contains(store.Edges, e => e.RelationshipName == CommandPlanner.RecordExporterRelation && e.SubjectEntityId == Exporter && e.SubjectTypeName == ResourceTypeNames.User);
        Assert.DoesNotContain(store.Commands.Single(c => c.CommandIdempotencyKey == "grant-exporter").CommandPayloadJson, "synthetic", StringComparison.Ordinal);
    }

    private static SecurityCommandRequest Request(UpdateRecordExportersPayload payload) =>
        new(Org, SecurityCommandKind.UpdateRecordExporters, new ResourceRef(ResourceKind.FormDefinition, Form), 3, JsonSerializer.SerializeToElement(payload, CanonicalJson.Options));

    [Fact]
    public void SchemaDefinesUserOnlyExportPermission()
    {
        var schema = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "authority", "AuthorizationAuthority.Infrastructure", "SpiceDb", "authority.schema.zed")).Replace("\r\n", "\n", StringComparison.Ordinal);
        var form = schema[schema.IndexOf("definition form_definition {", StringComparison.Ordinal)..];
        form = form[..(form.IndexOf("\n}", StringComparison.Ordinal) + 2)];
        Assert.Contains("    relation record_exporter: user\n", form, StringComparison.Ordinal);
        Assert.Contains("    permission export_records = record_exporter\n", form, StringComparison.Ordinal);
        Assert.DoesNotContain("record_exporter: user |", form, StringComparison.Ordinal);
        var lines = schema.Split('\n').Where(l => l.Contains("record_exporter", StringComparison.Ordinal) && !l.TrimStart().StartsWith("//", StringComparison.Ordinal)).Select(l => l.Trim()).ToList();
        Assert.Equal(["relation record_exporter: user", "permission export_records = record_exporter"], lines);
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
