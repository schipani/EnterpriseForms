using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C14 review m-1 (AC-C14-12): layout schema v3 publishes source labels and option labels in Unicode NFC, while a field-search
/// approval frozen from a v1/v2 version may hold the canonically equivalent decomposed text. Registering the next version compares the
/// approved label and option snapshots under NFC, so a translation-only republish keeps the approval; a genuinely different label still
/// invalidates it. The stored snapshot is never rewritten.
/// </summary>
public sealed class C14FieldSearchLabelNormalizationTests
{
    private const string Decomposed = "Caf" + "é"; // "Café" as e + COMBINING ACUTE ACCENT (NFD)
    private const string Composed = "Café"; // the same text in NFC

    private static readonly Guid Org = Guid.CreateVersion7();
    private static readonly Guid Form = Guid.CreateVersion7();
    private static readonly Guid Administrator = Guid.CreateVersion7();
    private static readonly Guid Designer = Guid.CreateVersion7();
    private static readonly Guid PublicText = Guid.CreateVersion7();
    private static readonly Guid Status = Guid.CreateVersion7();
    private static readonly Guid OpenOption = Guid.CreateVersion7();

    private static readonly FieldSearchApprovalGate Synthetic = FieldSearchApprovalGate.Create(FieldSearchApprovalGate.SyntheticMode, "Testing", "TestIdentityProvider");

    private readonly InMemoryAuthorityStore store = new();

