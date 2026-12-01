namespace EnterpriseForms.Domain.Features.FormDefinitions;

/// <summary>
/// Phase C14 (WP-0 §3.5, OD-C14-11 B): one language's translation of a form's catalog name and description. The authoritative
/// source texts stay <see cref="FormDefinition.FormDefinitionName"/> and <see cref="FormDefinition.FormDefinitionDescription"/> in
/// <see cref="FormDefinition.NameSourceLanguageCode"/>; this row is presentation metadata under the form's design authority, never an
/// identifier. Removal is soft (<see cref="TranslationRemovedOn"/>): a removed row is kept unchanged and a later translation in the
/// same language is a new row. Like <c>form_definitions</c>, these rows are unsigned: a BusinessDb rewrite is not detected (G21).
/// </summary>
public sealed class FormDefinitionTranslation
{
    public Guid FormDefinitionTranslationId { get; set; }

    public Guid TenantId { get; set; }

    public Guid FormDefinitionId { get; set; }

    /// <summary>One of the ten form languages (<see cref="FormLanguages"/>); never the form's name source language when written.</summary>
    public string LanguageCode { get; set; } = string.Empty;

    public string TranslatedFormDefinitionName { get; set; } = string.Empty;

    public string? TranslatedFormDefinitionDescription { get; set; }

    /// <summary>SHA-256 (lowercase hex) of the NFC source name and description when the translation was written (<see cref="FormLanguages.NameSourceDigestHex"/>).</summary>
    public string TranslationSourceDigest { get; set; } = string.Empty;

    public DateTimeOffset CreatedOn { get; set; }

    public Guid CreatedByUserId { get; set; }

    public DateTimeOffset ModifiedOn { get; set; }

    public Guid ModifiedByUserId { get; set; }

    public DateTimeOffset? TranslationRemovedOn { get; set; }

    public Guid? TranslationRemovedByUserId { get; set; }
}

/// <summary>
/// The ten form languages (CLAUDE.md §4F; OD-C14-5 B), in the regional catalog's database sort order, and the text rules shared by
/// layout translations and form-name translations. Codes are exact, case-sensitive BCP 47 tags; anything else is refused.
/// </summary>
public static class FormLanguages
{
    public const string English = "en";

    /// <summary>The ten codes in catalog sort order (RegionalCatalog version 2026.11.1).</summary>
    public static readonly IReadOnlyList<string> All = ["en", "fr", "es", "it", "zh-Hans", "de", "pt", "ar", "hi", "ru"];

    private static readonly HashSet<string> Known = new(All, StringComparer.Ordinal);

    public static bool IsSupported(string? code) => code is not null && Known.Contains(code);

    /// <summary>
    /// SHA-256 over the UTF-8 bytes of the NFC source name, a line feed (U+000A, which a name cannot contain) and the NFC source
    /// description (empty when absent), as lowercase hex. A translation records it when written; a different current value means the
    /// source changed since.
    /// </summary>
    public static string NameSourceDigestHex(string name, string? description)
    {
        ArgumentNullException.ThrowIfNull(name);
        var text = name.Normalize(System.Text.NormalizationForm.FormC) + "\n" + (description ?? string.Empty).Normalize(System.Text.NormalizationForm.FormC);
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
    }
}
