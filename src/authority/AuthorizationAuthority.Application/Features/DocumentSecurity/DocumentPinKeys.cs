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
    /// Returns the probe's MAC: the key check (AI review m-3) recorded with the catalogue entry.
    /// </summary>
    public static async Task<byte[]> ProveAsync(IIntegrityMacProvider macProvider, Guid organizationId, string providerKeyName, int version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(macProvider);
        try
        {
            var inspection = await macProvider.InspectKeyAsync(providerKeyName, cancellationToken).ConfigureAwait(false);
            if (!inspection.Exists || !inspection.Usable || inspection.LatestVersion < version)
            {
                throw new AuthorityException(AuthorityErrorCodes.OrganizationKeyNotProvisioned, 409, false, "the PIN-protection key is not provisioned and usable in the key provider");
            }

            var probe = Probe(organizationId, version);
            var target = new IntegrityKeyReference(organizationId, IntegrityKeyPurposes.DocumentPinVerifierV1, providerKeyName, version);
            var mac = await macProvider.SignAsync(target, probe, cancellationToken).ConfigureAwait(false);
            if (mac.KeyVersion != version || mac.Mac.Length != 32 || !await macProvider.VerifyAsync(target, probe, mac.Mac, cancellationToken).ConfigureAwait(false))
            {
                throw new AuthorityException(AuthorityErrorCodes.OrganizationKeyNotProvisioned, 409, false, "the Authority cannot sign and verify with the PIN-protection key");
            }

            return mac.Mac;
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

    /// <summary>The fixed, domain-separated key probe: label ‖ organization (16 bytes, big-endian) ‖ key version (int32, big-endian). Public data.</summary>
    public static byte[] Probe(Guid organizationId, int version)
    {
        var probe = new byte[ProbeDomain.Length + 16 + 4];
        ProbeDomain.CopyTo(probe, 0);
        organizationId.TryWriteBytes(probe.AsSpan(ProbeDomain.Length, 16), bigEndian: true, out _);
        BinaryPrimitives.WriteInt32BigEndian(probe.AsSpan(ProbeDomain.Length + 16), version);
        return probe;
    }

    /// <summary>Records the key check of a proven version on the catalogue entry (bootstrap, onboarding and the ceremony).</summary>
    public static void RecordKeyCheck(IntegrityKeyRegistration key, int version, byte[] mac)
    {
        ArgumentNullException.ThrowIfNull(key);
        key.KeyCheckMac = [.. mac];
        key.KeyCheckKeyVersion = version;
    }

    /// <summary>The non-secret journal body of a K_pin provisioning or proof (the G14 key inventory, deviation 7): never key material.</summary>
    public static object InventoryBody(IntegrityKeyRegistration key, string source, Guid correlationId) => new
    {
        organization_id = key.OrganizationId,
        key_purpose_name = key.KeyPurposeName,
        provider_name = key.ProviderName,
        provider_key_name = key.ProviderKeyName,
        current_signing_key_version = key.CurrentSigningKeyVersion,
        minimum_verification_key_version = key.MinimumVerificationKeyVersion,
        provider_key_version_reference = key.ProviderKeyVersionReference,
        key_check_key_version = key.KeyCheckKeyVersion,
        key_proven_on = key.KeyProvenOn,
        provisioning_source = source,
        correlation_id = correlationId,
    };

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

        var check = await ProveAsync(macProvider, organizationId, keyName, version, cancellationToken).ConfigureAwait(false);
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
            KeyCheckMac = check,
            KeyCheckKeyVersion = version,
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

    /// <summary>
    /// AI review m-12: the wait of a caller that holds the organization lock (PIN creation in an intent or an owner command, an idempotent
    /// replay): at most 100 ms, then 503 <c>DOCUMENT_PIN_SERVICE_BUSY</c>, so the lock is never held for the full queue wait.
    /// </summary>
    public TimeSpan LockedWait { get; } = TimeSpan.FromMilliseconds(Math.Clamp(options.HashingWaitMilliseconds, 1, 100));

    /// <summary>The C15 per-user verify-request limit (<see cref="RecordChallengeOptions.VerifyRequestsPerMinute"/>), reused for PIN verification.</summary>
    public int VerifyRequestsPerMinute { get; } = options.VerifyRequestsPerMinute;

    /// <summary>The number of concurrent evaluations one organization may hold (half the process limit, at least one).</summary>
    public int OrganizationShare => shareSize;

    public async Task<IDisposable> AcquireAsync(Guid organizationId, CancellationToken cancellationToken, bool holdingOrganizationLock = false)
    {
        var share = shares.GetOrAdd(organizationId, _ => new SemaphoreSlim(shareSize, shareSize));
        if (!await share.WaitAsync(holdingOrganizationLock ? LockedWait : wait, cancellationToken).ConfigureAwait(false))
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

/// <summary>
/// The outcome of one PIN evaluation: matched, and (on a match under an older key version) the verifier re-computed under the current one.
/// <see cref="RecomputeFailed"/>: matched, but the re-computation could not be signed (AI review m-5; the attempt is still a success).
/// <see cref="KeyCheckFailed"/>: the provider no longer reproduces the key check (AI review m-3: a lost or recreated K_pin); set whatever the PIN
/// was, with <see cref="Matched"/> false, so a correct and a wrong PIN get the same answer (re-review N1); never counted as a failed attempt.
/// </summary>
public sealed record DocumentPinEvaluation(bool Matched, DocumentPinVerifierMaterial? Recomputed, bool RecomputeFailed = false, bool KeyCheckFailed = false);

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

    /// <summary>
    /// A new verifier under the key's current version, with a fresh random salt. Always called under the organization lock (an intent or an
    /// owner command), so the hashing gate waits at most <see cref="DocumentPinHashingGate.LockedWait"/> (AI review m-12).
    /// </summary>
    public async Task<DocumentPinVerifierMaterial> CreateAsync(Guid organizationId, Guid pinProtectionLineageId, string pin, IntegrityKeyRegistration key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        RequireUsable(key);
        if (await KeyCheckFailsAsync(organizationId, key, cancellationToken).ConfigureAwait(false))
        {
            // AI review m-3: no verifier is ever created under a key that is not the proven one.
            throw Unavailable();
        }

        var salt = RandomNumberGenerator.GetBytes(derivation.SaltLength);
        var parametersVersion = derivation.CurrentParametersVersion;
        var message = await MessageAsync(organizationId, pinProtectionLineageId, pin, salt, parametersVersion, holdingOrganizationLock: true, cancellationToken).ConfigureAwait(false);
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
    /// other than the current one, the verifier is re-computed under the current version (the only moment the Argon2id output exists, §5.9.4);
    /// a re-computation that cannot be signed leaves the match standing (<see cref="DocumentPinEvaluation.RecomputeFailed"/>). The key check (AI
    /// review m-3) is re-verified for <b>every</b> PIN, matched or not, before the outcome is used (re-review N1): a failing check, or a provider
    /// failure while checking, answers a correct and a wrong PIN identically (never counted, never released), with the same provider calls. A
    /// verifier below the key's minimum version can never be evaluated: 409 <c>DOCUMENT_PIN_RESET_REQUIRED</c> (deviation 5; non-retryable).
    /// </summary>
    public async Task<DocumentPinEvaluation> EvaluateAsync(Guid organizationId, DocumentPinVerifierMaterial stored, string pin, IntegrityKeyRegistration key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(key);
        RequireUsable(key);
        RequireEvaluable(stored, key);
        var message = await MessageAsync(organizationId, stored.PinProtectionLineageId, pin, stored.PinHashSalt, stored.PinHashParametersVersion, holdingOrganizationLock: false, cancellationToken).ConfigureAwait(false);
        try
        {
            var matched = await VerifyStoredAsync(organizationId, stored, key, message, cancellationToken).ConfigureAwait(false);
            // Re-review N1: the key check runs whatever the comparison said. Checking only after a mismatch made the check an oracle: while it
            // failed (or the provider failed on it) and the stored verifier still verified, a wrong PIN was answered "unavailable" and released
            // uncounted, while the correct PIN unlocked. Its outcome now never depends on the PIN.
            if (await KeyCheckFailsAsync(organizationId, key, cancellationToken).ConfigureAwait(false))
            {
                return new DocumentPinEvaluation(false, null, KeyCheckFailed: true);
            }

            if (!matched)
            {
                return new DocumentPinEvaluation(false, null);
            }

            if (stored.PinProtectionKeyVersion == key.CurrentSigningKeyVersion)
            {
                return new DocumentPinEvaluation(true, null);
            }

            try
            {
                var recomputed = await SignCurrentAsync(organizationId, stored.PinProtectionLineageId, key, message, stored.PinHashSalt, stored.PinHashParametersVersion, cancellationToken).ConfigureAwait(false);
                return new DocumentPinEvaluation(true, recomputed);
            }
            catch (AuthorityException ex) when (ex.ErrorCode == DocumentPinErrorCodes.PinServiceUnavailable)
            {
                return new DocumentPinEvaluation(true, null, RecomputeFailed: true);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(message);
        }
    }

    /// <summary>
    /// Deviation 1 (idempotent replay of ProtectDocument / ChangeDocumentPin): whether a retried PIN matches the verifier the original command
    /// committed. Only a match; nothing is re-computed. Runs under the organization lock (short gate wait). Unavailable provider: 503.
    /// </summary>
    public async Task<bool> MatchesAsync(Guid organizationId, DocumentPinVerifierMaterial stored, string pin, IntegrityKeyRegistration key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(key);
        RequireUsable(key);
        RequireEvaluable(stored, key);
        var message = await MessageAsync(organizationId, stored.PinProtectionLineageId, pin, stored.PinHashSalt, stored.PinHashParametersVersion, holdingOrganizationLock: true, cancellationToken).ConfigureAwait(false);
        try
        {
            return await VerifyStoredAsync(organizationId, stored, key, message, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(message);
        }
    }

    /// <summary>Deviation 5: a verifier below the key's minimum version (or malformed) can never be evaluated; a record owner must set a new PIN.</summary>
    public static void RequireEvaluable(DocumentPinVerifierMaterial stored, IntegrityKeyRegistration key)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(key);
        if (stored.PinProtectionKeyVersion < key.MinimumVerificationKeyVersion || stored.PinSecretVerifier.Length != 32)
        {
            throw ResetRequired();
        }
    }

    public static AuthorityException ResetRequired() =>
        new(DocumentPinErrorCodes.PinResetRequired, 409, false, "the document's PIN can no longer be verified; a record owner must set a new PIN");

    private async Task<bool> VerifyStoredAsync(Guid organizationId, DocumentPinVerifierMaterial stored, IntegrityKeyRegistration key, byte[] message, CancellationToken cancellationToken)
    {
        try
        {
            var reference = new IntegrityKeyReference(organizationId, IntegrityKeyPurposes.DocumentPinVerifierV1, key.ProviderKeyName, stored.PinProtectionKeyVersion, stored.PinProtectionKeyVersionReference);
            return await macProvider.VerifyAsync(reference, message, stored.PinSecretVerifier, cancellationToken).ConfigureAwait(false);
        }
        catch (IntegrityProviderUnavailableException)
        {
            throw Unavailable();
        }
        catch (CryptographicException)
        {
            throw Unavailable();
        }
    }

    /// <summary>
    /// AI review m-3: true when the provider no longer reproduces the key check recorded at proof time (the key was lost or recreated, or the
    /// provider points elsewhere). False when the check holds, or when there is no usable check (none recorded, or its version is below the
    /// minimum): the mismatch is then an ordinary failure. Provider unavailability is 503 (the reservation is released, never counted).
    /// </summary>
    private async Task<bool> KeyCheckFailsAsync(Guid organizationId, IntegrityKeyRegistration key, CancellationToken cancellationToken)
    {
        if (key.KeyCheckMac is not { Length: 32 } check || key.KeyCheckKeyVersion is not { } version || version < key.MinimumVerificationKeyVersion)
        {
            return false;
        }

        try
        {
            var reference = new IntegrityKeyReference(organizationId, IntegrityKeyPurposes.DocumentPinVerifierV1, key.ProviderKeyName, version);
            return !await macProvider.VerifyAsync(reference, DocumentPinKeys.Probe(organizationId, version), check, cancellationToken).ConfigureAwait(false);
        }
        catch (IntegrityProviderUnavailableException)
        {
            throw Unavailable();
        }
        catch (CryptographicException)
        {
            // The provider refuses the recorded version (Vault: a deleted or trimmed version; HSM: an unknown version): the key is not the proven one.
            return true;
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
    private async Task<byte[]> MessageAsync(Guid organizationId, Guid lineage, string pin, byte[] salt, int parametersVersion, bool holdingOrganizationLock, CancellationToken cancellationToken)
    {
        var label = Label.Length;
        var message = new byte[label + 16 + 16 + derivation.OutputLength];
        Label.CopyTo(message);
        organizationId.TryWriteBytes(message.AsSpan(label, 16), bigEndian: true, out _);
        lineage.TryWriteBytes(message.AsSpan(label + 16, 16), bigEndian: true, out _);
        using (await gate.AcquireAsync(organizationId, cancellationToken, holdingOrganizationLock).ConfigureAwait(false))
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
