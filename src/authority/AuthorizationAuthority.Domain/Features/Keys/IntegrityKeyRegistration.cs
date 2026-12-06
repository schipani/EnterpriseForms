namespace AuthorizationAuthority.Domain.Features.Keys;

/// <summary>Authority-only key catalog entry: provider-native key name and the approved signing version. Never key material.</summary>
public sealed class IntegrityKeyRegistration
{
    public Guid IntegrityKeyRegistrationId { get; set; }

    public Guid OrganizationId { get; set; }

    public string KeyPurposeName { get; set; } = IntegrityKeyPurposes.RowIntegrityV1;

    public string ProviderName { get; set; } = string.Empty;

    public string ProviderKeyName { get; set; } = string.Empty;

    public int CurrentSigningKeyVersion { get; set; }

    public int MinimumVerificationKeyVersion { get; set; } = 1;

    public bool KeyUsagePaused { get; set; }

    public DateTimeOffset KeyRegisteredOn { get; set; }

    public DateTimeOffset KeyModifiedOn { get; set; }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (§5.9.4): the provider's own reference of <see cref="CurrentSigningKeyVersion"/> (opaque; Managed HSM and AWS do not
    /// number versions). Null for the local and Vault Transit providers, whose versions are the ordinal. Kept beside the Authority's ordinal.
    /// </summary>
    public string? ProviderKeyVersionReference { get; set; }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (§5.9.1): when the provisioning ceremony last proved the key (inspect + sign/verify probe). Protected documents are
    /// effectively available in the organization only while its <see cref="IntegrityKeyPurposes.DocumentPinVerifierV1"/> key is proven.
    /// </summary>
    public DateTimeOffset? KeyProvenOn { get; set; }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a AI review m-3: the MAC of the fixed, domain-separated key probe under <see cref="KeyCheckKeyVersion"/>, recorded when
    /// the key was proven. A PIN mismatch is counted only after the provider still reproduces it (a lost or recreated key is not a failure).
    /// </summary>
    public byte[]? KeyCheckMac { get; set; }

    /// <summary>The key version <see cref="KeyCheckMac"/> was computed under.</summary>
    public int? KeyCheckKeyVersion { get; set; }
}

public static class IntegrityKeyPurposes
{
    public const string RowIntegrityV1 = "row-integrity-v1";

    /// <summary>BL-DOCSEC-01 DS-2a (§5.9): the PIN-protection key K_pin. Used only by the Authority's internal PIN service; never a signing endpoint.</summary>
    public const string DocumentPinVerifierV1 = "document-pin-verifier-v1";

    public static bool IsAllowed(string purpose) => purpose is RowIntegrityV1 or DocumentPinVerifierV1;
}
