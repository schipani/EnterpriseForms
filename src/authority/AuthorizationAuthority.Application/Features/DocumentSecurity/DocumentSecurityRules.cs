using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;

namespace AuthorizationAuthority.Application.Features.DocumentSecurity;

/// <summary>
/// BL-DOCSEC-01 DS-1: which levels the deployment can offer now. An explicit input to every effective-settings decision (never a constant
/// scattered in code). Secured is always available. Protected needs the organization's proven K_pin and the PIN machinery (DS-2a); Sealed
/// needs the Sealed track (not authorized). In DS-1 both are false.
/// </summary>
public sealed record DocumentSecurityAvailability(bool ProtectedAvailable, bool SealedAvailable)
{
    /// <summary>The DS-1 deployment: Secured only.</summary>
    public static DocumentSecurityAvailability SecuredOnly { get; } = new(false, false);

    public bool IsAvailable(string level) => level switch
    {
        DocumentSecurityLevels.Secured => true,
        DocumentSecurityLevels.Protected => ProtectedAvailable,
        DocumentSecurityLevels.Sealed => SealedAvailable,
        _ => false,
    };

    public IReadOnlyList<string> AvailableLevels => [.. DocumentSecurityLevels.Ordered.Where(IsAvailable)];

    /// <summary>
    /// BL-DOCSEC-01 DS-2a: the deployment that offers Protected documents (Sealed stays unavailable). Protected is still effectively
    /// available in an organization only once its K_pin is proven (<see cref="ForOrganization"/>).
    /// </summary>
    public static DocumentSecurityAvailability ProtectedDeployment { get; } = new(true, false);

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (§5.9.1, §9.4): this deployment's availability for one organization. Protected requires the organization's proven
    /// <c>document-pin-verifier-v1</c> key, so users never meet a 503 for a level that is offered.
    /// </summary>
    public DocumentSecurityAvailability ForOrganization(bool pinKeyProven) => this with { ProtectedAvailable = ProtectedAvailable && pinKeyProven };
}

/// <summary>The organization policy as the rules read it (permitted set and minimum).</summary>
public sealed record DocumentSecurityOrganizationPolicy(IReadOnlyList<string> PermittedLevels, string MinimumLevel)
{
    /// <summary>The default policy (§9.4): Secured and Protected permitted (Sealed disabled until enabled), minimum Secured.</summary>
    public static DocumentSecurityOrganizationPolicy Default { get; } = new([DocumentSecurityLevels.Secured, DocumentSecurityLevels.Protected], DocumentSecurityLevels.Secured);
}

/// <summary>
/// BL-DOCSEC-01 DS-1 (§9.4): pure rules of field settings, organization policy and effective settings. No I/O; exhaustively tested.
/// </summary>
public static class DocumentSecurityRules
{
    /// <summary>The settings of a field entry without document-security settings (every version published before the feature).</summary>
    public static PublishedDocumentSecuritySettings PreFeatureFieldDefault { get; } =
        new([DocumentSecurityLevels.Secured, DocumentSecurityLevels.Protected], DocumentSecurityLevels.Secured, DocumentSecurityLevels.Secured);

    /// <summary>The field's settings, or the pre-feature default when the entry carries none.</summary>
    public static PublishedDocumentSecuritySettings FieldSettingsOrDefault(PublishedDocumentSecuritySettings? settings) => settings ?? PreFeatureFieldDefault;

    /// <summary>Ascending canonical order of a set of known levels, without duplicates.</summary>
    public static IReadOnlyList<string> Canonical(IEnumerable<string> levels) => [.. levels.Distinct(StringComparer.Ordinal).OrderBy(DocumentSecurityLevels.Rank)];

    /// <summary>The comma-separated persisted form of a permitted set.</summary>
    public static string Serialize(IEnumerable<string> levels) => string.Join(',', Canonical(levels));

