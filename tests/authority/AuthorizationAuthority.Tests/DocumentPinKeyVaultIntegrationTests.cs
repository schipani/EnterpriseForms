using System.Net.Http.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.DocumentSecurity;
using AuthorizationAuthority.Application.Features.RecordChallenges;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Keys;
using AuthorizationAuthority.Infrastructure.Signing;
using Microsoft.Extensions.Options;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a AI review (also: Vault Transit for the K_pin purpose, m-3): the PIN-protection key purpose against a REAL HashiCorp
/// Vault 1.20.4 dev server, through the Authority's <see cref="VaultTransitHmacProvider"/> with the development stack's Authority token
/// (read/hmac/verify on org-* only). Run only by <c>scripts/dev/e5-vault-hmac-integration.ps1</c>; skipped without the E5_VAULT_* variables.
/// The root token is used only for operator actions the Authority never performs: creating, rotating and recreating a throwaway K_pin key.
/// Covers the proof (a key check over the fixed probe), verifier creation and evaluation, rotation (lazy re-computation under the activated
/// version; each version verifies only as itself; a verifier below the raised floor needs a new PIN) and Vault's <c>valid=false</c> answer
/// for a recreated key, which is reported unavailable and never counted as a failed attempt. Synthetic data only; Development/Testing evidence.
/// </summary>
public sealed class DocumentPinKeyVaultIntegrationTests
{
    private static readonly string? Address = Environment.GetEnvironmentVariable("E5_VAULT_ADDRESS");
    private static readonly string? RootToken = Environment.GetEnvironmentVariable("E5_VAULT_ROOT_TOKEN");
    private static readonly string? AuthorityToken = Environment.GetEnvironmentVariable("E5_VAULT_AUTHORITY_TOKEN");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void RequireVault() => Assert.SkipWhen(
        new[] { Address, RootToken, AuthorityToken }.Any(string.IsNullOrEmpty),
        "E5_VAULT_* not set (run scripts/dev/e5-vault-hmac-integration.ps1)");

    private static string KeyName(Guid organization) => IntegrityKeyNaming.ProviderKeyName(organization, IntegrityKeyPurposes.DocumentPinVerifierV1);

    private static VaultTransitHmacProvider Provider() =>
        new(new Factory(), Options.Create(new VaultTransitOptions { Token = AuthorityToken, TimeoutSeconds = 5 }));

    private static DocumentPinCrypto Crypto(VaultTransitHmacProvider provider)
    {
        var options = new RecordChallengeOptions();
        return new DocumentPinCrypto(provider, new DocumentPinWorld.FastDerivation(), new DocumentPinHashingGate(new RecordChallengeHashingLimiter(options), options));
    }

    private static async Task RootAsync(HttpMethod method, string path, object? body = null)
    {
        using var client = new HttpClient { BaseAddress = new Uri(Address!) };
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Vault-Token", RootToken);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await client.SendAsync(request, Ct);
        Assert.True(response.IsSuccessStatusCode, $"{method} {path}: {(int)response.StatusCode}");
    }

    /// <summary>Operator action: a throwaway organization's K_pin, created as key custody does (non-exportable, no plaintext backup).</summary>
    private static Task CreateKeyAsync(Guid organization) =>
        RootAsync(HttpMethod.Post, $"v1/transit/keys/{KeyName(organization)}", new { type = "hmac", key_size = 32, exportable = false, allow_plaintext_backup = false });

    /// <summary>The Authority's catalogue entry for a proven version, with its key check (what bootstrap, onboarding and the ceremony record).</summary>
    private static async Task<IntegrityKeyRegistration> ProvenAsync(VaultTransitHmacProvider provider, Guid organization, int version)
    {
        var check = await DocumentPinKeys.ProveAsync(provider, organization, KeyName(organization), version, Ct);
        return new IntegrityKeyRegistration
        {
            IntegrityKeyRegistrationId = Guid.CreateVersion7(), OrganizationId = organization, KeyPurposeName = IntegrityKeyPurposes.DocumentPinVerifierV1, ProviderName = provider.ProviderName,
            ProviderKeyName = KeyName(organization), CurrentSigningKeyVersion = version, MinimumVerificationKeyVersion = 1, KeyRegisteredOn = DateTimeOffset.UtcNow,
            KeyModifiedOn = DateTimeOffset.UtcNow, KeyProvenOn = DateTimeOffset.UtcNow, KeyCheckMac = check, KeyCheckKeyVersion = version,
        };
    }