    public C14FieldSearchLabelNormalizationTests()
    {
        store.Organizations.Add(new OrganizationAuthorizationState { OrganizationId = Org, AuthorizationRevision = 3, ProjectionAppliedRevision = 3 });
        foreach (var user in new[] { Administrator, Designer })
        {
            store.Bindings.Add(new IdentityBinding { IdentityBindingId = Guid.CreateVersion7(), OrganizationId = Org, AuthorityUserId = user, IdentityIssuerUri = "https://idp", IdentitySubjectIdentifier = user.ToString("N"), IdentityBindingEnabled = true });
        }

        store.Resources.Add(new AuthorityResource { AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = Org, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = Form, ResourceLifecycleState = ResourceLifecycleStates.Active });
        store.Edges.Add(Edge(ResourceTypeNames.Organization, Org, OrganizationRoleNames.SystemAdministrator, Administrator));
        store.Edges.Add(Edge(ResourceTypeNames.FormDefinition, Form, "designer", Designer));
        store.Policies.Add(new OrganizationProtectionPolicy { OrganizationProtectionPolicyId = Guid.CreateVersion7(), OrganizationId = Org, MinimumFieldClassification = "Public", PlaintextInternalFieldsPermitted = true, PlaintextSearchPermitted = true, SearchPolicyRevision = 1 });
        store.PublishedVersions.Add(Version(1, Entries(Decomposed, Decomposed)));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static List<PublishedFieldEntry> Entries(string textLabel, string optionLabel) =>
    [
        new(PublicText, "String", "Public", "Standard", textLabel),
        new(Status, "Option", "Public", "Standard", "Status", [new PublishedOptionEntry(OpenOption, optionLabel)]),
    ];

    private static PublishedFormVersion Version(int number, IEnumerable<PublishedFieldEntry> fields) => new()
    {
        PublishedFormVersionId = Guid.CreateVersion7(),
        OrganizationId = Org,
        FormDefinitionId = Form,
        FormVersionNumber = number,
        LayoutDigest = new byte[32],
        FieldManifestJson = FieldSearchRules.WriteManifest(fields),
    };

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

    private async Task<CommandPlan> PlanAsync(Guid user, SecurityCommandKind kind, object payload)
    {
        await using var scope = await store.BeginScopeAsync(Ct);
        var graph = new DesiredStateGraph(store.Edges.Where(e => e.RemovedBySecurityCommandId is null).ToList());
        var request = new SecurityCommandRequest(Org, kind, new ResourceRef(ResourceKind.FormDefinition, Form), 3, JsonSerializer.SerializeToElement(payload, CanonicalJson.Options));
        return await CommandPlanner.PlanAsync(scope, Org, Actor(user), request, graph, Ct, Synthetic);
    }

    private async Task<FieldSearchApproval> ApprovedAsync(Guid field, string op)
    {
        var plan = await PlanAsync(Administrator, SecurityCommandKind.ApproveFieldSearch, new ApproveFieldSearchPayload(Form, field, [op], "GOV-2026-17", FieldSearchApprovalGate.SyntheticStepUpEvidence));
        var approval = Assert.Single(plan.NewApprovals);
        approval.ApprovedOn = DateTimeOffset.UtcNow;
        store.Approvals.Add(approval);
        return approval;
    }

    private Task<CommandPlan> RegisterAsync(int number, char digest, List<PublishedFieldEntry> entries) =>
        PlanAsync(Designer, SecurityCommandKind.RegisterPublishedFormVersion, new RegisterPublishedFormVersionPayload(Form, number, new string(digest, 64), entries));

    [Fact]
    public void LabelsAreComparedUnderNfcAndDifferentTextStillDiffers()
    {
        Assert.NotEqual(Decomposed, Composed); // ordinally different
        Assert.True(FieldSearchRules.SameLabel(Decomposed, Composed));
        Assert.True(FieldSearchRules.SameLabel(Composed, Decomposed));
        Assert.True(FieldSearchRules.SameLabel("Surname", "Surname"));
        Assert.False(FieldSearchRules.SameLabel(Composed, "Cafe"));
        Assert.False(FieldSearchRules.SameLabel("Surname", "surname"));
        Assert.False(FieldSearchRules.SameLabel(null, Composed));
        Assert.True(FieldSearchRules.SameLabel("\uD800x", "\uD800x")); // not valid Unicode: compared as stored, no exception
        Assert.False(FieldSearchRules.SameLabel("\uD800x", "\uD800y"));
    }

    [Fact]
    public async Task ATranslationOnlyRepublishInNfcKeepsApprovalsFrozenFromDecomposedLabels()
    {
        var text = await ApprovedAsync(PublicText, "equals");
        var status = await ApprovedAsync(Status, "is");
        Assert.Equal(Decomposed, text.ApprovedFieldLabelSnapshot);
        var optionSnapshot = status.ApprovedOptionSnapshotJson;

        // Version 2 (v3 layout): the same labels, now NFC; only the layout digest (translations) changed.
        await RegisterAsync(2, 'b', Entries(Composed, Composed));
        Assert.Equal((FieldSearchApprovalStates.Active, 2), (text.ApprovalStateName, text.ApprovedFormVersionNumber));
        Assert.Equal((FieldSearchApprovalStates.Active, 2), (status.ApprovalStateName, status.ApprovedFormVersionNumber));
        Assert.Equal(Decomposed, text.ApprovedFieldLabelSnapshot); // the stored snapshots are never rewritten
        Assert.Equal(optionSnapshot, status.ApprovedOptionSnapshotJson);
    }

    [Fact]
    public async Task AGenuinelyDifferentLabelOrOptionLabelStillInvalidates()
    {
        var text = await ApprovedAsync(PublicText, "equals");
        var status = await ApprovedAsync(Status, "is");

        await RegisterAsync(2, 'b', Entries("Cafè", Decomposed)); // grave instead of acute: a different label
        Assert.Equal((FieldSearchApprovalStates.Invalidated, FieldSearchInvalidationReasons.FormVersionChanged), (text.ApprovalStateName, text.InvalidationReasonCode));
        Assert.Equal((FieldSearchApprovalStates.Active, 2), (status.ApprovalStateName, status.ApprovedFormVersionNumber));

        await RegisterAsync(3, 'c', Entries("Cafè", "Cafè")); // a different option label
        Assert.Equal((FieldSearchApprovalStates.Invalidated, FieldSearchInvalidationReasons.FormVersionChanged), (status.ApprovalStateName, status.InvalidationReasonCode));
    }
}
