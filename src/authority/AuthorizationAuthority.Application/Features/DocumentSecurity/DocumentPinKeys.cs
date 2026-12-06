using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.RecordChallenges;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using AuthorizationAuthority.Domain.Features.Keys;

namespace AuthorizationAuthority.Application.Features.DocumentSecurity;

/// <summary>
/// BL-DOCSEC-01 DS-2a (§5.9): the organization's PIN-protection key K_pin (purpose <see cref="IntegrityKeyPurposes.DocumentPinVerifierV1"/>) in
/// the existing key catalogue, through the existing <see cref="IIntegrityMacProvider"/> port. No new key system, no fallback provider.
/// </summary>
public static class DocumentPinKeys
{
    private static readonly byte[] ProbeDomain = "EnterpriseForms/DocumentPinKeyProbe/v1\n"u8.ToArray();

    /// <summary>The organization's K_pin catalogue entry when it is proven and usable; null otherwise (Protected is then not available there).</summary>
    public static async Task<IntegrityKeyRegistration?> FindProvenAsync(IAuthorityScope scope, Guid organizationId, CancellationToken cancellationToken)
    {
        var key = await scope.FindKeyRegistrationAsync(organizationId, IntegrityKeyPurposes.DocumentPinVerifierV1, cancellationToken).ConfigureAwait(false);
        return key is { KeyProvenOn: not null, KeyUsagePaused: false, CurrentSigningKeyVersion: >= 1 } ? key : null;
    }

    /// <summary>
    /// The deployment's availability narrowed to one organization (§9.4): Protected only once the organization's K_pin is proven. The catalogue
    /// is read only when the deployment offers Protected at all.
    /// </summary>
    public static async Task<DocumentSecurityAvailability> AvailabilityAsync(IAuthorityScope scope, Guid organizationId, DocumentSecurityAvailability deployment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        return deployment.ProtectedAvailable
            ? deployment.ForOrganization(await FindProvenAsync(scope, organizationId, cancellationToken).ConfigureAwait(false) is not null)
            : deployment;
    }

    /// <summary>
    /// The proof of one K_pin version (bootstrap and the provisioning ceremony): the provider reports the key present, usable and at least this
    /// version, and the Authority can sign and verify a domain-separated probe with exactly that version. Throws a typed refusal otherwise.
    /// </summary>
    public static async Task ProveAsync(IIntegrityMacProvider macProvider, Guid organizationId, string providerKeyName, int version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(macProvider);
        try
        {
            var inspection = await macProvider.InspectKeyAsync(providerKeyName, cancellationToken).ConfigureAwait(false);
            if (!inspection.Exists || !inspection.Usable || inspection.LatestVersion < version)
            {
                throw new AuthorityException(AuthorityErrorCodes.OrganizationKeyNotProvisioned, 409, false, "the PIN-protection key is not provisioned and usable in the key provider");
            }

            var probe = new byte[ProbeDomain.Length + 16 + 4];
            ProbeDomain.CopyTo(probe, 0);
            organizationId.TryWriteBytes(probe.AsSpan(ProbeDomain.Length, 16), bigEndian: true, out _);
            BinaryPrimitives.WriteInt32BigEndian(probe.AsSpan(ProbeDomain.Length + 16), version);
            var target = new IntegrityKeyReference(organizationId, IntegrityKeyPurposes.DocumentPinVerifierV1, providerKeyName, version);
            var mac = await macProvider.SignAsync(target, probe, cancellationToken).ConfigureAwait(false);
            if (mac.KeyVersion != version || mac.Mac.Length != 32 || !await macProvider.VerifyAsync(target, probe, mac.Mac, cancellationToken).ConfigureAwait(false))
            {
                throw new AuthorityException(AuthorityErrorCodes.OrganizationKeyNotProvisioned, 409, false, "the Authority cannot sign and verify with the PIN-protection key");
            }
        }
        catch (IntegrityProviderUnavailableException)
        {
            throw new AuthorityException(AuthorityErrorCodes.SigningUnavailable, 503, true, "the key provider is unavailable; nothing changed");
        }
        catch (CryptographicException)
        {
            throw new AuthorityException(AuthorityErrorCodes.KeyUnavailable, 503, false, "the key reference is not accepted by the key provider");
        }
    }