    /// <summary>The permitted set of a persisted policy row (fails closed on an unknown level: the row is then unusable).</summary>
    public static IReadOnlyList<string> Deserialize(string persisted)
    {
        var levels = persisted.Split(',', StringSplitOptions.None);
        if (levels.Length == 0 || levels.Any(l => !DocumentSecurityLevels.IsKnown(l)))
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.PolicyInvalid, 503, false, "the stored document security policy is not readable");
        }

        return Canonical(levels);
    }

    /// <summary>The policy of a stored row, or the default when the organization has none.</summary>
    public static DocumentSecurityOrganizationPolicy PolicyOf(OrganizationDocumentSecurityPolicy? row) =>
        row is null ? DocumentSecurityOrganizationPolicy.Default : new(Deserialize(row.PermittedDocumentSecurityLevels), row.MinimumDocumentSecurityLevel);

    /// <summary>
    /// Structural validation shared by field settings and the organization policy: a non-empty set of known levels without duplicates, a
    /// known minimum and no permitted level below it. Returns null when valid, otherwise a short reason.
    /// </summary>
    public static string? StructuralProblem(IReadOnlyList<string>? permitted, string? minimum)
    {
        if (permitted is null || permitted.Count == 0)
        {
            return "at least one level must be permitted";
        }

        if (permitted.Any(l => !DocumentSecurityLevels.IsKnown(l)))
        {
            return "a permitted level is unknown";
        }

        if (permitted.Distinct(StringComparer.Ordinal).Count() != permitted.Count)
        {
            return "a permitted level is repeated";
        }

        if (!DocumentSecurityLevels.IsKnown(minimum))
        {
            return "the minimum level is unknown";
        }

        if (permitted.Any(l => DocumentSecurityLevels.Rank(l) < DocumentSecurityLevels.Rank(minimum)))
        {
            return "a permitted level is below the minimum";
        }

        return null;
    }

    /// <summary>
    /// §9.4 effective settings: effective minimum = the higher of field and organization minimums; effective permitted = field permitted ∩
    /// organization permitted, at least the effective minimum, and available; effective default = the field default if effectively
    /// permitted, otherwise the lowest effectively permitted level; no level → refused with DOCUMENT_SECURITY_LEVEL_UNAVAILABLE.
    /// </summary>
    public static EffectiveDocumentSecuritySettings Effective(PublishedDocumentSecuritySettings? field, DocumentSecurityOrganizationPolicy organization, DocumentSecurityAvailability availability)
    {
        ArgumentNullException.ThrowIfNull(organization);
        ArgumentNullException.ThrowIfNull(availability);
        var settings = FieldSettingsOrDefault(field);
        var fieldMinimumRank = DocumentSecurityLevels.Rank(settings.MinimumDocumentSecurityLevel);
        var organizationMinimumRank = DocumentSecurityLevels.Rank(organization.MinimumLevel);
        var minimumRank = Math.Max(fieldMinimumRank, organizationMinimumRank);
        if (fieldMinimumRank < 0 || organizationMinimumRank < 0)
        {
            // An unknown minimum never widens anything: no level is usable (fail closed).
            return new EffectiveDocumentSecuritySettings([], DocumentSecurityLevels.Sealed, null, DocumentSecurityErrorCodes.LevelUnavailable);
        }

        var minimum = DocumentSecurityLevels.Ordered[minimumRank];
        var permitted = DocumentSecurityLevels.Ordered
            .Where(l => settings.PermittedDocumentSecurityLevels.Contains(l, StringComparer.Ordinal)
                        && organization.PermittedLevels.Contains(l, StringComparer.Ordinal)
                        && DocumentSecurityLevels.Rank(l) >= minimumRank
                        && availability.IsAvailable(l))
            .ToList();
        if (permitted.Count == 0)
        {
            return new EffectiveDocumentSecuritySettings([], minimum, null, DocumentSecurityErrorCodes.LevelUnavailable);
        }

        var effectiveDefault = permitted.Contains(settings.DefaultDocumentSecurityLevel, StringComparer.Ordinal) ? settings.DefaultDocumentSecurityLevel : permitted[0];
        return new EffectiveDocumentSecuritySettings(permitted, minimum, effectiveDefault, null);
    }

    /// <summary>
    /// The level of a <b>new</b> document (§9.4): the requested level (or the effective default). Refused with
    /// DOCUMENT_SECURITY_LEVEL_UNAVAILABLE when the level (or every level) is unavailable, DOCUMENT_SECURITY_LEVEL_NOT_PERMITTED when it is
    /// outside the effective permitted set.
    /// </summary>
    public static string RequireNewDocumentLevel(string? requested, EffectiveDocumentSecuritySettings effective, DocumentSecurityAvailability availability)
    {
        if (requested is not null && !DocumentSecurityLevels.IsKnown(requested))
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.LevelNotPermitted, 422, false, "the requested document security level is unknown");
        }

        if (requested is not null && !availability.IsAvailable(requested))
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.LevelUnavailable, 422, false, $"{requested} documents are not available");
        }

        if (effective.EffectiveDefaultLevel is null)
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.LevelUnavailable, 422, false, "new documents cannot be added to this field under the organization's document security policy");
        }

        var level = requested ?? effective.EffectiveDefaultLevel;
        if (!effective.EffectivePermittedLevels.Contains(level, StringComparer.Ordinal))
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.LevelNotPermitted, 422, false, $"{level} is not permitted for new documents on this field");
        }

        return level;
    }

    /// <summary>
    /// The level of a replacement or restore of already-accepted content (§9.4): the document keeps its level, which must be at or above the
    /// effective minimum and available; it need not be among the permitted levels. A request naming another level is refused.
    /// </summary>
    public static string RequireExistingDocumentLevel(string currentLevel, string? requested, EffectiveDocumentSecuritySettings effective, DocumentSecurityAvailability availability)
    {
        if (requested is not null && !string.Equals(requested, currentLevel, StringComparison.Ordinal))
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.LevelNotPermitted, 422, false, "a replacement or restore keeps the document's level");
        }

        if (!availability.IsAvailable(currentLevel))
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.LevelUnavailable, 422, false, $"{currentLevel} documents are not available");
        }

        if (DocumentSecurityLevels.Rank(currentLevel) < DocumentSecurityLevels.Rank(effective.EffectiveMinimumLevel))
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.BelowMinimum, 422, false, "the document is below this field's current minimum security level");
        }

        return currentLevel;
    }

    /// <summary>
    /// §9.4 publication validation of one field entry: settings only on File fields; structurally valid; the default permitted; and, under
    /// the organization policy current at publication and the deployment's availability, at least one level remains effectively permitted.
    /// An entry without settings is valid (pre-feature default).
    /// </summary>
    public static void ValidatePublishedEntry(PublishedFieldEntry entry, DocumentSecurityOrganizationPolicy organization, DocumentSecurityAvailability availability)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.DocumentSecurity is not { } settings)
        {
            return;
        }

        if (!string.Equals(entry.FieldDataType, "File", StringComparison.Ordinal))
        {
            throw Invalid(entry, "document security settings belong to File fields only");
        }

        if (StructuralProblem(settings.PermittedDocumentSecurityLevels, settings.MinimumDocumentSecurityLevel) is { } problem)
        {
            throw Invalid(entry, problem);
        }

        if (!settings.PermittedDocumentSecurityLevels.Contains(settings.DefaultDocumentSecurityLevel, StringComparer.Ordinal))
        {
            throw Invalid(entry, "the default level is not permitted");
        }

        if (Effective(settings, organization, availability).EffectiveDefaultLevel is null)
        {
            throw Invalid(entry, "no level would remain permitted under the organization's document security policy");
        }
    }

    /// <summary>
    /// §9.2 loosening of a field entry relative to its baseline (the latest registered entry containing the field, or the pre-feature default
    /// for a field never registered): a level added to the permitted set, or a lowered minimum. Defaults are not compared.
    /// </summary>
    public static bool Loosens(PublishedDocumentSecuritySettings? proposed, PublishedDocumentSecuritySettings? baseline)
    {
        var next = FieldSettingsOrDefault(proposed);
        var previous = FieldSettingsOrDefault(baseline);
        return next.PermittedDocumentSecurityLevels.Any(l => !previous.PermittedDocumentSecurityLevels.Contains(l, StringComparer.Ordinal))
               || DocumentSecurityLevels.Rank(next.MinimumDocumentSecurityLevel) < DocumentSecurityLevels.Rank(previous.MinimumDocumentSecurityLevel);
    }

    /// <summary>
    /// Validates a proposed organization policy (§9.2, §9.4): structurally valid; Sealed is not permitted (the Sealed track is not
    /// authorized); the minimum is available (a Protected or Sealed minimum is refused before its machinery exists); and at least one
    /// permitted level is currently available.
    /// </summary>
    public static DocumentSecurityOrganizationPolicy ValidateProposedPolicy(IReadOnlyList<string>? permitted, string? minimum, DocumentSecurityAvailability availability)
    {
        if (StructuralProblem(permitted, minimum) is { } problem)
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.PolicyInvalid, 422, false, problem);
        }

        if (permitted!.Contains(DocumentSecurityLevels.Sealed, StringComparer.Ordinal) && !availability.SealedAvailable)
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.LevelUnavailable, 422, false, "Sealed documents are not available");
        }

        if (!availability.IsAvailable(minimum!))
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.LevelUnavailable, 422, false, $"a {minimum} minimum cannot be set while {minimum} documents are not available");
        }

        if (!permitted!.Any(availability.IsAvailable))
        {
            // A policy whose every permitted level is unavailable would accept no new document anywhere in the organization.
            throw new AuthorityException(DocumentSecurityErrorCodes.LevelUnavailable, 422, false, "at least one permitted level must be currently available");
        }

        return new DocumentSecurityOrganizationPolicy(Canonical(permitted!), minimum!);
    }

    private static AuthorityException Invalid(PublishedFieldEntry entry, string reason) =>
        new(DocumentSecurityErrorCodes.FieldSettingsInvalid, 422, false, $"field {entry.FieldDefinitionId}: {reason}");
}
