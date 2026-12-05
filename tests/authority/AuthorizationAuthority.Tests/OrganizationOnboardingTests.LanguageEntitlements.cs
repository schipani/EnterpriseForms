using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.OrganizationCatalogs;
using AuthorizationAuthority.Application.Features.OrganizationOnboarding;
using AuthorizationAuthority.Application.Features.PlatformOperators;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>BL-LANG-01 (C-245, design §3): the language pack entitlement frozen into the onboarding statement and written at initialization.</summary>
public sealed partial class OrganizationOnboardingTests
{
    private Task<OrganizationOnboardingCreateResponse> CreateWithLanguagesAsync(string name, string defaultLanguage, IReadOnlyList<string>? permitted) =>
        Service.CreateAsync(alice.Actor, new OrganizationOnboardingCreateRequest("create-" + Guid.NewGuid().ToString("N"), name,
            [Owner("owner-one"), Owner("owner-two"), Owner("owner-three")], Justification, false,
            new OrganizationOnboardingInitialDefaults("CA", null, "America/Toronto", defaultLanguage, "iso-24h", "en-ca", permitted)), Guid.CreateVersion7(), Ct);

    [Fact]
    public async Task InvalidPermittedLanguageSetsAreRefusedAtCreate()
    {
        foreach (var (permitted, code) in new (string[], string)[]
        {
            ([], OrganizationLanguageEntitlementErrorCodes.PermittedSetInvalid),
            (["fr"], OrganizationLanguageEntitlementErrorCodes.PermittedSetInvalid),
            (["en", "xx"], OrganizationLanguageEntitlementErrorCodes.PermittedSetInvalid),
            (["en", "fr", "fr"], OrganizationLanguageEntitlementErrorCodes.PermittedSetInvalid),
            (["en", "de"], OrganizationLanguageEntitlementErrorCodes.DefaultLanguageWithdrawn), // the default language fr is not in the set
        })
        {
            var refusal = await Assert.ThrowsAsync<AuthorityException>(() => CreateWithLanguagesAsync("Bilingual Clinic", "fr", permitted));
            Assert.Equal(code, refusal.ErrorCode);
            Assert.Equal(422, refusal.HttpStatusCode);
        }
    }

    [Fact]
    public async Task ThePermittedSetIsFrozenInCatalogueOrderAndInitializationWritesTheRowAwaitingEverythingButEnglishAndTheDefault()
    {
        var request = (await CreateWithLanguagesAsync("Bilingual Clinic", "fr", ["de", "fr", "en", "es"])).Request!;
        Assert.Contains("\"permitted_language_codes\":[\"en\",\"fr\",\"es\",\"de\"]", Row(request).OnboardingStatementJson, StringComparison.Ordinal);
        await DecideAsync(alice, request, PlatformDecisions.Approve);
        await DecideAsync(blake, request, PlatformDecisions.Approve);
        ProvisionKey(request);
        Assert.Equal("Initialized", (await DecideAsync(casey, request, PlatformDecisions.Initialize)).Outcome);

        var row = Assert.Single(store.LanguageEntitlements, e => e.OrganizationId == request.OrganizationId);
        Assert.Equal(["en", "fr", "es", "de"], row.PermittedLanguageCodes);
        Assert.Equal(["es", "de"], row.AwaitingEnablementLanguageCodes); // permitting never enables; en and the default language are accepted from the start
        Assert.Equal(1, row.EntitlementRevision);
        Assert.Equal(casey.Id, row.ModifiedByPlatformOperatorId); // the operator who initialized the organization
        Assert.Null(row.ModifiedByAuthorityUserId);
        Assert.Single(store.Journal, j => j.OrganizationId == request.OrganizationId && j.JournalEventKind == OrganizationLanguageEntitlementService.InitializedEvent); // on the organization audit stream

        var heads = await new OrganizationCatalogService(store, clock, OrganizationCatalogOptions.ForEnvironment("Testing"))
            .GetHeadsAsync(null, new OrganizationCatalogHeadsQuery(request.OrganizationId), Guid.CreateVersion7(), Ct);
        Assert.Equal(["es", "de"], heads.LanguageEntitlement!.AwaitingEnablementLanguageCodes);
        Assert.Equal(1, heads.LanguageEntitlement.EntitlementRevision);
    }

    [Fact]
    public async Task WithoutAPermittedSetTheStatementIsUnchangedAndNoEntitlementRowIsWritten()
    {
        var request = (await CreateWithLanguagesAsync("Unrestricted Clinic", "en", null)).Request!;
        Assert.DoesNotContain("permitted_language_codes", Row(request).OnboardingStatementJson, StringComparison.Ordinal);
        await DecideAsync(alice, request, PlatformDecisions.Approve);
        await DecideAsync(blake, request, PlatformDecisions.Approve);
        ProvisionKey(request);
        Assert.Equal("Initialized", (await DecideAsync(casey, request, PlatformDecisions.Initialize)).Outcome);
        Assert.DoesNotContain(store.LanguageEntitlements, e => e.OrganizationId == request.OrganizationId);
        Assert.DoesNotContain(store.Journal, j => j.JournalEventKind == OrganizationLanguageEntitlementService.InitializedEvent);
        Assert.Null((await new OrganizationCatalogService(store, clock, OrganizationCatalogOptions.ForEnvironment("Testing"))
            .GetHeadsAsync(null, new OrganizationCatalogHeadsQuery(request.OrganizationId), Guid.CreateVersion7(), Ct)).LanguageEntitlement);
    }
}
