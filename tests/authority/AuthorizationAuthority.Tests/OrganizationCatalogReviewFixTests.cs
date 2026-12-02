using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.OperatorPlane;
using AuthorizationAuthority.Application.Features.OrganizationCatalogs;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.OrganizationCatalogs;
using AuthorizationAuthority.Domain.Features.Organizations;
using EnterpriseForms.Integrity.Catalogs;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C14b: the AI security review fixes of the catalogue head protocol (M-1, M-2, M-3, m-1, m-3, m-5, m-6, m-7, m-9, m-11, m-12) and
/// the operator reconciliation that leaves RecoveryBlocked (m13, AC-C14b-02): two distinct approvers, the Authority's own committed body
/// only, the business finalizing (or blocking) the reconciled revision.
/// </summary>
public sealed class OrganizationCatalogReviewFixTests : IDisposable
{
    private static readonly Guid Toronto = Guid.CreateVersion7();
    private static readonly Guid Vancouver = Guid.CreateVersion7();
    private static readonly Guid Winnipeg = Guid.CreateVersion7();

    private readonly ImportWorld world = new();
    private readonly ECDsa first = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa second = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly TestProjection.RecordingAlerts alerts = new();

    public void Dispose()
    {
        first.Dispose();
        second.Dispose();
    }

    private OrganizationCatalogService Service => new(world.Store, world.Clock, OrganizationCatalogOptions.ForEnvironment("Testing"), alerts: alerts);

    private OrganizationCatalogReconciliationService Reconciliation => new(world.Store, OperatorApprovalVerifier.Create(new OperatorApprovalOptions
    {
        Mode = OperatorApprovalVerifier.SyntheticMode,
        Approvers =
        [
            new OperatorApproverOptions { ApproverId = "approver-1", PublicKeyBase64 = Convert.ToBase64String(first.ExportSubjectPublicKeyInfo()) },
            new OperatorApproverOptions { ApproverId = "approver-2", PublicKeyBase64 = Convert.ToBase64String(second.ExportSubjectPublicKeyInfo()) },
        ],
    }, "Testing"), alerts, TimeProvider.System);

    private static CancellationToken Ct => ImportWorld.Ct;

    private static CatalogPolicyFenceEntry At(string key, long revision) => new(key, revision);

    private static OrganizationCatalogBody Defaults(string zone = "America/Toronto") =>
        new(OrganizationCatalogTypeKeys.OrganizationDefaults, OrganizationDefaults: new CatalogOrganizationDefaultsRow("CA", null, zone, "en", "iso-24h", "en-ca"));

    private static OrganizationCatalogBody Zones(params (Guid Id, string Key, bool Enabled)[] rows) =>
        new(OrganizationCatalogTypeKeys.TimeZone, OptionPolicies: rows.Select(r => new CatalogOptionPolicyRow(r.Id, r.Enabled, r.Key)).ToList());

    private static string Zero => Convert.ToHexStringLower(new byte[32]);

    private Task<OrganizationCatalogHeads> BootstrapAsync() => Service.BootstrapAsync(new BootstrapOrganizationCatalogueHeadsRequest(world.Org, Defaults()), Guid.CreateVersion7(), Ct);

    private Task<OrganizationCatalogCommandView> PrepareAsync(IReadOnlyList<CatalogPolicyFenceEntry> expected, IReadOnlyList<OrganizationCatalogBody> bodies, string kind = OrganizationCatalogCommandKinds.OptionPolicyUpdate, Guid? user = null,
        IReadOnlyList<ReferenceListDependency>? references = null) =>
        Service.PrepareAsync(ImportWorld.Actor(user ?? world.OrganizationOwner), new PrepareOrganizationCatalogCommandRequest(world.Org, Guid.CreateVersion7(), kind, expected, bodies, null, references), "key-" + Guid.CreateVersion7().ToString("N"), Guid.CreateVersion7(), Ct);

    private Task<OrganizationCatalogCommandView> CommitAsync(OrganizationCatalogCommandView command) => Service.CommitAsync(null, world.Org, command.OrganizationCatalogCommandId, Guid.CreateVersion7(), Ct);

    private Task<OrganizationCatalogCommandView> FinalizeAsync(OrganizationCatalogCommandView command, Guid? marker = null) =>
        Service.FinalizeAsync(command.OrganizationCatalogCommandId, new FinalizeOrganizationCatalogCommandRequest(world.Org, command.MovedHeads.Select(h => new CatalogPolicyDigestEntry(h.CatalogTypeKey, h.CandidatePolicyDigestHex)).ToList(),
            marker ?? command.OrganizationCatalogCommandId), Guid.CreateVersion7(), Ct);

