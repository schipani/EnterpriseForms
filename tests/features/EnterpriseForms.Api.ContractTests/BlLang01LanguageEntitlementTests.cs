using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.UserPreferences;
using Xunit;
using AuthorityCodes = EnterpriseForms.Application.Common.Authority.OrganizationCatalogErrorCodes;
using W = EnterpriseForms.Api.ContractTests.C14bCatalogueWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// BL-LANG-01 (C-245), business lane: the Authority's language entitlement reaches <c>OrganizationCatalogState</c> and is merged into the LANGUAGE
/// disabled set (the one seam every consumer reads); PG-044 lists only permitted languages with the <c>AwaitingEnablement</c> status; enabling
/// is refused for a language that is not permitted and accepts an awaiting one through the Authority first. In-memory store and Authority.
/// </summary>
public sealed class BlLang01LanguageEntitlementTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly CatalogLookupQuery Lookup = new(null, true, false, null, null);

    private static RequestContext OwnerContext => W.Context(W.Owner);

    private static RequestContext MemberContext => W.Context(W.Member);

    private static AuthorityLanguageEntitlement Entitlement(string[] permitted, string[] awaiting, long revision = 1) => new(permitted, awaiting, revision);

    private static async Task<CatalogOptionPoliciesResponse> ListAsync(W world) =>
        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Language, new CatalogPolicyQuery(null, null, null, null, null, null, null, null), None);

    [Fact]
    public async Task WithoutAnEntitlementEveryLanguageIsListedAndAvailableAsBefore()
    {
        var world = new W();
        var list = await ListAsync(world);
        Assert.Equal(10, list.Policies.Count);
        Assert.All(list.Policies, e => Assert.Equal(OptionAvailabilityStatuses.Available, e.AvailabilityStatus));
        var options = (await ((IGetLanguageCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None)).EffectiveOptions!;
        Assert.Equal(10, options.Count);
    }

    [Fact]
    public async Task TheEntitlementReachesTheStateAndMergesIntoTheLanguageDisabledSet()
    {
        var world = new W();
        world.Authority.LanguageEntitlements[W.Organization] = Entitlement(["en", "fr", "es"], ["es"]);
        var state = await world.StateProvider.GetStateAsync(null, W.Organization, [CatalogTypeKeys.Language], null, None);
        Assert.True(state.IsVerified(CatalogTypeKeys.Language));
        Assert.NotNull(state.LanguageEntitlement);

        Assert.True(state.ResolveReferenceEntry(CatalogTypeKeys.Language, "en").IsAvailable);
        Assert.True(state.ResolveReferenceEntry(CatalogTypeKeys.Language, "fr").IsAvailable);
        Assert.False(state.ResolveReferenceEntry(CatalogTypeKeys.Language, "es").IsAvailable); // awaiting enablement
        Assert.False(state.ResolveReferenceEntry(CatalogTypeKeys.Language, "de").IsAvailable); // not permitted
        Assert.True(state.IsDisabled(CatalogTypeKeys.Language, W.LanguageId("de")));
        Assert.Contains(W.LanguageId("es"), state.DisabledEntries(CatalogTypeKeys.Language));
        Assert.DoesNotContain(W.LanguageId("fr"), state.DisabledEntries(CatalogTypeKeys.Language));

        // The seam is for LANGUAGE only: other types are untouched, and the organization's own policy rows stay separate.
        Assert.Empty(state.DisabledEntries(CatalogTypeKeys.TimeZone));
        Assert.False(state.IsDisabledByPolicy(CatalogTypeKeys.Language, W.LanguageId("de")));
    }

    [Fact]
    public async Task EnglishIsAlwaysEffectiveEvenIfTheEntitlementOmitsIt()
    {
        var world = new W();
        world.Authority.LanguageEntitlements[W.Organization] = Entitlement(["fr"], ["en"]);
        var state = await world.StateProvider.GetStateAsync(null, W.Organization, [CatalogTypeKeys.Language], null, None);
        Assert.True(state.ResolveReferenceEntry(CatalogTypeKeys.Language, "en").IsAvailable);
    }

    [Fact]
    public async Task AnUnverifiableLanguageHeadStaysUnverifiedWhateverTheEntitlementSays()
    {
        var world = new W();
        world.Authority.LanguageEntitlements[W.Organization] = Entitlement(["en", "fr"], []);
        world.Authority.Unavailable = true;
        var state = await world.StateProvider.GetStateAsync(null, W.Organization, [CatalogTypeKeys.Language], null, None);
        Assert.False(state.IsVerified(CatalogTypeKeys.Language));
        Assert.True(state.ResolveReferenceEntry(CatalogTypeKeys.Language, "fr").IntegrityUnverified);
        Assert.True(state.ResolveReferenceEntry(CatalogTypeKeys.Language, "de").IntegrityUnverified);
    }

    [Fact]
    public async Task TheEntitlementIsReadFreshOnEveryRequestEvenWhenTheVerifiedRowsAreCached()
    {
        var world = new W();
        var first = await world.StateProvider.GetStateAsync(null, W.Organization, [CatalogTypeKeys.Language], null, None);
        Assert.True(first.ResolveReferenceEntry(CatalogTypeKeys.Language, "de").IsAvailable);
        world.Authority.LanguageEntitlements[W.Organization] = Entitlement(["en", "fr"], [], 2);
        var second = await world.StateProvider.GetStateAsync(null, W.Organization, [CatalogTypeKeys.Language], null, None);
        Assert.False(second.ResolveReferenceEntry(CatalogTypeKeys.Language, "de").IsAvailable);
        Assert.Equal(2, second.LanguageEntitlement!.EntitlementRevision);
    }

    [Fact]
    public async Task PickersOfferOnlyEffectiveLanguagesAndTheManagerGroupOmitsNonPermittedOnes()
    {
        var world = new W();
        world.Authority.LanguageEntitlements[W.Organization] = Entitlement(["en", "fr", "es"], ["es"]);
        var member = (await ((IGetLanguageCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None)).EffectiveOptions!;
        Assert.Equal(["en", "fr"], member.Select(o => o.Key).Order());

        var manager = (await ((IGetLanguageCatalogHandler)world.Lookups).HandleAsync(OwnerContext, Lookup with { IncludeUnavailable = true }, None)).EffectiveOptions!;
        Assert.DoesNotContain(manager, o => o.Key == "de");
        Assert.Equal(OptionAvailabilityStatuses.AwaitingEnablement, manager.Single(o => o.Key == "es").AvailabilityStatus);
        Assert.Equal(OptionAvailabilityStatuses.Available, manager.Single(o => o.Key == "fr").AvailabilityStatus);
    }

    [Fact]
    public async Task Pg044ListsPermittedLanguagesOnlyWithTheAwaitingStatus()
    {
        var world = new W();
        world.Authority.LanguageEntitlements[W.Organization] = Entitlement(["en", "fr", "es"], ["es"]);
        var list = await ListAsync(world);
        Assert.Equal(["en", "es", "fr"], list.Policies.Select(e => e.OptionKey).Order());
        var spanish = list.Policies.Single(e => e.OptionKey == "es");
        Assert.Equal(OptionAvailabilityStatuses.AwaitingEnablement, spanish.AvailabilityStatus);
        Assert.False(spanish.IsOptionEnabled);
        Assert.Equal(OptionAvailabilityStatuses.Available, list.Policies.Single(e => e.OptionKey == "fr").AvailabilityStatus);
        Assert.Equal(2, list.EnabledCount);
        Assert.Equal(1, list.DisabledCount);
    }

    [Fact]
    public async Task EnablingANonPermittedLanguageIsRefusedAndNothingChanges()
    {
        var world = new W();
        world.Authority.LanguageEntitlements[W.Organization] = Entitlement(["en", "fr"], []);
        var prepares = world.Authority.Prepares;
        var error = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Language,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(W.LanguageId("de"), true)], "reason"), world.Revision(CatalogTypeKeys.Language), "bl-1", None));
        Assert.Equal("LANGUAGE_NOT_PERMITTED_FOR_ORGANIZATION", error.ErrorCode);
        Assert.Equal(422, error.HttpStatusCode);
        Assert.Equal(prepares, world.Authority.Prepares);
        Assert.Empty(world.Authority.EnabledLanguageCalls);
    }

    [Fact]
    public async Task EnablingAnAwaitingLanguageAcceptsItThroughTheAuthorityAndMakesItAvailable()
    {
        var world = new W();
        world.Authority.LanguageEntitlements[W.Organization] = Entitlement(["en", "fr", "es"], ["es"]);
        var result = await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Language,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(W.LanguageId("es"), true)], "accept"), world.Revision(CatalogTypeKeys.Language), "bl-2", None);
        Assert.Equal([["es"]], world.Authority.EnabledLanguageCalls.Select(c => c.ToArray()));
        Assert.Equal(1, result.Results.Single().ChangedCount);
        var list = await ListAsync(world);
        Assert.Equal(OptionAvailabilityStatuses.Available, list.Policies.Single(e => e.OptionKey == "es").AvailabilityStatus);
        var options = (await ((IGetLanguageCatalogHandler)world.Lookups).HandleAsync(MemberContext, Lookup, None)).EffectiveOptions!;
        Assert.Contains(options, o => o.Key == "es");
    }

    [Fact]
    public async Task EnablingAnAwaitingLanguageThatAlsoHasADisabledPolicyRowRemovesTheRow()
    {
        var world = new W();
        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Language,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(W.LanguageId("es"), false)], "off"), world.Revision(CatalogTypeKeys.Language), "bl-3a", None);
        world.Authority.LanguageEntitlements[W.Organization] = Entitlement(["en", "fr", "es"], ["es"]);
        Assert.Single(world.State.Policies, p => p.IsOptionEnabled == false && p.SupportedLanguageId == W.LanguageId("es"));
        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Language,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(W.LanguageId("es"), true)], "on"), world.Revision(CatalogTypeKeys.Language), "bl-3b", None);
        Assert.DoesNotContain(world.State.Policies, p => p.IsOptionEnabled == false && p.SupportedLanguageId == W.LanguageId("es") && p.RowVersionStateName == CatalogRowVersionStates.Effective);
        Assert.Single(world.Authority.EnabledLanguageCalls);
        var list = await ListAsync(world);
        Assert.Equal(OptionAvailabilityStatuses.Available, list.Policies.Single(e => e.OptionKey == "es").AvailabilityStatus);
    }

    [Fact]
    public async Task ARetryAfterAMidwayFailureIsSafe()
    {
        var world = new W();
        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Language,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(W.LanguageId("es"), false)], "off"), world.Revision(CatalogTypeKeys.Language), "bl-4a", None);
        world.Authority.LanguageEntitlements[W.Organization] = Entitlement(["en", "es"], ["es"]);
        var request = new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(W.LanguageId("es"), true)], "on");
        world.Authority.FailNextLanguageEnable = new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true);
        var failure = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Language, request, world.Revision(CatalogTypeKeys.Language), "bl-4b", None));
        Assert.Equal("AUTHORITY_UNAVAILABLE", failure.ErrorCode);
        Assert.Empty(world.Authority.EnabledLanguageCalls);

        await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Language, request, world.Revision(CatalogTypeKeys.Language), "bl-4b", None);
        Assert.Single(world.Authority.EnabledLanguageCalls);
        Assert.Equal(OptionAvailabilityStatuses.Available, (await ListAsync(world)).Policies.Single(e => e.OptionKey == "es").AvailabilityStatus);
    }

    [Fact]
    public async Task DisablingAnAwaitingLanguageIsANoOp()
    {
        var world = new W();
        world.Authority.LanguageEntitlements[W.Organization] = Entitlement(["en", "fr", "es"], ["es"]);
        var prepares = world.Authority.Prepares;
        var result = await world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Language,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(W.LanguageId("es"), false)], "no-op"), world.Revision(CatalogTypeKeys.Language), "bl-5", None);
        Assert.Equal(prepares, world.Authority.Prepares);
        Assert.Empty(world.Authority.EnabledLanguageCalls);
        Assert.Empty(world.State.Policies);
        Assert.Equal(0, result.Results.Single().ChangedCount);
        Assert.Equal(OptionAvailabilityStatuses.AwaitingEnablement, (await ListAsync(world)).Policies.Single(e => e.OptionKey == "es").AvailabilityStatus);
    }

    [Fact]
    public async Task AStaleEntitlementRevisionIsRefusedByTheAuthorityAsAStaleRevision()
    {
        var world = new W();
        world.Authority.LanguageEntitlements[W.Organization] = Entitlement(["en", "es"], ["es"], 3);
        world.Authority.FailNextLanguageEnable = new AuthorityClientException(AuthorityCodes.LanguageEntitlementRevisionStale, 409, false);
        var error = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, CatalogTypeKeys.Language,
            new UpdateCatalogOptionPoliciesRequest([new CatalogOptionPolicyChange(W.LanguageId("es"), true)], "x"), world.Revision(CatalogTypeKeys.Language), "bl-6", None));
        Assert.Equal(412, error.HttpStatusCode);
    }

    [Fact]
    public async Task TheDefaultLanguageMustBeEffective()
    {
        var world = new W();
        world.Authority.LanguageEntitlements[W.Organization] = Entitlement(["en", "fr", "es"], ["es"]);
        var settings = await world.Settings.GetAsync(MemberContext, None);
        var revision = settings.HeadRevisions![CatalogHeadKeys.OrganizationDefaults];

        var notPermitted = await Assert.ThrowsAsync<BusinessException>(() => world.Settings.UpdateAsync(OwnerContext, new UpdateOrganizationSettingsRequest("CA", "America/Toronto", "de", "iso-24h", "en-ca"), revision, None));
        Assert.Equal("LANGUAGE_NOT_PERMITTED_FOR_ORGANIZATION", notPermitted.ErrorCode);

        var awaiting = await Assert.ThrowsAsync<BusinessException>(() => world.Settings.UpdateAsync(OwnerContext, new UpdateOrganizationSettingsRequest("CA", "America/Toronto", "es", "iso-24h", "en-ca"), revision, None));
        Assert.Equal("ORGANIZATION_DEFAULT_DISABLED", awaiting.ErrorCode);

        var saved = await world.Settings.UpdateAsync(OwnerContext, new UpdateOrganizationSettingsRequest("CA", "America/Toronto", "fr", "iso-24h", "en-ca"), revision, None);
        Assert.Equal("fr", saved.DefaultLanguageCode);
    }

    [Fact]
    public async Task ADefaultReplacementMustBeAnEffectiveLanguage()
    {
        var world = new W();
        world.Authority.LanguageEntitlements[W.Organization] = Entitlement(["en", "fr", "es"], ["es"]);
        var expected = new Dictionary<string, long> { [CatalogTypeKeys.Language] = world.Revision(CatalogTypeKeys.Language), [CatalogHeadKeys.OrganizationDefaults] = world.Revision(CatalogHeadKeys.OrganizationDefaults) };
        var notPermitted = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, new CatalogPolicyBulkUpdateRequest(
            [new CatalogPolicyEntryChange(CatalogTypeKeys.Language, W.LanguageId("fr"), false)], "r", expected, [new CatalogDefaultReplacement(CatalogTypeKeys.Language, W.LanguageId("de"))]), "bl-7a", None));
        Assert.Equal("LANGUAGE_NOT_PERMITTED_FOR_ORGANIZATION", notPermitted.ErrorCode);
        var awaiting = await Assert.ThrowsAsync<BusinessException>(() => world.Policies.HandleAsync(OwnerContext, new CatalogPolicyBulkUpdateRequest(
            [new CatalogPolicyEntryChange(CatalogTypeKeys.Language, W.LanguageId("fr"), false)], "r", expected, [new CatalogDefaultReplacement(CatalogTypeKeys.Language, W.LanguageId("es"))]), "bl-7b", None));
        Assert.Equal("ORGANIZATION_DEFAULT_DISABLED", awaiting.ErrorCode);
    }

    [Fact]
    public async Task ConsumersSeeAWithdrawnOrAwaitingLanguageAsDisabledButStoredValuesAreNotRewritten()
    {
        var world = new W();
        world.Preference = new UserPreference { UserPreferenceId = Guid.CreateVersion7(), TenantId = W.Organization, UserId = W.Member, LanguagePreferenceMode = "Explicit", LanguageCode = "de" };
        world.Authority.LanguageEntitlements[W.Organization] = Entitlement(["en", "fr"], []);
        var read = await world.Preferences.GetAsync(MemberContext, None);
        Assert.Equal("de", read.LanguageCode);
        Assert.Equal(OptionAvailabilityStatuses.DisabledByOrganization, read.LanguageAvailabilityStatus);

        var save = new UpdateUserPreferencesRequest("OrganizationDefault", null, "OrganizationDefault", null, "OrganizationDefault", null, "Explicit", "de");
        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.Preferences.UpdateAsync(MemberContext, save, null, None));
        Assert.Equal("ORGANIZATION_OPTION_DISABLED", refused.ErrorCode);
        Assert.Equal("de", world.Preference.LanguageCode);

        var ok = await world.Preferences.UpdateAsync(MemberContext, save with { LanguageCode = "fr" }, null, None);
        Assert.Equal("fr", ok.LanguageCode);
    }
}
