namespace AuthorizationAuthority.Application.Common.Ports;

/// <summary>The stored form of a challenge passphrase: the password-hash output, its random salt and the parameter version used.</summary>
public sealed record ChallengeSecretHash(byte[] SecretHash, byte[] HashSalt, int ParametersVersion);

/// <summary>
/// Phase C15 (SEC-16): password hashing of record access challenge passphrases (Argon2id in production). The input is the already
/// normalized passphrase; implementations never log, store or return it, compare in constant time, and verify with the recorded
/// parameter version so a later parameter change never invalidates an existing challenge.
/// </summary>
public interface IChallengeSecretHasher
{
    int CurrentParametersVersion { get; }

    ChallengeSecretHash Hash(string normalizedSecret);

    /// <summary>False for a wrong passphrase, an unknown parameter version or a malformed stored hash (never throws on a mismatch).</summary>
    bool Verify(string normalizedSecret, byte[] secretHash, byte[] hashSalt, int parametersVersion);
}

/// <summary>
/// BL-DOCSEC-01 DS-2a (§5.4, §5.9.1): the raw Argon2id derivation the document PIN verifier needs. Implemented by the same C15 hasher
/// (<c>Argon2idChallengeSecretHasher</c>, same parameter sets): <see cref="IChallengeSecretHasher"/> deliberately never returns the raw output.
/// The output is written into a caller-owned buffer, which the caller clears after use; no copy is kept.
/// </summary>
public interface IDocumentPinSecretDerivation
{
    int CurrentParametersVersion { get; }

    /// <summary>The salt length in bytes (16).</summary>
    int SaltLength { get; }

    /// <summary>The output length in bytes (32).</summary>
    int OutputLength { get; }

    /// <summary>
    /// Derives Argon2id(<paramref name="pin"/>, <paramref name="salt"/>, parameter set <paramref name="parametersVersion"/>) into
    /// <paramref name="destination"/> (exactly <see cref="OutputLength"/> bytes). False for an unknown parameter version or a malformed salt
    /// (nothing is written). The PIN's UTF-8 bytes are cleared after use.
    /// </summary>
    bool TryDerive(string pin, ReadOnlySpan<byte> salt, int parametersVersion, Span<byte> destination);
}