    private OrganizationCatalogHead Head(string key) => world.Store.CatalogHeads.Single(h => h.OrganizationId == world.Org && h.CatalogTypeKey == key);

    private static string Hex(byte[]? bytes) => Convert.ToHexStringLower(bytes ?? []);

    // ---- M-1 sticky baseline provenance ----

    [Fact]
    public async Task ATrustOnFirstUseBaselineStaysVisibleAfterLaterCommands()
    {
        await BootstrapAsync();
        var command = await PrepareAsync([At(OrganizationCatalogTypeKeys.OrganizationDefaults, 1)], [Defaults(zone: "America/Winnipeg")], OrganizationCatalogCommandKinds.OrganizationSettingsUpdate);
        await CommitAsync(command);
        await FinalizeAsync(command);
        var head = (await Service.GetHeadsAsync(null, new OrganizationCatalogHeadsQuery(world.Org, [OrganizationCatalogTypeKeys.OrganizationDefaults]), Guid.CreateVersion7(), Ct)).Heads.Single();
        Assert.Equal((OrganizationCatalogHeadProvenances.Command, OrganizationCatalogHeadProvenances.TrustOnFirstUse), (head.HeadProvenanceName, head.BaselineProvenanceName));
        Assert.Equal(OrganizationCatalogHeadProvenances.Command, Head(OrganizationCatalogTypeKeys.TimeZone).BaselineProvenanceName); // empty set: known to the Authority
    }

    // ---- M-2 and m-5: integrity outcomes ----

