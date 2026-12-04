using System.Text.Json;
using Xunit;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.OrganizationCatalogs;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.OrganizationCatalogs;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using EnterpriseForms.Integrity.Catalogs;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C14b (design §3.7, §3.8; OD-C14b-4 A; delta-review M5–M8; re-review CM-1, CM-2, X-1, m-1, m-2): the organization catalogue head
/// protocol — bootstrap, Prepare (multi-head CAS, permission per head, Authority-computed digests, cross-head invariants), Commit (the
/// commit point, re-checked), Finalize, Abandon, RecoveryBlocked, mismatch reports and the commit fence.
/// </summary>
public sealed class OrganizationCatalogHeadTests
{
    private static readonly Guid Toronto = Guid.CreateVersion7();
    private static readonly Guid Winnipeg = Guid.CreateVersion7();
    private static readonly Guid Vancouver = Guid.CreateVersion7();
    private static readonly Guid English = Guid.CreateVersion7();
    private static readonly Guid French = Guid.CreateVersion7();

    private readonly ImportWorld world = new();

    private OrganizationCatalogService Service => new(world.Store, world.Clock, OrganizationCatalogOptions.ForEnvironment("Testing"));

    private static CancellationToken Ct => ImportWorld.Ct;

    private static VerifiedActor Actor(Guid user) => ImportWorld.Actor(user);

    private static OrganizationCatalogBody Defaults(string zone = "America/Toronto", string language = "en") =>
        new(OrganizationCatalogTypeKeys.OrganizationDefaults, OrganizationDefaults: new CatalogOrganizationDefaultsRow("CA", null, zone, language, "iso-24h", "en-ca"));

    private static OrganizationCatalogBody Zones(params (Guid Id, string Key, bool Enabled)[] rows) =>
        new(OrganizationCatalogTypeKeys.TimeZone, OptionPolicies: rows.Select(r => new CatalogOptionPolicyRow(r.Id, r.Enabled, r.Key)).ToList());

    private static OrganizationCatalogBody Languages(params (Guid Id, string Key, bool Enabled)[] rows) =>
        new(OrganizationCatalogTypeKeys.Language, OptionPolicies: rows.Select(r => new CatalogOptionPolicyRow(r.Id, r.Enabled, r.Key)).ToList());

    private Task<OrganizationCatalogHeads> BootstrapAsync(OrganizationCatalogBody? defaults = null, OrganizationCatalogService? service = null) =>
        (service ?? Service).BootstrapAsync(new BootstrapOrganizationCatalogueHeadsRequest(world.Org, defaults ?? Defaults()), Guid.CreateVersion7(), Ct);

    private Task<OrganizationCatalogCommandView> PrepareAsync(Guid user, IReadOnlyList<CatalogPolicyFenceEntry> expected, IReadOnlyList<OrganizationCatalogBody> bodies, string? key = null, Guid? command = null, string kind = OrganizationCatalogCommandKinds.OptionPolicyUpdate) =>
        Service.PrepareAsync(Actor(user), new PrepareOrganizationCatalogCommandRequest(world.Org, command ?? Guid.CreateVersion7(), kind, expected, bodies), key ?? "key-" + Guid.CreateVersion7().ToString("N"), Guid.CreateVersion7(), Ct);

    private Task<OrganizationCatalogCommandView> CommitAsync(OrganizationCatalogCommandView command, Guid? user = null) =>
        Service.CommitAsync(user is { } u ? Actor(u) : null, world.Org, command.OrganizationCatalogCommandId, Guid.CreateVersion7(), Ct);

    private Task<OrganizationCatalogCommandView> FinalizeAsync(OrganizationCatalogCommandView command, string? digest = null, Guid? marker = null) =>
        Service.FinalizeAsync(command.OrganizationCatalogCommandId, new FinalizeOrganizationCatalogCommandRequest(world.Org,
            command.MovedHeads.Select(h => new CatalogPolicyDigestEntry(h.CatalogTypeKey, digest ?? h.CandidatePolicyDigestHex)).ToList(), marker ?? command.OrganizationCatalogCommandId), Guid.CreateVersion7(), Ct);

    private async Task<OrganizationCatalogCommandView> ApplyAsync(Guid user, IReadOnlyList<CatalogPolicyFenceEntry> expected, IReadOnlyList<OrganizationCatalogBody> bodies, string kind = OrganizationCatalogCommandKinds.OptionPolicyUpdate)
    {
        var prepared = await PrepareAsync(user, expected, bodies, kind: kind);
        await CommitAsync(prepared, user);
        return await FinalizeAsync(prepared);
    }

    private static string Digest(Guid org, OrganizationCatalogBody body) => Convert.ToHexStringLower(OrganizationCatalogDigestV1.Digest(org, OrganizationCatalogBodies.ToModel(body)));

    private OrganizationCatalogHead Head(string key) => world.Store.CatalogHeads.Single(h => h.OrganizationId == world.Org && h.CatalogTypeKey == key);

    private static CatalogPolicyFenceEntry At(string key, long revision) => new(key, revision);

    private static JsonElement Body(SecurityJournalEntry entry) => JsonDocument.Parse(entry.JournalEventBodyJson).RootElement.GetProperty("body");

    // ---- bootstrap (CM-2) and onboarding ----

