using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Projection;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Application.Features.Organizations.Catalogues;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Commands;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Recovery;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;
using EnterpriseForms.Integrity.Catalogs;
using Xunit;
using W = EnterpriseForms.Api.ContractTests.C14bCatalogueWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C14b lane L-BE-FIX: the corrections of the AI backend review (B-1..B-3, M-1..M-5, minors) and the AI security review (M-1, M-3,
/// m-1..m-5), over the in-memory catalogue world (fault-injecting Authority and store). No Docker; PostgreSQL behaviour is Stage B's.
/// </summary>
public sealed class C14bBackendFixTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly CatalogLookupQuery Lookup = new(null, true, false, null, null);

    private static RequestContext OwnerContext => W.Context(W.Owner);

    private static RequestContext MemberContext => W.Context(W.Member);

    private static Guid Germany => ReferenceCatalogSeed.Countries.Single(c => c.CountryCode == "DE").CountryId;

    private static UpdateCatalogOptionPoliciesRequest DisableCountry(Guid country) => new([new CatalogOptionPolicyChange(country, false)], "reason");

    private static OrganizationCatalogBodyV1 OnboardingDefaults(string country = "CA", string zone = "America/Toronto") =>
        new(CatalogHeadKeys.OrganizationDefaults, ListConfigurations: [], OrganizationDefaults: new CatalogOrganizationDefaultsRowV1(country, null, zone, "en", "iso-24h", "en-ca"));

    // ---- B-1: a new organization's defaults are materialized, never reported as tampering -------------------------------------------

    [Fact]
    public async Task ANewOrganizationsDefaultsAreMaterializedFromTheAuthorityBodyBeforeVerificationWithoutAFalseMismatch()
    {
        var world = new W(bootstrap: false);
        world.Authority.Onboard(W.Organization, OnboardingDefaults());
        Assert.DoesNotContain(world.State.Settings, s => s.TenantId == W.Organization);

        // The first request (a picker, before any worker pass) materializes the settings row and serves.
        var zones = await ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None);
        Assert.NotEmpty(zones.EffectiveOptions!);
        var setting = Assert.Single(world.State.Settings, s => s.TenantId == W.Organization);
        Assert.Equal(("CA", "America/Toronto"), (setting.DefaultCountryCode, setting.DefaultIanaTimeZoneId));
        Assert.Empty(world.Authority.Reports);
        Assert.Empty(world.IncidentLog);
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, world.Authority.Heads(W.Organization)[CatalogHeadKeys.OrganizationDefaults].State);
        Assert.Equal(1, world.StateProvider.Statistics.Materialized);

        // The worker pass then finds nothing to materialize.
        Assert.Equal(0, (await world.Recovery.RunOnceAsync(None)).SettingsMaterialized);
    }

    [Fact]
    public async Task ALaggingTenantRowFailsClosedRetryablyWithoutAnIncidentAndTheWorkerMaterializesLater()
    {
        var world = new W(bootstrap: false);
        world.Authority.Onboard(W.Organization, OnboardingDefaults());
        world.Store.FailStagingFor = W.Organization;

        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.Settings.UpdateAsync(OwnerContext,
            new UpdateOrganizationSettingsRequest("CA", "America/Winnipeg", "en", "iso-24h", "en-ca"), 1, None));
        Assert.Equal((503, "AUTHORITY_NOT_READY"), (refused.HttpStatusCode, refused.ErrorCode));
        Assert.Empty(world.Authority.Reports);
        Assert.Empty(world.IncidentLog);
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, world.Authority.Heads(W.Organization)[CatalogHeadKeys.OrganizationDefaults].State);

        world.Store.FailStagingFor = null;
        Assert.Equal(1, (await world.Recovery.RunOnceAsync(None)).SettingsMaterialized);
        var saved = await world.Settings.UpdateAsync(OwnerContext, new UpdateOrganizationSettingsRequest("CA", "America/Winnipeg", "en", "iso-24h", "en-ca"), 1, None);
        Assert.Equal("America/Winnipeg", saved.DefaultIanaTimeZoneId);
    }

    [Fact]
    public async Task OnboardingDefaultsOutsideTheReferenceSnapshotAreNeverMaterializedNorReportedAsTampering()
    {
        var world = new W(bootstrap: false);
        world.Authority.Onboard(W.Organization, OnboardingDefaults(country: "ZZ"));
        Assert.False(CatalogueMaterialization.FitsReference(OnboardingDefaults(country: "ZZ"), (await world.Reference.GetAsync(None))!));

        var error = await Assert.ThrowsAsync<BusinessException>(() => world.Settings.UpdateAsync(OwnerContext, new UpdateOrganizationSettingsRequest("CA", "America/Winnipeg", "en", "iso-24h", "en-ca"), 1, None));
        Assert.Equal("AUTHORITY_NOT_READY", error.ErrorCode);
        Assert.DoesNotContain(world.State.Settings, s => s.TenantId == W.Organization);
        Assert.Empty(world.Authority.Reports);
        Assert.Single(world.IncidentLog, i => i.VerificationErrorCode == "CATALOG_NOT_MATERIALIZED");
        // A second request does not write another detection (one per head revision).
        await Assert.ThrowsAsync<BusinessException>(() => world.Settings.UpdateAsync(OwnerContext, new UpdateOrganizationSettingsRequest("CA", "America/Winnipeg", "en", "iso-24h", "en-ca"), 1, None));
        Assert.Single(world.IncidentLog);
    }

    // ---- B-2: an unknown commit outcome is never abandoned locally ------------------------------------------------------------------

    [Fact]
    public async Task ACommitWhoseOutcomeIsUnknownStaysStagedReturnsARetryable503AndRecoveryCompletesIt()
    {
        var world = new W();
        world.Authority.LoseNextCommitResponse = true;
        world.Authority.FailCommandReads = 1;
        var unknown = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, DisableCountry(Germany), world.Revision(CatalogTypeKeys.Country), "key-b2-1", None));
        Assert.Equal((503, "AUTHORITY_UNAVAILABLE"), (unknown.HttpStatusCode, unknown.ErrorCode));
        // Never abandoned locally: the change is still Staged and the Authority head is Committed.
        Assert.Single(world.State.Changes, c => c.ChangeStateName == CatalogChangeStates.Staged);
        Assert.DoesNotContain(world.State.Changes, c => c.ChangeStateName == CatalogChangeStates.Abandoned);
        Assert.Equal(OrganizationCatalogHeadStates.Committed, world.Authority.Heads(W.Organization)[CatalogTypeKeys.Country].State);
        Assert.DoesNotContain(world.State.Audit, a => a.EventOutcome == "Denied");

        // An identical retry before recovery: pending (the outcome is being resolved), never a second command.
        var pending = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, DisableCountry(Germany), world.Revision(CatalogTypeKeys.Country) - 1, "key-b2-1", None));
        Assert.Equal("CATALOG_POLICY_PENDING", pending.ErrorCode);

        // The worker decides from the Authority's command state (Committed): switch and finalize; the identical retry then replays.
        var report = await world.Recovery.RunOnceAsync(None);
        Assert.Equal((1, 1), (report.Switched, report.Finalized));
        Assert.Equal(OrganizationCatalogHeadStates.Finalized, world.Authority.Heads(W.Organization)[CatalogTypeKeys.Country].State);
        var replay = await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, DisableCountry(Germany), world.Revision(CatalogTypeKeys.Country) - 1, "key-b2-1", None);
        Assert.Equal(world.Revision(CatalogTypeKeys.Country), replay.HeadRevisions[CatalogTypeKeys.Country]);
        Assert.Equal(1, world.Authority.Prepares);
    }

    [Fact]
    public async Task ACommitThatNeverReachedTheAuthorityIsAbandonedOnlyAfterTheAuthorityConfirmsAndOtherwiseStaysStaged()
    {
        // The Authority confirms the abandon: the change is abandoned locally and the refusal is a retryable 409.
        var world = new W();
        world.Authority.DropNextCommit = true;
        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, DisableCountry(Germany), world.Revision(CatalogTypeKeys.Country), "key-b2-2", None));
        Assert.Equal("CATALOG_POLICY_CHANGED", refused.ErrorCode);
        Assert.Single(world.State.Changes, c => c.ChangeStateName == CatalogChangeStates.Abandoned);
        Assert.Contains(world.Authority.Calls, c => c == "abandon");

        // The abandon cannot be confirmed either: unknown, the change stays Staged (503), never abandoned locally.
        var other = new W();
        other.Authority.DropNextCommit = true;
        other.Authority.FailAbandon = true;
        var unknown = await Assert.ThrowsAsync<BusinessException>(() => other.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, DisableCountry(Germany), other.Revision(CatalogTypeKeys.Country), "key-b2-3", None));
        Assert.Equal((503, "AUTHORITY_UNAVAILABLE"), (unknown.HttpStatusCode, unknown.ErrorCode));
        Assert.Single(other.State.Changes, c => c.ChangeStateName == CatalogChangeStates.Staged);
        Assert.DoesNotContain(other.State.Changes, c => c.ChangeStateName == CatalogChangeStates.Abandoned);

        // A commit the Authority refused (and abandoned): abandoned locally and audited once as a refusal with the code.
        var third = new W();
        third.Authority.RefuseNextCommit = true;
        var policyChanged = await Assert.ThrowsAsync<BusinessException>(() => third.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, DisableCountry(Germany), third.Revision(CatalogTypeKeys.Country), "key-b2-4", None));
        Assert.Equal("CATALOG_POLICY_CHANGED", policyChanged.ErrorCode);
        Assert.Single(third.State.Changes, c => c.ChangeStateName == CatalogChangeStates.Abandoned);
        Assert.Single(third.State.Audit, a => a.EventOutcome == "Denied" && a.EventMetadataJson.Contains("CATALOG_POLICY_CHANGED", StringComparison.Ordinal));
    }

    // ---- M-1: idempotency ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ARetryAfterALostPrepareResponseReplaysTheSameCommandAndADifferentRequestUnderTheKeyIsANonRetryableConflict()
    {
        var world = new W();
        var revision = world.Revision(CatalogTypeKeys.Country);
        world.Authority.LoseNextPrepareResponse = true;
        var lost = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, DisableCountry(Germany), revision, "key-m1-1", None));
        Assert.Equal((503, "AUTHORITY_UNAVAILABLE"), (lost.HttpStatusCode, lost.ErrorCode));
        Assert.Empty(world.State.Changes);

        // The identical retry (the head is pending with this attempt's own command) is replayed by the Authority and completes.
        var done = await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, DisableCountry(Germany), revision, "key-m1-1", None);
        Assert.Equal(revision + 1, done.HeadRevisions[CatalogTypeKeys.Country]);
        Assert.Equal(1, world.Authority.Prepares);
        Assert.Single(world.State.Changes, c => c.ChangeStateName == CatalogChangeStates.Registered);

        // The same key with a different request: 409 IDEMPOTENCY_CONFLICT (not the retryable pending code).
        var france = ReferenceCatalogSeed.Countries.Single(c => c.CountryCode == "FR").CountryId;
        var conflict = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, DisableCountry(france), revision + 1, "key-m1-1", None));
        Assert.Equal((409, "IDEMPOTENCY_CONFLICT"), (conflict.HttpStatusCode, conflict.ErrorCode));
        Assert.Equal("IDEMPOTENCY_CONFLICT", CatalogueErrors.FromAuthority(new AuthorityClientException("IDEMPOTENCY_CONFLICT", 409, false)).ErrorCode);
    }

    [Fact]
    public async Task AnAbandonedAttemptDoesNotPreventTheIdenticalRequestLaterAndIdsAreDeterministicPerAttempt()
    {
        var world = new W();
        var revision = world.Revision(CatalogTypeKeys.Country);
        world.Authority.RefuseNextCommit = true;
        await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, DisableCountry(Germany), revision, "key-m1-2", None));
        var done = await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, DisableCountry(Germany), revision, "key-m1-2", None);
        Assert.Equal(revision + 1, done.HeadRevisions[CatalogTypeKeys.Country]);
        Assert.Equal(2, world.Authority.Prepares);
        var ids = world.State.Changes.Select(c => c.OrganizationCatalogChangeId).ToList();
        Assert.Equal(2, ids.Distinct().Count());

        // The same holds for the settings route (no client key: the request digest is the key).
        world.Authority.RefuseNextCommit = true;
        var request = new UpdateOrganizationSettingsRequest("CA", "America/Winnipeg", "en", "iso-24h", "en-ca");
        var od = world.Revision(CatalogHeadKeys.OrganizationDefaults);
        await Assert.ThrowsAsync<BusinessException>(() => world.Settings.UpdateAsync(OwnerContext, request, od, None));
        Assert.Equal("America/Winnipeg", (await world.Settings.UpdateAsync(OwnerContext, request, od, None)).DefaultIanaTimeZoneId);

        // Attempt digests, change ids and Authority keys are deterministic and distinct per attempt.
        var digest = CatalogueCommandExecutor.IdempotencyDigest(W.Organization, W.Owner, "k", "r");
        Assert.Equal(digest, CatalogueCommandExecutor.AttemptDigest(digest, 0));
        Assert.NotEqual(CatalogueCommandExecutor.ChangeId(CatalogueCommandExecutor.AttemptDigest(digest, 0)), CatalogueCommandExecutor.ChangeId(CatalogueCommandExecutor.AttemptDigest(digest, 1)));
        Assert.Equal(CatalogueCommandExecutor.ChangeId(digest), CatalogueCommandExecutor.ChangeId(digest));
        var authorityKey = CatalogueCommandExecutor.AuthorityIdempotencyKey(W.Organization, W.Owner, new string('k', 200), 15);
        Assert.InRange(authorityKey.Length, 8, 128);
    }

    // ---- B-3: reconciliation rebuild with fresh row versions ---------------------------------------------------------------------

    [Fact]
    public async Task AReconciliationRebuildStagesFreshRowVersionsCarryingTheCanonicalIdentifierWhenTheOriginalIdIsTaken()
    {
        var world = new W();
        var lists = await world.Lists.HandleAsync(OwnerContext, None);
        var provinces = ReferenceCatalogSeed.GlobalLists.Single(l => l.GlobalListKey == "administrative_divisions_ca").OptionListId;
        await world.Lists.HandleAsync(OwnerContext, new UpdateListConfigurationRequest(provinces, false, null, null, new Dictionary<string, long> { [CatalogTypeKeys.ListOption] = lists.ListOptionPolicyRevision }), lists.PolicyRevision, "key-b3", None);
        var original = Assert.Single(world.State.Configurations, c => c.RowVersionStateName == CatalogRowVersionStates.Effective);

        // A hostile in-place edit of the configuration (same primary key): the head fails closed and is blocked.
        original.IsListEnabled = true;
        world.StateProvider.Invalidate(W.Organization);
        await Assert.ThrowsAsync<BusinessException>(() => world.Lists.HandleAsync(OwnerContext, None));
        Assert.Equal(OrganizationCatalogHeadStates.RecoveryBlocked, world.Authority.Heads(W.Organization)[CatalogHeadKeys.OrganizationDefaults].State);

        // Operator reconciliation: the rebuilt version has a fresh id (the original id is taken) and carries it as its canonical id.
        world.Authority.Reconcile(W.Organization, CatalogHeadKeys.OrganizationDefaults);
        var report = await world.Recovery.RunOnceAsync(None);
        Assert.Equal((1, 0, 0), (report.Finalized, report.Blocked, report.Failures));
        var rebuilt = Assert.Single(world.State.Configurations, c => c.RowVersionStateName == CatalogRowVersionStates.Effective);
        Assert.NotEqual(original.OrganizationListConfigurationId, rebuilt.OrganizationListConfigurationId);
        Assert.Equal(original.OrganizationListConfigurationId, rebuilt.CanonicalOrganizationListConfigurationId);
        Assert.False(rebuilt.IsListEnabled);
        Assert.False((await world.Lists.HandleAsync(OwnerContext, None)).Lists.Single(l => l.OptionListId == provinces).IsListEnabled);
    }

    // ---- M-2: connection disposal (see BusinessStoreConnectionLifetimeTests for the EF-level proof) ---------------------------------

    // ---- M-3: one organization's failure does not stop recovery of the others ---------------------------------------------------

    [Fact]
    public async Task RecoveryIsolatesAFailingOrganizationAndContinuesWithTheOthers()
    {
        var world = new W(bootstrap: false);
        world.Store.FailRowsFor = W.Organization;
        var report = await world.Recovery.RunOnceAsync(None);
        Assert.Equal(1, report.Failures);
        Assert.Equal(["TimeoutException"], report.FailureKinds);
        Assert.Equal(1, report.Bootstrapped);
        Assert.True(world.Authority.IsBootstrapped(W.OtherOrganization));
        Assert.False(world.Authority.IsBootstrapped(W.Organization));
    }

    // ---- M-4: verified-state cache, readability batch, no catalogue load for forms without option fields ------------------------

    [Fact]
    public async Task VerifiedStateIsReusedOnlyWhileTheHeadsAreUnchangedAndNeverServedStaleAfterAHeadChange()
    {
        var world = new W();
        string[] heads = [CatalogTypeKeys.Country, CatalogHeadKeys.OrganizationDefaults, CatalogHeadKeys.OptionAffinity];
        await world.StateProvider.GetStateAsync(null, W.Organization, heads, null, None);
        var reads = world.Store.RowReads;
        var hits = world.StateProvider.Statistics.CacheHits;
        var state = await world.StateProvider.GetStateAsync(null, W.Organization, heads, null, None);
        Assert.Equal(reads, world.Store.RowReads);
        Assert.Equal(hits + 1, world.StateProvider.Statistics.CacheHits);
        Assert.False(state.IsDisabled(CatalogTypeKeys.Country, Germany));

        // A committed change moves the head: a miss, fresh rows, the new state (never the cached one).
        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, DisableCountry(Germany), world.Revision(CatalogTypeKeys.Country), "key-m4", None);
        var after = await world.StateProvider.GetStateAsync(null, W.Organization, heads, null, None);
        Assert.True(after.IsDisabled(CatalogTypeKeys.Country, Germany));
        Assert.Equal(world.Revision(CatalogTypeKeys.Country), after.HeadRevision(CatalogTypeKeys.Country));
        Assert.DoesNotContain((await ((IGetCountryCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None)).EffectiveOptions!, o => o.Key == "DE");

        // Another organization never sees this organization's cached state.
        var other = await world.StateProvider.GetStateAsync(null, W.OtherOrganization, heads, null, None);
        Assert.False(other.IsDisabled(CatalogTypeKeys.Country, Germany));
    }

    [Fact]
    public async Task AHostileRowWriteAfterAVerifiedReadIsDetectedOnTheNextRequestNotServedFromTheCache()
    {
        // Stage B b1 (AC-C14b-02): the cache must not defer detection of a hostile BusinessDb write to its lifetime.
        var world = new W();
        string[] heads = [CatalogTypeKeys.TimeZone, CatalogHeadKeys.OrganizationDefaults];
        Assert.True((await world.StateProvider.GetStateAsync(null, W.Organization, heads, null, None)).IsVerified(CatalogTypeKeys.TimeZone));
        var hits = world.StateProvider.Statistics.CacheHits;
        Assert.True((await world.StateProvider.GetStateAsync(null, W.Organization, heads, null, None)).IsVerified(CatalogTypeKeys.TimeZone));
        Assert.Equal(hits + 1, world.StateProvider.Statistics.CacheHits);

        // A hostile inserted policy row (no command): the row-set stamp changes, so the next request reads, verifies, fails closed and reports.
        var row = new OrganizationCatalogOptionPolicy { OrganizationCatalogOptionPolicyId = Guid.CreateVersion7(), TenantId = W.Organization, IsOptionEnabled = false, RowVersionStateName = CatalogRowVersionStates.Effective, StagedByOrganizationCatalogChangeId = Guid.CreateVersion7() };
        CatalogTypedReferences.Write(row, new CatalogEntryReference(CatalogTypeKeys.TimeZone, W.ZoneId("America/Halifax")));
        world.State.Policies.Add(row);
        var reads = world.Store.RowReads;
        var after = await world.StateProvider.GetStateAsync(null, W.Organization, heads, null, None);
        Assert.False(after.IsVerified(CatalogTypeKeys.TimeZone));
        Assert.True(world.Store.RowReads > reads);
        Assert.Single(world.Authority.Reports);
        Assert.Equal(hits + 1, world.StateProvider.Statistics.CacheHits);
    }

    [Fact]
    public async Task ARecordReadOfAFormWithoutOptionFieldsLoadsNoCatalogueState()
    {
        var calls = 0;
        var source = C14bStubs.Create<IOptionAvailabilitySource>((m, _) =>
        {
            calls++;
            return Task.FromResult(OptionAvailability.DesignerOnly);
        });
        var reader = new VerifiedRecordReader(null!, null!, null!, null!, null!, source);
        var text = new FieldDefinition { FieldDefinitionId = Guid.CreateVersion7(), FieldKey = "name", FieldDataType = "String" };
        var option = new FieldDefinition { FieldDefinitionId = Guid.CreateVersion7(), FieldKey = "status", FieldDataType = "Option" };
        Assert.Same(OptionAvailability.DesignerOnly, await reader.AvailabilityForReadAsync(OwnerContext, [text], None));
        Assert.Equal(0, calls);
        await reader.AvailabilityForReadAsync(OwnerContext, [text, option], None);
        Assert.Equal(1, calls);
    }

    // ---- Security M-1: impact counts only over readable forms --------------------------------------------------------------------

    [Fact]
    public async Task BindingCountsNeverIncludeFormsTheCallerCannotRead()
    {
        var world = new W();
        var countries = ReferenceCatalogSeed.GlobalLists.Single(l => l.GlobalListKey == "countries").OptionListId;
        var canada = ReferenceCatalogSeed.GlobalListItems.Single(i => i.OptionListId == countries && i.OptionKey == "ca").OptionListItemId;
        var form = AddBoundForm(world, canada);

        // No grant (or only a team grant): 0 bindings and 0 bound fields, global list included.
        world.FormGrants.Add((form, "Team", Guid.CreateVersion7(), "designer"));
        var policies = await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.ListOption, new CatalogPolicyQuery(null, null, countries, null, null, null, null, null), None);
        Assert.Equal(0, policies.Policies.Single(p => p.CatalogOptionId == canada).FormBindingCount);
        Assert.Equal(0, (await world.Lists.HandleAsync(OwnerContext, None)).Lists.Single(l => l.OptionListId == countries).BoundFieldCount);

        // A direct design grant: counted.
        world.FormGrants.Add((form, "User", W.Owner, "designer"));
        policies = await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.ListOption, new CatalogPolicyQuery(null, null, countries, null, null, null, null, null), None);
        Assert.Equal(1, policies.Policies.Single(p => p.CatalogOptionId == canada).FormBindingCount);
        Assert.Equal(1, (await world.Lists.HandleAsync(OwnerContext, None)).Lists.Single(l => l.OptionListId == countries).BoundFieldCount);
    }

    // ---- Security M-3: restore-to-draft and the M9 language rule -----------------------------------------------------------------

    [Fact]
    public async Task RestoringAVersionCannotSetADisabledSourceLanguageButRetainsItsTranslations()
    {
        var world = new C14FormsWorld();
        var heads = new[] { new CatalogHeadObservation(CatalogTypeKeys.Language, 1, CatalogHeadVerification.Verified), new CatalogHeadObservation(CatalogHeadKeys.OrganizationDefaults, 1, CatalogHeadVerification.Verified) };
        var noGerman = OptionAvailability.ForOrganization([], [], [], [], ["de"], [], heads);
        var source = C14bStubs.Create<IOptionAvailabilitySource>((_, _) => Task.FromResult(noGerman));
        var handlers = world.Handlers(source);
        string Json(string language, string translated) => C14FormsWorld.DraftLayout(sourceLanguage: language, titleTranslations: "{\"" + translated + "\":" + C14FormsWorld.Text("Formular") + "}");
        var german = new FormVersion { FormVersionId = Guid.CreateVersion7(), FormDefinitionId = world.Definition.FormDefinitionId, VersionNumber = 1, LayoutSchemaVersion = 3, LayoutJson = Json("de", "fr"), ChangeReason = "v1" };
        var english = new FormVersion { FormVersionId = Guid.CreateVersion7(), FormDefinitionId = world.Definition.FormDefinitionId, VersionNumber = 2, LayoutSchemaVersion = 3, LayoutJson = Json("en", "de"), ChangeReason = "v2" };
        world.Versions.Add(german);
        world.Versions.Add(english);

        var refused = await Assert.ThrowsAsync<BusinessException>(() => handlers.RestoreToDraftAsync(C14FormsWorld.Context, world.Definition.FormDefinitionId, new RestoreVersionRequest(german.FormVersionId), None));
        Assert.Equal("LANGUAGE_DISABLED_BY_ORGANIZATION", refused.ErrorCode);
        Assert.Equal(0, world.Commits);

        // An English-source version restores, its German translation retained (not treated as newly added).
        await handlers.RestoreToDraftAsync(C14FormsWorld.Context, world.Definition.FormDefinitionId, new RestoreVersionRequest(english.FormVersionId), None);
        Assert.Equal("Formular", FormLayoutCodec.Parse(world.Draft!.LayoutJson).TitleTranslations!["de"].Text);
    }

    // ---- Minors -------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnAuthorityOutageIsAuthorityUnavailableWithoutAnIncidentAndNeverAnIntegrityFailure()
    {
        var world = new W();
        world.Authority.Unavailable = true;
        var error = await Assert.ThrowsAsync<BusinessException>(() => ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None));
        Assert.Equal((503, "AUTHORITY_UNAVAILABLE"), (error.HttpStatusCode, error.ErrorCode));
        Assert.Empty(world.IncidentLog);
        Assert.Empty(world.Authority.Reports);
        Assert.Equal("AUTHORITY_UNAVAILABLE", CatalogueErrors.FromAuthority(new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true)).ErrorCode);
    }

    [Fact]
    public async Task AConfirmedMismatchIsReportedOncePerHeadRevisionNotOnEveryRequest()
    {
        var world = new W();
        var row = new OrganizationCatalogOptionPolicy { OrganizationCatalogOptionPolicyId = Guid.CreateVersion7(), TenantId = W.Organization, IsOptionEnabled = false, RowVersionStateName = CatalogRowVersionStates.Effective, StagedByOrganizationCatalogChangeId = Guid.CreateVersion7() };
        CatalogTypedReferences.Write(row, new CatalogEntryReference(CatalogTypeKeys.TimeZone, W.ZoneId("America/Halifax")));
        world.State.Policies.Add(row);
        world.StateProvider.Invalidate(W.Organization);
        await Assert.ThrowsAsync<BusinessException>(() => ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None));
        await Assert.ThrowsAsync<BusinessException>(() => ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None));
        Assert.Single(world.Authority.Reports);
        Assert.Single(world.IncidentLog, i => i.VerificationErrorCode.StartsWith("CATALOG_DIGEST_MISMATCH", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheDisabledGroupIsServedOnlyToCallersWhoMayManageTheCatalogue()
    {
        var world = new W();
        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Country, DisableCountry(Germany), world.Revision(CatalogTypeKeys.Country), "key-m2", None);
        var withUnavailable = new CatalogLookupQuery(null, true, true, null, null);
        var owner = await ((IGetCountryCatalogHandler)world.Lookups).HandleAsync(OwnerContext, withUnavailable, None);
        Assert.Contains(owner.EffectiveOptions!, o => o.Key == "DE" && o.AvailabilityStatus == "DisabledByOrganization");
        var member = await ((IGetCountryCatalogHandler)world.Lookups).HandleAsync(MemberContext, withUnavailable, None);
        Assert.DoesNotContain(member.EffectiveOptions!, o => o.Key == "DE");
    }

    [Fact]
    public async Task APickerCursorIsInvalidatedWhenTheOrganizationDefaultsChangeBetweenPages()
    {
        var world = new W();
        var page = await ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, new CatalogLookupQuery(null, true, false, null, 10), None);
        Assert.NotNull(page.NextCursor);
        await world.Settings.UpdateAsync(OwnerContext, new UpdateOrganizationSettingsRequest("US", "America/New_York", "en", "iso-24h", "en-ca"), world.Revision(CatalogHeadKeys.OrganizationDefaults), None);
        var stale = await Assert.ThrowsAsync<BusinessException>(() => ((IGetTimeZoneCatalogHandler)world.Lookups).HandleAsync(MemberContext, new CatalogLookupQuery(null, true, false, page.NextCursor, 10), None));
        Assert.Equal("INVALID_REQUEST", stale.ErrorCode);
    }

    [Fact]
    public async Task ABulkUpdateNeedsTheClientRevisionOfEveryMovedHead()
    {
        var world = new W();
        var toronto = W.ZoneId("America/Toronto");
        var winnipeg = W.ZoneId("America/Winnipeg");
        // Disabling the default zone with a replacement moves TIME_ZONE and ORGANIZATION_DEFAULTS; only TIME_ZONE's revision is given.
        var request = new CatalogPolicyBulkUpdateRequest([new CatalogPolicyEntryChange(CatalogTypeKeys.TimeZone, toronto, false)], "reason",
            new Dictionary<string, long> { [CatalogTypeKeys.TimeZone] = world.Revision(CatalogTypeKeys.TimeZone) }, [new CatalogDefaultReplacement(CatalogTypeKeys.TimeZone, winnipeg)]);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, request, "key-m5", None));
        Assert.Equal(428, refused.HttpStatusCode);
        var complete = request with { ExpectedHeadRevisions = new Dictionary<string, long> { [CatalogTypeKeys.TimeZone] = world.Revision(CatalogTypeKeys.TimeZone), [CatalogHeadKeys.OrganizationDefaults] = world.Revision(CatalogHeadKeys.OrganizationDefaults) } };
        Assert.Contains(CatalogHeadKeys.OrganizationDefaults, (await world.Policies.HandleAsync(OwnerContext, complete, "key-m5b", None)).HeadRevisions.Keys);
    }

    [Fact]
    public async Task GlobalListsAreServedOnlyFromTheVerifiedSnapshot()
    {
        var world = new W();
        var catalogue = new GlobalListCatalogue(world.Reference);
        Assert.NotEmpty((await catalogue.GetVerifiedListsAsync(None))!);

        var tampered = new W();
        tampered.Store.ReferenceTamper = data => data with { GlobalListItems = [.. data.GlobalListItems.Select(i => i.OptionKey == "ca" ? new OptionListItem { OptionListItemId = i.OptionListItemId, OptionListId = i.OptionListId, OptionKey = "ca", OptionDisplayText = "Tampered", OptionSortOrder = i.OptionSortOrder, IsActive = i.IsActive, CountryId = i.CountryId } : i)] };
        var tamperedCatalogue = new GlobalListCatalogue(new ReferenceCatalogSnapshotProvider(tampered.Store, TimeProvider.System));
        Assert.Null(await tamperedCatalogue.GetVerifiedListsAsync(None));
        var countries = ReferenceCatalogSeed.GlobalLists.Single(l => l.GlobalListKey == "countries").OptionListId;
        Assert.Equal("CATALOG_INTEGRITY_UNVERIFIED", (await Assert.ThrowsAsync<BusinessException>(() => tamperedCatalogue.FindVerifiedListAsync(countries, None))).ErrorCode);

        // Source scan: only the reference loader reads null-tenant (global) rows of the list and edge tables.
        var infrastructure = Path.Combine(RepositoryPaths.Root, "src", "backend", "EnterpriseForms.Infrastructure");
        var readers = Directory.GetFiles(infrastructure, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f), @"\.TenantId == null"))
            .Select(Path.GetFileName).ToList();
        Assert.Equal(["OrganizationCatalogueStore.cs"], readers);
    }

    private static Guid AddBoundForm(W world, Guid listItem)
    {
        var form = Guid.CreateVersion7();
        var field = Guid.CreateVersion7();
        var version = Guid.CreateVersion7();
        var option = Guid.CreateVersion7();
        var layout = $$"""
            {"layoutSchemaVersion":2,"title":"Intake","sections":[{"sectionKey":"main","title":"Main","gridColumns":4,"elements":[
              {"kind":"field","fieldDefinitionId":"{{field}}","control":"select","label":"Country","required":false,"options":[{"fieldOptionId":"{{option}}","optionKey":"ca","label":"Canada","sortOrder":1,"isActive":true}]}]}]}
            """;
        world.State.Forms.Add(new FormDefinition { FormDefinitionId = form, TenantId = W.Organization, FormDefinitionName = "Intake", CurrentFormVersionId = version });
        world.State.Versions.Add(new FormVersion { FormVersionId = version, FormDefinitionId = form, VersionNumber = 1, LayoutJson = layout });
        world.State.FieldKeys[field] = "country";
        world.State.FieldOptions.Add(new CatalogFieldOptionFact(option, field, form, "ca", "Canada", 1, true, listItem));
        return form;
    }
}
