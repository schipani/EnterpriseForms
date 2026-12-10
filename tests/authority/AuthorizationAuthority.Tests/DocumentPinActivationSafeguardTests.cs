using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.DocumentSecurity;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using AuthorizationAuthority.Infrastructure.Faults;
using Xunit;
using W = AuthorizationAuthority.Tests.DocumentPinWorld;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2b: the Protected activation safeguard (<c>DocumentSecurity:ProtectedActivationEnabled</c>, off by default). Turning it off
/// narrows availability for NEW protection only; it never relaxes enforcement of a document that is already Protected.
/// </summary>
public sealed class DocumentPinActivationSafeguardTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The same Authority state read through a deployment where the safeguard is off.</summary>
    private static ContentService WithSafeguardOff(W w) =>
        new(w.Store, w.H.Signer, TestProjection.Verifier(w.Store, (ISpiceDbProjection)(object)w.Spice), new NoOpFaultInjector(), TimeProvider.System, w.H.Switch,
            documentSecurityAvailability: DocumentSecurityAvailability.SecuredOnly, documentPinCrypto: w.Crypto);

    [Fact]
    public async Task ADisabledSafeguardNeverReleasesAnExistingProtectedDocumentWithoutItsUnlock()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        var off = WithSafeguardOff(w);
        w.Allow(w.H.Owner);

        var locked = await off.AuthorizeDocumentContentReleaseAsync(w.Actor(), new AuthorizeDocumentContentReleaseRequest(w.Org, w.Record, doc, DocumentContentReleasePurposes.InteractiveDownload, null, null), Guid.CreateVersion7(), Ct);
        Assert.False(locked.Released);
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, locked.RefusalReasonCode);

        // The PIN still verifies and unlocks, and the unlock still releases: the flag only narrows what may be newly protected.
        await w.VerifyAsync(doc);
        var unlocked = await off.AuthorizeDocumentContentReleaseAsync(w.Actor(), new AuthorizeDocumentContentReleaseRequest(w.Org, w.Record, doc, DocumentContentReleasePurposes.InteractiveDownload, null, null), Guid.CreateVersion7(), Ct);
        Assert.True(unlocked.Released);
    }

    [Fact]
    public void ADisabledSafeguardOffersNoProtectedLevelAndAnEnabledOneOffersIt()
    {
        Assert.DoesNotContain(DocumentSecurityLevels.Protected, DocumentSecurityAvailability.SecuredOnly.AvailableLevels);
        Assert.Contains(DocumentSecurityLevels.Protected, DocumentSecurityAvailability.ProtectedDeployment.AvailableLevels);
        Assert.DoesNotContain(DocumentSecurityLevels.Sealed, DocumentSecurityAvailability.ProtectedDeployment.AvailableLevels);
    }
}
