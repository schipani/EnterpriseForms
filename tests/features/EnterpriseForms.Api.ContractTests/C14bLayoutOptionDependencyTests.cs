using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Ports;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C14b (lane WP-A1; WP-0 §3.4, OD-C14b-3 A): the additive layout v3 <c>optionDependency</c> shape. Only the shape is checked by the
/// codec (binding semantics are validated at publish by lane L-BE-WRITE): round trip, refusal before v3, on other element kinds, of
/// malformed objects and self references; layouts without it serialize byte-for-byte as before; partial projections drop it.
/// </summary>
public sealed class C14bLayoutOptionDependencyTests
{
    private const string Parent = "0199a2b3-c4d5-7e6f-8123-456789abc001";
    private const string Child = "0199a2b3-c4d5-7e6f-8123-456789abc002";

    private static string Layout(string? dependency, int version = 3, string childKind = "field")
    {
        var extra = dependency is null ? string.Empty : $",\"optionDependency\":{dependency}";
        var child = childKind == "field"
            ? $"{{\"kind\":\"field\",\"fieldDefinitionId\":\"{Child}\",\"control\":\"select\",\"label\":\"Province\"{extra}}}"
            : $"{{\"kind\":\"documentCollection\",\"fieldDefinitionId\":\"{Child}\",\"label\":\"Files\"{extra}}}";
        return $"{{\"layoutSchemaVersion\":{version},\"title\":\"Intake\",\"sections\":[{{\"sectionKey\":\"main\",\"title\":\"Main\",\"gridColumns\":4,\"elements\":[" +
            $"{{\"kind\":\"field\",\"fieldDefinitionId\":\"{Parent}\",\"control\":\"select\",\"label\":\"Country\"}},{child}]}}]}}";
    }

    private static string Reason(string json) => Assert.Throws<BusinessException>(() => FormLayoutCodec.ParseInput(json)).Reason!.ReasonCode;

    [Fact]
    public void AV3FieldCarriesItsParentAndRoundTripsDeterministically()
    {
        var layout = FormLayoutCodec.ParseInput(Layout($"{{\"parentFieldDefinitionId\":\"{Parent}\"}}"));
        var child = layout.Elements.Single(e => e.FieldDefinitionId == Guid.Parse(Child));
        Assert.Equal(Guid.Parse(Parent), child.OptionDependency!.ParentFieldDefinitionId);
        var canonical = FormLayoutCodec.Serialize(layout);
        Assert.Contains($"\"optionDependency\":{{\"parentFieldDefinitionId\":\"{Parent}\"}}", canonical, StringComparison.Ordinal);
        Assert.Equal(canonical, FormLayoutCodec.Serialize(FormLayoutCodec.Parse(canonical)));
    }

    [Fact]
    public void ALayoutWithoutItSerializesWithoutTheProperty()
    {
        var canonical = FormLayoutCodec.Serialize(FormLayoutCodec.ParseInput(Layout(null)));
        Assert.DoesNotContain("optionDependency", canonical, StringComparison.Ordinal);
        Assert.Null(FormLayoutCodec.ParseInput(Layout("null")).Elements.Last().OptionDependency);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ItRequiresSchemaVersion3(int version) =>
        Assert.Equal("OPTION_DEPENDENCY_REQUIRES_SCHEMA_3", Reason(Layout($"{{\"parentFieldDefinitionId\":\"{Parent}\"}}", version)));

    [Theory]
    [InlineData("\"x\"")]
    [InlineData("{}")]
    [InlineData("{\"parentFieldDefinitionId\":\"not-a-guid\"}")]
    [InlineData("{\"parentFieldDefinitionId\":\"00000000-0000-0000-0000-000000000000\"}")]
    [InlineData("{\"parentFieldDefinitionId\":\"" + Child + "\"}")]
    [InlineData("{\"parentFieldDefinitionId\":\"" + Parent + "\",\"extra\":1}")]
    public void MalformedOrSelfReferencingDependenciesAreRefused(string dependency) =>
        Assert.Equal("OPTION_DEPENDENCY_INVALID", Reason(Layout(dependency)));

    [Fact]
    public void OnlyFieldElementsMayCarryIt() =>
        Assert.Equal("OPTION_DEPENDENCY_INVALID", Reason(Layout($"{{\"parentFieldDefinitionId\":\"{Parent}\"}}", childKind: "documentCollection")));

    [Fact]
    public void APartialProjectionDropsItSoNoHiddenParentIsReferenced()
    {
        var layout = FormLayoutCodec.ParseInput(Layout($"{{\"parentFieldDefinitionId\":\"{Parent}\"}}"));
        var projected = AuthorizedRecordLayout.Project(layout, new HashSet<Guid> { Guid.Parse(Child) }, new HashSet<Guid>());
        Assert.Null(Assert.Single(projected.Elements).OptionDependency);
        Assert.DoesNotContain(Parent, FormLayoutCodec.SerializePresentation(projected), StringComparison.OrdinalIgnoreCase);
    }
}