    [Fact]
    public async Task AMismatchReportWithAnAcceptableDigestChangesNothing()
    {
        await BootstrapAsync();
        var command = await PrepareAsync([At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))]);
        await CommitAsync(command);
        var head = Head(OrganizationCatalogTypeKeys.TimeZone);
        foreach (var digest in new[] { Hex(head.CommittedPolicyDigest), Hex(head.PreviousPolicyDigest) })
        {
            var view = await Service.ReportMismatchAsync(new ReportOrganizationCatalogMismatchRequest(world.Org, OrganizationCatalogTypeKeys.TimeZone, 2, digest, "DIGEST_MISMATCH"), Guid.CreateVersion7(), Ct);
            Assert.Equal(OrganizationCatalogHeadStates.Committed, view.HeadStateName);
        }

        var block = await Service.BlockAsync(command.OrganizationCatalogCommandId, new BlockOrganizationCatalogCommandRequest(world.Org, "NEITHER_DIGEST", [new(OrganizationCatalogTypeKeys.TimeZone, Hex(head.CommittedPolicyDigest))]), Guid.CreateVersion7(), Ct);
        Assert.Equal(OrganizationCatalogCommandStates.Committed, block.CommandStateName);
        Assert.DoesNotContain(world.Store.Journal, j => j.JournalEventKind == OrganizationCatalogService.RecoveryBlockedEvent);
        Assert.Empty(alerts.Raised);

        var missing = await Assert.ThrowsAsync<AuthorityException>(() => Service.ReportMismatchAsync(new ReportOrganizationCatalogMismatchRequest(world.Org, OrganizationCatalogTypeKeys.TimeZone, 2, null!, "DIGEST_MISMATCH"), Guid.CreateVersion7(), Ct));
        Assert.Equal(OrganizationCatalogErrorCodes.BodyInvalid, missing.ErrorCode);

        var real = await Service.ReportMismatchAsync(new ReportOrganizationCatalogMismatchRequest(world.Org, OrganizationCatalogTypeKeys.TimeZone, 2, Zero, "DIGEST_MISMATCH"), Guid.CreateVersion7(), Ct);
        Assert.Equal(OrganizationCatalogHeadStates.RecoveryBlocked, real.HeadStateName);
        Assert.Contains(alerts.Raised, a => a.AlertKind == "OrganizationCatalogIntegrityMismatch"); // m-11
    }

    [Fact]
    public async Task FinalizeNeedsTheMarkerOfTheCommittedCommand()
    {
        await BootstrapAsync();
        var command = await PrepareAsync([At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))]);
        await CommitAsync(command);
        var wrong = await Assert.ThrowsAsync<AuthorityException>(() => FinalizeAsync(command, Guid.CreateVersion7()));
        Assert.Equal(OrganizationCatalogErrorCodes.SwitchUnverified, wrong.ErrorCode);
        Assert.Equal(OrganizationCatalogHeadStates.Committed, Head(OrganizationCatalogTypeKeys.TimeZone).HeadStateName);
        Assert.Equal(OrganizationCatalogCommandStates.Finalized, (await FinalizeAsync(command)).CommandStateName);
    }

    [Fact]
    public void IntegrityOutcomesAreWorkloadOnlyRoutesAndTheReconciliationIsAnOperatorRoute()
    {
        var root = RepositoryRoot();
        var endpoints = File.ReadAllText(Path.Combine(root, "src", "authority", "AuthorizationAuthority.Api", "Features", "OrganizationCatalogs", "OrganizationCatalogEndpoints.cs"));
        foreach (var call in new[] { "service.FinalizeAsync(WorkloadOnly(", "service.AbandonAsync(WorkloadOnly(", "service.BlockAsync(WorkloadOnly(", "service.ReportMismatchAsync(WorkloadOnly(" })
        {
            Assert.Contains(call, endpoints, StringComparison.Ordinal);
        }

        // The reconciliation is mapped only on the operator group (operator credential), never on the business workload group.
        var operatorGroup = endpoints.IndexOf("RequireAuthorization(InternalAuthentication.OperatorPolicy)", StringComparison.Ordinal);
        Assert.True(operatorGroup > 0 && endpoints.IndexOf("catalog-heads/reconciliation", StringComparison.Ordinal) > operatorGroup);
        var port = File.ReadAllText(Path.Combine(root, "src", "backend", "EnterpriseForms.Application", "Common", "Authority", "IOrganizationCatalogAuthority.cs"));
        Assert.DoesNotContain("Reconcile", port[port.IndexOf("public interface IOrganizationCatalogAuthority", StringComparison.Ordinal)..], StringComparison.Ordinal); // no business route
    }

    // ---- m-1 fence while Committed ----

    [Fact]
    public async Task APreviousRevisionFenceIsPendingWhileCommittedAndChangedOnceFinalized()
    {
        await BootstrapAsync();
        var command = await PrepareAsync([At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))]);
        await CommitAsync(command);
        var view = (await Service.GetHeadsAsync(null, new OrganizationCatalogHeadsQuery(world.Org, [OrganizationCatalogTypeKeys.TimeZone]), Guid.CreateVersion7(), Ct)).Heads.Single();
        Assert.Equal(1L, view.PreviousHeadRevision); // m-2
        var scope = await world.Store.BeginScopeAsync(Ct);
        Assert.Equal(OrganizationCatalogErrorCodes.PolicyPending, (await Assert.ThrowsAsync<AuthorityException>(() => OrganizationCatalogFence.RequireAsync(scope, world.Org, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], Ct))).ErrorCode);
        await FinalizeAsync(command);
        Assert.Equal(OrganizationCatalogErrorCodes.PolicyChanged, (await Assert.ThrowsAsync<AuthorityException>(() => OrganizationCatalogFence.RequireAsync(scope, world.Org, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], Ct))).ErrorCode);
        Assert.Null((await Service.GetHeadsAsync(null, new OrganizationCatalogHeadsQuery(world.Org, [OrganizationCatalogTypeKeys.TimeZone]), Guid.CreateVersion7(), Ct)).Heads.Single().PreviousHeadRevision);
    }

    // ---- m-3 head bodies ----

    [Fact]
    public async Task HeadBodiesAreReadByTheWorkloadOrTheManagePermissionOnly()
    {
        await BootstrapAsync();
        var query = new OrganizationCatalogHeadBodyQuery(world.Org, OrganizationCatalogTypeKeys.FieldOption);
        Assert.Equal(OrganizationCatalogErrorCodes.PermissionRequired, (await Assert.ThrowsAsync<AuthorityException>(() => Service.GetHeadBodyAsync(ImportWorld.Actor(world.Other), query, Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.Equal(OrganizationCatalogErrorCodes.PermissionRequired, (await Assert.ThrowsAsync<AuthorityException>(() => Service.GetHeadBodyAsync(ImportWorld.Actor(world.Designer), query, Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.NotNull(await Service.GetHeadBodyAsync(ImportWorld.Actor(world.OrganizationOwner), query, Guid.CreateVersion7(), Ct));
        Assert.NotNull(await Service.GetHeadBodyAsync(null, query, Guid.CreateVersion7(), Ct));
    }

    // ---- m-6, m-7 ----

    [Fact]
    public async Task ABootstrapRetryAfterLaterCommandsReturnsTheOriginalOutcome()
    {
        await BootstrapAsync();
        var command = await PrepareAsync([At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))]);
        await CommitAsync(command);
        await FinalizeAsync(command);
        var replay = await BootstrapAsync();
        Assert.True(replay.Bootstrapped);
        Assert.Equal(2, replay.Heads.Single(h => h.CatalogTypeKey == OrganizationCatalogTypeKeys.TimeZone).HeadRevision);
        Assert.Equal(OrganizationCatalogErrorCodes.AlreadyBootstrapped, (await Assert.ThrowsAsync<AuthorityException>(() =>
            Service.BootstrapAsync(new BootstrapOrganizationCatalogueHeadsRequest(world.Org, Defaults(zone: "America/Winnipeg")), Guid.CreateVersion7(), Ct))).ErrorCode);
    }

    [Fact]
    public async Task ADisabledIssuerAbandonsTheCommitButAClosedGateIsRetryable()
    {
        await BootstrapAsync();
        var command = await PrepareAsync([At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))]);
        world.State.ProjectionAppliedRevision = world.State.AuthorizationRevision - 1; // projection catching up: the gate is closed
        await Assert.ThrowsAsync<AuthorityException>(() => CommitAsync(command));
        Assert.Equal(OrganizationCatalogCommandStates.Prepared, world.Store.CatalogCommands.Single(c => c.OrganizationCatalogCommandId == command.OrganizationCatalogCommandId).CommandStateName);
        world.Settle();

        world.Store.Bindings.Single(b => b.OrganizationId == world.Org && b.AuthorityUserId == world.OrganizationOwner).IdentityBindingEnabled = false;
        Assert.Equal(OrganizationCatalogErrorCodes.PermissionRequired, (await Assert.ThrowsAsync<AuthorityException>(() => CommitAsync(command))).ErrorCode);
        Assert.Equal(OrganizationCatalogCommandStates.Abandoned, world.Store.CatalogCommands.Single(c => c.OrganizationCatalogCommandId == command.OrganizationCatalogCommandId).CommandStateName);
        Assert.Equal(1, Head(OrganizationCatalogTypeKeys.TimeZone).HeadRevision);
    }

    // ---- m-9 FIELD_OPTION negatives, m-11, m-12 ----

    [Fact]
    public async Task FieldOptionChecksRepeatAtCommitIgnoreUnchangedOrphansAndRefuseForeignForms()
    {
        await BootstrapAsync();
        var option = Guid.CreateVersion7();
        var orphanOption = Guid.CreateVersion7();
        var unreadableForm = Guid.CreateVersion7();
        world.Store.Publications.Single(p => p.FormDefinitionId == world.FormA).FieldManifestJson =
            JsonSerializer.Serialize(new[] { new PublishedFieldEntry(Guid.CreateVersion7(), "Option", "Internal", "Standard", "Status", [new PublishedOptionEntry(option, "Active")]) }, CanonicalJson.Options);
        world.AddEdge(ResourceTypeNames.FormDefinition, world.FormA, "form_user", world.OrganizationOwner);

        // An orphan restriction on a form the owner cannot read, committed earlier (here placed in the committed body directly).
        var orphanBody = new OrganizationCatalogBody(OrganizationCatalogTypeKeys.FieldOption, [new CatalogOptionPolicyRow(orphanOption, false, null, unreadableForm)]);
        var orphanRevision = world.Store.CatalogRevisions.Single(r => r.OrganizationId == world.Org && r.CatalogTypeKey == OrganizationCatalogTypeKeys.FieldOption);
        orphanRevision.PolicyBodyJson = CanonicalJson.Serialize(orphanBody);
        orphanRevision.PolicyDigest = OrganizationCatalogDigestV1.Digest(world.Org, OrganizationCatalogBodies.ToModel(orphanBody));
        Head(OrganizationCatalogTypeKeys.FieldOption).CommittedPolicyDigest = orphanRevision.PolicyDigest;

        var withOrphan = new OrganizationCatalogBody(OrganizationCatalogTypeKeys.FieldOption, [.. orphanBody.OptionPolicies!, new CatalogOptionPolicyRow(option, false, null, world.FormA)]);
        var prepared = await PrepareAsync([At(OrganizationCatalogTypeKeys.FieldOption, 1)], [withOrphan]); // the unchanged orphan does not block
        world.RemoveEdge(ResourceTypeNames.FormDefinition, world.FormA, "form_user", world.OrganizationOwner); // revoked between Prepare and Commit
        Assert.Equal(OrganizationCatalogErrorCodes.EntryUnavailable, (await Assert.ThrowsAsync<AuthorityException>(() => CommitAsync(prepared))).ErrorCode);

        // A form id of another organization is refused like a nonexistent one.
        var foreignForm = Guid.CreateVersion7();
        world.Store.Resources.Add(new AuthorityResource { AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = world.OtherOrg, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = foreignForm, ResourceLifecycleState = ResourceLifecycleStates.Active });
        Assert.Equal(OrganizationCatalogErrorCodes.EntryUnavailable, (await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync([At(OrganizationCatalogTypeKeys.FieldOption, 1)],
            [new OrganizationCatalogBody(OrganizationCatalogTypeKeys.FieldOption, [.. orphanBody.OptionPolicies!, new CatalogOptionPolicyRow(option, false, null, foreignForm)])]))).ErrorCode);
    }

    [Fact]
    public async Task AMismatchReportAbandonsAPreparedCommandAndAStaleCommittedCommandIsReported()
    {
        await BootstrapAsync();
        var prepared = await PrepareAsync([At(OrganizationCatalogTypeKeys.OptionAffinity, 1)], [new OrganizationCatalogBody(OrganizationCatalogTypeKeys.OptionAffinity,
            OptionAffinities: [new CatalogOptionAffinityRow(Guid.CreateVersion7(), OrganizationCatalogTypeKeys.TimeZone, Winnipeg, Guid.CreateVersion7(), null, 0)])], OrganizationCatalogCommandKinds.OptionAffinityUpdate);
        await Service.ReportMismatchAsync(new ReportOrganizationCatalogMismatchRequest(world.Org, OrganizationCatalogTypeKeys.OptionAffinity, 1, Zero, "DIGEST_MISMATCH"), Guid.CreateVersion7(), Ct);
        Assert.Equal(OrganizationCatalogCommandStates.Abandoned, world.Store.CatalogCommands.Single(c => c.OrganizationCatalogCommandId == prepared.OrganizationCatalogCommandId).CommandStateName);

        var committed = await PrepareAsync([At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))]);
        await CommitAsync(committed);
        world.Clock.Advance(OrganizationCatalogService.PreparedLifetime + TimeSpan.FromMinutes(1));
        Assert.Equal(OrganizationCatalogErrorCodes.CommandPending, (await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync([At(OrganizationCatalogTypeKeys.TimeZone, 2)], [Zones((Winnipeg, "America/Winnipeg", false))]))).ErrorCode);
        Assert.Contains(world.Store.Journal, j => j.JournalEventKind == OrganizationCatalogService.StaleCommittedEvent);
        Assert.Contains(alerts.Raised, a => a.AlertKind == "OrganizationCatalogCommittedCommandStale");
    }

    [Fact]
    public async Task TheCycleCheckIncludesTheReferenceEdges()
    {
        await BootstrapAsync();
        Guid a = Guid.CreateVersion7(), b = Guid.CreateVersion7();
        var body = new OrganizationCatalogBody(OrganizationCatalogTypeKeys.ListDependency, ListDependencies: [new CatalogListDependencyRow(Guid.CreateVersion7(), a, b, 1)]);
        var cycle = await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync([At(OrganizationCatalogTypeKeys.ListDependency, 1)], [body], OrganizationCatalogCommandKinds.ListDependencyUpdate, references: [new ReferenceListDependency(b, a)]));
        Assert.Equal(OrganizationCatalogErrorCodes.DependencyCycle, cycle.ErrorCode);
        Assert.Equal(OrganizationCatalogCommandStates.Prepared, (await PrepareAsync([At(OrganizationCatalogTypeKeys.ListDependency, 1)], [body], OrganizationCatalogCommandKinds.ListDependencyUpdate)).CommandStateName);
    }

    [Fact]
    public async Task ACycleThroughAGlobalEdgeIsRefusedAtCommit()
    {
        await BootstrapAsync();
        Guid a = Guid.CreateVersion7(), b = Guid.CreateVersion7();

        // X changes the defaults and was prepared with the global edge b → a (no organization dependency yet: no cycle at Prepare).
        var x = await PrepareAsync([At(OrganizationCatalogTypeKeys.OrganizationDefaults, 1)], [Defaults(zone: "America/Winnipeg")], OrganizationCatalogCommandKinds.OrganizationSettingsUpdate, references: [new ReferenceListDependency(b, a)]);
        Assert.NotNull(world.Store.CatalogCommands.Single(c => c.OrganizationCatalogCommandId == x.OrganizationCatalogCommandId).ReferenceListDependenciesJson);

        // Y then commits the organization dependency a → b (it did not supply the global edge).
        var y = await PrepareAsync([At(OrganizationCatalogTypeKeys.ListDependency, 1)],
            [new OrganizationCatalogBody(OrganizationCatalogTypeKeys.ListDependency, ListDependencies: [new CatalogListDependencyRow(Guid.CreateVersion7(), a, b, 1)])], OrganizationCatalogCommandKinds.ListDependencyUpdate);
        await CommitAsync(y);
        await FinalizeAsync(y);

        // X's commit repeats the cycle check over the committed a → b and its own global b → a: refused, X abandoned, nothing moves.
        Assert.Equal(OrganizationCatalogErrorCodes.DependencyCycle, (await Assert.ThrowsAsync<AuthorityException>(() => CommitAsync(x))).ErrorCode);
        Assert.Equal(OrganizationCatalogCommandStates.Abandoned, world.Store.CatalogCommands.Single(c => c.OrganizationCatalogCommandId == x.OrganizationCatalogCommandId).CommandStateName);
        Assert.Equal(1, Head(OrganizationCatalogTypeKeys.OrganizationDefaults).HeadRevision);
    }

    // ---- fault point CrashAfterCatalogCommandCommit ----

    private sealed class ThrowingFaultInjector(string faultName) : AuthorizationAuthority.Application.Common.Ports.IFaultInjector
    {
        public void CrashIfArmed(string name)
        {
            if (string.Equals(name, faultName, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("crash: " + name);
            }
        }
    }

    [Fact]
    public async Task TheCatalogueCommitCrashPointFiresAfterTheCommitAndIsArmableOnlyInTesting()
    {
        Assert.True(AuthorizationAuthority.Infrastructure.Faults.FaultInjectionGate.Accepts(FaultNames.CrashAfterCatalogCommandCommit));
        Assert.False(AuthorizationAuthority.Infrastructure.Faults.FaultInjectionGate.Accepts("organization-catalog-command:after-commit"));
        Assert.True(AuthorizationAuthority.Infrastructure.Faults.FaultInjectionGate.Enabled(true, "Testing"));
        foreach (var environment in new[] { "Development", "Staging", "Production" })
        {
            Assert.False(AuthorizationAuthority.Infrastructure.Faults.FaultInjectionGate.Enabled(true, environment));
        }

        Assert.False(AuthorizationAuthority.Infrastructure.Faults.FaultInjectionGate.Enabled(false, "Testing")); // no Testing crash injector composed

        await BootstrapAsync();
        var command = await PrepareAsync([At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))]);
        var crashing = new OrganizationCatalogService(world.Store, world.Clock, OrganizationCatalogOptions.ForEnvironment("Testing"), new ThrowingFaultInjector(FaultNames.CrashAfterCatalogCommandCommit));
        await Assert.ThrowsAsync<InvalidOperationException>(() => crashing.CommitAsync(null, world.Org, command.OrganizationCatalogCommandId, Guid.CreateVersion7(), Ct));
        // The crash point lies after the commit: the Authority's state is Committed and the command status tells the business so.
        Assert.Equal(OrganizationCatalogCommandStates.Committed, (await Service.GetCommandAsync(null, world.Org, command.OrganizationCatalogCommandId, Guid.CreateVersion7(), Ct)).CommandStateName);
        Assert.Equal(OrganizationCatalogHeadStates.Committed, Head(OrganizationCatalogTypeKeys.TimeZone).HeadStateName);
    }

    // ---- operator reconciliation (m13, AC-C14b-02) ----

    private async Task<OrganizationCatalogCommandView> BlockedTimeZoneAsync()
    {
        await BootstrapAsync();
        var command = await PrepareAsync([At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))]);
        await CommitAsync(command);
        await Service.BlockAsync(command.OrganizationCatalogCommandId, new BlockOrganizationCatalogCommandRequest(world.Org, "NEITHER_DIGEST", [new(OrganizationCatalogTypeKeys.TimeZone, Zero)]), Guid.CreateVersion7(), Ct);
        return command;
    }

    private static OrganizationCatalogReconciliationRequest Request(Guid operation, bool dryRun, IReadOnlyList<string>? approvals = null, Guid? confirm = null, Guid? org = null) =>
        new(operation, confirm ?? org ?? Guid.Empty, OrganizationCatalogTypeKeys.TimeZone, "Rows tampered in BusinessDb; restore from journal", "INC-2026-77", dryRun, approvals);

    private static string Sign(ECDsa key, string approverId, OrganizationCatalogReconciliationResponse preview)
    {
        var iat = DateTimeOffset.UtcNow;
        var claims = new Dictionary<string, object>
        {
            ["iss"] = OperatorApprovalClaims.Issuer,
            ["aud"] = OperatorApprovalClaims.Audience,
            ["sub"] = approverId,
            ["jti"] = Guid.NewGuid().ToString("N"),
            ["iat"] = iat.ToUnixTimeSeconds(),
            ["nbf"] = iat.AddSeconds(-5).ToUnixTimeSeconds(),
            ["exp"] = iat.AddMinutes(10).ToUnixTimeSeconds(),
            [OperatorApprovalClaims.StatementDigest] = preview.ApprovalStatementSha256,
            [OperatorApprovalClaims.OperationId] = preview.OperationId.ToString("D"),
            [OperatorApprovalClaims.OperationKind] = preview.OperationKind,
            [OperatorApprovalClaims.OrganizationId] = preview.OrganizationId.ToString("D"),
            [OperatorApprovalClaims.TargetAuthorityUserId] = Guid.Empty.ToString("D"),
        };
        var header = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new { alg = "ES256", typ = "JWT", kid = approverId }));
        var payload = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(claims));
        return header + "." + payload + "." + Base64Url.EncodeToString(key.SignData(Encoding.ASCII.GetBytes(header + "." + payload), HashAlgorithmName.SHA256));
    }

    [Fact]
    public async Task ReconciliationNeedsTwoDistinctApproversAndReRegistersTheJournalledBody()
    {
        var blocked = await BlockedTimeZoneAsync();
        var operation = Guid.CreateVersion7();
        var preview = await Reconciliation.ReconcileAsync(world.Org, Request(operation, true, org: world.Org), "ops-harness", Guid.CreateVersion7(), Ct);
        Assert.True(preview.Eligible);
        Assert.Equal((OrganizationCatalogHeadStates.RecoveryBlocked, 2L), (preview.HeadStateName, preview.HeadRevision));
        Assert.Equal(OrganizationCatalogHeadStates.RecoveryBlocked, Head(OrganizationCatalogTypeKeys.TimeZone).HeadStateName); // a dry run changes nothing

        // One approval, or the same approver twice, is refused; nothing changes.
        Assert.Equal(AuthorityErrorCodes.OperatorApprovalInvalid, (await Assert.ThrowsAsync<AuthorityException>(() =>
            Reconciliation.ReconcileAsync(world.Org, Request(operation, false, [Sign(first, "approver-1", preview)], org: world.Org), "ops-harness", Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.Equal(AuthorityErrorCodes.OperatorApprovalsNotIndependent, (await Assert.ThrowsAsync<AuthorityException>(() =>
            Reconciliation.ReconcileAsync(world.Org, Request(operation, false, [Sign(first, "approver-1", preview), Sign(first, "approver-1", preview)], org: world.Org), "ops-harness", Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.Equal(OrganizationCatalogHeadStates.RecoveryBlocked, Head(OrganizationCatalogTypeKeys.TimeZone).HeadStateName);
        Assert.Contains(world.Store.Journal, j => j.JournalEventKind == OrganizationCatalogReconciliationService.RefusedEvent);

        var done = await Reconciliation.ReconcileAsync(world.Org, Request(operation, false, [Sign(first, "approver-1", preview), Sign(second, "approver-2", preview)], org: world.Org), "ops-harness", Guid.CreateVersion7(), Ct);
        Assert.Equal(3L, done.ReconciledHeadRevision);
        var head = Head(OrganizationCatalogTypeKeys.TimeZone);
        Assert.Equal((OrganizationCatalogHeadStates.Committed, 3L, operation), (head.HeadStateName, head.HeadRevision, head.CommittedCatalogCommandId));
        var blockedBody = world.Store.CatalogRevisions.Single(r => r.OrganizationCatalogCommandId == blocked.OrganizationCatalogCommandId);
        var reconciledBody = world.Store.CatalogRevisions.Single(r => r.OrganizationCatalogCommandId == operation);
        Assert.Equal(blockedBody.PolicyBodyJson, reconciledBody.PolicyBodyJson); // the Authority's own committed body, never business data
        Assert.Equal(Hex(blockedBody.PolicyDigest), Hex(head.CommittedPolicyDigest));
        Assert.Contains(world.Store.Journal, j => j.JournalEventKind == OrganizationCatalogReconciliationService.ReconciledEvent && j.JournalEventBodyJson.Contains("approver-2", StringComparison.Ordinal));

        // Idempotent replay; then the business finalizes the reconciled revision after verifying its rebuilt rows.
        Assert.True((await Reconciliation.ReconcileAsync(world.Org, Request(operation, false, [Sign(first, "approver-1", preview), Sign(second, "approver-2", preview)], org: world.Org), "ops-harness", Guid.CreateVersion7(), Ct)).Replayed);
        var command = await Service.GetCommandAsync(null, world.Org, operation, Guid.CreateVersion7(), Ct);
        Assert.Equal(OrganizationCatalogCommandStates.Finalized, (await FinalizeAsync(command)).CommandStateName);
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, Head(OrganizationCatalogTypeKeys.TimeZone).HeadStateName);
    }

    [Fact]
    public async Task ReconciliationRefusesAHeadThatIsNotBlockedAndATamperedAuthorityBody()
    {
        await BootstrapAsync();
        var notBlocked = await Reconciliation.ReconcileAsync(world.Org, Request(Guid.CreateVersion7(), true, org: world.Org), "ops-harness", Guid.CreateVersion7(), Ct);
        Assert.Equal((false, OrganizationCatalogErrorCodes.HeadNotBlocked), (notBlocked.Eligible, notBlocked.RefusalCode));

        await BlockedTimeZoneAsync();
        var blocked = world.Store.CatalogRevisions.Single(r => r.CatalogTypeKey == OrganizationCatalogTypeKeys.TimeZone && r.HeadRevision == 2);
        blocked.PolicyBodyJson = CanonicalJson.Serialize(Zones((Winnipeg, "America/Winnipeg", false))); // the stored body no longer reproduces the head
        var operation = Guid.CreateVersion7();
        var preview = await Reconciliation.ReconcileAsync(world.Org, Request(operation, true, org: world.Org), "ops-harness", Guid.CreateVersion7(), Ct);
        Assert.Equal(OrganizationCatalogErrorCodes.JournalBodyMismatch, preview.RefusalCode);
        Assert.Equal(OrganizationCatalogErrorCodes.JournalBodyMismatch, (await Assert.ThrowsAsync<AuthorityException>(() =>
            Reconciliation.ReconcileAsync(world.Org, Request(operation, false, [Sign(first, "approver-1", preview), Sign(second, "approver-2", preview)], org: world.Org), "ops-harness", Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.Equal(OrganizationCatalogHeadStates.RecoveryBlocked, Head(OrganizationCatalogTypeKeys.TimeZone).HeadStateName);
    }

    [Fact]
    public async Task ReconciliationIsUnavailableWithoutDualControlAndRequiresTheOrganizationConfirmation()
    {
        await BlockedTimeZoneAsync();
        var unavailable = new OrganizationCatalogReconciliationService(world.Store, OperatorApprovalVerifier.Unavailable, alerts, TimeProvider.System);
        Assert.Equal(AuthorityErrorCodes.OperatorDualControlUnavailable, (await Assert.ThrowsAsync<AuthorityException>(() =>
            unavailable.ReconcileAsync(world.Org, Request(Guid.CreateVersion7(), false, ["a.b.c", "d.e.f"], org: world.Org), "ops-harness", Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.Equal(AuthorityErrorCodes.InvalidCommand, (await Assert.ThrowsAsync<AuthorityException>(() =>
            Reconciliation.ReconcileAsync(world.Org, Request(Guid.CreateVersion7(), true, confirm: Guid.CreateVersion7()), "ops-harness", Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.Equal(OrganizationCatalogHeadStates.RecoveryBlocked, Head(OrganizationCatalogTypeKeys.TimeZone).HeadStateName);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "global.json")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repository root not found");
    }
}
