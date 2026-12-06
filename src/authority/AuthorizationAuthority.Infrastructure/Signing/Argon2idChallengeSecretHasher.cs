using System.Security.Cryptography;
using System.Text;
using AuthorizationAuthority.Application.Common.Ports;
using Konscious.Security.Cryptography;

namespace AuthorizationAuthority.Infrastructure.Signing;

/// <summary>
/// Phase C15 (SEC-16): Argon2id hashing of record access challenge passphrases with versioned parameters. Version 1: 64 MiB, 3 iterations,
/// parallelism 1, 32-byte output, 16-byte random salt per hash. Comparison is constant time; the UTF-8 bytes of the passphrase are
/// cleared after use. A server pepper is deferred (needs PRD-3 key custody).
/// </summary>
public sealed class Argon2idChallengeSecretHasher : IChallengeSecretHasher, IDocumentPinSecretDerivation
{
    public const int SaltLength = 16;
    public const int HashLength = 32;

    /// <summary>The parameter sets by version; a new set is added, never changed, so stored hashes stay verifiable.</summary>
    private static readonly Dictionary<int, (int MemoryKibibytes, int Iterations, int Parallelism)> ParameterSets = new()
    {
        [1] = (65536, 3, 1),
    };

    public int CurrentParametersVersion => 1;

    int IDocumentPinSecretDerivation.SaltLength => SaltLength;

    int IDocumentPinSecretDerivation.OutputLength => HashLength;

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (§5.9.1): the one added method — the raw Argon2id output for the document PIN verifier, written into the caller's
    /// buffer (the library's own array is cleared before returning). Same implementation and parameter sets as <see cref="Hash"/>.
    /// </summary>
    public bool TryDerive(string pin, ReadOnlySpan<byte> salt, int parametersVersion, Span<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(pin);
        if (salt.Length != SaltLength || destination.Length != HashLength || !ParameterSets.ContainsKey(parametersVersion))
        {
            return false;
        }

        var computed = Compute(pin, salt.ToArray(), parametersVersion);
        try
        {
            computed.CopyTo(destination);
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(computed);
        }
    }

    public ChallengeSecretHash Hash(string normalizedSecret)
    {
        ArgumentNullException.ThrowIfNull(normalizedSecret);
        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        return new ChallengeSecretHash(Compute(normalizedSecret, salt, CurrentParametersVersion), salt, CurrentParametersVersion);
    }

    public bool Verify(string normalizedSecret, byte[] secretHash, byte[] hashSalt, int parametersVersion)
    {
        ArgumentNullException.ThrowIfNull(normalizedSecret);
        if (secretHash is not { Length: HashLength } || hashSalt is not { Length: SaltLength } || !ParameterSets.ContainsKey(parametersVersion))
        {
            return false;
        }

        var computed = Compute(normalizedSecret, hashSalt, parametersVersion);
        try
        {
            return CryptographicOperations.FixedTimeEquals(computed, secretHash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(computed);
        }
    }

    private static byte[] Compute(string normalizedSecret, byte[] salt, int parametersVersion)
    {
        var (memory, iterations, parallelism) = ParameterSets[parametersVersion];
        var password = Encoding.UTF8.GetBytes(normalizedSecret);
        try
        {
            using var argon = new Argon2id(password)
            {
                Salt = salt,
                MemorySize = memory,
                Iterations = iterations,
                DegreeOfParallelism = parallelism,
            };
            return argon.GetBytes(HashLength);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(password);
        }
    }
}
