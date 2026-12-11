using System.Security.Cryptography;
using System.Text;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.DocumentSecurity;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Keys;
using AuthorizationAuthority.Infrastructure.Signing;
using Xunit;
using W = AuthorizationAuthority.Tests.DocumentPinWorld;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a K_pin (§5.4 "Verifier", §5.9): the verifier construction, Argon2id, the provider outage and pause (fail closed, nothing
/// falls back), lazy re-computation after a rotation, the verification floor, and the idempotent operator ceremony and runbook revocation.
/// </summary>
public sealed class DocumentPinKeyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheVerifierIsTheKeyedMacOfLabelOrganizationLineageAndTheDerivedSecret()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        var registration = w.Registration(doc);

        var derived = SHA256.HashData([.. registration.PinHashSalt!, .. Encoding.UTF8.GetBytes(W.Pin)]);
        var message = new byte[DocumentPinCrypto.Label.Length + 32 + 32];
        DocumentPinCrypto.Label.CopyTo(message);
        w.Org.TryWriteBytes(message.AsSpan(DocumentPinCrypto.Label.Length, 16), bigEndian: true, out _);
        registration.PinProtectionLineageId!.Value.TryWriteBytes(message.AsSpan(DocumentPinCrypto.Label.Length + 16, 16), bigEndian: true, out _);
        derived.CopyTo(message.AsSpan(DocumentPinCrypto.Label.Length + 32));
        var expected = await w.PinMac.Inner.SignAsync(new IntegrityKeyReference(w.Org, IntegrityKeyPurposes.DocumentPinVerifierV1, w.Key!.ProviderKeyName, 1), message, Ct);

        Assert.Equal(expected.Mac, registration.PinSecretVerifier);
        Assert.Equal((1, 1, 16), (registration.PinProtectionKeyVersion, registration.PinHashParametersVersion, registration.PinHashSalt!.Length));
        Assert.Equal("EnterpriseForms/DocumentPinVerifier/v1", Encoding.ASCII.GetString(DocumentPinCrypto.Label));

        // The organization and the lineage are bound: the same PIN and salt under another lineage give another verifier.
        var other = await w.Crypto.CreateAsync(w.Org, Guid.CreateVersion7(), W.Pin, w.Key, Ct);
        Assert.NotEqual(registration.PinSecretVerifier, other.PinSecretVerifier);
    }

    [Fact]
    public void TheRealArgon2idDerivationIsDeterministicPerSaltAndRefusesUnknownParameters()
    {
        IDocumentPinSecretDerivation argon = new Argon2idChallengeSecretHasher();
        var salt = RandomNumberGenerator.GetBytes(argon.SaltLength);
        var first = new byte[argon.OutputLength];
        var second = new byte[argon.OutputLength];
        var otherSalt = new byte[argon.OutputLength];

        Assert.True(argon.TryDerive(W.Pin, salt, argon.CurrentParametersVersion, first));
        Assert.True(argon.TryDerive(W.Pin, salt, argon.CurrentParametersVersion, second));
        Assert.True(argon.TryDerive(W.Pin, RandomNumberGenerator.GetBytes(argon.SaltLength), argon.CurrentParametersVersion, otherSalt));
        Assert.Equal(first, second);
        Assert.NotEqual(first, otherSalt);
        Assert.False(argon.TryDerive(W.Pin, salt, 99, new byte[argon.OutputLength]));
        Assert.False(argon.TryDerive(W.Pin, new byte[3], argon.CurrentParametersVersion, new byte[argon.OutputLength]));
    }

    [Fact]
    public async Task AProviderOutageReleasesNothingLocksNobodyOutAndChangesNothing()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        var before = w.Registration(doc).PinSecretVerifier!.ToArray();
        w.PinMac.Down = true;

        var verify = await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(doc));
        Assert.Equal((DocumentPinErrorCodes.PinServiceUnavailable, 503), (verify.ErrorCode, verify.HttpStatusCode));
        Assert.Empty(w.Store.DocumentUnlocks);
        Assert.Equal(0, w.Failures(Domain.Features.DocumentSecurity.DocumentPinAttemptScopes.UserDocumentWindow, w.Owner));
        Assert.Equal(0, w.Failures(Domain.Features.DocumentSecurity.DocumentPinAttemptScopes.UserDocumentConsecutive, w.Owner));

        Assert.Equal(DocumentPinErrorCodes.PinServiceUnavailable, await w.RefusedAsync(() => w.RegisterAsync(w.NewIntent())));
        var revision = w.H.State.AuthorizationRevision;
        Assert.Equal(DocumentPinErrorCodes.PinServiceUnavailable, await w.RefusedAsync(() => w.ChangePinAsync(doc)));
        Assert.Equal(revision, w.H.State.AuthorizationRevision);
        Assert.Equal(before, w.Registration(doc).PinSecretVerifier);
        Assert.False((await w.ReleaseAsync(doc)).Released);

        // A derivation failure is the same outage.
        w.PinMac.Down = false;
        w.Derivation.Fail = true;
        Assert.Equal(DocumentPinErrorCodes.PinServiceUnavailable, await w.RefusedAsync(() => w.VerifyAsync(doc)));
        w.Derivation.Fail = false;
        await w.VerifyAsync(doc);
        Assert.True((await w.ReleaseAsync(doc)).Released);
    }

    [Fact]
    public async Task APausedOrUnprovenKeyMakesProtectedUnavailableAndRefusesVerification()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.Key!.KeyUsagePaused = true;

        Assert.Equal(DocumentPinErrorCodes.PinServiceUnavailable, await w.RefusedAsync(() => w.VerifyAsync(doc)));
        Assert.Equal(DocumentSecurityErrorCodes.LevelUnavailable, await w.RefusedAsync(() => w.RegisterAsync(w.NewIntent())));

        w.Key.KeyUsagePaused = false;
        w.Key.KeyProvenOn = null;
        Assert.Equal(DocumentPinErrorCodes.PinServiceUnavailable, await w.RefusedAsync(() => w.VerifyAsync(doc)));
        Assert.Equal(DocumentSecurityErrorCodes.LevelUnavailable, await w.RefusedAsync(() => w.RegisterAsync(w.NewIntent())));

        // Secured documents are unaffected by the key.
        var secured = await w.AddDocumentAsync(DocumentSecurityLevels.Secured, fill: 6);
        Assert.True((await w.ReleaseAsync(secured)).Released);
    }

    [Fact]
    public async Task WithoutAProvenKeyProtectedIsUnavailableAndSecuredIsUnchanged()
    {
        var w = await W.CreateAsync(provisionKey: false);

        Assert.Equal(DocumentSecurityErrorCodes.LevelUnavailable, await w.RefusedAsync(() => w.RegisterAsync(w.NewIntent())));
        var secured = await w.AddDocumentAsync(DocumentSecurityLevels.Secured);
        Assert.Equal(DocumentSecurityLevels.Secured, w.Registration(secured).DocumentSecurityLevel);
        Assert.Null(w.Registration(secured).PinProtectionLineageId);
        Assert.True((await w.ReleaseAsync(secured)).Released);
        Assert.Equal(DocumentPinErrorCodes.NotProtected, await w.RefusedAsync(() => w.VerifyAsync(secured)));
        Assert.Equal(0, w.Derivation.Calls);
    }

    [Fact]
    public async Task ARotationRecomputesTheVerifierLazilyOnTheNextCorrectPinWithoutAdvancingAnything()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        var old = w.Registration(doc).PinSecretVerifier!.ToArray();
        var (registrationRevision, credentialRevision, authorization) = (w.Registration(doc).RegistrationRevision, w.Registration(doc).PinCredentialRevision, w.H.State.AuthorizationRevision);

        Assert.Equal(2, w.PinMac.Inner.ProvisionKeyVersion(w.Key!.ProviderKeyName));
        w.Key.CurrentSigningKeyVersion = 2;

        // A wrong PIN under the old version recomputes nothing.
        Assert.Equal(DocumentPinErrorCodes.PinFailed, await w.RefusedAsync(() => w.VerifyAsync(doc, W.WrongPin)));
        Assert.Equal(1, w.Registration(doc).PinProtectionKeyVersion);

        await w.VerifyAsync(doc);
        var registration = w.Registration(doc);
        Assert.Equal(2, registration.PinProtectionKeyVersion);
        Assert.NotEqual(old, registration.PinSecretVerifier);
        Assert.Equal((registrationRevision, credentialRevision, authorization), (registration.RegistrationRevision, registration.PinCredentialRevision, w.H.State.AuthorizationRevision));
        var recomputed = Assert.Single(w.Audit(ContentService.DocumentPinVerifierRecomputedEvent));
        Assert.Contains("\"previous_pin_protection_key_version\":1", recomputed.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.True((await w.ReleaseAsync(doc)).Released);

        // The re-computed verifier verifies under version 2 only; the old one is gone.
        await w.VerifyAsync(doc);
        Assert.Single(w.Audit(ContentService.DocumentPinVerifierRecomputedEvent));
    }

    [Fact]
    public async Task AVerifierBelowTheVerificationFloorNeedsANewPinAndIsNeverRetryable()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.PinMac.Inner.ProvisionKeyVersion(w.Key!.ProviderKeyName);
        w.Key.CurrentSigningKeyVersion = 2;
        w.Key.MinimumVerificationKeyVersion = 2;

        // Deviation 5 (AI review): 409 DOCUMENT_PIN_RESET_REQUIRED, non-retryable; never a retryable 503, and no attempt is reserved.
        var refusal = await Assert.ThrowsAsync<Application.Common.AuthorityException>(() => w.VerifyAsync(doc));
        Assert.Equal(DocumentPinErrorCodes.PinResetRequired, refusal.ErrorCode);
        Assert.Equal(409, refusal.HttpStatusCode);
        Assert.False(refusal.Retryable);
        Assert.Equal(0, w.Failures(Domain.Features.DocumentSecurity.DocumentPinAttemptScopes.UserDocumentWindow, w.Owner));

        // The owner sets a new PIN under the current version; the document is usable again.
        await w.ChangePinAsync(doc);
        Assert.Equal(2, w.Registration(doc).PinProtectionKeyVersion);
        await w.VerifyAsync(doc, W.OtherPin);
    }

    [Fact]
    public async Task TheCeremonyProvisionsProvesAndJournalsOnceAndIsIdempotent()
    {
        var w = await W.CreateAsync(provisionKey: false);
        var operators = new DocumentPinOperatorService(w.Store, w.PinMac, TimeProvider.System);

        var first = await operators.ProvisionKeyAsync(w.Org, new ProvisionDocumentPinKeyRequest("DS-2a onboarding"), "operator-one", Guid.CreateVersion7(), Ct);
        Assert.False(first.AlreadyProvisioned);
        Assert.Equal(IntegrityKeyPurposes.DocumentPinVerifierV1, first.KeyPurposeName);
        var key = Assert.Single(w.Store.Keys, k => k.KeyPurposeName == IntegrityKeyPurposes.DocumentPinVerifierV1);
        Assert.NotNull(key.KeyProvenOn);
        Assert.Single(w.Audit(DocumentPinOperatorService.KeyProvisionedEvent));

        var second = await operators.ProvisionKeyAsync(w.Org, new ProvisionDocumentPinKeyRequest("again"), "operator-one", Guid.CreateVersion7(), Ct);
        Assert.True(second.AlreadyProvisioned);
        Assert.Single(w.Store.Keys, k => k.KeyPurposeName == IntegrityKeyPurposes.DocumentPinVerifierV1);
        Assert.Single(w.Audit(DocumentPinOperatorService.KeyProvisionedEvent));
        Assert.Empty(w.Audit(DocumentPinOperatorService.KeyProvenEvent));

        // Protected is now available in the organization.
        var doc = await w.AddDocumentAsync();
        await w.VerifyAsync(doc);

        // An unproven catalogue entry is proven (once) by the ceremony; the reason is mandatory and bounded.
        key.KeyProvenOn = null;
        var proven = await operators.ProvisionKeyAsync(w.Org, new ProvisionDocumentPinKeyRequest("prove"), "operator-one", Guid.CreateVersion7(), Ct);
        Assert.False(proven.AlreadyProvisioned);
        Assert.Single(w.Audit(DocumentPinOperatorService.KeyProvenEvent));
        Assert.Equal(AuthorityErrorCodes.InvalidCommand, (await Assert.ThrowsAsync<AuthorityException>(() => operators.ProvisionKeyAsync(w.Org, new ProvisionDocumentPinKeyRequest(" "), "operator-one", Guid.CreateVersion7(), Ct))).ErrorCode);
    }

    [Fact]
    public async Task TheCeremonyRefusesAnOutageAPausedKeyOrAnotherProviderAndChangesNothing()
    {
        var w = await W.CreateAsync(provisionKey: false);
        var operators = new DocumentPinOperatorService(w.Store, w.PinMac, TimeProvider.System);
        w.PinMac.Down = true;
        Assert.Equal(AuthorityErrorCodes.SigningUnavailable, (await Assert.ThrowsAsync<AuthorityException>(() => operators.ProvisionKeyAsync(w.Org, new ProvisionDocumentPinKeyRequest("outage"), "op", Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.DoesNotContain(w.Store.Keys, k => k.KeyPurposeName == IntegrityKeyPurposes.DocumentPinVerifierV1);
        Assert.Empty(w.Audit(DocumentPinOperatorService.KeyProvisionedEvent));

        w.PinMac.Down = false;
        await operators.ProvisionKeyAsync(w.Org, new ProvisionDocumentPinKeyRequest("ok"), "op", Guid.CreateVersion7(), Ct);
        var key = w.Store.Keys.Single(k => k.KeyPurposeName == IntegrityKeyPurposes.DocumentPinVerifierV1);
        key.KeyUsagePaused = true;
        Assert.Equal(AuthorityErrorCodes.KeyUnavailable, (await Assert.ThrowsAsync<AuthorityException>(() => operators.ProvisionKeyAsync(w.Org, new ProvisionDocumentPinKeyRequest("paused"), "op", Guid.CreateVersion7(), Ct))).ErrorCode);
        key.KeyUsagePaused = false;
        key.ProviderName = "SomeOtherProvider";
        Assert.Equal(AuthorityErrorCodes.KeyUnavailable, (await Assert.ThrowsAsync<AuthorityException>(() => operators.ProvisionKeyAsync(w.Org, new ProvisionDocumentPinKeyRequest("other"), "op", Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.Equal(AuthorityErrorCodes.NotFound, (await Assert.ThrowsAsync<AuthorityException>(() => operators.ProvisionKeyAsync(Guid.CreateVersion7(), new ProvisionDocumentPinKeyRequest("unknown"), "op", Guid.CreateVersion7(), Ct))).ErrorCode);
    }

    [Fact]
    public async Task TheRunbookRevokesEveryLiveUnlockOfTheOrganizationAndJournalsTheCount()
    {
        var w = await W.CreateAsync();
        var first = await w.AddDocumentAsync(fill: 5);
        var second = await w.AddDocumentAsync(fill: 6);
        await w.VerifyAsync(first);
        await w.VerifyAsync(second);
        var operators = new DocumentPinOperatorService(w.Store, w.PinMac, TimeProvider.System);

        var result = await operators.RevokeAllUnlocksAsync(w.Org, new RevokeDocumentUnlocksRequest("recovery cut-over"), "operator-one", Guid.CreateVersion7(), Ct);

        Assert.Equal(2, result.RevokedUnlockCount);
        Assert.All(w.Store.DocumentUnlocks, u => Assert.Equal(DocumentUnlockRevocationReasons.RecoveryRunbook, u.UnlockRevocationReason));
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(first)).RefusalReasonCode);
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(second)).RefusalReasonCode);
        var entry = Assert.Single(w.Audit(DocumentPinOperatorService.UnlocksRevokedEvent));
        Assert.Contains("\"revoked_unlock_count\":2", entry.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.Equal(0, (await operators.RevokeAllUnlocksAsync(w.Org, new RevokeDocumentUnlocksRequest("again"), "operator-one", Guid.CreateVersion7(), Ct)).RevokedUnlockCount);
    }
}
