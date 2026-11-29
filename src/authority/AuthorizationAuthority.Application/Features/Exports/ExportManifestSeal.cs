using System.Security.Cryptography;
using AuthorizationAuthority.Application.Common.Ports;
using EnterpriseForms.Integrity.Exports;
using EnterpriseForms.Integrity.Search;

namespace AuthorizationAuthority.Application.Features.Exports;

/// <summary>The approved providers of the export manifest seal (C12-DR2-5). Only the first two are ever operational, and only in Development/Testing.</summary>
public enum ExportManifestSealProviderKind
{
    Unconfigured = 0,

    /// <summary>In-process synthetic P-256 key from configuration. Development/Testing only.</summary>
    LocalDevelopment = 1,

    /// <summary>Vault Transit non-exportable ecdsa-p256 key in the Docker stacks. Development/Testing only.</summary>
    VaultTransit = 2,

    /// <summary>Azure Managed HSM. Not validated for this purpose (PRD-3): always composed as Unavailable.</summary>
    AzureManagedHsm = 3,
}

/// <summary>A pinned export seal verification key with its validity window (applied to the statement's <c>publishedOn</c>).</summary>
public sealed class PinnedExportSealKey
{
    public string KeyName { get; set; } = string.Empty;

    public int KeyVersion { get; set; }

    /// <summary>DER SubjectPublicKeyInfo, base64. From deployment configuration only, never from AuthorityDb or BusinessDb.</summary>
    public string SubjectPublicKeyInfoBase64 { get; set; } = string.Empty;

    public DateTimeOffset? NotBefore { get; set; }

    /// <summary>On compromise, set to the compromise instant: statements published after it stop verifying (§3.8.1 "Rotation and compromise").</summary>
    public DateTimeOffset? NotAfter { get; set; }
}

/// <summary>
/// Configuration section <c>Exports:ManifestSeal</c> (C12-DR2-4). Deliberately a distinct type from the search seal options, and with
/// <b>no default key name or version</b>: an export key is never selected implicitly, and startup refuses a key name equal to the
/// search seal's or a pin whose public key is a search pin.
/// </summary>
public sealed class ExportManifestSealOptions
{
    public const string SectionName = "Exports:ManifestSeal";

    public ExportManifestSealProviderKind Provider { get; set; } = ExportManifestSealProviderKind.Unconfigured;

    public string? SigningKeyName { get; set; }

    public int SigningKeyVersion { get; set; }

    public List<PinnedExportSealKey> PinnedKeys { get; set; } = [];

    /// <summary>LocalDevelopment only: the PKCS#8 private key (base64) of the synthetic test key. Never set outside Development/Testing.</summary>
    public string? LocalPrivateKeyPkcs8Base64 { get; set; }
}

/// <summary>Thrown when the export seal cannot sign or a pin check fails; publication fails closed (503 EXPORT_MANIFEST_SEAL_UNAVAILABLE).</summary>
public sealed class ExportManifestSealUnavailableException(string reason, Exception? inner = null) : Exception(reason, inner);

/// <summary>
/// The export manifest signer (C12-DR2-4): wraps one instance of an approved seal provider class constructed for this purpose only from
/// <see cref="ExportManifestSealOptions"/>. It is never registered as, or resolvable as, the search seal signer, and the search seal's
/// registrations never resolve it. <see cref="Unavailable"/> fails every call closed.
/// </summary>
public sealed class ExportManifestSigner
{
    private readonly ISearchSealSigner? provider;

    public ExportManifestSigner(ISearchSealSigner provider)
    {
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
        UnavailableReason = null;
    }

    private ExportManifestSigner(string reason, string? keyName, int keyVersion)
    {
        UnavailableReason = reason;
        unavailableKeyName = keyName ?? string.Empty;
        unavailableKeyVersion = keyVersion;
    }

    private readonly string unavailableKeyName = string.Empty;
    private readonly int unavailableKeyVersion;

    public static ExportManifestSigner Unavailable(string reason, ExportManifestSealOptions? options = null) => new(reason, options?.SigningKeyName, options?.SigningKeyVersion ?? 0);

    /// <summary>Null when a provider is composed; otherwise why exports cannot be published here.</summary>
    public string? UnavailableReason { get; }

    public string ProviderName => provider?.ProviderName ?? "Unavailable";

    public string SigningKeyName => provider?.SigningKeyName ?? unavailableKeyName;

    public int SigningKeyVersion => provider?.SigningKeyVersion ?? unavailableKeyVersion;

