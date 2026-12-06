using AuthorizationAuthority.Application.Features.DocumentSecurity;
using AuthorizationAuthority.Application.Features.OperatorPlane;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Keys;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a, AI review m-9 and deviation 7: a deployment that offers Protected documents provisions and proves the organization's
/// PIN-protection key K_pin at onboarding exactly as at the legacy bootstrap, records its key check, and journals the provisioning for the
/// G14 key inventory (non-secret body). Without Protected, nothing changes.
/// </summary>
public sealed partial class OrganizationOnboardingTests
{
    [Fact]
    public async Task OnboardingProvisionsProvesAndJournalsThePinProtectionKeyWhenProtectedIsOffered()
    {
        OnboardingDocumentSecurity = DocumentSecurityAvailability.ProtectedDeployment;
        var request = await ApprovedAsync();
        ProvisionKey(request);
        Assert.Equal("Initialized", (await DecideAsync(casey, request, PlatformDecisions.Initialize)).Outcome);

        AssertPinKeyProvisioned(request.OrganizationId, "Onboarding");
    }

    [Fact]
    public async Task WithoutProtectedOnboardingProvisionsNoPinProtectionKey()
    {
        var request = await ApprovedAsync();
        ProvisionKey(request);
        Assert.Equal("Initialized", (await DecideAsync(casey, request, PlatformDecisions.Initialize)).Outcome);
        Assert.DoesNotContain(store.Keys, k => k.OrganizationId == request.OrganizationId && k.KeyPurposeName == IntegrityKeyPurposes.DocumentPinVerifierV1);
        Assert.DoesNotContain(store.Journal, e => e.OrganizationId == request.OrganizationId && e.JournalEventKind == DocumentPinOperatorService.KeyProvisionedEvent);
    }

    [Fact]
    public async Task TheLegacyBootstrapJournalsThePinProtectionKeyItProvisions()
    {
        var org = Guid.CreateVersion7();
        var bootstrap = new BootstrapOrganizationRequest(org, "Fixture Org", [new BootstrapIdentity(Guid.CreateVersion7(), OwnerIssuer, "fixture-owner", [OrganizationRoleNames.OrganizationOwner])]);
        var legacy = new OrganizationBootstrapService(store, mac, spiceProxy, Policy(legacy: true), clock, DocumentSecurityAvailability.ProtectedDeployment);
        await legacy.BootstrapAsync(bootstrap, "dev-seed", Guid.CreateVersion7(), Ct);

        AssertPinKeyProvisioned(org, "Bootstrap");
    }

    private void AssertPinKeyProvisioned(Guid organizationId, string source)
    {
        var key = Assert.Single(store.Keys, k => k.OrganizationId == organizationId && k.KeyPurposeName == IntegrityKeyPurposes.DocumentPinVerifierV1);
        Assert.NotNull(key.KeyProvenOn);
        Assert.Equal(32, key.KeyCheckMac!.Length);
        Assert.Equal(key.CurrentSigningKeyVersion, key.KeyCheckKeyVersion);

        var entry = Assert.Single(store.Journal, e => e.OrganizationId == organizationId && e.JournalEventKind == DocumentPinOperatorService.KeyProvisionedEvent);
        Assert.Equal(JournalStreamNames.Audit, entry.JournalStreamName);
        Assert.Contains("\"provisioning_source\":\"" + source + "\"", entry.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.Contains(key.ProviderKeyName, entry.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(key.KeyCheckMac), entry.JournalEventBodyJson, StringComparison.Ordinal);
    }
}
