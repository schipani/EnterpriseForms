using System.Text;

namespace AuthorizationAuthority.Application.Features.RecordChallenges;

/// <summary>
/// Phase C15: the passphrase rules (C15 accepts passphrases only, no numeric PIN). NFC normalization first, so the same passphrase
/// typed on different platforms hashes identically; then 12..256 Unicode scalar values, not only white space. A violation never echoes
/// the passphrase or its length.
/// </summary>
public static class RecordChallengeSecretRules
{
    public const int MinimumLength = 12;
    public const int MaximumLength = 256;

    /// <summary>Verify bound: anything longer is refused before throttling or hashing (it can never match a valid passphrase).</summary>
    public const int MaximumPresentedLength = 1024;

    /// <summary>The NFC form of a passphrase that satisfies the rules, or null.</summary>
    public static string? NormalizeValid(string? secret)
    {
        if (string.IsNullOrEmpty(secret) || secret.Length > MaximumPresentedLength || !CanNormalize(secret))
        {
            return null;
        }

        var normalized = secret.Normalize(NormalizationForm.FormC);
        var length = normalized.EnumerateRunes().Count();
        return length is < MinimumLength or > MaximumLength || string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }

    /// <summary>The NFC form of a presented passphrase for verification (no length rule), or null when it cannot be valid.</summary>
    public static string? NormalizePresented(string? secret) =>
        string.IsNullOrEmpty(secret) || secret.Length > MaximumPresentedLength || !CanNormalize(secret) ? null : secret.Normalize(NormalizationForm.FormC);

    private static bool CanNormalize(string secret)
    {
        try
        {
            _ = secret.IsNormalized(NormalizationForm.FormC);
            return true;
        }
        catch (ArgumentException)
        {
            // Ill-formed UTF-16 (a lone surrogate) cannot be normalized and can never be a valid passphrase.
            return false;
        }
    }
}