    public async Task<(byte[] Signature, string KeyName, int KeyVersion)> SignAsync(ReadOnlyMemory<byte> statement, CancellationToken cancellationToken)
    {
        if (provider is null)
        {
            throw new ExportManifestSealUnavailableException(UnavailableReason ?? "EXPORT_SEAL_UNCONFIGURED");
        }

        try
        {
            var signature = await provider.SignAsync(statement, cancellationToken).ConfigureAwait(false);
            return (signature.Signature, signature.KeyName, signature.KeyVersion);
        }
        catch (SearchSealUnavailableException ex)
        {
            throw new ExportManifestSealUnavailableException("EXPORT_SEAL_PROVIDER_UNAVAILABLE", ex);
        }
    }

    public async Task<byte[]> GetPublicKeyAsync(CancellationToken cancellationToken)
    {
        if (provider is null)
        {
            throw new ExportManifestSealUnavailableException(UnavailableReason ?? "EXPORT_SEAL_UNCONFIGURED");
        }

        try
        {
            return await provider.GetPublicKeyAsync(provider.SigningKeyName, provider.SigningKeyVersion, cancellationToken).ConfigureAwait(false);
        }
        catch (SearchSealUnavailableException ex)
        {
            throw new ExportManifestSealUnavailableException("EXPORT_SEAL_PROVIDER_UNAVAILABLE", ex);
        }
    }
}

public enum ExportSealVerificationOutcome
{
    Valid = 1,
    Invalid = 2,

    /// <summary>No pin for the stated name and version.</summary>
    UnknownKey = 3,

    /// <summary>The pin exists but <c>publishedOn</c> lies outside its validity window.</summary>
    OutsideValidityWindow = 4,
}

/// <summary>
/// ES256 verification of export statements with the public keys pinned in <c>Exports:ManifestSeal:PinnedKeys</c> only (no AuthorityDb,
/// no provider). A pin verifies only statements whose <c>publishedOn</c> lies inside its window, so history keeps verifying after a
/// rotation and nothing published after a compromise does. It holds no search pin and cannot verify search entry seals.
/// </summary>
public sealed class ExportManifestVerifier : IDisposable
{
    private readonly Dictionary<(string KeyName, int KeyVersion), (ECDsa Key, byte[] Spki, PinnedExportSealKey Pin)> keys = [];

    public ExportManifestVerifier(ExportManifestSealOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        foreach (var pin in options.PinnedKeys)
        {
            if (string.IsNullOrWhiteSpace(pin.KeyName) || pin.KeyVersion < 1)
            {
                throw new InvalidOperationException("Exports:ManifestSeal:PinnedKeys entries need a key name and a version >= 1.");
            }

            if (pin.NotBefore is { } from && pin.NotAfter is { } to && to <= from)
            {
                throw new InvalidOperationException($"Pinned export seal key {pin.KeyName} v{pin.KeyVersion}: NotAfter must be later than NotBefore.");
            }

            byte[] spki;
            try
            {
                spki = Convert.FromBase64String(pin.SubjectPublicKeyInfoBase64);
            }
            catch (FormatException ex)
            {
                throw new InvalidOperationException($"Pinned export seal key {pin.KeyName} v{pin.KeyVersion} is not base64.", ex);
            }

            var key = SearchSealSignatureV1.ImportPinnedPublicKey(spki);
            if (!keys.TryAdd((pin.KeyName, pin.KeyVersion), (key, key.ExportSubjectPublicKeyInfo(), pin)))
            {
                key.Dispose();
                throw new InvalidOperationException($"Pinned export seal key {pin.KeyName} v{pin.KeyVersion} is listed twice.");
            }
        }
    }

    public IReadOnlyList<(string KeyName, int KeyVersion, byte[] SubjectPublicKeyInfo, DateTimeOffset? NotBefore, DateTimeOffset? NotAfter)> Pins =>
        keys.OrderBy(k => k.Key.KeyName, StringComparer.Ordinal).ThenBy(k => k.Key.KeyVersion)
            .Select(k => (k.Key.KeyName, k.Key.KeyVersion, (byte[])k.Value.Spki.Clone(), k.Value.Pin.NotBefore, k.Value.Pin.NotAfter)).ToList();

    public bool TryGetPinnedPublicKey(string keyName, int keyVersion, out byte[] subjectPublicKeyInfo)
    {
        if (keys.TryGetValue((keyName, keyVersion), out var entry))
        {
            subjectPublicKeyInfo = (byte[])entry.Spki.Clone();
            return true;
        }

        subjectPublicKeyInfo = [];
        return false;
    }

