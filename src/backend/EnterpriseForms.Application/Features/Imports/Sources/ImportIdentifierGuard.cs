using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace EnterpriseForms.Application.Features.Imports.Sources;

/// <summary>
/// Phase C13 WP2 (WP-0 §3.11 "Identifier spoofing", finding m6): field keys, option keys and team names match exactly after NFC. A candidate
/// that is not an exact match but whose Unicode TR39 skeleton equals a target's skeleton is refused with
/// <see cref="ImportSourceErrorCodes.IdentifierSpoofed"/> (never silently mapped, never treated as merely unknown).
/// <para>The skeleton uses Unicode's <c>confusables.txt</c> version 16.0.0, vendored byte-exact as an embedded resource
/// (<c>Features/Imports/Sources/Data/confusables-16.0.0.txt</c>) and pinned by <see cref="ConfusablesSha256"/>. The pin is verified on first
/// load; a mismatch fails closed (every later call throws the same <see cref="InvalidOperationException"/>).</para>
/// </summary>
public static class ImportIdentifierGuard
{
    /// <summary>SHA-256 (lower-case hex) of <c>https://www.unicode.org/Public/security/16.0.0/confusables.txt</c> as vendored.</summary>
    public const string ConfusablesSha256 = "95bd0aad6dced5ebc63436f459c06ab21a8d107cd842fb57f5c3a1e91bca8611";

    internal const string ConfusablesResourceName = "EnterpriseForms.Application.Imports.confusables-16.0.0.txt";

    private static readonly Lazy<IReadOnlyDictionary<int, string>> Prototypes = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The TR39 skeleton: NFD, each code point replaced by its confusable prototype, NFD again.</summary>
    public static string Skeleton(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var map = Prototypes.Value;
        var builder = new StringBuilder(value.Length);
        foreach (var rune in value.Normalize(NormalizationForm.FormD).EnumerateRunes())
        {
            if (map.TryGetValue(rune.Value, out var prototype))
            {
                builder.Append(prototype);
            }
            else
            {
                builder.Append(rune.ToString());
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormD);
    }

    /// <summary>
    /// The target that <paramref name="candidate"/> names exactly after NFC, or null when it names none; throws
    /// <see cref="ImportSourceException"/> (<see cref="ImportSourceErrorCodes.IdentifierSpoofed"/>) when it is confusable with a target.
    /// The exception never carries the candidate or the target.
    /// </summary>
    public static string? Resolve(string candidate, IEnumerable<string> targets)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(targets);
        var normalized = Normalize(candidate);
        var list = targets.ToList();
        foreach (var target in list)
        {
            if (string.Equals(Normalize(target), normalized, StringComparison.Ordinal))
            {
                return target;
            }
        }

        var skeleton = Skeleton(normalized);
        if (list.Any(target => string.Equals(Skeleton(target), skeleton, StringComparison.Ordinal)))
        {
            throw new ImportSourceException(ImportSourceErrorCodes.IdentifierSpoofed, "an identifier is confusable with, but not equal to, an identifier of the target");
        }

        return null;
    }

    /// <summary>Throws when <paramref name="data"/> is not the pinned file (fail closed).</summary>
    internal static void VerifyPin(ReadOnlySpan<byte> data)
    {
        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(data)), ConfusablesSha256, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("the vendored confusables.txt does not match its SHA-256 pin; identifier spoofing checks are unavailable");
        }
    }

    /// <summary>Parses <c>source ; target ; type # comment</c> lines (hexadecimal code points; the target is a space-separated sequence).</summary>
    internal static Dictionary<int, string> Parse(ReadOnlySpan<byte> data)
    {
        var map = new Dictionary<int, string>();
        var text = Encoding.UTF8.GetString(data);
        if (text.Length > 0 && text[0] == '﻿')
        {
            text = text[1..];
        }

        foreach (var raw in text.Split('\n'))
        {
            var hash = raw.IndexOf('#', StringComparison.Ordinal);
            var line = (hash >= 0 ? raw[..hash] : raw).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var fields = line.Split(';');
            if (fields.Length < 3)
            {
                throw new InvalidOperationException("the vendored confusables.txt has a malformed line");
            }

            var source = int.Parse(fields[0].Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            var target = new StringBuilder();
            foreach (var point in fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                target.Append(char.ConvertFromUtf32(int.Parse(point, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)));
            }

            if (!map.TryAdd(source, target.ToString()))
            {
                throw new InvalidOperationException("the vendored confusables.txt maps a code point twice");
            }
        }

        return map;
    }

    private static string Normalize(string value) => value.Normalize(NormalizationForm.FormC);

    private static Dictionary<int, string> Load()
    {
        using var stream = typeof(ImportIdentifierGuard).Assembly.GetManifestResourceStream(ConfusablesResourceName)
            ?? throw new InvalidOperationException("the vendored confusables.txt is missing; identifier spoofing checks are unavailable");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        var data = copy.ToArray();
        VerifyPin(data);
        return Parse(data);
    }
}
