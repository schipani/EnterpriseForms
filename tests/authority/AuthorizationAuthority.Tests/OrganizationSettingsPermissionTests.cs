using System.Reflection;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C14b (design §3.8, orchestrator decision 2): <c>organization.settings.view</c> is any member of the organization — the
/// Authority's enabled identity binding, decided without SpiceDB — while the catalogue, settings and localization manage permissions are
/// SpiceDB permissions of organization owners only.
/// </summary>
public sealed class OrganizationSettingsPermissionTests
{
    private const string Issuer = "https://issuer.test";

    private readonly Guid org = Guid.CreateVersion7();
    private readonly Guid member = Guid.CreateVersion7();
    private readonly Guid owner = Guid.CreateVersion7();
    private readonly Guid disabled = Guid.CreateVersion7();
    private readonly InMemoryAuthorityStore store = new();
    private readonly ShareAccessExpiryTests.SpiceDb spice;
    private readonly PermissionCheckService service;

    public OrganizationSettingsPermissionTests()
    {
        var state = new OrganizationAuthorizationState { OrganizationId = org, AuthorizationRevision = 7, ProjectionAppliedRevision = 7, ProjectionZedToken = "zed-7", CheckpointEnforcementModeName = CheckpointEnforcementModes.Asynchronous }.WithJournalDigest();
        store.Organizations.Add(state);
        foreach (var (user, enabled) in new[] { (member, true), (owner, true), (disabled, false) })
        {
            store.Bindings.Add(new IdentityBinding { IdentityBindingId = Guid.CreateVersion7(), OrganizationId = org, AuthorityUserId = user, IdentityIssuerUri = Issuer, IdentitySubjectIdentifier = user.ToString("N"), IdentityBindingEnabled = enabled });
        }

        var proxy = DispatchProxy.Create<ISpiceDbProjection, ShareAccessExpiryTests.SpiceDb>();
        spice = (ShareAccessExpiryTests.SpiceDb)(object)proxy;
        spice.Markers = _ => TestProjection.MarkerFor(state);
        spice.Grants = c => c.ResourceType == ResourceTypeNames.Organization && c.Permission.StartsWith("manage_organization_", StringComparison.Ordinal) && c.SubjectId == owner.ToString("D");
        var transition = new ProjectionMarkerTransitionState();
        transition.MarkCompleted();
        service = new PermissionCheckService(store, new ProjectionIntegrityVerifier(store, proxy, transition, new TestProjection.RecordingAlerts(), new ProjectionIntegrityMetrics(), TimeProvider.System));
    }

    private static VerifiedActor Actor(Guid user) => new(Issuer, user.ToString("N"), "test");

    private PermissionCheckRequest Check(RequestedAction action, Guid? resource = null) => new(org, new ResourceRef(ResourceKind.Organization, resource ?? org), action);

    [Fact]
    public async Task AnyMemberMayViewSettingsWithoutASpiceDbCheck()
    {
        var decision = await service.CheckAsync(Actor(member), Check(RequestedAction.ViewOrganizationSettings), Guid.CreateVersion7(), TestContext.Current.CancellationToken);
        Assert.True(decision.Allowed);
        Assert.DoesNotContain(spice.Asked, c => c.Permission.Contains("settings", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OnlyOwnersHoldTheManagePermissionsAndABatchKeepsItsOrder()
    {
        var actions = new[] { RequestedAction.ManageOrganizationCatalog, RequestedAction.ViewOrganizationSettings, RequestedAction.ManageOrganizationLocalization, RequestedAction.ManageOrganizationSettings };
        var memberDecisions = await service.CheckBatchAsync(Actor(member), actions.Select(a => Check(a)).ToList(), Guid.CreateVersion7(), TestContext.Current.CancellationToken);
        Assert.Equal([false, true, false, false], memberDecisions.Select(d => d.Allowed));
        var ownerDecisions = await service.CheckBatchAsync(Actor(owner), actions.Select(a => Check(a)).ToList(), Guid.CreateVersion7(), TestContext.Current.CancellationToken);
        Assert.Equal([true, true, true, true], ownerDecisions.Select(d => d.Allowed));
        Assert.Contains(spice.Asked, c => c.Permission == "manage_organization_catalog");
    }

    [Fact]
    public async Task ADisabledOrUnboundIdentityAndAnotherOrganizationAreRefused()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(AuthorityErrorCodes.ActorNotBound, (await Assert.ThrowsAsync<AuthorityException>(() => service.CheckAsync(Actor(disabled), Check(RequestedAction.ViewOrganizationSettings), Guid.CreateVersion7(), ct))).ErrorCode);
        Assert.Equal(AuthorityErrorCodes.ActorNotBound, (await Assert.ThrowsAsync<AuthorityException>(() => service.CheckAsync(Actor(Guid.CreateVersion7()), Check(RequestedAction.ViewOrganizationSettings), Guid.CreateVersion7(), ct))).ErrorCode);
        // Membership answers only for the caller's own organization resource; naming another organization is not a membership decision.
        Assert.Equal(AuthorityErrorCodes.InvalidCommand, (await Assert.ThrowsAsync<AuthorityException>(() => service.CheckAsync(Actor(member), Check(RequestedAction.ViewOrganizationSettings, Guid.CreateVersion7()), Guid.CreateVersion7(), ct))).ErrorCode);
    }
}
