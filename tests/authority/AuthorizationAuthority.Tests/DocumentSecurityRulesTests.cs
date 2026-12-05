using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.DocumentSecurity;
using AuthorizationAuthority.Contracts.V1;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-1 (§9.4): the pure effective-settings function over every combination of field settings (including the pre-feature
/// default), organization policy and availability, checked against an independently written oracle; the new-document, existing-document,
/// loosening, publication-entry and organization-policy rules; and that DS-1 availability never yields Protected or Sealed.
/// </summary>
public sealed class DocumentSecurityRulesTests
{
    private const string S = DocumentSecurityLevels.Secured;
    private const string P = DocumentSecurityLevels.Protected;
    private const string X = DocumentSecurityLevels.Sealed;

    private static readonly string[] Levels = [S, P, X];

    private static readonly DocumentSecurityAvailability[] Availabilities =
    [
        DocumentSecurityAvailability.SecuredOnly, new(true, false), new(false, true), new(true, true),
    ];

    private static IEnumerable<IReadOnlyList<string>> NonEmptySubsets()
    {
        for (var mask = 1; mask < 8; mask++)
        {
            yield return Levels.Where((_, i) => (mask & (1 << i)) != 0).ToList();
        }
    }

    private static IEnumerable<PublishedDocumentSecuritySettings?> AllFieldSettings()
    {
        yield return null; // pre-feature entry
        foreach (var permitted in NonEmptySubsets())
        {
            foreach (var minimum in Levels)
            {
                foreach (var defaultLevel in Levels)
                {
                    yield return new PublishedDocumentSecuritySettings(permitted, minimum, defaultLevel);
                }
            }
        }
    }

    private static IEnumerable<DocumentSecurityOrganizationPolicy> AllPolicies() =>
        from permitted in NonEmptySubsets() from minimum in Levels select new DocumentSecurityOrganizationPolicy(permitted, minimum);

    /// <summary>Oracle written from the §9.4 text, without the production code's ranks.</summary>
    private static (List<string> Permitted, string Minimum, string? Default) Oracle(PublishedDocumentSecuritySettings? field, DocumentSecurityOrganizationPolicy organization, DocumentSecurityAvailability availability)
    {
        var f = field ?? new PublishedDocumentSecuritySettings([S, P], S, S);
        string[] order = [S, P, X];
        var minimum = Array.IndexOf(order, f.MinimumDocumentSecurityLevel) >= Array.IndexOf(order, organization.MinimumLevel) ? f.MinimumDocumentSecurityLevel : organization.MinimumLevel;
        var permitted = new List<string>();
        foreach (var level in order)
        {
            var available = level == S || (level == P && availability.ProtectedAvailable) || (level == X && availability.SealedAvailable);
            if (f.PermittedDocumentSecurityLevels.Contains(level) && organization.PermittedLevels.Contains(level) && Array.IndexOf(order, level) >= Array.IndexOf(order, minimum) && available)
            {
                permitted.Add(level);
            }
        }

        string? effectiveDefault = permitted.Count == 0 ? null : permitted.Contains(f.DefaultDocumentSecurityLevel) ? f.DefaultDocumentSecurityLevel : permitted[0];
        return (permitted, minimum, effectiveDefault);
    }

    [Fact]
    public void EffectiveSettingsMatchTheOracleForEveryCombination()
    {
        var count = 0;
        foreach (var field in AllFieldSettings())
        {
            foreach (var policy in AllPolicies())
            {
                foreach (var availability in Availabilities)
                {
                    var actual = DocumentSecurityRules.Effective(field, policy, availability);
                    var expected = Oracle(field, policy, availability);
                    Assert.Equal(expected.Permitted, actual.EffectivePermittedLevels);
                    Assert.Equal(expected.Minimum, actual.EffectiveMinimumLevel);
                    Assert.Equal(expected.Default, actual.EffectiveDefaultLevel);
                    Assert.Equal(expected.Default is null ? DocumentSecurityErrorCodes.LevelUnavailable : null, actual.RefusalReasonCode);
                    count++;
                }
            }
        }

        Assert.Equal((1 + 7 * 3 * 3) * 7 * 3 * 4, count);
    }

    [Fact]
    public void Ds1AvailabilityNeverYieldsProtectedOrSealed()
    {
        foreach (var field in AllFieldSettings())
        {
            foreach (var policy in AllPolicies())
            {
                var actual = DocumentSecurityRules.Effective(field, policy, DocumentSecurityAvailability.SecuredOnly);
                Assert.All(actual.EffectivePermittedLevels, l => Assert.Equal(S, l));
                Assert.True(actual.EffectiveDefaultLevel is null or S);
            }
        }
    }

    [Fact]
    public void PreFeatureFieldUnderTheDefaultPolicyIsSecuredOnlyInDs1()
    {
        var actual = DocumentSecurityRules.Effective(null, DocumentSecurityOrganizationPolicy.Default, DocumentSecurityAvailability.SecuredOnly);
        Assert.Equal([S], actual.EffectivePermittedLevels);
        Assert.Equal(S, actual.EffectiveMinimumLevel);
        Assert.Equal(S, actual.EffectiveDefaultLevel);
        Assert.Null(actual.RefusalReasonCode);
    }

    [Fact]
    public void UnknownMinimumFailsClosed()
    {
        var actual = DocumentSecurityRules.Effective(new PublishedDocumentSecuritySettings([S], "Bogus", S), DocumentSecurityOrganizationPolicy.Default, new(true, true));
        Assert.Empty(actual.EffectivePermittedLevels);
        Assert.Null(actual.EffectiveDefaultLevel);
        Assert.Equal(DocumentSecurityErrorCodes.LevelUnavailable, actual.RefusalReasonCode);
    }

    [Theory]
    [InlineData(null, S, null)]
    [InlineData(S, S, null)]
    [InlineData(P, null, DocumentSecurityErrorCodes.LevelUnavailable)]
    [InlineData(X, null, DocumentSecurityErrorCodes.LevelUnavailable)]
    [InlineData("Bogus", null, DocumentSecurityErrorCodes.LevelNotPermitted)]
    public void NewDocumentLevelInDs1(string? requested, string? expectedLevel, string? expectedCode)
    {
        var effective = DocumentSecurityRules.Effective(null, DocumentSecurityOrganizationPolicy.Default, DocumentSecurityAvailability.SecuredOnly);
        if (expectedCode is null)
        {
            Assert.Equal(expectedLevel, DocumentSecurityRules.RequireNewDocumentLevel(requested, effective, DocumentSecurityAvailability.SecuredOnly));
        }
        else
        {
            var refused = Assert.Throws<AuthorityException>(() => DocumentSecurityRules.RequireNewDocumentLevel(requested, effective, DocumentSecurityAvailability.SecuredOnly));
            Assert.Equal(expectedCode, refused.ErrorCode);
        }
    }

    [Fact]
    public void NewDocumentRefusedWhenNoLevelIsEffectivelyPermitted()
    {
        // A Protected-only field in DS-1: nothing is available.
        var effective = DocumentSecurityRules.Effective(new PublishedDocumentSecuritySettings([P], P, P), DocumentSecurityOrganizationPolicy.Default, DocumentSecurityAvailability.SecuredOnly);
        var refused = Assert.Throws<AuthorityException>(() => DocumentSecurityRules.RequireNewDocumentLevel(null, effective, DocumentSecurityAvailability.SecuredOnly));
        Assert.Equal(DocumentSecurityErrorCodes.LevelUnavailable, refused.ErrorCode);
    }

    [Fact]
    public void NewDocumentOutsideThePermittedSetIsNotPermitted()
    {
        var availability = new DocumentSecurityAvailability(true, false);
        var effective = DocumentSecurityRules.Effective(new PublishedDocumentSecuritySettings([P], P, P), DocumentSecurityOrganizationPolicy.Default, availability);
        var refused = Assert.Throws<AuthorityException>(() => DocumentSecurityRules.RequireNewDocumentLevel(S, effective, availability));
        Assert.Equal(DocumentSecurityErrorCodes.LevelNotPermitted, refused.ErrorCode);
    }

    [Fact]
    public void ExistingDocumentKeepsItsLevelAndRespectsTheMinimum()
    {
        var availability = new DocumentSecurityAvailability(true, false);
        var protectedMinimum = DocumentSecurityRules.Effective(new PublishedDocumentSecuritySettings([P], P, P), DocumentSecurityOrganizationPolicy.Default, availability);
        Assert.Equal(DocumentSecurityErrorCodes.BelowMinimum,
            Assert.Throws<AuthorityException>(() => DocumentSecurityRules.RequireExistingDocumentLevel(S, null, protectedMinimum, availability)).ErrorCode);
        Assert.Equal(DocumentSecurityErrorCodes.LevelNotPermitted,
            Assert.Throws<AuthorityException>(() => DocumentSecurityRules.RequireExistingDocumentLevel(S, P, protectedMinimum, availability)).ErrorCode);

        // A Secured document on a field that no longer permits Secured for new documents may still be replaced (minimum Secured).
        var securedMinimum = DocumentSecurityRules.Effective(new PublishedDocumentSecuritySettings([P], S, P), DocumentSecurityOrganizationPolicy.Default, availability);
        Assert.Equal(S, DocumentSecurityRules.RequireExistingDocumentLevel(S, null, securedMinimum, availability));

        // An unavailable current level is refused (a Protected document in DS-1).
        var ds1 = DocumentSecurityRules.Effective(null, DocumentSecurityOrganizationPolicy.Default, DocumentSecurityAvailability.SecuredOnly);
        Assert.Equal(DocumentSecurityErrorCodes.LevelUnavailable,
            Assert.Throws<AuthorityException>(() => DocumentSecurityRules.RequireExistingDocumentLevel(P, null, ds1, DocumentSecurityAvailability.SecuredOnly)).ErrorCode);
    }

    [Fact]
    public void LooseningIsAnAddedLevelOrALoweredMinimum()
    {
        var baseline = new PublishedDocumentSecuritySettings([P], P, P);
        Assert.True(DocumentSecurityRules.Loosens(new PublishedDocumentSecuritySettings([S, P], P, P), baseline));
        Assert.True(DocumentSecurityRules.Loosens(new PublishedDocumentSecuritySettings([P], S, P), baseline));
        Assert.False(DocumentSecurityRules.Loosens(new PublishedDocumentSecuritySettings([P], P, P), baseline));
        Assert.False(DocumentSecurityRules.Loosens(new PublishedDocumentSecuritySettings([P, X], X, X), new PublishedDocumentSecuritySettings([P, X], P, P)));

        // Against the pre-feature default (Secured+Protected, minimum Secured): adding Sealed loosens; dropping settings to the default
        // from a tighter baseline loosens; tightening never loosens.
        Assert.True(DocumentSecurityRules.Loosens(new PublishedDocumentSecuritySettings([S, P, X], S, S), null));
        Assert.True(DocumentSecurityRules.Loosens(null, baseline));
        Assert.False(DocumentSecurityRules.Loosens(new PublishedDocumentSecuritySettings([S], S, S), null));
        Assert.False(DocumentSecurityRules.Loosens(null, null));
    }

    [Theory]
    [InlineData("String", new[] { S }, S, S, true)]
    [InlineData("File", new string[0], S, S, true)]
    [InlineData("File", new[] { S, S }, S, S, true)]
    [InlineData("File", new[] { "Bogus" }, S, S, true)]
    [InlineData("File", new[] { S }, P, S, true)]
    [InlineData("File", new[] { S }, S, P, true)]
    [InlineData("File", new[] { P }, P, P, true)]
    [InlineData("File", new[] { S, P }, S, P, false)]
    [InlineData("File", new[] { S }, S, S, false)]
    public void PublishedEntryValidation(string dataType, string[] permitted, string minimum, string defaultLevel, bool refused)
    {
        var entry = new PublishedFieldEntry(Guid.CreateVersion7(), dataType, "Confidential", "ApplicationEncrypted", "Documents",
            DocumentSecurity: new PublishedDocumentSecuritySettings(permitted, minimum, defaultLevel));
        void Validate() => DocumentSecurityRules.ValidatePublishedEntry(entry, DocumentSecurityOrganizationPolicy.Default, DocumentSecurityAvailability.SecuredOnly);
        if (refused)
        {
            Assert.Equal(DocumentSecurityErrorCodes.FieldSettingsInvalid, Assert.Throws<AuthorityException>(Validate).ErrorCode);
        }
        else
        {
            Validate();
        }
    }

    [Fact]
    public void PublishedEntryWithoutSettingsIsValid()
    {
        DocumentSecurityRules.ValidatePublishedEntry(new PublishedFieldEntry(Guid.CreateVersion7(), "File", "Confidential", "ApplicationEncrypted", "Documents"),
            DocumentSecurityOrganizationPolicy.Default, DocumentSecurityAvailability.SecuredOnly);
    }

    [Theory]
    [InlineData(new[] { S, P }, S, null)]
    [InlineData(new[] { S }, S, null)]
    [InlineData(new[] { P }, S, DocumentSecurityErrorCodes.LevelUnavailable)] // finding 4: no permitted level is available in DS-1
    [InlineData(new[] { S, P, X }, S, DocumentSecurityErrorCodes.LevelUnavailable)]
    [InlineData(new[] { X }, X, DocumentSecurityErrorCodes.LevelUnavailable)]
    [InlineData(new[] { P }, P, DocumentSecurityErrorCodes.LevelUnavailable)]
    [InlineData(new string[0], S, DocumentSecurityErrorCodes.PolicyInvalid)]
    [InlineData(new[] { S }, P, DocumentSecurityErrorCodes.PolicyInvalid)]
    [InlineData(new[] { "Bogus" }, S, DocumentSecurityErrorCodes.PolicyInvalid)]
    [InlineData(new[] { S }, "Bogus", DocumentSecurityErrorCodes.PolicyInvalid)]
    public void ProposedPolicyValidationInDs1(string[] permitted, string minimum, string? expectedCode)
    {
        if (expectedCode is null)
        {
            var policy = DocumentSecurityRules.ValidateProposedPolicy(permitted, minimum, DocumentSecurityAvailability.SecuredOnly);
            Assert.Equal(DocumentSecurityRules.Canonical(permitted), policy.PermittedLevels);
        }
        else
        {
            Assert.Equal(expectedCode, Assert.Throws<AuthorityException>(() => DocumentSecurityRules.ValidateProposedPolicy(permitted, minimum, DocumentSecurityAvailability.SecuredOnly)).ErrorCode);
        }
    }

    [Fact]
    public void APermittedSetWithoutAnAvailableLevelIsRefusedOnlyWhileNoneIsAvailable()
    {
        Assert.Equal(DocumentSecurityErrorCodes.LevelUnavailable,
            Assert.Throws<AuthorityException>(() => DocumentSecurityRules.ValidateProposedPolicy([P], S, DocumentSecurityAvailability.SecuredOnly)).ErrorCode);
        // Once Protected is available the same policy is valid.
        Assert.Equal(DocumentSecurityRules.Canonical([P]), DocumentSecurityRules.ValidateProposedPolicy([P], S, new(true, false)).PermittedLevels);
    }

    [Fact]
    public void SealedIsRefusedEvenWhenEveryOtherLevelIsAvailable()
    {
        Assert.Equal(DocumentSecurityErrorCodes.LevelUnavailable,
            Assert.Throws<AuthorityException>(() => DocumentSecurityRules.ValidateProposedPolicy([S, X], S, new(true, false))).ErrorCode);
    }

    [Fact]
    public void SerializedLevelsRoundTripInCanonicalOrder()
    {
        Assert.Equal("Secured,Protected", DocumentSecurityRules.Serialize([P, S, P]));
        Assert.Equal([S, P], DocumentSecurityRules.Deserialize("Secured,Protected"));
        Assert.Equal(DocumentSecurityOrganizationPolicy.Default.PermittedLevels, DocumentSecurityRules.PolicyOf(null).PermittedLevels);
    }
}