    /// <summary>True when the pin of (name, version) is valid at <paramref name="instant"/>.</summary>
    public bool PinValidAt(string keyName, int keyVersion, DateTimeOffset instant) =>
        keys.TryGetValue((keyName, keyVersion), out var entry) && InWindow(entry.Pin, instant);

    /// <summary>
    /// Verifies the signature over the canonical statement bytes with the pin named by the statement itself, inside its window, and that
    /// the statement is a canonical <see cref="ExportManifestSealV1.Domain"/> statement. Never Valid for any other domain or bytes.
    /// </summary>
    public ExportSealVerificationOutcome Verify(ReadOnlySpan<byte> statementBytes, ReadOnlySpan<byte> signature)
    {
        ExportManifestStatementV1 statement;
        try
        {
            statement = ExportManifestSealV1.Parse(statementBytes);
        }
        catch (EnterpriseForms.Integrity.IntegrityFormatException)
        {
            return ExportSealVerificationOutcome.Invalid;
        }

        if (!keys.TryGetValue((statement.SigningKeyName, statement.SigningKeyVersion), out var entry))
        {
            return ExportSealVerificationOutcome.UnknownKey;
        }

        if (!InWindow(entry.Pin, statement.PublishedOn))
        {
            return ExportSealVerificationOutcome.OutsideValidityWindow;
        }

        return SearchSealSignatureV1.Verify(entry.Key, statementBytes, signature) ? ExportSealVerificationOutcome.Valid : ExportSealVerificationOutcome.Invalid;
    }

    public void Dispose()
    {
        foreach (var (key, _, _) in keys.Values)
        {
            key.Dispose();
        }

        keys.Clear();
    }

    private static bool InWindow(PinnedExportSealKey pin, DateTimeOffset instant) => (pin.NotBefore is not { } from || instant >= from) && (pin.NotAfter is not { } to || instant < to);
}

/// <summary>
/// The only path to <see cref="ExportManifestSigner"/>: before the first signature it requires the provider's public key to equal the pin
/// of the signing version, and after every signature it verifies the signature with that pin (a provider that signs with another key is
/// detected at once). Every failure is <see cref="ExportManifestSealUnavailableException"/>.
/// </summary>
public sealed class ExportManifestSigningGate(ExportManifestSigner signer, ExportManifestVerifier verifier) : IDisposable
{
    private readonly SemaphoreSlim pinCheck = new(1, 1);
    private volatile bool pinVerified;

    public string KeyName => signer.SigningKeyName;

    public int KeyVersion => signer.SigningKeyVersion;

    public string ProviderName => signer.ProviderName;

    public bool Operational => signer.UnavailableReason is null;

    /// <summary>Signs the canonical statement, which must already name this gate's key name and version.</summary>
    public async Task<byte[]> SignAsync(byte[] statementBytes, ExportManifestStatementV1 statement, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(statementBytes);
        ArgumentNullException.ThrowIfNull(statement);
        if (!string.Equals(statement.SigningKeyName, KeyName, StringComparison.Ordinal) || statement.SigningKeyVersion != KeyVersion)
        {
            throw new ExportManifestSealUnavailableException("EXPORT_SEAL_KEY_MISMATCH");
        }

        // C12 review finding 11: the bytes signed are exactly the canonical serialization of the statement that was checked (the parsed
        // bytes re-serialize to themselves and equal the serialization of the supplied statement); anything else is never signed.
        if (!StatementBinds(statementBytes, statement))
        {
            throw new ExportManifestSealUnavailableException("EXPORT_SEAL_STATEMENT_NOT_BOUND");
        }

        if (!verifier.PinValidAt(KeyName, KeyVersion, statement.PublishedOn))
        {
            throw new ExportManifestSealUnavailableException("EXPORT_SEAL_KEY_NOT_PINNED_FOR_INSTANT");
        }

        await EnsurePinnedAsync(cancellationToken).ConfigureAwait(false);
        var (signature, keyName, keyVersion) = await signer.SignAsync(statementBytes, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(keyName, KeyName, StringComparison.Ordinal) || keyVersion != KeyVersion || verifier.Verify(statementBytes, signature) != ExportSealVerificationOutcome.Valid)
        {
            throw new ExportManifestSealUnavailableException("EXPORT_SEAL_SIGNATURE_NOT_VERIFIABLE_WITH_PIN");
        }

        return signature;
    }