    /// <summary>
    /// Provisions (or confirms) the organization's K_pin in the provider and proves it; returns a new catalogue entry (not yet added). Used at
    /// organization bootstrap, exactly as the row-integrity key, and by the provisioning ceremony for an organization that has none.
    /// </summary>
    public static async Task<IntegrityKeyRegistration> ProvisionAndProveAsync(IIntegrityMacProvider macProvider, Guid organizationId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(macProvider);
        var keyName = IntegrityKeyNaming.ProviderKeyName(organizationId, IntegrityKeyPurposes.DocumentPinVerifierV1);
        int version;
        try
        {
            version = await macProvider.ProvisionKeyAsync(organizationId, IntegrityKeyPurposes.DocumentPinVerifierV1, keyName, cancellationToken).ConfigureAwait(false);
        }
        catch (IntegrityProviderUnavailableException ex)
        {
            throw new AuthorityException(AuthorityErrorCodes.SigningUnavailable, 503, true, ex.Message);
        }

        await ProveAsync(macProvider, organizationId, keyName, version, cancellationToken).ConfigureAwait(false);
        return new IntegrityKeyRegistration
        {
            IntegrityKeyRegistrationId = Guid.CreateVersion7(),
            OrganizationId = organizationId,
            KeyPurposeName = IntegrityKeyPurposes.DocumentPinVerifierV1,
            ProviderName = macProvider.ProviderName,
            ProviderKeyName = keyName,
            CurrentSigningKeyVersion = version,
            MinimumVerificationKeyVersion = 1,
            KeyRegisteredOn = now,
            KeyModifiedOn = now,
            KeyProvenOn = now,
        };
    }
}

/// <summary>
/// BL-DOCSEC-01 DS-2a (§5.4 "Hashing-cost abuse"): the per-organization share of the process-wide Argon2id limiter
/// (<see cref="RecordChallengeHashingLimiter"/>, shared with C15). One organization's load can make only its own PIN evaluations wait. A
/// refusal is 503 <c>DOCUMENT_PIN_SERVICE_BUSY</c>.
/// </summary>
public sealed class DocumentPinHashingGate(RecordChallengeHashingLimiter limiter, RecordChallengeOptions options)
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> shares = new();
    private readonly int shareSize = Math.Max(1, (options.HashingConcurrencyLimit + 1) / 2);
    private readonly TimeSpan wait = TimeSpan.FromMilliseconds(options.HashingWaitMilliseconds);

    /// <summary>The C15 per-user verify-request limit (<see cref="RecordChallengeOptions.VerifyRequestsPerMinute"/>), reused for PIN verification.</summary>
    public int VerifyRequestsPerMinute { get; } = options.VerifyRequestsPerMinute;

    /// <summary>The number of concurrent evaluations one organization may hold (half the process limit, at least one).</summary>
    public int OrganizationShare => shareSize;

    public async Task<IDisposable> AcquireAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var share = shares.GetOrAdd(organizationId, _ => new SemaphoreSlim(shareSize, shareSize));
        if (!await share.WaitAsync(wait, cancellationToken).ConfigureAwait(false))
        {
            throw Busy();
        }

        try
        {
            var slot = await limiter.AcquireAsync(cancellationToken).ConfigureAwait(false);
            return new Lease(share, slot);
        }
        catch (AuthorityException ex) when (ex.ErrorCode == AuthorityErrorCodes.RateLimited)
        {
            share.Release();
            throw Busy();
        }
        catch
        {
            share.Release();
            throw;
        }
    }

    public static AuthorityException Busy() =>
        new(DocumentPinErrorCodes.PinServiceBusy, 503, true, "the PIN cannot be evaluated right now; try again shortly") { RetryAfterSeconds = 1 };

    private sealed class Lease(SemaphoreSlim share, IDisposable slot) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
            {
                slot.Dispose();
                share.Release();
            }
        }
    }
}

/// <summary>The verifier material of one protection (never the PIN): what a registration, a pending intent and a journal body carry.</summary>
public sealed record DocumentPinVerifierMaterial(Guid PinProtectionLineageId, byte[] PinSecretVerifier, byte[] PinHashSalt, int PinHashParametersVersion, int PinProtectionKeyVersion, string? PinProtectionKeyVersionReference);

/// <summary>The outcome of one PIN evaluation: matched, and (on a match under an older key version) the verifier re-computed under the current one.</summary>
public sealed record DocumentPinEvaluation(bool Matched, DocumentPinVerifierMaterial? Recomputed);

