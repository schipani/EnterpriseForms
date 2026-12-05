using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using AuthorizationAuthority.Infrastructure.Faults;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-1 (§9.4): <c>UpdateDocumentSecurityPolicy</c> through the real <see cref="SecurityCommandService"/> on the in-memory store:
/// Organization Owner only, step-up required and never stored, If-Match on the policy revision, idempotent replay, an advanced
/// authorization revision, the complete journal body with previous and new values, and the refusals (Sealed, an unavailable minimum, an
/// invalid policy). A refused command changes nothing.
/// </summary>
public sealed class DocumentSecurityPolicyCommandTests
{
    private static readonly HumanCommandStepUpGate Gate = HumanCommandStepUpGate.Create(HumanCommandStepUpGate.SyntheticMode, "Testing", "TestIdentityProvider");
    private readonly Guid org = Guid.CreateVersion7();
    private readonly Guid owner = Guid.CreateVersion7();
    private readonly Guid administrator = Guid.CreateVersion7();
    private readonly InMemoryAuthorityStore store = new();

    public DocumentSecurityPolicyCommandTests()
    {
        store.Organizations.Add(new OrganizationAuthorizationState { OrganizationId = org, AuthorizationRevision = 5, ProjectionAppliedRevision = 5 });
        foreach (var user in new[] { owner, administrator })
        {
            store.Bindings.Add(new IdentityBinding { IdentityBindingId = Guid.CreateVersion7(), OrganizationId = org, AuthorityUserId = user, IdentityIssuerUri = "https://idp", IdentitySubjectIdentifier = user.ToString("N"), IdentityBindingEnabled = true });
        }

        Edge(OrganizationRoleNames.OrganizationOwner, owner);
        Edge(OrganizationRoleNames.SystemAdministrator, administrator);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private long Revision => store.Organizations.Single().AuthorizationRevision;

    private void Edge(string relation, Guid user) => store.Edges.Add(new AuthorityRelationshipEdge
    {
        AuthorityRelationshipEdgeId = Guid.CreateVersion7(), OrganizationId = org, ResourceTypeName = ResourceTypeNames.Organization, ResourceEntityId = org, RelationshipName = relation,
        SubjectTypeName = ResourceTypeNames.User, SubjectEntityId = user, SubjectRelationName = string.Empty,
    });

    private SecurityCommandRequest Request(string[] permitted, string minimum, long expectedPolicyRevision, string? stepUp = HumanCommandStepUpGate.SyntheticStepUpEvidence, long? expectedRevision = null) =>
        new(org, SecurityCommandKind.UpdateDocumentSecurityPolicy, new ResourceRef(ResourceKind.Organization, org), expectedRevision ?? Revision,
            JsonSerializer.SerializeToElement(new UpdateDocumentSecurityPolicyPayload(permitted, minimum, expectedPolicyRevision, stepUp), CanonicalJson.Options));

    private Task<OperationStatus> SubmitAsync(SecurityCommandRequest request, Guid? user = null, string? key = null) =>
        new SecurityCommandService(store, new NoOpFaultInjector(), TimeProvider.System, FieldSearchApprovalGate.Unavailable, humanCommandGate: Gate)
            .SubmitAsync(new VerifiedActor("https://idp", (user ?? owner).ToString("N"), "test"), request, key ?? "policy-" + Guid.NewGuid().ToString("N")[..12], Guid.CreateVersion7(), Ct);

    private async Task<string> RefusedAsync(SecurityCommandRequest request, Guid? user = null)
    {
        var before = (Revision, store.DocumentSecurityPolicies.Select(p => (p.PermittedDocumentSecurityLevels, p.MinimumDocumentSecurityLevel, p.DocumentSecurityPolicyRevision)).ToList());
        var refused = await Assert.ThrowsAsync<AuthorityException>(() => SubmitAsync(request, user));
        Assert.Equal(before.Revision, Revision);
        Assert.Equal(before.Item2, store.DocumentSecurityPolicies.Select(p => (p.PermittedDocumentSecurityLevels, p.MinimumDocumentSecurityLevel, p.DocumentSecurityPolicyRevision)).ToList());
        Assert.All(store.Commands.Where(c => c.CommandStateName == SecurityCommandStates.Rejected), c => Assert.Equal("{}", c.CommandPayloadJson));
        return refused.ErrorCode;
    }

    [Fact]
    public async Task TheOwnerChangesThePolicyWithStepUpAndTheRevisionAdvances()
    {
        var status = await SubmitAsync(Request([DocumentSecurityLevels.Secured], DocumentSecurityLevels.Secured, 0));
        Assert.Equal(6, Revision);
        Assert.Equal(6, status.AuthorizationRevision);
        var policy = Assert.Single(store.DocumentSecurityPolicies);
        Assert.Equal("Secured", policy.PermittedDocumentSecurityLevels);
        Assert.Equal(DocumentSecurityLevels.Secured, policy.MinimumDocumentSecurityLevel);
        Assert.Equal(1, policy.DocumentSecurityPolicyRevision);
        Assert.Equal(DocumentSecurityEnforcementPhases.IntentsRecorded, policy.EnforcementPhaseName);
        Assert.Equal(status.CommandId, policy.UpdatedBySecurityCommandId);

        // The stored command payload never holds the step-up evidence; the journal body records previous and new values.
        var command = store.Commands.Single(c => c.SecurityCommandId == status.CommandId);
        Assert.DoesNotContain(HumanCommandStepUpGate.SyntheticStepUpEvidence, command.CommandPayloadJson, StringComparison.Ordinal);
        var journal = store.Journal.Where(e => e.JournalStreamName == JournalStreamNames.Authorization).Select(e => e.JournalEventBodyJson).Single(b => b.Contains("previous_minimum_document_security_level", StringComparison.Ordinal));
        Assert.DoesNotContain(HumanCommandStepUpGate.SyntheticStepUpEvidence, journal, StringComparison.Ordinal);
        Assert.Contains("\"previous_permitted_document_security_levels\":[\"Secured\",\"Protected\"]", journal, StringComparison.Ordinal);
        Assert.Contains("\"permitted_document_security_levels\":[\"Secured\"]", journal, StringComparison.Ordinal);
        Assert.Contains("\"previous_document_security_policy_revision\":0", journal, StringComparison.Ordinal);
        Assert.Contains("\"document_security_policy_revision\":1", journal, StringComparison.Ordinal);

        // The next change names revision 1 (If-Match).
        await SubmitAsync(Request([DocumentSecurityLevels.Secured, DocumentSecurityLevels.Protected], DocumentSecurityLevels.Secured, 1));
        Assert.Equal(2, policy.DocumentSecurityPolicyRevision);
        Assert.Equal("Secured,Protected", policy.PermittedDocumentSecurityLevels);
        Assert.Equal(7, Revision);
    }

    [Fact]
    public async Task AStalePolicyRevisionIsRefusedWith412()
    {
        await SubmitAsync(Request([DocumentSecurityLevels.Secured], DocumentSecurityLevels.Secured, 0));
        var refused = await Assert.ThrowsAsync<AuthorityException>(() => SubmitAsync(Request([DocumentSecurityLevels.Secured, DocumentSecurityLevels.Protected], DocumentSecurityLevels.Secured, 0)));
        Assert.Equal((DocumentSecurityErrorCodes.PolicyRevisionStale, 412), (refused.ErrorCode, refused.HttpStatusCode));
        Assert.Equal(1, store.DocumentSecurityPolicies.Single().DocumentSecurityPolicyRevision);
    }

    [Fact]
    public async Task AReplayWithTheSameIdempotencyKeyAnswersTheFirstCommand()
    {
        var request = Request([DocumentSecurityLevels.Secured], DocumentSecurityLevels.Secured, 0);
        var first = await SubmitAsync(request, key: "policy-replay");
        var replay = await SubmitAsync(request with { ExpectedAuthorizationRevision = Revision }, key: "policy-replay");
        Assert.Equal(first.CommandId, replay.CommandId);
        Assert.Equal(1, store.DocumentSecurityPolicies.Single().DocumentSecurityPolicyRevision);
        Assert.Equal(6, Revision);
        Assert.Single(store.Commands, c => c.CommandStateName != SecurityCommandStates.Rejected);
    }

    [Fact]
    public async Task OnlyTheOrganizationOwnerWithStepUpMayChangeThePolicy()
    {
        Assert.Equal(AuthorityErrorCodes.Forbidden, await RefusedAsync(Request([DocumentSecurityLevels.Secured], DocumentSecurityLevels.Secured, 0), administrator));
        Assert.Equal(AuthorityErrorCodes.StepUpRequired, await RefusedAsync(Request([DocumentSecurityLevels.Secured], DocumentSecurityLevels.Secured, 0, stepUp: null)));
        Assert.Equal(AuthorityErrorCodes.StepUpRequired, await RefusedAsync(Request([DocumentSecurityLevels.Secured], DocumentSecurityLevels.Secured, 0, stepUp: "forged")));
        Assert.Empty(store.DocumentSecurityPolicies);
    }

    [Theory]
    [InlineData(new[] { "Secured", "Protected", "Sealed" }, "Secured", DocumentSecurityErrorCodes.LevelUnavailable)]
    [InlineData(new[] { "Sealed" }, "Sealed", DocumentSecurityErrorCodes.LevelUnavailable)]
    [InlineData(new[] { "Protected" }, "Protected", DocumentSecurityErrorCodes.LevelUnavailable)]
    // Finding 4: a permitted set with no currently available level would accept no new document anywhere in the organization.
    [InlineData(new[] { "Protected" }, "Secured", DocumentSecurityErrorCodes.LevelUnavailable)]
    [InlineData(new string[0], "Secured", DocumentSecurityErrorCodes.PolicyInvalid)]
    [InlineData(new[] { "Secured" }, "Protected", DocumentSecurityErrorCodes.PolicyInvalid)]
    [InlineData(new[] { "Secured", "Secured" }, "Secured", DocumentSecurityErrorCodes.PolicyInvalid)]
    public async Task SealedAnUnavailableMinimumAndInvalidPoliciesAreRefused(string[] permitted, string minimum, string expected)
    {
        Assert.Equal(expected, await RefusedAsync(Request(permitted, minimum, 0)));
        Assert.Empty(store.DocumentSecurityPolicies);
    }
}