    internal static bool StatementBinds(byte[] statementBytes, ExportManifestStatementV1 statement)
    {
        byte[] canonical;
        byte[] reserialized;
        try
        {
            canonical = ExportManifestSealV1.Serialize(statement);
            reserialized = ExportManifestSealV1.Serialize(ExportManifestSealV1.Parse(statementBytes));
        }
        catch (EnterpriseForms.Integrity.IntegrityFormatException)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(reserialized, statementBytes) && CryptographicOperations.FixedTimeEquals(canonical, statementBytes);
    }

    public async Task EnsurePinnedAsync(CancellationToken cancellationToken)
    {
        if (pinVerified)
        {
            return;
        }

        await pinCheck.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (pinVerified)
            {
                return;
            }

            if (!verifier.TryGetPinnedPublicKey(signer.SigningKeyName, signer.SigningKeyVersion, out var pinned))
            {
                throw new ExportManifestSealUnavailableException("EXPORT_SEAL_KEY_NOT_PINNED");
            }

            var provided = await signer.GetPublicKeyAsync(cancellationToken).ConfigureAwait(false);
            if (!CryptographicOperations.FixedTimeEquals(provided, pinned))
            {
                throw new ExportManifestSealUnavailableException("EXPORT_SEAL_KEY_PIN_MISMATCH");
            }

            pinVerified = true;
        }
        finally
        {
            pinCheck.Release();
        }
    }

    public void Dispose() => pinCheck.Dispose();
}

/// <summary>Startup policy of the export seal (C12-DR2-4/5). Pure functions so the host and the tests apply exactly the same rules.</summary>
public static class ExportManifestSealPolicy
{
    /// <summary>
    /// Refuses (throws) an export configuration that could share a key with the search seal: the same signing key name, or any export pin
    /// whose SubjectPublicKeyInfo equals a search pin, or a signing version that is not pinned while a provider is selected.
    /// </summary>
    public static void RequireSeparation(ExportManifestSealOptions export, string searchSigningKeyName, IEnumerable<string> searchPinSubjectPublicKeyInfosBase64)
    {
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(searchPinSubjectPublicKeyInfosBase64);
        if (export.SigningKeyName is { Length: > 0 } name && string.Equals(name, searchSigningKeyName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Exports:ManifestSeal:SigningKeyName equals the search seal key name; the export manifest seal needs its own key. Refusing to start.");
        }

        var searchPins = searchPinSubjectPublicKeyInfosBase64.Select(Normalize).Where(p => p is not null).Select(p => Convert.ToHexStringLower(p!)).ToHashSet(StringComparer.Ordinal);
        foreach (var pin in export.PinnedKeys)
        {
            if (string.Equals(pin.KeyName, searchSigningKeyName, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("An Exports:ManifestSeal pin is named like the search seal key. Refusing to start.");
            }

            if (Normalize(pin.SubjectPublicKeyInfoBase64) is { } spki && searchPins.Contains(Convert.ToHexStringLower(spki)))
            {
                throw new InvalidOperationException($"Exports:ManifestSeal pin {pin.KeyName} v{pin.KeyVersion} is a search seal public key. Refusing to start.");
            }
        }

        if (export.Provider is ExportManifestSealProviderKind.LocalDevelopment or ExportManifestSealProviderKind.VaultTransit)
        {
            if (string.IsNullOrWhiteSpace(export.SigningKeyName) || export.SigningKeyVersion < 1)
            {
                throw new InvalidOperationException("Exports:ManifestSeal:SigningKeyName and SigningKeyVersion (>= 1) are required for an export seal provider; there is no default. Refusing to start.");
            }

            if (!export.PinnedKeys.Any(p => p.KeyName == export.SigningKeyName && p.KeyVersion == export.SigningKeyVersion))
            {
                throw new InvalidOperationException("Exports:ManifestSeal:PinnedKeys must include the signing key version. Refusing to start.");
            }
        }
    }

    /// <summary>
    /// The provider that is actually composed: LocalDevelopment or VaultTransit in Development/Testing; Unavailable everywhere else and for
    /// every other configured value (Managed HSM included), until PRD-3 validates a production signer for this purpose.
    /// </summary>
    public static ExportManifestSealProviderKind Effective(ExportManifestSealProviderKind configured, bool developmentOrTesting) =>
        developmentOrTesting && configured is (ExportManifestSealProviderKind.LocalDevelopment or ExportManifestSealProviderKind.VaultTransit)
            ? configured
            : ExportManifestSealProviderKind.Unconfigured;

    private static byte[]? Normalize(string base64)
    {
        try
        {
            using var key = SearchSealSignatureV1.ImportPinnedPublicKey(Convert.FromBase64String(base64));
            return key.ExportSubjectPublicKeyInfo();
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return null;
        }
    }
}
