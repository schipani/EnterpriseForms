using AuthorizationAuthority.Domain.Features.OrganizationCatalogs;
using EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;
using Xunit;

namespace EnterpriseForms.ArchitectureTests;

/// <summary>
/// BL-LANG-01 (C-245): the Authority cannot reference the business reference catalogue, so the ten platform-supported languages the entitlement
/// is validated against are a constant of the Authority domain. This pin fails when the two drift apart (code, order or count).
/// </summary>
public sealed class LanguageEntitlementSetTests
{
    [Fact]
    public void TheAuthoritySupportedLanguageSetEqualsTheActiveReferenceCatalogueLanguagesInDisplayOrder()
    {
        var reference = ReferenceCatalogSeed.SupportedLanguages.Where(l => l.IsLanguageActive).OrderBy(l => l.DisplaySortOrder).Select(l => l.LanguageCode).ToArray();
        Assert.Equal(reference, OrganizationLanguageEntitlementRules.SupportedLanguageCodes);
        Assert.Equal(10, reference.Length);
        Assert.Equal(OrganizationLanguageEntitlementRules.FallbackLanguageCode, reference[0]);
    }
}
