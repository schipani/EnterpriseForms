using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Exports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ordering;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;
using EnterpriseForms.Domain.Features.UserPreferences;
using Xunit;
using W = EnterpriseForms.Api.ContractTests.C14bCatalogueWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C14b lane L-BE-CAT: reference verification, organization head verification (CM-1), availability resolution, contextual ordering,
/// the Authority-anchored command protocol (prepare → stage → commit → switch → finalize), recovery (CM-1, CM-2), OD-C14b-9 C field-option
/// boundary, M10, preferences, organization settings and the export zone check. In-memory store and Authority (see the world); no Docker.
/// </summary>
public sealed class C14bCatalogueTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly CatalogLookupQuery Lookup = new(null, true, false, null, null);

    private static RequestContext OwnerContext => W.Context(W.Owner);

    private static RequestContext MemberContext => W.Context(W.Member);

    [Fact]
    public async Task SeededReferenceCatalogueVerifiesAgainstTheCompiledDigests()
    {
        var world = new W();
        var snapshot = await world.Reference.GetAsync(None);
        Assert.NotNull(snapshot);
        Assert.True(snapshot.IsFullyVerified);
        Assert.Equal(321, snapshot.EntriesOf(CatalogTypeKeys.TimeZone).Count());
        Assert.Equal(102, snapshot.EntriesOf(CatalogTypeKeys.AdministrativeDivision).Count());
    }

    [Fact]
    public async Task ATamperedReferenceRowFailsClosedForItsTypeOnlyAndIsNeverServed()
    {
        var world = new W();
        world.Store.ReferenceTamper = data => data with { TimeZones = [.. data.TimeZones.Select(z => z.IanaTimeZoneId == "America/Toronto" ? new CatalogTimeZone { TimeZoneCatalogId = z.TimeZoneCatalogId, IanaTimeZoneId = z.IanaTimeZoneId, TimeZoneSortOrder = 999, IsTimeZoneActive = true } : z)] };
        var snapshot = new ReferenceCatalogSnapshot(await world.Store.LoadReferenceCatalogAsync(None), ReferenceCatalogSeed.Digests, ReferenceCatalogSeed.CatalogVersion);
        Assert.Contains(ReferenceCatalogDigests.TimeZoneCatalogTable, snapshot.UnverifiedTables);
        Assert.False(snapshot.IsTypeVerified(CatalogTypeKeys.TimeZone));
        Assert.True(snapshot.IsTypeVerified(CatalogTypeKeys.Language));
        Assert.Empty(snapshot.EntriesOf(CatalogTypeKeys.TimeZone));

        var tampered = new W(bootstrap: false);
        tampered.Store.ReferenceTamper = world.Store.ReferenceTamper;
        await tampered.Recovery.RunOnceAsync(None);
        var error = await Assert.ThrowsAsync<BusinessException>(() => ((IGetTimeZoneCatalogHandler)tampered.Lookups).HandleAsync(MemberContext, Lookup, None));
        Assert.Equal("CATALOG_INTEGRITY_UNVERIFIED", error.ErrorCode);
        Assert.Equal(503, error.HttpStatusCode);
        var languages = await ((IGetLanguageCatalogHandler)tampered.Lookups).HandleAsync(MemberContext, Lookup, None);
        Assert.NotEmpty(languages.EffectiveOptions!);
    }

    [Fact]
    public async Task CanadianZonesComeFirstFromZoneTabOnlyEachOnceWithTheDefaultInPlace()
    {
        var world = new W();
        var page = await ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None);
        var options = page.EffectiveOptions!;
        Assert.Equal(options.Count, options.Select(o => o.Key).Distinct().Count());
        var tier0 = options.TakeWhile(o => o.ContextPriority == 0).Select(o => o.Key).ToList();
        Assert.Contains("America/Toronto", tier0);
        Assert.Contains("America/Vancouver", tier0);
        Assert.DoesNotContain("America/Panama", tier0);
        Assert.DoesNotContain("America/Phoenix", tier0);
        Assert.DoesNotContain("America/Puerto_Rico", tier0);
        Assert.All(options.Where(o => o.ContextPriority == 0), o => Assert.Equal(CatalogContextReasons.OrganizationCountry, o.ContextReason));
        Assert.Equal(Enumerable.Range(0, options.Count), options.Select(o => o.EffectiveSortOrder));
        var ordered = options.OrderBy(o => o.ContextPriority).ThenBy(o => o.DatabaseSortOrder).ThenBy(o => o.Key, StringComparer.Ordinal).Select(o => o.Key);
        Assert.Equal(ordered, options.Select(o => o.Key));
        Assert.True(options.Single(o => o.Key == "America/Toronto").IsDefault);
        Assert.Equal(W.ZoneId("America/Toronto"), page.EffectiveOptions![0].Id == W.ZoneId("America/Toronto") ? W.ZoneId("America/Toronto") : options.Single(o => o.IsDefault).Id);
    }

    [Fact]
    public async Task DisablingZonesNarrowsFutureLookupsAuditsAndIsTenantIsolated()
    {
        var world = new W();
        var allCanadian = (await ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None)).EffectiveOptions!.Where(o => o.ContextPriority == 0 && o.Key is not "America/Toronto" and not "America/Winnipeg").ToList();
        var others = (await ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None)).EffectiveOptions!.Where(o => o.ContextPriority != 0).ToList();
        var revision = world.Revision(CatalogTypeKeys.TimeZone);
        var result = await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.TimeZone,
            new UpdateCatalogOptionPoliciesRequest([.. allCanadian.Concat(others).Select(o => new CatalogOptionPolicyChange(o.Id, false))], "Ontario business"), revision, "k-1", None);
        Assert.Equal(revision + 1, result.HeadRevisions[CatalogTypeKeys.TimeZone]);
        var after = (await ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None)).EffectiveOptions!;
        Assert.Equal(["America/Toronto", "America/Winnipeg"], after.Select(o => o.Key));
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, world.Authority.Heads(W.Organization)[CatalogTypeKeys.TimeZone].State);
        Assert.Contains(world.State.Audit, a => a.EventAction == "ORGANIZATION_OPTION_POLICY_UPDATED" && a.EventOutcome == "Success" && !a.EventMetadataJson.Contains("Ontario", StringComparison.Ordinal));
        Assert.Contains(world.Authority.Calls, c => c == "finalize:workload");

        var other = await ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(W.Context(W.Member, W.OtherOrganization), Lookup, None);
        Assert.True(other.EffectiveOptions!.Count > 300);

        // The disabled group is served to a caller who may manage the catalogue only (security review m-2); a member's flag is ignored.
        var withUnavailable = await ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(OwnerContext, Lookup with { IncludeUnavailable = true }, None);
        Assert.Equal(OptionAvailabilityStatuses.DisabledByOrganization, withUnavailable.EffectiveOptions!.Single(o => o.Key == "America/Vancouver").AvailabilityStatus);
        var memberFlag = await ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup with { IncludeUnavailable = true }, None);
        Assert.DoesNotContain(memberFlag.EffectiveOptions!, o => o.Key == "America/Vancouver");
    }

    [Fact]
    public async Task ADefaultCannotBeDisabledWithoutItsReplacementAndEnglishStaysEnabled()
    {
        var world = new W();
        var revision = world.Revision(CatalogTypeKeys.TimeZone);
        var error = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.TimeZone,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(W.ZoneId("America/Toronto"), false)], "reason"), revision, "k-2", None));
        Assert.Equal("ORGANIZATION_DEFAULT_DISABLED", error.ErrorCode);
        Assert.Empty(world.State.Policies);

        var english = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Language,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(W.LanguageId("en"), false)], "reason"), world.Revision(CatalogTypeKeys.Language), "k-3", None));
        Assert.Equal("FALLBACK_LANGUAGE_REQUIRED", english.ErrorCode);

        var expected = new Dictionary<string, long> { [CatalogTypeKeys.TimeZone] = revision, [CatalogHeadKeys.OrganizationDefaults] = world.Revision(CatalogHeadKeys.OrganizationDefaults) };
        await world.Policies.HandleAsync(OwnerContext, new CatalogPolicyBulkUpdateRequest([new CatalogPolicyEntryChange(CatalogTypeKeys.TimeZone, W.ZoneId("America/Toronto"), false)], "move west", expected,
            [new CatalogDefaultReplacement(CatalogTypeKeys.TimeZone, W.ZoneId("America/Vancouver"))]), "k-4", None);
        Assert.Equal("America/Vancouver", world.State.Settings.Single(s => s.TenantId == W.Organization).DefaultIanaTimeZoneId);
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, world.Authority.Heads(W.Organization)[CatalogHeadKeys.OrganizationDefaults].State);
    }

    [Fact]
    public async Task NonOwnersStaleRevisionsReplaysAndPendingCommandsAreHandled()
    {
        var world = new W();
        var revision = world.Revision(CatalogTypeKeys.Country);
        var change = new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(ReferenceCatalogSeed.Countries.Single(c => c.CountryCode == "DE").CountryId, false)], "reason");
        var forbidden = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(MemberContext, CatalogTypeKeys.Country, change, revision, "k-5", None));
        Assert.Equal(403, forbidden.HttpStatusCode);
        var listing = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(MemberContext, CatalogTypeKeys.Country, new CatalogPolicyQuery(null, null, null, null, null, null, null, null), None));
        Assert.Equal(403, listing.HttpStatusCode);

        var stale = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, change, revision + 5, "k-6", None));
        Assert.Equal(412, stale.HttpStatusCode);

        var first = await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, change, revision, "k-7", None);
        var prepares = world.Authority.Calls.Count(c => c == "prepare");
        var replay = await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, change, revision, "k-7", None);
        Assert.Equal(first.HeadRevisions, replay.HeadRevisions);
        Assert.Equal(prepares, world.Authority.Calls.Count(c => c == "prepare"));

        // A pending (Committed, not finalized) command on the head refuses the next command: never superseded.
        world.Authority.FailNextFinalize = true;
        var spain = ReferenceCatalogSeed.Countries.Single(c => c.CountryCode == "ES").CountryId;
        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(spain, false)], "reason"), revision + 1, "k-8", None);
        Assert.Equal(OrganizationCatalogHeadStates.Committed, world.Authority.Heads(W.Organization)[CatalogTypeKeys.Country].State);
        var pending = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(spain, true)], "reason"), revision + 2, "k-9", None));
        Assert.Equal("CATALOG_POLICY_PENDING", pending.ErrorCode);

        // Lookups during Committed serve the switched state (marker selects the committed digest, CM-1).
        var countries = await ((IGetCountryCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None);
        Assert.DoesNotContain(countries.EffectiveOptions!, o => o.Key is "ES" or "DE");

        // Recovery finalizes from the switched rows without operator action.
        var report = await world.Recovery.RunOnceAsync(None);
        Assert.Equal(1, report.Finalized);
        Assert.Equal(0, report.Blocked);
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, world.Authority.Heads(W.Organization)[CatalogTypeKeys.Country].State);
    }

    [Fact]
    public async Task ACrashBetweenCommitAndSwitchIsSwitchedAndFinalizedByRecovery()
    {
        var world = new W();
        world.Store.CrashAtNextSwitch = true;
        var germany = ReferenceCatalogSeed.Countries.Single(c => c.CountryCode == "DE").CountryId;
        // The change is committed at the Authority; the failed switch is a retryable 409 (minor 11), never a 500 and never audited as a refusal.
        Assert.Equal("CATALOG_POLICY_PENDING", (await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(germany, false)], "reason"), world.Revision(CatalogTypeKeys.Country), "k-10", None))).ErrorCode);
        Assert.DoesNotContain(world.State.Audit, a => a.EventOutcome == "Denied");
        Assert.Equal(OrganizationCatalogHeadStates.Committed, world.Authority.Heads(W.Organization)[CatalogTypeKeys.Country].State);

        // Before the switch the readers verify against the previous digest: the old state is served, never both.
        var before = await ((IGetCountryCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None);
        Assert.Contains(before.EffectiveOptions!, o => o.Key == "DE");
        // ... and a write fence on that head is refused as pending (validated against the previous state).
        var state = await world.StateProvider.GetStateAsync(null, W.Organization, [CatalogTypeKeys.Country], null, None);
        Assert.Equal("CATALOG_POLICY_PENDING", Assert.Throws<BusinessException>(() => state.Fence([CatalogTypeKeys.Country])).ErrorCode);

        var report = await world.Recovery.RunOnceAsync(None);
        Assert.Equal(1, report.Switched);
        var after = await ((IGetCountryCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None);
        Assert.DoesNotContain(after.EffectiveOptions!, o => o.Key == "DE");
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, world.Authority.Heads(W.Organization)[CatalogTypeKeys.Country].State);
    }

    [Fact]
    public async Task TamperedStagedRowsBlockRecoveryAndTamperedEffectiveRowsFailClosedWithAReport()
    {
        var world = new W();
        world.Store.CrashAtNextSwitch = true;
        var germany = ReferenceCatalogSeed.Countries.Single(c => c.CountryCode == "DE").CountryId;
        await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(germany, false)], "reason"), world.Revision(CatalogTypeKeys.Country), "k-11", None));
        // A hostile DBA rewrites the staged row (now disabling France instead).
        var staged = world.State.Policies.Single(p => p.RowVersionStateName == CatalogRowVersionStates.Staged);
        staged.CountryId = ReferenceCatalogSeed.Countries.Single(c => c.CountryCode == "FR").CountryId;
        var report = await world.Recovery.RunOnceAsync(None);
        Assert.Equal(1, report.Blocked);
        Assert.Equal(OrganizationCatalogHeadStates.RecoveryBlocked, world.Authority.Heads(W.Organization)[CatalogTypeKeys.Country].State);
        var blocked = await Assert.ThrowsAsync<BusinessException>(() => ((IGetCountryCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None));
        Assert.Equal("CATALOG_INTEGRITY_UNVERIFIED", blocked.ErrorCode);

        // Inserting a policy row directly (no command): the TIME_ZONE type fails closed, the mismatch is reported with the observed digest.
        var fresh = new W();
        var row = new OrganizationCatalogOptionPolicy { OrganizationCatalogOptionPolicyId = Guid.CreateVersion7(), TenantId = W.Organization, IsOptionEnabled = false, RowVersionStateName = CatalogRowVersionStates.Effective, StagedByOrganizationCatalogChangeId = Guid.CreateVersion7() };
        CatalogTypedReferences.Write(row, new CatalogEntryReference(CatalogTypeKeys.TimeZone, W.ZoneId("America/Halifax")));
        fresh.State.Policies.Add(row);
        var error = await Assert.ThrowsAsync<BusinessException>(() => ((IGetTimeZoneCatalogHandler)fresh.Lookups).HandleAsync(MemberContext, Lookup, None));
        Assert.Equal("CATALOG_INTEGRITY_UNVERIFIED", error.ErrorCode);
        var reported = Assert.Single(fresh.Authority.Reports);
        Assert.Equal(CatalogTypeKeys.TimeZone, reported.CatalogTypeKey);
        Assert.NotNull(reported.ObservedPolicyDigestHex);
        Assert.Contains(fresh.IncidentLog, i => i.VerificationErrorCode.StartsWith("CATALOG_DIGEST_MISMATCH:TIME_ZONE", StringComparison.Ordinal));
        Assert.NotEmpty((await ((IGetLanguageCatalogHandler)fresh.Lookups).HandleAsync(MemberContext, Lookup, None)).EffectiveOptions!);
    }

    [Fact]
    public async Task NotBootstrappedFailsClosedAndRecoveryBootstrapsUnlessTheAuthorityRefuses()
    {
        var world = new W(bootstrap: false);
        world.Authority.BootstrapPermitted = false;
        var error = await Assert.ThrowsAsync<BusinessException>(() => ((IGetLanguageCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None));
        Assert.Equal("CATALOG_INTEGRITY_UNVERIFIED", error.ErrorCode);

        var refused = await world.Recovery.RunOnceAsync(None);
        Assert.Equal(2, refused.BootstrapRefused);
        Assert.False(world.Authority.IsBootstrapped(W.Organization));

        world.Authority.BootstrapPermitted = true;
        var report = await world.Recovery.RunOnceAsync(None);
        Assert.Equal(2, report.Bootstrapped);
        Assert.NotEmpty((await ((IGetLanguageCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None)).EffectiveOptions!);
        Assert.Equal(0, (await world.Recovery.RunOnceAsync(None)).Bootstrapped);
    }

    [Fact]
    public async Task ANewOrganizationIsBootstrappedOnDemandWithoutWaitingForTheSweep()
    {
        var world = new W(bootstrap: false);
        // The first lookup bootstraps synchronously (business workload) and then serves; no recovery pass ran.
        var languages = await ((IGetLanguageCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None);
        Assert.NotEmpty(languages.EffectiveOptions!);
        Assert.True(world.Authority.IsBootstrapped(W.Organization));
        // A save validates at once too.
        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(ReferenceCatalogSeed.Countries.Single(c => c.CountryCode == "DE").CountryId, false)], "reason"), world.Revision(CatalogTypeKeys.Country), "k-30", None);
        // The sweep then finds nothing to bootstrap for this organization (already bootstrapped counts as success, never a refusal).
        Assert.Equal(0, (await world.Recovery.RunOnceAsync(None)).BootstrapRefused);
    }

    [Fact]
    public async Task ACommittedCommandWhoseChangeRecordWasRemovedIsBlockedOrFinalizedButNeverLoops()
    {
        var world = new W();
        world.Store.CrashAtNextSwitch = true;
        var germany = ReferenceCatalogSeed.Countries.Single(c => c.CountryCode == "DE").CountryId;
        await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(germany, false)], "reason"), world.Revision(CatalogTypeKeys.Country), "k-31", None));
        // A hostile edit removes the business change record (and with it its staged rows).
        var change = world.State.Changes.Single(c => c.ChangeStateName == CatalogChangeStates.Staged);
        world.State.Policies.RemoveAll(p => p.StagedByOrganizationCatalogChangeId == change.OrganizationCatalogChangeId);
        world.State.Changes.Remove(change);
        var report = await world.Recovery.RunOnceAsync(None);
        Assert.Equal(1, report.Blocked);
        Assert.Equal(0, report.Failures);
        Assert.Single(world.Authority.Calls, c => c == "block");
        // The rows show the previous digest; the business reports the missing change record (CHANGE_RECORD_MISSING), so the Authority blocks
        // the command and its head even on the previous digest (L-AUTH-BLOCK): the command can never be switched. The head fails closed
        // (RecoveryBlocked, operator recovery) and this process never retries the command (no loop).
        Assert.Equal(["CHANGE_RECORD_MISSING"], world.Authority.BlockReasons);
        Assert.Equal(OrganizationCatalogHeadStates.RecoveryBlocked, world.Authority.Heads(W.Organization)[CatalogTypeKeys.Country].State);
        var again = await world.Recovery.RunOnceAsync(None);
        Assert.Equal(0, again.Blocked + again.Failures);
        Assert.Single(world.Authority.Calls, c => c == "block");
        world.StateProvider.Invalidate(W.Organization);
        await Assert.ThrowsAsync<BusinessException>(() => ((IGetCountryCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None));

        // The record is missing AND the current rows were edited: blocked (RecoveryBlocked) with the observed digest.
        var tampered = new W();
        tampered.Store.CrashAtNextSwitch = true;
        await Assert.ThrowsAsync<BusinessException>(() => tampered.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(germany, false)], "reason"), tampered.Revision(CatalogTypeKeys.Country), "k-31b", None));
        tampered.State.Changes.Remove(tampered.State.Changes.Single(c => c.ChangeStateName == CatalogChangeStates.Staged));
        var forged = new OrganizationCatalogOptionPolicy { OrganizationCatalogOptionPolicyId = Guid.CreateVersion7(), TenantId = W.Organization, IsOptionEnabled = false, RowVersionStateName = CatalogRowVersionStates.Effective, StagedByOrganizationCatalogChangeId = Guid.CreateVersion7() };
        CatalogTypedReferences.Write(forged, new CatalogEntryReference(CatalogTypeKeys.Country, ReferenceCatalogSeed.Countries.Single(c => c.CountryCode == "FR").CountryId));
        tampered.State.Policies.Add(forged);
        Assert.Equal(1, (await tampered.Recovery.RunOnceAsync(None)).Blocked);
        Assert.Equal(OrganizationCatalogHeadStates.RecoveryBlocked, tampered.Authority.Heads(W.Organization)[CatalogTypeKeys.Country].State);

        // When the switched rows already reproduce the committed digest, the missing record does not block: the command is finalized.
        var other = new W();
        other.Authority.FailNextFinalize = true;
        await other.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(germany, false)], "reason"), other.Revision(CatalogTypeKeys.Country), "k-32", None);
        other.State.Changes.RemoveAll(c => true);
        other.State.Policies.ForEach(p => p.StagedByOrganizationCatalogChangeId = null);
        var finalized = await other.Recovery.RunOnceAsync(None);
        Assert.Equal(1, finalized.Finalized);
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, other.Authority.Heads(W.Organization)[CatalogTypeKeys.Country].State);
    }

    [Fact]
    public async Task OperatorReconciliationRebuildsTheHeadedRowsFromTheAuthorityBodyAndServiceResumes()
    {
        var world = new W();
        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.TimeZone,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(W.ZoneId("America/Halifax"), false)], "reason"), world.Revision(CatalogTypeKeys.TimeZone), "k-33", None);
        // A hostile DBA flips the disabled row to enabled: the type fails closed and the head is blocked (once the verified-state cache entry
        // is no longer used: here dropped explicitly instead of waiting for its lifetime).
        world.State.Policies.Single(p => p.RowVersionStateName == CatalogRowVersionStates.Effective).IsOptionEnabled = true;
        world.StateProvider.Invalidate(W.Organization);
        await Assert.ThrowsAsync<BusinessException>(() => ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None));
        Assert.Equal(OrganizationCatalogHeadStates.RecoveryBlocked, world.Authority.Heads(W.Organization)[CatalogTypeKeys.TimeZone].State);

        // The Authority's operator reconciliation re-registers the journaled body; the business rebuilds its rows from that body only.
        world.Authority.Reconcile(W.Organization, CatalogTypeKeys.TimeZone);
        var report = await world.Recovery.RunOnceAsync(None);
        Assert.Equal(1, report.Switched);
        Assert.Equal(1, report.Finalized);
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, world.Authority.Heads(W.Organization)[CatalogTypeKeys.TimeZone].State);
        var zones = await ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None);
        Assert.DoesNotContain(zones.EffectiveOptions!, o => o.Key == "America/Halifax");
        Assert.Contains(zones.EffectiveOptions!, o => o.Key == "America/Toronto");
    }

    [Fact]
    public async Task AFailedReconciliationRebuildOnThePreviousDigestIsBlockedNotLeftCommitted()
    {
        var world = new W();
        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.TimeZone,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(W.ZoneId("America/Halifax"), false)], "reason"), world.Revision(CatalogTypeKeys.TimeZone), "k-33b", None);
        world.State.Policies.Single(p => p.RowVersionStateName == CatalogRowVersionStates.Effective).IsOptionEnabled = true;
        world.StateProvider.Invalidate(W.Organization);
        await Assert.ThrowsAsync<BusinessException>(() => ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None));
        var tampered = world.Authority.Reports.Last().ObservedPolicyDigestHex;

        // The operator reconciliation names the tampered rows' digest as its previous digest, and the rebuild fails (a deterministic store
        // failure at the switch; a retryable one is retried on the next pass instead, re-review m-E): the rows still show the previous digest.
        // After an operator reconciliation that is no benign race (L-AUTH-BLOCK): the business blocks with RECONCILIATION_UNVERIFIED and the
        // head becomes RecoveryBlocked instead of staying Committed.
        world.Authority.Reconcile(W.Organization, CatalogTypeKeys.TimeZone, previousDigest: tampered);
        world.Store.FailNextSwitches = 1;
        var report = await world.Recovery.RunOnceAsync(None);
        Assert.Equal((1, 0, 0), (report.Blocked, report.Finalized, report.Failures));
        Assert.Equal("RECONCILIATION_UNVERIFIED", world.Authority.BlockReasons.Last());
        Assert.Equal(OrganizationCatalogHeadStates.RecoveryBlocked, world.Authority.Heads(W.Organization)[CatalogTypeKeys.TimeZone].State);
        Assert.Equal(1, world.Authority.Calls.Count(c => c == "block"));
        var again = await world.Recovery.RunOnceAsync(None);
        Assert.Equal(0, again.Blocked + again.Failures);
        Assert.Equal(1, world.Authority.Calls.Count(c => c == "block"));
        world.StateProvider.Invalidate(W.Organization);
        await Assert.ThrowsAsync<BusinessException>(() => ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None));
    }

    [Fact]
    public async Task RefusedCatalogueCommandsAreAuditedAsRefusalsWithCodesOnly()
    {
        var world = new W();
        var germany = ReferenceCatalogSeed.Countries.Single(c => c.CountryCode == "DE").CountryId;
        var change = new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(germany, false)], "secret reason text");
        await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(MemberContext, CatalogTypeKeys.Country, change, world.Revision(CatalogTypeKeys.Country), "k-34", None));
        await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, change, world.Revision(CatalogTypeKeys.Country) + 3, "k-35", None));
        await Assert.ThrowsAsync<BusinessException>(() => world.Settings.UpdateAsync(MemberContext, new UpdateOrganizationSettingsRequest("CA", "America/Toronto", "en", "iso-24h", "en-ca"), 1, None));
        await Assert.ThrowsAsync<BusinessException>(() => world.Dependencies.HandleAsync(OwnerContext, new UpdateListDependenciesRequest(Guid.CreateVersion7(), Guid.CreateVersion7(), [], " "), 1, "k-36", None));
        var denied = world.State.Audit.Where(a => a.EventOutcome == "Denied").ToList();
        Assert.Equal(4, denied.Count);
        Assert.Contains(denied, a => a.EventAction == "ORGANIZATION_OPTION_POLICY_UPDATED" && a.EventMetadataJson.Contains("FORBIDDEN", StringComparison.Ordinal));
        Assert.Contains(denied, a => a.EventAction == "ORGANIZATION_OPTION_POLICY_UPDATED" && a.EventMetadataJson.Contains("PRECONDITION_FAILED", StringComparison.Ordinal));
        Assert.Contains(denied, a => a.EventAction == "ORGANIZATION_SETTINGS_UPDATED");
        Assert.Contains(denied, a => a.EventAction == "ORGANIZATION_LIST_DEPENDENCY_UPDATED" && a.EventMetadataJson.Contains("CATALOG_REASON_INVALID", StringComparison.Ordinal));
        Assert.All(denied, a => Assert.DoesNotContain("secret", a.EventMetadataJson, StringComparison.Ordinal));
    }

    [Fact]
    public async Task FieldOptionOverlaysFollowTheOd9cBoundary()
    {
        var world = new W();
        var (form, field, published, draftOnly, inactive) = AddForm(world, required: false);
        var policyRequest = (Guid option) => new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(option, false)], "reason");

        // No grant, or only a team grant: refused exactly like a nonexistent option.
        world.FormGrants.Add((form, "Team", Guid.CreateVersion7(), "designer"));
        var unreadable = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.FieldOption, policyRequest(published), world.Revision(CatalogTypeKeys.FieldOption), "k-12", None));
        var nonexistent = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.FieldOption, policyRequest(Guid.CreateVersion7()), world.Revision(CatalogTypeKeys.FieldOption), "k-13", None));
        Assert.Equal(nonexistent.ErrorCode, unreadable.ErrorCode);
        Assert.Equal(nonexistent.HttpStatusCode, unreadable.HttpStatusCode);
        Assert.Equal("CATALOG_ENTRY_UNAVAILABLE", unreadable.ErrorCode);
        var listing = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.FieldOption, new CatalogPolicyQuery(null, null, null, form, null, null, null, null), None));
        Assert.Equal(404, listing.HttpStatusCode);

        // create_record (direct): only options of the published version; draft-only options cannot be restricted.
        world.FormGrants.Add((form, "User", W.Owner, "form_user"));
        var draft = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.FieldOption, policyRequest(draftOnly), world.Revision(CatalogTypeKeys.FieldOption), "k-14", None));
        Assert.Equal("CATALOG_ENTRY_UNAVAILABLE", draft.ErrorCode);
        var listed = await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.FieldOption, new CatalogPolicyQuery(null, null, null, form, null, null, null, null), None);
        Assert.DoesNotContain(listed.Policies, p => p.CatalogOptionId == draftOnly);
        Assert.Equal("Intake", listed.Policies[0].FormName);
        Assert.Equal("status", listed.Policies[0].FieldKey);
        Assert.Equal("Status", listed.Policies[0].FieldLabel);
        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.FieldOption, policyRequest(published), world.Revision(CatalogTypeKeys.FieldOption), "k-15", None);

        // Effective availability: overlay narrows; a designer-deactivated option stays deactivated (cause DESIGNER_DEACTIVATED).
        var state = await world.StateProvider.GetStateAsync(null, W.Organization, CatalogFenceSets.OptionFields, null, None);
        Assert.Equal("DISABLED_BY_ORGANIZATION", state.ResolveFieldOption(new FieldOptionAvailabilityRequest(published, true, null)).CauseCode);
        Assert.Equal("DESIGNER_DEACTIVATED", state.ResolveFieldOption(new FieldOptionAvailabilityRequest(inactive, false, null)).CauseCode);
        Assert.True(state.ResolveFieldOption(new FieldOptionAvailabilityRequest(draftOnly, true, null)).IsAvailable);
        Assert.Equal(2, state.Fence(CatalogFenceSets.OptionFields).Count);

        // Orphaned restriction: the grant is gone, the restriction stays and only its count is shown.
        world.FormGrants.Clear();
        var orphan = await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.FieldOption, new CatalogPolicyQuery(null, null, null, null, null, null, null, null), None);
        Assert.Empty(orphan.Policies);
        Assert.Equal(1, orphan.UnreadableFormRestrictionCount);
        _ = field;
    }

    [Fact]
    public async Task ARequiredFieldCannotBeLeftWithoutAnOptionAndUnreadableFormsAreNotNamed()
    {
        var world = new W();
        var (form, _, published, _, _) = AddForm(world, required: true, singleActiveOption: true);
        world.FormGrants.Add((form, "User", W.Owner, "designer"));
        var error = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.FieldOption,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(published, false)], "reason"), world.Revision(CatalogTypeKeys.FieldOption), "k-16", None));
        Assert.Equal("REQUIRED_FIELD_WOULD_HAVE_NO_OPTION", error.ErrorCode);
        Assert.Equal("REQUIRED_FIELD_NAMED", error.Reason!.ReasonCode);
    }

    [Fact]
    public async Task PreferencesRefuseHeldDisabledExplicitValuesAndReportTheirStatus()
    {
        var world = new W();
        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.TimeZone,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(W.ZoneId("America/Halifax"), false)], "reason"), world.Revision(CatalogTypeKeys.TimeZone), "k-17", None);
        world.Preference = new UserPreference { UserPreferenceId = Guid.CreateVersion7(), TenantId = W.Organization, UserId = W.Member, TimeZonePreferenceMode = "Explicit", IanaTimeZoneId = "America/Halifax" };
        var read = await world.Preferences.GetAsync(MemberContext, None);
        Assert.Equal(OptionAvailabilityStatuses.DisabledByOrganization, read.TimeZoneAvailabilityStatus);
        Assert.Null(read.LanguageAvailabilityStatus);

        var save = new UpdateUserPreferencesRequest("Explicit", "America/Halifax", "OrganizationDefault", null, "Explicit", "fr-ca", "OrganizationDefault", null);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.Preferences.UpdateAsync(MemberContext, save, null, None));
        Assert.Equal("ORGANIZATION_OPTION_DISABLED", refused.ErrorCode);
        Assert.Equal("PREFERENCE_VALUE_DISABLED", refused.Reason!.ReasonCode);
        Assert.Equal(["ianaTimeZoneId"], refused.FieldKeys);
        Assert.Equal("America/Halifax", world.Preference.IanaTimeZoneId);

        var switched = await world.Preferences.UpdateAsync(MemberContext, save with { TimeZonePreferenceMode = "BrowserDefault", IanaTimeZoneId = null }, null, None);
        Assert.Equal("BrowserDefault", switched.TimeZonePreferenceMode);
        var unknown = await Assert.ThrowsAsync<BusinessException>(() => world.Preferences.UpdateAsync(MemberContext, save with { IanaTimeZoneId = "Mars/Olympus" }, null, None));
        Assert.Equal("INVALID_TIME_ZONE", unknown.ErrorCode);
    }

    [Fact]
    public async Task OrganizationSettingsSaveIsAHeadCommandKeepingTheRegionAndRefusingDisabledDefaults()
    {
        var world = new W();
        var settings = await world.Settings.GetAsync(MemberContext, None);
        Assert.NotNull(settings.HeadRevisions);
        var defaultsRevision = settings.HeadRevisions![CatalogHeadKeys.OrganizationDefaults];
        var europe = ReferenceCatalogSeed.GeographicRegions.Single(r => r.RegionCode == "EUROPE").GeographicRegionId;
        var mismatch = await Assert.ThrowsAsync<BusinessException>(() => world.Settings.UpdateAsync(OwnerContext,
            new UpdateOrganizationSettingsRequest("CA", "America/Toronto", "en", "iso-24h", "en-ca", europe), defaultsRevision, None));
        Assert.Equal("DEFAULT_REGION_MISMATCH", mismatch.ErrorCode);

        var saved = await world.Settings.UpdateAsync(OwnerContext, new UpdateOrganizationSettingsRequest("DE", "Europe/Berlin", "fr", "iso-24h", "de-de", europe, "moved"), defaultsRevision, None);
        Assert.Equal("EUROPE", saved.DefaultRegionCode);
        Assert.Equal(defaultsRevision + 1, saved.HeadRevisions![CatalogHeadKeys.OrganizationDefaults]);
        // An older client omits the region: the stored region is kept.
        var kept = await world.Settings.UpdateAsync(OwnerContext, new UpdateOrganizationSettingsRequest("FR", "Europe/Paris", "fr", "iso-24h", "fr-fr"), defaultsRevision + 1, None);
        Assert.Equal(europe, kept.DefaultRegionId);
        var stale = await Assert.ThrowsAsync<BusinessException>(() => world.Settings.UpdateAsync(OwnerContext, new UpdateOrganizationSettingsRequest("FR", "Europe/Paris", "en", "iso-24h", "fr-fr"), defaultsRevision, None));
        Assert.Equal(412, stale.HttpStatusCode);

        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.TimeZone,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(W.ZoneId("Europe/Rome"), false)], "reason"), world.Revision(CatalogTypeKeys.TimeZone), "k-18", None);
        var disabledDefault = await Assert.ThrowsAsync<BusinessException>(() => world.Settings.UpdateAsync(OwnerContext,
            new UpdateOrganizationSettingsRequest("FR", "Europe/Rome", "fr", "iso-24h", "fr-fr"), world.Revision(CatalogHeadKeys.OrganizationDefaults), None));
        Assert.Equal("ORGANIZATION_DEFAULT_DISABLED", disabledDefault.ErrorCode);
        var forbidden = await Assert.ThrowsAsync<BusinessException>(() => world.Settings.UpdateAsync(MemberContext,
            new UpdateOrganizationSettingsRequest("FR", "Europe/Paris", "fr", "iso-24h", "fr-fr"), world.Revision(CatalogHeadKeys.OrganizationDefaults), None));
        Assert.Equal(403, forbidden.HttpStatusCode);
    }

    [Fact]
    public async Task ListConfigurationDependenciesAndListLookupsAreHeadCommandsAndParentFiltered()
    {
        var world = new W();
        var countries = ReferenceCatalogSeed.GlobalLists.Single(l => l.GlobalListKey == "countries").OptionListId;
        var provinces = ReferenceCatalogSeed.GlobalLists.Single(l => l.GlobalListKey == "administrative_divisions_ca").OptionListId;
        var canada = ReferenceCatalogSeed.GlobalListItems.Single(i => i.OptionListId == countries && i.OptionKey == "ca").OptionListItemId;
        var children = await ((IGetListOptionsHandler)world.Lookups).HandleAsync(MemberContext, provinces, canada, Lookup, None);
        Assert.Equal(13, children.EffectiveOptions.Count);
        var unitedStates = ReferenceCatalogSeed.GlobalListItems.Single(i => i.OptionListId == countries && i.OptionKey == "us").OptionListItemId;
        Assert.Empty((await ((IGetListOptionsHandler)world.Lookups).HandleAsync(MemberContext, provinces, unitedStates, Lookup, None)).EffectiveOptions);

        var lists = await world.Lists.HandleAsync(OwnerContext, None);
        Assert.Contains(lists.Lists, l => l.OptionListId == provinces && l.IsListEnabled);
        var ontario = children.EffectiveOptions.Single(o => o.Key.EndsWith("on", StringComparison.OrdinalIgnoreCase)).Id;
        var updated = await world.Lists.HandleAsync(OwnerContext, new UpdateListConfigurationRequest(provinces, true, ontario, null, new Dictionary<string, long> { [CatalogTypeKeys.ListOption] = lists.ListOptionPolicyRevision }),
            lists.PolicyRevision, "k-19", None);
        Assert.Equal(ontario, updated.Lists.Single(l => l.OptionListId == provinces).DefaultOptionListItemId);
        Assert.True((await ((IGetListOptionsHandler)world.Lookups).HandleAsync(MemberContext, provinces, canada, Lookup, None)).EffectiveOptions.Single(o => o.Id == ontario).IsDefault);

        // A global dependency cannot be re-declared as the organization's own.
        var scope = await Assert.ThrowsAsync<BusinessException>(() => world.Dependencies.HandleAsync(OwnerContext,
            new UpdateListDependenciesRequest(countries, provinces, [new ListDependencyEntryRequest(canada, ontario, 1)], "reason"), world.Revision(CatalogHeadKeys.ListDependency), "k-20", None));
        Assert.Equal("DEPENDENCY_SCOPE_INVALID", scope.ErrorCode);
        var maps = await world.Dependencies.HandleAsync(OwnerContext, new ListDependencyQuery(null, null, null, null, null), None);
        Assert.Contains(maps.Maps, m => m.ParentOptionListId == countries && m.ChildOptionListId == provinces && m.GlobalDependencyCount == 13);
    }

    [Fact]
    public async Task ExportZoneGuardRefusesADisabledZoneServerSide()
    {
        var world = new W();
        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.TimeZone,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(W.ZoneId("America/Halifax"), false)], "reason"), world.Revision(CatalogTypeKeys.TimeZone), "k-21", None);
        var guard = new ExportTimeZoneGuard(world.StateProvider);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => guard.RequireEnabledAsync(MemberContext, "America/Halifax", None));
        Assert.Equal("TIME_ZONE_DISABLED_BY_ORGANIZATION", refused.ErrorCode);
        await guard.RequireEnabledAsync(MemberContext, "America/Toronto", None);
    }

    [Fact]
    public void GlobalCatalogueRowsAreGuardedAgainstEveryRoleButTheTableOwner()
    {
        var path = Directory.GetFiles(Path.Combine(RepositoryPaths.Root, "src", "backend", "EnterpriseForms.Infrastructure", "Persistence", "Migrations"), "*_BusinessC14bCatalogueGlobalRowGuards.cs").Single();
        var source = File.ReadAllText(path);
        foreach (var table in new[] { "option_lists", "option_list_items", "list_option_dependencies", "option_geographic_affinities" })
        {
            Assert.Contains($"BEFORE INSERT OR UPDATE OR DELETE ON {table}", source, StringComparison.Ordinal);
            Assert.Contains($"DROP TRIGGER IF EXISTS trg_{table}_global_row_guard ON {table};", source, StringComparison.Ordinal);
        }

        Assert.Contains("pg_catalog.pg_has_role(current_user, owner_oid, 'MEMBER')", source, StringComparison.Ordinal);
        Assert.Contains("RAISE EXCEPTION 'CATALOG_GLOBAL_ROW_IMMUTABLE'", source, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON FUNCTION public.catalog_global_row_write_guard() FROM PUBLIC;", source, StringComparison.Ordinal);
        Assert.Contains("LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$", source, StringComparison.Ordinal);
    }

    [Fact]
    public void OrderingAndCursorsFollowTheRule()
    {
        var ca = Guid.CreateVersion7();
        var na = Guid.CreateVersion7();
        var ordered = ContextualOrderingResolver.Order(
        [
            new OrderingCandidate(Guid.CreateVersion7(), "b", 1, [], []),
            new OrderingCandidate(Guid.CreateVersion7(), "a", 1, [], [na]),
            new OrderingCandidate(Guid.CreateVersion7(), "z", 9, [ca], []),
            new OrderingCandidate(Guid.CreateVersion7(), "c", 1, [], []),
        ], ca, na);
        Assert.Equal(["z", "a", "b", "c"], ordered.Select(o => o.Candidate.Key));
        Assert.Equal([0, 1, 2, 2], ordered.Select(o => o.ContextPriority));

        var binding = CatalogCursor.Binding(W.Owner, W.Organization, "TIME_ZONE", 3, "x");
        var cursor = CatalogCursor.Encode(500, binding);
        Assert.Equal(500, CatalogCursor.Decode(cursor, binding));
        Assert.Equal("INVALID_REQUEST", Assert.Throws<BusinessException>(() => CatalogCursor.Decode(cursor, CatalogCursor.Binding(W.Member, W.Organization, "TIME_ZONE", 3, "x"))).ErrorCode);
        Assert.Equal("INVALID_REQUEST", Assert.Throws<BusinessException>(() => CatalogCursor.Decode(cursor, CatalogCursor.Binding(W.Owner, W.Organization, "TIME_ZONE", 4, "x"))).ErrorCode);
    }

    private static (Guid Form, Guid Field, Guid Published, Guid DraftOnly, Guid Inactive) AddForm(W world, bool required, bool singleActiveOption = false)
    {
        var form = Guid.CreateVersion7();
        var field = Guid.CreateVersion7();
        var version = Guid.CreateVersion7();
        var published = Guid.CreateVersion7();
        var inactive = Guid.CreateVersion7();
        var draftOnly = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var options = singleActiveOption
            ? $$"""[{"fieldOptionId":"{{published}}","optionKey":"active","label":"Active","sortOrder":1,"isActive":true},{"fieldOptionId":"{{inactive}}","optionKey":"old","label":"Old","sortOrder":2,"isActive":false}]"""
            : $$"""[{"fieldOptionId":"{{published}}","optionKey":"active","label":"Active","sortOrder":1,"isActive":true},{"fieldOptionId":"{{other}}","optionKey":"closed","label":"Closed","sortOrder":2,"isActive":true},{"fieldOptionId":"{{inactive}}","optionKey":"old","label":"Old","sortOrder":3,"isActive":false}]""";
        var layout = $$"""
            {"layoutSchemaVersion":2,"title":"Intake","sections":[{"sectionKey":"main","title":"Main","gridColumns":4,"elements":[
              {"kind":"field","fieldDefinitionId":"{{field}}","control":"select","label":"Status","required":{{(required ? "true" : "false")}},"options":{{options}}}]}]}
            """;
        world.State.Forms.Add(new FormDefinition { FormDefinitionId = form, TenantId = W.Organization, FormDefinitionName = "Intake", CurrentFormVersionId = version });
        world.State.Versions.Add(new FormVersion { FormVersionId = version, FormDefinitionId = form, VersionNumber = 1, LayoutJson = layout });
        world.State.FieldKeys[field] = "status";
        world.State.FieldOptions.AddRange(
        [
            new(published, field, form, "active", "Active", 1, true, null),
            new(other, field, form, "closed", "Closed", 2, true, null),
            new(inactive, field, form, "old", "Old", 3, false, null),
            new(draftOnly, field, form, "draft", "Draft", 4, true, null),
        ]);
        return (form, field, published, draftOnly, inactive);
    }
}