    [Fact]
    public async Task BeforeBootstrapEveryHeadIsMissingAndEveryCommandAndFenceFailsClosed()
    {
        var heads = await Service.GetHeadsAsync(null, new OrganizationCatalogHeadsQuery(world.Org), Guid.CreateVersion7(), Ct);
        Assert.False(heads.Bootstrapped);
        Assert.Equal(12, heads.Heads.Count);
        Assert.All(heads.Heads, h => Assert.Equal(OrganizationCatalogHeadStates.Missing, h.HeadStateName));

        var refused = await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Winnipeg, "America/Winnipeg", false))]));
        Assert.Equal(OrganizationCatalogErrorCodes.HeadMissing, refused.ErrorCode);
        var fence = await Assert.ThrowsAsync<AuthorityException>(async () => await OrganizationCatalogFence.RequireAsync(await world.Store.BeginScopeAsync(Ct), world.Org, [At(OrganizationCatalogTypeKeys.FieldOption, 1)], Ct));
        Assert.Equal(OrganizationCatalogErrorCodes.HeadMissing, fence.ErrorCode);
    }

    [Fact]
    public async Task BootstrapRegistersEmptyPolicyHeadsItselfAndTheDefaultsAsTrustOnFirstUseOnce()
    {
        var heads = await BootstrapAsync();
        Assert.True(heads.Bootstrapped);
        Assert.All(heads.Heads, h =>
        {
            Assert.Equal(OrganizationCatalogHeadStates.Finalized, h.HeadStateName);
            Assert.Equal(1, h.HeadRevision);
            Assert.Null(h.PendingCommand);
            Assert.Null(h.PreviousPolicyDigestHex);
            Assert.Equal(h.CatalogTypeKey == OrganizationCatalogTypeKeys.OrganizationDefaults ? OrganizationCatalogHeadProvenances.TrustOnFirstUse : OrganizationCatalogHeadProvenances.Command, h.HeadProvenanceName);
            if (h.CatalogTypeKey != OrganizationCatalogTypeKeys.OrganizationDefaults)
            {
                Assert.Equal(Convert.ToHexStringLower(OrganizationCatalogDigestV1.EmptyDigest(world.Org, h.CatalogTypeKey)), h.CommittedPolicyDigestHex);
            }
        });
        Assert.Equal(Digest(world.Org, Defaults()), heads.Heads.Single(h => h.CatalogTypeKey == OrganizationCatalogTypeKeys.OrganizationDefaults).CommittedPolicyDigestHex);

        var journal = world.Store.Journal.Single(j => j.JournalEventKind == OrganizationCatalogService.BootstrappedEvent);
        Assert.Equal(JournalStreamNames.Audit, journal.JournalStreamName);
        Assert.Equal(12, Body(journal).GetProperty("heads").GetArrayLength());

        var replay = await BootstrapAsync();
        Assert.Equal(heads.Heads.Select(h => h.CommittedPolicyDigestHex), replay.Heads.Select(h => h.CommittedPolicyDigestHex));
        var other = await Assert.ThrowsAsync<AuthorityException>(() => BootstrapAsync(Defaults(zone: "America/Winnipeg")));
        Assert.Equal(OrganizationCatalogErrorCodes.AlreadyBootstrapped, other.ErrorCode);
        Assert.Equal(12, world.Store.CatalogHeads.Count);
        Assert.Single(world.Store.Journal, j => j.JournalEventKind == OrganizationCatalogService.BootstrappedEvent);
    }

    [Fact]
    public async Task TrustOnFirstUseBootstrapIsRefusedOutsideDevelopmentAndTesting()
    {
        Assert.False(OrganizationCatalogOptions.ForEnvironment("Production").TrustOnFirstUseBootstrapPermitted);
        Assert.False(OrganizationCatalogOptions.ForEnvironment("Staging").TrustOnFirstUseBootstrapPermitted);
        Assert.True(OrganizationCatalogOptions.ForEnvironment("Development").TrustOnFirstUseBootstrapPermitted);
        var production = new OrganizationCatalogService(world.Store, world.Clock);
        var refused = await Assert.ThrowsAsync<AuthorityException>(() => BootstrapAsync(service: production));
        Assert.Equal(OrganizationCatalogErrorCodes.BootstrapNotPermitted, refused.ErrorCode);
        Assert.Empty(world.Store.CatalogHeads);
        Assert.False((await production.GetHeadsAsync(null, new OrganizationCatalogHeadsQuery(world.Org), Guid.CreateVersion7(), Ct)).Bootstrapped);
    }

    [Fact]
    public async Task BootstrapRefusesInconsistentBodiesAndLeavesTheOrganizationUnbootstrapped()
    {
        var wrongKey = await Assert.ThrowsAsync<AuthorityException>(() => Service.BootstrapAsync(new BootstrapOrganizationCatalogueHeadsRequest(world.Org, Zones()), Guid.CreateVersion7(), Ct));
        Assert.Equal(OrganizationCatalogErrorCodes.BodyInvalid, wrongKey.ErrorCode);
        Guid a = Guid.CreateVersion7(), b = Guid.CreateVersion7();
        var cycle = await Assert.ThrowsAsync<AuthorityException>(() => Service.BootstrapAsync(new BootstrapOrganizationCatalogueHeadsRequest(world.Org, Defaults(),
            new OrganizationCatalogBody(OrganizationCatalogTypeKeys.ListDependency, ListDependencies: [new(Guid.CreateVersion7(), a, b, 1), new(Guid.CreateVersion7(), b, a, 1)])), Guid.CreateVersion7(), Ct));
        Assert.Equal(OrganizationCatalogErrorCodes.DependencyCycle, cycle.ErrorCode);
        Assert.Empty(world.Store.CatalogHeads);
    }

    [Fact]
    public async Task OnboardingRegistersTheInitialHeadsWithTheExplicitDefaults()
    {
        Service.RegisterOnboardingHeads(await world.Store.BeginScopeAsync(Ct), world.State, new CatalogOrganizationDefaultsRowV1("MX", null, "America/Mexico_City", "es", "iso-24h", "es-mx"), Guid.CreateVersion7());
        Assert.Equal(12, world.Store.CatalogHeads.Count);
        Assert.All(world.Store.CatalogHeads, h => Assert.Equal(OrganizationCatalogHeadProvenances.Command, h.HeadProvenanceName));
        var defaults = await Service.GetHeadBodyAsync(null, new OrganizationCatalogHeadBodyQuery(world.Org, OrganizationCatalogTypeKeys.OrganizationDefaults), Guid.CreateVersion7(), Ct);
        Assert.Equal("MX", defaults.Body.OrganizationDefaults!.DefaultCountryCode);
        Assert.Equal(OrganizationCatalogCommandStates.Finalized, defaults.CommandStateName);
        Assert.Equal(Digest(world.Org, defaults.Body), defaults.PolicyDigestHex);
    }

    // ---- Prepare, Commit, Finalize ----

    [Fact]
    public async Task C17AFrozenOrganizationAcceptsNoCatalogueOrSettingsCommandWhileAnotherOrganizationDoes()
    {
        await BootstrapAsync();
        var prepared = await PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))]);
        world.State.OrganizationWriteFenceEnabled = true; // the offboarding freeze (Authority-held)
        Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, (await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Winnipeg, "America/Winnipeg", false))]))).ErrorCode);
        Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, (await Assert.ThrowsAsync<AuthorityException>(() => CommitAsync(prepared, world.OrganizationOwner))).ErrorCode); // prepared before the freeze
        Assert.Equal(OrganizationCatalogCommandStates.Prepared, world.Store.CatalogCommands.Single(c => c.OrganizationCatalogCommandId == prepared.OrganizationCatalogCommandId).CommandStateName);
        // Another organization's settings are unaffected.
        var other = await Service.BootstrapAsync(new BootstrapOrganizationCatalogueHeadsRequest(world.OtherOrg, Defaults()), Guid.CreateVersion7(), Ct);
        Assert.NotEmpty(other.Heads);
    }

    [Fact]
    public async Task PrepareMovesNothingCommitIsTheCommitPointAndFinalizeCompletesTheSwitch()
    {
        await BootstrapAsync();
        var emptyDigest = Convert.ToHexStringLower(OrganizationCatalogDigestV1.EmptyDigest(world.Org, OrganizationCatalogTypeKeys.TimeZone));
        var candidate = Zones((Vancouver, "America/Vancouver", false));
        var prepared = await PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [candidate]);
        Assert.Equal(OrganizationCatalogCommandStates.Prepared, prepared.CommandStateName);
        var moved = Assert.Single(prepared.MovedHeads);
        Assert.Equal(Digest(world.Org, candidate), moved.CandidatePolicyDigestHex); // the Authority's own digest
        Assert.Equal(emptyDigest, moved.PreviousPolicyDigestHex);

        // Prepared: reads and fences serve the committed state; the head shows the pending command.
        var head = (await Service.GetHeadsAsync(Actor(world.Other), new OrganizationCatalogHeadsQuery(world.Org, [OrganizationCatalogTypeKeys.TimeZone]), Guid.CreateVersion7(), Ct)).Heads.Single();
        Assert.Equal((OrganizationCatalogHeadStates.Finalized, 1L, emptyDigest), (head.HeadStateName, head.HeadRevision, head.CommittedPolicyDigestHex));
        Assert.Equal(OrganizationCatalogCommandStates.Prepared, head.PendingCommand!.CommandStateName);
        await OrganizationCatalogFence.RequireAsync(await world.Store.BeginScopeAsync(Ct), world.Org, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], Ct);
        Assert.DoesNotContain(world.Store.Journal, j => j.JournalEventKind == OrganizationCatalogService.CommittedEvent);

        // Commit: the head advances, keeps the previous digest for readers without the finalize marker, and the body is journalled.
        var committed = await CommitAsync(prepared, world.OrganizationOwner);
        Assert.Equal(OrganizationCatalogCommandStates.Committed, committed.CommandStateName);
        head = (await Service.GetHeadsAsync(null, new OrganizationCatalogHeadsQuery(world.Org, [OrganizationCatalogTypeKeys.TimeZone]), Guid.CreateVersion7(), Ct)).Heads.Single();
        Assert.Equal((OrganizationCatalogHeadStates.Committed, 2L, moved.CandidatePolicyDigestHex, emptyDigest), (head.HeadStateName, head.HeadRevision, head.CommittedPolicyDigestHex, head.PreviousPolicyDigestHex));
        Assert.Equal(prepared.OrganizationCatalogCommandId, head.CommittedCommandId);
        var journal = world.Store.Journal.Single(j => j.JournalEventKind == OrganizationCatalogService.CommittedEvent);
        var journalled = Body(journal).GetProperty("moved_heads")[0].GetProperty("committed_body").Deserialize<OrganizationCatalogBody>(CanonicalJson.Options)!;
        Assert.Equal(moved.CandidatePolicyDigestHex, Digest(world.Org, journalled)); // replayable body reproduces the committed digest (G14)
        var fenceOld = await Assert.ThrowsAsync<AuthorityException>(async () => await OrganizationCatalogFence.RequireAsync(await world.Store.BeginScopeAsync(Ct), world.Org, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], Ct));
        Assert.Equal(OrganizationCatalogErrorCodes.PolicyPending, fenceOld.ErrorCode); // review m-1: the previous revision while Committed
        Assert.Equal(OrganizationCatalogCommandStates.Committed, (await CommitAsync(prepared)).CommandStateName); // idempotent

        // Finalize: a wrong digest changes nothing; the committed digests finalize.
        var wrong = await Assert.ThrowsAsync<AuthorityException>(() => FinalizeAsync(prepared, emptyDigest));
        Assert.Equal(OrganizationCatalogErrorCodes.SwitchUnverified, wrong.ErrorCode);
        Assert.Equal(OrganizationCatalogHeadStates.Committed, Head(OrganizationCatalogTypeKeys.TimeZone).HeadStateName);
        var finalized = await FinalizeAsync(prepared);
        Assert.Equal(OrganizationCatalogCommandStates.Finalized, finalized.CommandStateName);
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, Head(OrganizationCatalogTypeKeys.TimeZone).HeadStateName);
        Assert.Null(Head(OrganizationCatalogTypeKeys.TimeZone).PreviousPolicyDigest);
        Assert.Null(Head(OrganizationCatalogTypeKeys.TimeZone).PendingCatalogCommandId);
        Assert.Equal(OrganizationCatalogCommandStates.Finalized, (await FinalizeAsync(prepared)).CommandStateName); // idempotent

        // The commit is the Authority's own: no authorization revision moved, no security command.
        Assert.Equal(7, world.State.AuthorizationRevision);
        Assert.Empty(world.Store.Commands);
    }

    [Fact]
    public async Task ARetryWithTheSameKeyIsIdempotentAndAReusedKeyWithAnotherRequestIsRefused()
    {
        await BootstrapAsync();
        var id = Guid.CreateVersion7();
        var first = await PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))], "same-key-0001", id);
        var replay = await PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))], "same-key-0001", id);
        Assert.Equal(first.OrganizationCatalogCommandId, replay.OrganizationCatalogCommandId);
        Assert.Single(world.Store.CatalogCommands, c => c.CommandIdempotencyKey is not null);

        var conflict = await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Winnipeg, "America/Winnipeg", false))], "same-key-0001", id));
        Assert.Equal(AuthorityErrorCodes.IdempotencyConflict, conflict.ErrorCode);
        var otherActor = await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(world.Other, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))], "same-key-0001", id));
        Assert.Equal(AuthorityErrorCodes.IdempotencyConflict, otherActor.ErrorCode);
    }

    [Fact]
    public async Task APendingCommandIsNeverSupersededAndStaleExpectedRevisionsAreRefused()
    {
        await BootstrapAsync();
        var first = await PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))]);

        var moving = await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Winnipeg, "America/Winnipeg", false))]));
        Assert.Equal(OrganizationCatalogErrorCodes.CommandPending, moving.ErrorCode);
        var validating = await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(world.OrganizationOwner,
            [At(OrganizationCatalogTypeKeys.TimeZone, 1), At(OrganizationCatalogTypeKeys.OrganizationDefaults, 1)], [Defaults(zone: "America/Winnipeg")], kind: OrganizationCatalogCommandKinds.OrganizationSettingsUpdate));
        Assert.Equal(OrganizationCatalogErrorCodes.CommandPending, validating.ErrorCode);

        // Still refused while Committed and not yet Finalized.
        await CommitAsync(first);
        var whileCommitted = await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 2)], [Zones((Winnipeg, "America/Winnipeg", false))]));
        Assert.Equal(OrganizationCatalogErrorCodes.CommandPending, whileCommitted.ErrorCode);
        Assert.Equal(first.OrganizationCatalogCommandId, Head(OrganizationCatalogTypeKeys.TimeZone).PendingCatalogCommandId);

        await FinalizeAsync(first);
        var stale = await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Winnipeg, "America/Winnipeg", false))]));
        Assert.Equal(OrganizationCatalogErrorCodes.HeadRevisionStale, stale.ErrorCode);
        var staleValidated = await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(world.OrganizationOwner,
            [At(OrganizationCatalogTypeKeys.Language, 3), At(OrganizationCatalogTypeKeys.TimeZone, 2)], [Zones((Vancouver, "America/Vancouver", false), (Winnipeg, "America/Winnipeg", false))]));
        Assert.Equal(OrganizationCatalogErrorCodes.HeadRevisionStale, staleValidated.ErrorCode);
    }

    [Fact]
    public async Task AValidatedHeadThatAdvancedAfterPrepareAbandonsTheCommandAtCommit()
    {
        await BootstrapAsync();
        // Command A validates LANGUAGE (unmoved) and moves TIME_ZONE; command B then commits a LANGUAGE change.
        var a = await PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.Language, 1), At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))]);
        await ApplyAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.Language, 1)], [Languages((French, "fr", false))]);
        var refused = await Assert.ThrowsAsync<AuthorityException>(() => CommitAsync(a));
        Assert.Equal(OrganizationCatalogErrorCodes.HeadRevisionStale, refused.ErrorCode);
        Assert.Equal(OrganizationCatalogCommandStates.Abandoned, world.Store.CatalogCommands.Single(c => c.OrganizationCatalogCommandId == a.OrganizationCatalogCommandId).CommandStateName);
        Assert.Null(Head(OrganizationCatalogTypeKeys.TimeZone).PendingCatalogCommandId);
        Assert.Equal(1, Head(OrganizationCatalogTypeKeys.TimeZone).HeadRevision);
    }

    [Fact]
    public async Task ARevocationBetweenPrepareAndCommitRefusesTheCommit()
    {
        await BootstrapAsync();
        var prepared = await PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))]);
        world.RemoveEdge(ResourceTypeNames.Organization, world.Org, OrganizationRoleNames.OrganizationOwner, world.OrganizationOwner);
        var refused = await Assert.ThrowsAsync<AuthorityException>(() => CommitAsync(prepared)); // even when the workload commits
        Assert.Equal(OrganizationCatalogErrorCodes.PermissionRequired, refused.ErrorCode);
        Assert.Equal(1, Head(OrganizationCatalogTypeKeys.TimeZone).HeadRevision);
        Assert.Contains(world.Store.Journal, j => j.JournalEventKind == OrganizationCatalogService.AbandonedEvent);
        var again = await Assert.ThrowsAsync<AuthorityException>(() => CommitAsync(prepared));
        Assert.Equal(OrganizationCatalogErrorCodes.CommandStateInvalid, again.ErrorCode);
    }

    [Fact]
    public async Task OnlyAPreparedCommandCanBeAbandonedAndAnExpiredOneIsAbandonedByTheNextPrepare()
    {
        await BootstrapAsync();
        var prepared = await PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))]);
        var abandoned = await Service.AbandonAsync(prepared.OrganizationCatalogCommandId, new AbandonOrganizationCatalogCommandRequest(world.Org, "STAGING_FAILED"), Guid.CreateVersion7(), Ct);
        Assert.Equal(OrganizationCatalogCommandStates.Abandoned, abandoned.CommandStateName);
        Assert.Null(Head(OrganizationCatalogTypeKeys.TimeZone).PendingCatalogCommandId);
        var commitAbandoned = await Assert.ThrowsAsync<AuthorityException>(() => CommitAsync(prepared));
        Assert.Equal(OrganizationCatalogErrorCodes.CommandStateInvalid, commitAbandoned.ErrorCode);

        // A Committed command can never be abandoned.
        var committed = await PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Winnipeg, "America/Winnipeg", false))]);
        await CommitAsync(committed);
        var refused = await Assert.ThrowsAsync<AuthorityException>(() => Service.AbandonAsync(committed.OrganizationCatalogCommandId, new AbandonOrganizationCatalogCommandRequest(world.Org, "LOST"), Guid.CreateVersion7(), Ct));
        Assert.Equal(OrganizationCatalogErrorCodes.CommandStateInvalid, refused.ErrorCode);
        await FinalizeAsync(committed);

        // Expiry: a commit after the lifetime abandons; a stale Prepared command no longer blocks the next Prepare.
        var late = await PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 2)], [Zones((Winnipeg, "America/Winnipeg", false), (Vancouver, "America/Vancouver", false))]);
        world.Clock.Advance(OrganizationCatalogService.PreparedLifetime + TimeSpan.FromSeconds(1));
        var next = await PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 2)], [Zones((Toronto, "America/Toronto", true))]);
        Assert.Equal(OrganizationCatalogCommandStates.Abandoned, world.Store.CatalogCommands.Single(c => c.OrganizationCatalogCommandId == late.OrganizationCatalogCommandId).CommandStateName);
        Assert.Equal(next.OrganizationCatalogCommandId, Head(OrganizationCatalogTypeKeys.TimeZone).PendingCatalogCommandId);
        world.Clock.Advance(OrganizationCatalogService.PreparedLifetime + TimeSpan.FromSeconds(1));
        var expired = await Assert.ThrowsAsync<AuthorityException>(() => CommitAsync(next));
        Assert.Equal(OrganizationCatalogErrorCodes.CommandExpired, expired.ErrorCode);
    }

    [Fact]
    public async Task DisablingADefaultNeedsItsReplacementInTheSameCommandWhichMovesBothHeadsAtomically()
    {
        await BootstrapAsync();
        var alone = await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Toronto, "America/Toronto", false))]));
        Assert.Equal(OrganizationCatalogErrorCodes.DefaultDisabled, alone.ErrorCode);
        Assert.Contains(world.Store.Journal, j => j.JournalEventKind == OrganizationCatalogService.RejectedEvent && j.JournalEventBodyJson.Contains(OrganizationCatalogErrorCodes.DefaultDisabled, StringComparison.Ordinal));
        Assert.Null(Head(OrganizationCatalogTypeKeys.TimeZone).PendingCatalogCommandId);

        var both = await PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1), At(OrganizationCatalogTypeKeys.OrganizationDefaults, 1)],
            [Zones((Toronto, "America/Toronto", false)), Defaults(zone: "America/Winnipeg")], kind: OrganizationCatalogCommandKinds.OrganizationSettingsUpdate);
        Assert.Equal(2, both.MovedHeads.Count);
        await CommitAsync(both, world.OrganizationOwner);
        Assert.All(new[] { OrganizationCatalogTypeKeys.TimeZone, OrganizationCatalogTypeKeys.OrganizationDefaults }, k =>
        {
            Assert.Equal(2, Head(k).HeadRevision);
            Assert.Equal(OrganizationCatalogHeadStates.Committed, Head(k).HeadStateName);
            Assert.Equal(both.OrganizationCatalogCommandId, Head(k).CommittedCatalogCommandId);
        });
        await FinalizeAsync(both);
        Assert.All(new[] { OrganizationCatalogTypeKeys.TimeZone, OrganizationCatalogTypeKeys.OrganizationDefaults }, k => Assert.Equal(OrganizationCatalogHeadStates.Finalized, Head(k).HeadStateName));
    }

    [Fact]
    public async Task TheFallbackLanguageListDefaultsAndDependencyCyclesAreCheckedByTheAuthority()
    {
        await BootstrapAsync();
        var english = await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.Language, 1)], [Languages((English, "en", false))]));
        Assert.Equal(OrganizationCatalogErrorCodes.FallbackLanguageRequired, english.ErrorCode);

        var item = Guid.CreateVersion7();
        var listDefault = await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.ListOption, 1), At(OrganizationCatalogTypeKeys.OrganizationDefaults, 1)],
            [new OrganizationCatalogBody(OrganizationCatalogTypeKeys.ListOption, [new CatalogOptionPolicyRow(item, false)]),
             Defaults() with { ListConfigurations = [new CatalogListConfigurationRow(Guid.CreateVersion7(), Guid.CreateVersion7(), true, item)] }], kind: OrganizationCatalogCommandKinds.ListConfigurationUpdate));
        Assert.Equal(OrganizationCatalogErrorCodes.DefaultDisabled, listDefault.ErrorCode);

        Guid a = Guid.CreateVersion7(), b = Guid.CreateVersion7(), c = Guid.CreateVersion7();
        var cycle = await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.ListDependency, 1)],
            [new OrganizationCatalogBody(OrganizationCatalogTypeKeys.ListDependency, ListDependencies: [new(Guid.CreateVersion7(), a, b, 1), new(Guid.CreateVersion7(), b, c, 1), new(Guid.CreateVersion7(), c, a, 1)])],
            kind: OrganizationCatalogCommandKinds.ListDependencyUpdate));
        Assert.Equal(OrganizationCatalogErrorCodes.DependencyCycle, cycle.ErrorCode);

        var malformed = await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)],
            [new OrganizationCatalogBody(OrganizationCatalogTypeKeys.TimeZone, [new CatalogOptionPolicyRow(Winnipeg, false)])])); // no natural key
        Assert.Equal(OrganizationCatalogErrorCodes.BodyInvalid, malformed.ErrorCode);
        var noChange = await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones()]));
        Assert.Equal(OrganizationCatalogErrorCodes.NoChange, noChange.ErrorCode);
        var unnamed = await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.Language, 1)], [Zones((Winnipeg, "America/Winnipeg", false))]));
        Assert.Equal(OrganizationCatalogErrorCodes.BodyInvalid, unnamed.ErrorCode); // a moved head must be among the expected revisions
        Assert.Single(world.Store.CatalogCommands); // only the bootstrap
    }

    [Fact]
    public async Task OnlyOrganizationOwnersMayChangeCataloguesAndNoOtherRoleGainsAnything()
    {
        await BootstrapAsync();
        var auditor = Guid.CreateVersion7();
        world.AddUser(world.Org, auditor);
        world.AddEdge(ResourceTypeNames.Organization, world.Org, OrganizationRoleNames.SecurityAuditor, auditor);
        foreach (var user in new[] { world.Designer, world.Administrator, world.Other, auditor })
        {
            foreach (var (key, body) in new[]
            {
                (OrganizationCatalogTypeKeys.TimeZone, Zones((Winnipeg, "America/Winnipeg", false))),
                (OrganizationCatalogTypeKeys.Language, Languages((French, "fr", false))),
                (OrganizationCatalogTypeKeys.OrganizationDefaults, Defaults(zone: "America/Winnipeg")),
            })
            {
                var refused = await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(user, [At(key, 1)], [body]));
                Assert.Equal(OrganizationCatalogErrorCodes.PermissionRequired, refused.ErrorCode);
            }
        }

        var foreignOwner = Guid.CreateVersion7();
        world.AddUser(world.OtherOrg, foreignOwner);
        var foreign = await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(foreignOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Winnipeg, "America/Winnipeg", false))]));
        Assert.Equal(AuthorityErrorCodes.ActorNotBound, foreign.ErrorCode);
        Assert.Single(world.Store.CatalogCommands);
        Assert.Equal(12, world.Store.Journal.Count(j => j.JournalEventKind == OrganizationCatalogService.RejectedEvent));

        // Another user can neither commit nor see the owner's command; the business workload can.
        var prepared = await PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Winnipeg, "America/Winnipeg", false))]);
        var other = await Assert.ThrowsAsync<AuthorityException>(() => CommitAsync(prepared, world.Other));
        Assert.Equal(AuthorityErrorCodes.NotFound, other.ErrorCode);
        Assert.Equal(OrganizationCatalogCommandStates.Committed, (await CommitAsync(prepared)).CommandStateName);
    }

    [Fact]
    public void CataloguePermissionsMapToTheHeadAndTheChangedDefaults()
    {
        var before = OrganizationCatalogBodies.ToModel(Defaults());
        Assert.Equal([OrganizationCatalogPermissions.ManageLocalization], OrganizationCatalogPermissions.Required(OrganizationCatalogTypeKeys.Language, null, OrganizationCatalogBodies.ToModel(Languages())));
        Assert.Equal([OrganizationCatalogPermissions.ManageCatalog], OrganizationCatalogPermissions.Required(OrganizationCatalogTypeKeys.FieldOption, null, OrganizationCatalogBodies.ToModel(new OrganizationCatalogBody(OrganizationCatalogTypeKeys.FieldOption))));
        Assert.Equal([OrganizationCatalogPermissions.ManageSettings], OrganizationCatalogPermissions.Required(OrganizationCatalogTypeKeys.OrganizationDefaults, before, OrganizationCatalogBodies.ToModel(Defaults(zone: "America/Winnipeg"))));
        Assert.Equal([OrganizationCatalogPermissions.ManageLocalization], OrganizationCatalogPermissions.Required(OrganizationCatalogTypeKeys.OrganizationDefaults, before, OrganizationCatalogBodies.ToModel(Defaults(language: "fr"))));
        Assert.Equal([OrganizationCatalogPermissions.ManageCatalog], OrganizationCatalogPermissions.Required(OrganizationCatalogTypeKeys.OrganizationDefaults, before,
            OrganizationCatalogBodies.ToModel(Defaults() with { ListConfigurations = [new CatalogListConfigurationRow(Guid.CreateVersion7(), Guid.CreateVersion7(), false, null)] })));
    }

    [Fact]
    public async Task FieldOptionRestrictionsNeedADirectGrantAndCreateRecordOnlyReachesPublishedOptions()
    {
        await BootstrapAsync();
        var published = Guid.CreateVersion7();
        var draftOnly = Guid.CreateVersion7();
        world.Store.Publications.Single(p => p.FormDefinitionId == world.FormA).FieldManifestJson =
            JsonSerializer.Serialize(new[] { new PublishedFieldEntry(Guid.CreateVersion7(), "Option", "Internal", "Standard", "Status", [new PublishedOptionEntry(published, "Active")]) }, CanonicalJson.Options);
        OrganizationCatalogBody Restrict(Guid option, Guid form) => new(OrganizationCatalogTypeKeys.FieldOption, [new CatalogOptionPolicyRow(option, false, null, form)]);
        async Task<string> RefusalAsync(Guid user, Guid option, Guid form) =>
            (await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(user, [At(OrganizationCatalogTypeKeys.FieldOption, 1)], [Restrict(option, form)]))).ErrorCode;

        Assert.Equal(OrganizationCatalogErrorCodes.EntryUnavailable, await RefusalAsync(world.OrganizationOwner, published, world.FormA)); // no grant
        Assert.Equal(OrganizationCatalogErrorCodes.EntryUnavailable, await RefusalAsync(world.OrganizationOwner, published, Guid.CreateVersion7())); // nonexistent, same code

        // A team-derived grant does not count (M2).
        world.Store.Edges.Add(new AuthorityRelationshipEdge
        {
            AuthorityRelationshipEdgeId = Guid.CreateVersion7(), OrganizationId = world.Org, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = world.FormA, RelationshipName = "form_user",
            SubjectTypeName = ResourceTypeNames.Team, SubjectEntityId = world.Team, SubjectRelationName = "member",
        });
        world.AddEdge(ResourceTypeNames.Team, world.Team, "member", world.OrganizationOwner);
        Assert.Equal(OrganizationCatalogErrorCodes.EntryUnavailable, await RefusalAsync(world.OrganizationOwner, published, world.FormA));

        // A direct create_record grant reaches the published options only (m-1); design reaches the draft options too.
        world.AddEdge(ResourceTypeNames.FormDefinition, world.FormA, "form_user", world.OrganizationOwner);
        Assert.Equal(OrganizationCatalogErrorCodes.EntryUnavailable, await RefusalAsync(world.OrganizationOwner, draftOnly, world.FormA));
        var accepted = await PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.FieldOption, 1)], [Restrict(published, world.FormA)]);
        Assert.Equal(OrganizationCatalogCommandStates.Prepared, accepted.CommandStateName);
        await Service.AbandonAsync(accepted.OrganizationCatalogCommandId, new AbandonOrganizationCatalogCommandRequest(world.Org, "TEST"), Guid.CreateVersion7(), Ct);
        world.AddEdge(ResourceTypeNames.FormDefinition, world.FormA, "designer", world.OrganizationOwner);
        // Review M-3: a designer cannot restrict a draft-only option either (a stated narrowing), nor an option of another form.
        Assert.Equal(OrganizationCatalogErrorCodes.EntryUnavailable, await RefusalAsync(world.OrganizationOwner, draftOnly, world.FormA));
        var otherFormOption = Guid.CreateVersion7();
        world.Store.Publications.Single(p => p.FormDefinitionId == world.FormB).FieldManifestJson =
            JsonSerializer.Serialize(new[] { new PublishedFieldEntry(Guid.CreateVersion7(), "Option", "Internal", "Standard", "Other", [new PublishedOptionEntry(otherFormOption, "Other")]) }, CanonicalJson.Options);
        Assert.Equal(OrganizationCatalogErrorCodes.EntryUnavailable, await RefusalAsync(world.OrganizationOwner, otherFormOption, world.FormA));
        Assert.Equal(OrganizationCatalogCommandStates.Prepared, (await PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.FieldOption, 1)], [Restrict(published, world.FormA)])).CommandStateName);
    }

    // ---- RecoveryBlocked and mismatch reports ----

    [Fact]
    public async Task ACommittedCommandThatCannotBeSwitchedBlocksItsHeadsAndEverythingThatNeedsThemFailsClosed()
    {
        await BootstrapAsync();
        var command = await PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))]);
        var notCommitted = await Assert.ThrowsAsync<AuthorityException>(() => Service.BlockAsync(command.OrganizationCatalogCommandId, new BlockOrganizationCatalogCommandRequest(world.Org, "NEITHER_DIGEST", [new(OrganizationCatalogTypeKeys.TimeZone, Convert.ToHexStringLower(new byte[32]))]), Guid.CreateVersion7(), Ct));
        Assert.Equal(OrganizationCatalogErrorCodes.CommandStateInvalid, notCommitted.ErrorCode);
        await CommitAsync(command);
        var blocked = await Service.BlockAsync(command.OrganizationCatalogCommandId, new BlockOrganizationCatalogCommandRequest(world.Org, "NEITHER_DIGEST", [new(OrganizationCatalogTypeKeys.TimeZone, Convert.ToHexStringLower(new byte[32]))]), Guid.CreateVersion7(), Ct);
        Assert.Equal(OrganizationCatalogCommandStates.RecoveryBlocked, blocked.CommandStateName);
        Assert.Equal(OrganizationCatalogHeadStates.RecoveryBlocked, Head(OrganizationCatalogTypeKeys.TimeZone).HeadStateName);
        Assert.Contains(world.Store.Journal, j => j.JournalEventKind == OrganizationCatalogService.RecoveryBlockedEvent);

        Assert.Equal(OrganizationCatalogErrorCodes.CommandStateInvalid, (await Assert.ThrowsAsync<AuthorityException>(() => FinalizeAsync(command))).ErrorCode);
        Assert.Equal(OrganizationCatalogErrorCodes.RecoveryBlocked, (await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 2)], [Zones((Winnipeg, "America/Winnipeg", false))]))).ErrorCode);
        Assert.Equal(OrganizationCatalogErrorCodes.RecoveryBlocked, (await Assert.ThrowsAsync<AuthorityException>(async () => await OrganizationCatalogFence.RequireAsync(await world.Store.BeginScopeAsync(Ct), world.Org, [At(OrganizationCatalogTypeKeys.TimeZone, 2)], Ct))).ErrorCode);
        // A defaults change re-checks the invariants against the blocked zone head: refused.
        Assert.Equal(OrganizationCatalogErrorCodes.RecoveryBlocked, (await Assert.ThrowsAsync<AuthorityException>(() => PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.OrganizationDefaults, 1)], [Defaults(zone: "America/Winnipeg")],
            kind: OrganizationCatalogCommandKinds.OrganizationSettingsUpdate))).ErrorCode);
    }

    [Fact]
    public async Task AReportedMismatchBlocksTheHeadAndAStaleReportChangesNothing()
    {
        await BootstrapAsync();
        var stale = await Assert.ThrowsAsync<AuthorityException>(() => Service.ReportMismatchAsync(
            new ReportOrganizationCatalogMismatchRequest(world.Org, OrganizationCatalogTypeKeys.FieldOption, 5, Convert.ToHexStringLower(new byte[32]), "DIGEST_MISMATCH"), Guid.CreateVersion7(), Ct));
        Assert.Equal(OrganizationCatalogErrorCodes.HeadRevisionStale, stale.ErrorCode);
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, Head(OrganizationCatalogTypeKeys.FieldOption).HeadStateName);

        var head = await Service.ReportMismatchAsync(
            new ReportOrganizationCatalogMismatchRequest(world.Org, OrganizationCatalogTypeKeys.FieldOption, 1, Convert.ToHexStringLower(new byte[32]), "DIGEST_MISMATCH"), Guid.CreateVersion7(), Ct);
        Assert.Equal(OrganizationCatalogHeadStates.RecoveryBlocked, head.HeadStateName);
        var incident = world.Store.Journal.Single(j => j.JournalEventKind == OrganizationCatalogService.RecoveryBlockedEvent);
        Assert.Equal(JournalStreamNames.Audit, incident.JournalStreamName);
        Assert.Contains("DIGEST_MISMATCH", incident.JournalEventBodyJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMismatchOnACommittedHeadBlocksEveryHeadOfItsCommand()
    {
        await BootstrapAsync();
        var both = await PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1), At(OrganizationCatalogTypeKeys.OrganizationDefaults, 1)],
            [Zones((Toronto, "America/Toronto", false)), Defaults(zone: "America/Winnipeg")], kind: OrganizationCatalogCommandKinds.OrganizationSettingsUpdate);
        await CommitAsync(both);
        await Service.ReportMismatchAsync(new ReportOrganizationCatalogMismatchRequest(world.Org, OrganizationCatalogTypeKeys.TimeZone, 2, Convert.ToHexStringLower(new byte[32]), "NEITHER_DIGEST"), Guid.CreateVersion7(), Ct);
        Assert.Equal(OrganizationCatalogHeadStates.RecoveryBlocked, Head(OrganizationCatalogTypeKeys.TimeZone).HeadStateName);
        Assert.Equal(OrganizationCatalogHeadStates.RecoveryBlocked, Head(OrganizationCatalogTypeKeys.OrganizationDefaults).HeadStateName);
        Assert.Equal(OrganizationCatalogCommandStates.RecoveryBlocked, world.Store.CatalogCommands.Single(c => c.OrganizationCatalogCommandId == both.OrganizationCatalogCommandId).CommandStateName);
    }

    // ---- the fence ----

    [Fact]
    public async Task TheFenceNamesCommittedRevisionsAndRefusesAdvancedBlockedMissingOrMalformedEntries()
    {
        await BootstrapAsync();
        var scope = await world.Store.BeginScopeAsync(Ct);
        await OrganizationCatalogFence.RequireAsync(scope, world.Org, OrganizationCatalogFence.Normalize([At(OrganizationCatalogTypeKeys.FieldOption, 1), At(OrganizationCatalogTypeKeys.ListOption, 1)]), Ct);
        await OrganizationCatalogFence.RequireAsync(scope, world.Org, OrganizationCatalogFence.Normalize(null), Ct); // no fence: no catalogue validation happened

        var command = await PrepareAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))]);
        await CommitAsync(command);
        var pendingSwitch = await Assert.ThrowsAsync<AuthorityException>(() => OrganizationCatalogFence.RequireAsync(scope, world.Org, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], Ct));
        Assert.Equal((OrganizationCatalogErrorCodes.PolicyPending, 409, true), (pendingSwitch.ErrorCode, pendingSwitch.HttpStatusCode, pendingSwitch.Retryable)); // review m-1
        await FinalizeAsync(command);
        var advanced = await Assert.ThrowsAsync<AuthorityException>(() => OrganizationCatalogFence.RequireAsync(scope, world.Org, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], Ct));
        Assert.Equal((OrganizationCatalogErrorCodes.PolicyChanged, 409, true), (advanced.ErrorCode, advanced.HttpStatusCode, advanced.Retryable));
        await OrganizationCatalogFence.RequireAsync(scope, world.Org, [At(OrganizationCatalogTypeKeys.TimeZone, 2)], Ct); // validated against the committed rows (marker present)

        Assert.Equal(OrganizationCatalogErrorCodes.BodyInvalid, Assert.Throws<AuthorityException>(() => OrganizationCatalogFence.Normalize([At(OrganizationCatalogTypeKeys.OptionAffinity, 1)])).ErrorCode);
        Assert.Equal(OrganizationCatalogErrorCodes.BodyInvalid, Assert.Throws<AuthorityException>(() => OrganizationCatalogFence.Normalize([At("UNKNOWN", 1)])).ErrorCode);
        Assert.Equal(OrganizationCatalogErrorCodes.BodyInvalid, Assert.Throws<AuthorityException>(() => OrganizationCatalogFence.Normalize([At(OrganizationCatalogTypeKeys.FieldOption, 1), At(OrganizationCatalogTypeKeys.FieldOption, 1)])).ErrorCode);
        var foreign = await Assert.ThrowsAsync<AuthorityException>(() => OrganizationCatalogFence.RequireAsync(scope, world.OtherOrg, [At(OrganizationCatalogTypeKeys.FieldOption, 1)], Ct));
        Assert.Equal(OrganizationCatalogErrorCodes.HeadMissing, foreign.ErrorCode);
    }

    [Fact]
    public async Task TheImportRegistrationCommandIsRefusedWhenAFencedHeadAdvanced()
    {
        await BootstrapAsync();
        await ApplyAsync(world.OrganizationOwner, [At(OrganizationCatalogTypeKeys.TimeZone, 1)], [Zones((Vancouver, "America/Vancouver", false))]);
        world.Settle();
        var payload = JsonSerializer.SerializeToElement(new RegisterImportedRecordsPayload(Guid.CreateVersion7(), 1, Convert.ToBase64String(new byte[32]),
            [new ImportedRecordRegistration("row-1", Guid.CreateVersion7(), world.FormA, world.VersionA, ImportWorld.RandomHex())], [At(OrganizationCatalogTypeKeys.TimeZone, 1)]), CanonicalJson.Options);
        var request = new SecurityCommandRequest(world.Org, SecurityCommandKind.RegisterImportedRecords, new ResourceRef(ResourceKind.Organization, world.Org), world.State.AuthorizationRevision, payload);
        var refused = await Assert.ThrowsAsync<AuthorityException>(() => world.Commands.SubmitAsync(Actor(world.Importer), request, "import-fence-0001", Guid.CreateVersion7(), Ct));
        Assert.Equal(OrganizationCatalogErrorCodes.PolicyChanged, refused.ErrorCode);
        Assert.Contains(world.Store.Commands, c => c.CommandStateName == SecurityCommandStates.Rejected && c.RejectionReasonCode == OrganizationCatalogErrorCodes.PolicyChanged);
    }
}
