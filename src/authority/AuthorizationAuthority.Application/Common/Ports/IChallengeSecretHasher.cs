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