/// <summary>
/// BL-DOCSEC-01 DS-2a (§5.4 "Verifier"): <c>HMAC-SHA-256(K_pin[v], "EnterpriseForms/DocumentPinVerifier/v1" ‖ organization_id ‖
/// pin_protection_lineage_id ‖ Argon2id(pin, salt, params))</c>. The identifiers are 16-byte big-endian UUIDs. The message is built only here;
/// no endpoint accepts caller-chosen bytes (no signing oracle, §4P). Argon2id runs under the hashing gate; the derived bytes and the message are
/// zeroed after use. Provider failures are 503 <c>DOCUMENT_PIN_SERVICE_UNAVAILABLE</c>; nothing falls back.
/// </summary>
public sealed class DocumentPinCrypto(IIntegrityMacProvider macProvider, IDocumentPinSecretDerivation derivation, DocumentPinHashingGate gate)
{
    public static ReadOnlySpan<byte> Label => "EnterpriseForms/DocumentPinVerifier/v1"u8;

    /// <summary>The per-user verify-request limit per minute (C15's, reused).</summary>
    public int VerifyRequestsPerMinute => gate.VerifyRequestsPerMinute;

    /// <summary>A new verifier under the key's current version, with a fresh random salt.</summary>
    public async Task<DocumentPinVerifierMaterial> CreateAsync(Guid organizationId, Guid pinProtectionLineageId, string pin, IntegrityKeyRegistration key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        RequireUsable(key);
        var salt = RandomNumberGenerator.GetBytes(derivation.SaltLength);
        var parametersVersion = derivation.CurrentParametersVersion;
        var message = await MessageAsync(organizationId, pinProtectionLineageId, pin, salt, parametersVersion, cancellationToken).ConfigureAwait(false);
        try
        {
            return await SignCurrentAsync(organizationId, pinProtectionLineageId, key, message, salt, parametersVersion, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(message);
        }
    }

    /// <summary>
    /// Evaluates a PIN against stored material: the provider verifies under the stored key version (constant time). On a match under a version
    /// other than the current one, the verifier is re-computed under the current version (the only moment the Argon2id output exists, §5.9.4).
    /// </summary>
    public async Task<DocumentPinEvaluation> EvaluateAsync(Guid organizationId, DocumentPinVerifierMaterial stored, string pin, IntegrityKeyRegistration key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(key);
        RequireUsable(key);
        if (stored.PinProtectionKeyVersion < key.MinimumVerificationKeyVersion || stored.PinSecretVerifier.Length != 32)
        {
            throw Unavailable();
        }

        var message = await MessageAsync(organizationId, stored.PinProtectionLineageId, pin, stored.PinHashSalt, stored.PinHashParametersVersion, cancellationToken).ConfigureAwait(false);
        try
        {
            bool matched;
            try
            {
                var reference = new IntegrityKeyReference(organizationId, IntegrityKeyPurposes.DocumentPinVerifierV1, key.ProviderKeyName, stored.PinProtectionKeyVersion, stored.PinProtectionKeyVersionReference);
                matched = await macProvider.VerifyAsync(reference, message, stored.PinSecretVerifier, cancellationToken).ConfigureAwait(false);
            }
            catch (IntegrityProviderUnavailableException)
            {
                throw Unavailable();
            }
            catch (CryptographicException)
            {
                throw Unavailable();
            }

            if (!matched || stored.PinProtectionKeyVersion == key.CurrentSigningKeyVersion)
            {
                return new DocumentPinEvaluation(matched, null);
            }

            var recomputed = await SignCurrentAsync(organizationId, stored.PinProtectionLineageId, key, message, stored.PinHashSalt, stored.PinHashParametersVersion, cancellationToken).ConfigureAwait(false);
            return new DocumentPinEvaluation(true, recomputed);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(message);
        }
    }

    public static AuthorityException Unavailable() =>
        new(DocumentPinErrorCodes.PinServiceUnavailable, 503, true, "the PIN-protection key is unavailable; nothing was released") { RetryAfterSeconds = 5 };

    private void RequireUsable(IntegrityKeyRegistration key)
    {
        if (key.KeyUsagePaused || key.KeyProvenOn is null || !string.Equals(key.KeyPurposeName, IntegrityKeyPurposes.DocumentPinVerifierV1, StringComparison.Ordinal)
            || !string.Equals(key.ProviderName, macProvider.ProviderName, StringComparison.Ordinal))
        {
            throw Unavailable();
        }
    }

    private async Task<DocumentPinVerifierMaterial> SignCurrentAsync(Guid organizationId, Guid lineage, IntegrityKeyRegistration key, byte[] message, byte[] salt, int parametersVersion, CancellationToken cancellationToken)
    {
        IntegrityMacResult mac;
        try
        {
            mac = await macProvider.SignAsync(new IntegrityKeyReference(organizationId, IntegrityKeyPurposes.DocumentPinVerifierV1, key.ProviderKeyName, key.CurrentSigningKeyVersion, key.ProviderKeyVersionReference),
                message, cancellationToken).ConfigureAwait(false);
        }
        catch (IntegrityProviderUnavailableException)
        {
            throw Unavailable();
        }
        catch (CryptographicException)
        {
            throw Unavailable();
        }

        if (mac.KeyVersion != key.CurrentSigningKeyVersion || mac.Mac.Length != 32)
        {
            throw Unavailable();
        }

        return new DocumentPinVerifierMaterial(lineage, mac.Mac, [.. salt], parametersVersion, key.CurrentSigningKeyVersion, key.ProviderKeyVersionReference);
    }

    /// <summary>label ‖ organization ‖ lineage ‖ Argon2id(pin, salt, params), with Argon2id under the organization's hashing share.</summary>
    private async Task<byte[]> MessageAsync(Guid organizationId, Guid lineage, string pin, byte[] salt, int parametersVersion, CancellationToken cancellationToken)
    {
        var label = Label.Length;
        var message = new byte[label + 16 + 16 + derivation.OutputLength];
        Label.CopyTo(message);
        organizationId.TryWriteBytes(message.AsSpan(label, 16), bigEndian: true, out _);
        lineage.TryWriteBytes(message.AsSpan(label + 16, 16), bigEndian: true, out _);
        using (await gate.AcquireAsync(organizationId, cancellationToken).ConfigureAwait(false))
        {
            if (!derivation.TryDerive(pin, salt, parametersVersion, message.AsSpan(label + 32)))
            {
                CryptographicOperations.ZeroMemory(message);
                throw Unavailable();
            }
        }

        return message;
    }
}

/// <summary>Stored material of a registration (Active state only).</summary>
public static class DocumentPinMaterial
{
    public static DocumentPinVerifierMaterial? Of(DocumentSecurityRegistration registration) =>
        registration is { PinProtectionLineageId: { } lineage, PinSecretVerifier: { Length: 32 } verifier, PinHashSalt: { } salt, PinHashParametersVersion: { } parameters, PinProtectionKeyVersion: { } keyVersion }
            ? new DocumentPinVerifierMaterial(lineage, verifier, salt, parameters, keyVersion, registration.PinProtectionKeyVersionReference)
            : null;