    [Fact]
    public async Task TheKPinPurposeIsProvenSignsAndVerifiesAndRotationKeepsEveryVersionAsItself()
    {
        RequireVault();
        var organization = Guid.CreateVersion7();
        await CreateKeyAsync(organization);
        var provider = Provider();

        // The proof: the key check over the fixed probe is a 32-byte MAC, stable for the version.
        var key = await ProvenAsync(provider, organization, 1);
        Assert.Equal(32, key.KeyCheckMac!.Length);
        Assert.Equal(key.KeyCheckMac, await DocumentPinKeys.ProveAsync(provider, organization, KeyName(organization), 1, Ct));
        // A version Vault does not have yet cannot be proven.
        Assert.Equal(AuthorityErrorCodes.OrganizationKeyNotProvisioned,
            (await Assert.ThrowsAsync<AuthorityException>(() => DocumentPinKeys.ProveAsync(provider, organization, KeyName(organization), 2, Ct))).ErrorCode);

        var crypto = Crypto(provider);
        var lineage = Guid.CreateVersion7();
        var material = await crypto.CreateAsync(organization, lineage, DocumentPinWorld.Pin, key, Ct);
        Assert.Equal((1, 32), (material.PinProtectionKeyVersion, material.PinSecretVerifier.Length));
        Assert.Equal(new DocumentPinEvaluation(true, null), await crypto.EvaluateAsync(organization, material, DocumentPinWorld.Pin, key, Ct));
        var wrong = await crypto.EvaluateAsync(organization, material, DocumentPinWorld.WrongPin, key, Ct);
        Assert.Equal((false, false), (wrong.Matched, wrong.KeyCheckFailed)); // a real failure: the key check still verifies

        // Rotation (operator action) and activation (the catalogue moves to version 2): a match under version 1 is re-computed under 2.
        await RootAsync(HttpMethod.Post, $"v1/transit/keys/{KeyName(organization)}/rotate", new { });
        var v2Check = await DocumentPinKeys.ProveAsync(provider, organization, KeyName(organization), 2, Ct);
        Assert.NotEqual(key.KeyCheckMac, v2Check);
        DocumentPinKeys.RecordKeyCheck(key, 2, v2Check);
        key.CurrentSigningKeyVersion = 2;
        var matched = await crypto.EvaluateAsync(organization, material, DocumentPinWorld.Pin, key, Ct);
        Assert.True(matched.Matched);
        var recomputed = Assert.IsType<DocumentPinVerifierMaterial>(matched.Recomputed);
        Assert.Equal(2, recomputed.PinProtectionKeyVersion);
        Assert.Equal(material.PinHashSalt, recomputed.PinHashSalt);
        Assert.NotEqual(material.PinSecretVerifier, recomputed.PinSecretVerifier);
        Assert.Equal(new DocumentPinEvaluation(true, null), await crypto.EvaluateAsync(organization, recomputed, DocumentPinWorld.Pin, key, Ct));

        // Each version verifies only as itself: the version-1 verifier presented as version 2 (and the reverse) does not match.
        Assert.False((await crypto.EvaluateAsync(organization, material with { PinProtectionKeyVersion = 2 }, DocumentPinWorld.Pin, key, Ct)).Matched);
        Assert.False((await crypto.EvaluateAsync(organization, recomputed with { PinProtectionKeyVersion = 1 }, DocumentPinWorld.Pin, key, Ct)).Matched);

        // The floor raised to version 2: the version-1 verifier can never be evaluated; a non-retryable 409 asks for a new PIN (deviation 5).
        key.MinimumVerificationKeyVersion = 2;
        var refusal = await Assert.ThrowsAsync<AuthorityException>(() => crypto.EvaluateAsync(organization, material, DocumentPinWorld.Pin, key, Ct));
        Assert.Equal((DocumentPinErrorCodes.PinResetRequired, 409, false), (refusal.ErrorCode, refusal.HttpStatusCode, refusal.Retryable));
    }

    [Fact]
    public async Task ARecreatedKeyIsUnavailableAndACorrectPinIsNeverCountedAsAFailure()
    {
        RequireVault();
        var organization = Guid.CreateVersion7();
        await CreateKeyAsync(organization);
        var provider = Provider();
        var key = await ProvenAsync(provider, organization, 1);
        var crypto = Crypto(provider);
        var material = await crypto.CreateAsync(organization, Guid.CreateVersion7(), DocumentPinWorld.Pin, key, Ct);

        // Operator action: the key is lost and recreated under the same name (same version number, different secret).
        await RootAsync(HttpMethod.Post, $"v1/transit/keys/{KeyName(organization)}/config", new { deletion_allowed = true });
        await RootAsync(HttpMethod.Delete, $"v1/transit/keys/{KeyName(organization)}");
        await CreateKeyAsync(organization);

        // Vault answers valid=false (not an error) for the stored verifier and for the recorded key check: the correct PIN is a mismatch whose key
        // check fails, so the caller reports the service unavailable instead of counting a failed attempt (AI review m-3).
        var evaluation = await crypto.EvaluateAsync(organization, material, DocumentPinWorld.Pin, key, Ct);
        Assert.Equal((false, true), (evaluation.Matched, evaluation.KeyCheckFailed));
        // No new verifier is ever created under a key that is not the proven one.
        var create = await Assert.ThrowsAsync<AuthorityException>(() => crypto.CreateAsync(organization, Guid.CreateVersion7(), DocumentPinWorld.Pin, key, Ct));
        Assert.Equal(DocumentPinErrorCodes.PinServiceUnavailable, create.ErrorCode);
    }

    private sealed class Factory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new SocketsHttpHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(Address!) };
    }
}
