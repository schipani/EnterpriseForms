using EnterpriseForms.Application.Features.Organizations;
using EnterpriseForms.Application.Features.Search.FieldSearch;
using EnterpriseForms.Contracts.Features;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C14 phase 7: theme contrast failures carry stable pair keys (and a reason), the team detail and form access sources carry codes, and
/// the field search result scope statement carries a code with count parameters (R-WEB1-2, R-L-WEB-3-6).
/// </summary>
public sealed class C14TextPhase7Tests
{
    [Fact]
    public void EveryFailingContrastPairHasItsStableKeyInCheckOrder()
    {
        Assert.Empty(ThemeContrast.ValidatePairs("#111111", "#FFFFFF", "#FFFFFF", "#111111", "#111111", "Light"));
        var failures = ThemeContrast.ValidatePairs("#FFFF00", "#FFFFFF", "#FFFFFF", "#CCCCCC", "#EEEEEE", "Light");
        Assert.Contains(failures, f => f.PairKey == "primaryButtonText");
        Assert.Contains(failures, f => f.PairKey == "secondaryButtonBorderSurface");
        Assert.All(failures, f => Assert.Contains(f.PairKey, ThemeContrast.PairKeys));
        Assert.Equal(failures.Select(f => ThemeContrast.PairKeys.ToList().IndexOf(f.PairKey)).Order(), failures.Select(f => ThemeContrast.PairKeys.ToList().IndexOf(f.PairKey)));
        // The English diagnostics are unchanged (deprecated as display text).
        Assert.Equal(ThemeContrast.Validate("#FFFF00", "#FFFFFF", "#FFFFFF", "#CCCCCC", "#EEEEEE", "Light").Count, failures.Count);
        Assert.Equal(ThemeContrast.PairKeys.Count, ThemeContrast.PairKeys.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void TheContrastRefusalCarriesTheFirstFailingPairAsItsReason()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "src", "backend", "EnterpriseForms.Application", "Features", "Organizations", "BrandingHandlers.cs"));
        Assert.Contains("ErrorReason.Of(\"CONTRAST_PAIR_BELOW_MINIMUM\").Code(\"pairKey\", first.PairKey)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSearchScopeStatementParametersAreCountsOnly()
    {
        var parameters = FieldSearchHandler.ScopeParameters(42, 3)!;
        Assert.Equal(["pendingCreationCount", "scopeRecordCount"], parameters.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal((42L, 3L), ((long)parameters["scopeRecordCount"], Convert.ToInt64(parameters["pendingCreationCount"], System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Null(FieldSearchHandler.ScopeParameters(null, null)); // a cursor issued before C14
        Assert.All([FieldSearchHandler.ScopeVerifiedCode, FieldSearchHandler.ScopeVerifiedIndexFallbackCode, FieldSearchHandler.ScopeIndexedCode], c => Assert.True(C14TextCodeScanner.IsCode(c), c));
    }

    [Theory]
    // Phase C15 outstanding (OD-AI-6): the producers also pass the locked-record count (lockedRecordCount); each still sends the code.
    [InlineData("Search/FieldSearch/FieldSearchHandler.cs", "statementNote is null ? ScopeVerifiedCode : ScopeVerifiedIndexFallbackCode, scope.Records.Count, scope.RecordsWithoutContent, scope.RecordsLockedByChallenge)")]
    [InlineData("Search/FieldSearch/FieldSearchHandler.cs", "cursor.ScopeStatementCode, ScopeParameters(cursor.ScopeRecordCount, cursor.PendingCreationCount, cursor.ChallengeLockedRecordCount))")]
    [InlineData("Search/FieldSearch/FieldSearchIndexedEngine.cs", "FieldSearchHandler.ScopeIndexedCode, result.ScopeRecordCount, result.RecordsWithoutContent, result.RecordsLockedByChallenge)")]
    [InlineData("Search/FieldSearch/FieldSearchIndexedEngine.cs", "cursor.ScopeStatementCode, FieldSearchHandler.ScopeParameters(cursor.ScopeRecordCount, cursor.PendingCreationCount, cursor.ChallengeLockedRecordCount))")]
    [InlineData("Teams/ManageTeam/TeamDirectoryHandlers.cs", "members, available, operations, SourceCode)")]
    public void EachProducerSendsTheCode(string file, string needle) =>
        Assert.Contains(needle, File.ReadAllText(Path.Combine(RepositoryPaths.Root, "src", "backend", "EnterpriseForms.Application", "Features", file)), StringComparison.Ordinal);

    [Fact]
    public void TheFormAccessSourceHasItsCode() =>
        Assert.Equal("FORM_ACCESS_AUTHORITY_STATE", new FormAccessResponse(Guid.Empty, 1, "Authorization Authority", [], [], []).SourceCode);
}