    public static void Apply(DocumentSecurityRegistration registration, DocumentPinVerifierMaterial material)
    {
        registration.PinProtectionLineageId = material.PinProtectionLineageId;
        registration.PinSecretVerifier = material.PinSecretVerifier;
        registration.PinHashSalt = material.PinHashSalt;
        registration.PinHashParametersVersion = material.PinHashParametersVersion;
        registration.PinProtectionKeyVersion = material.PinProtectionKeyVersion;
        registration.PinProtectionKeyVersionReference = material.PinProtectionKeyVersionReference;
    }

    public static void Clear(DocumentSecurityRegistration registration)
    {
        registration.PinSecretVerifier = null;
        registration.PinHashSalt = null;
        registration.PinHashParametersVersion = null;
        registration.PinProtectionKeyVersion = null;
        registration.PinProtectionKeyVersionReference = null;
    }

    /// <summary>The journal form of the material (§5.8: verifier, salt, parameter and key versions; never the PIN).</summary>
    public static object Body(DocumentPinVerifierMaterial material) => new
    {
        pin_protection_lineage_id = material.PinProtectionLineageId,
        pin_secret_verifier = Convert.ToBase64String(material.PinSecretVerifier),
        pin_hash_salt = Convert.ToBase64String(material.PinHashSalt),
        pin_hash_parameters_version = material.PinHashParametersVersion,
        pin_protection_key_version = material.PinProtectionKeyVersion,
        pin_protection_key_version_reference = material.PinProtectionKeyVersionReference,
    };
}
