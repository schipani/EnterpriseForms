using AuthorizationAuthority.Application.Features.Journal.Recovery;
using AuthorizationAuthority.Application.Features.OperatorPlane;
using AuthorizationAuthority.Application.Features.PlatformOperators;
using AuthorizationAuthority.Contracts.V1;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// C14 (design §3.3 invariant 2): every producer of an approval or evidence assurance states its stable assurance mode explicitly; the
/// mode is never derived from the English explanation. Pins the mapping of every assurance constant to its mode.
/// </summary>
public sealed class C14AssuranceModeTests
{
    public static TheoryData<string, string, string> AssuranceConstants => new()
    {
        { "OperatorApprovalVerifier.Synthetic", OperatorApprovalVerifier.SyntheticAssurance, OperatorApprovalVerifier.SyntheticAssuranceMode },
        { "OperatorApprovalVerifier.Unavailable", OperatorApprovalVerifier.UnavailableAssurance, OperatorApprovalVerifier.UnavailableAssuranceMode },
        { "PlatformOperatorPolicy.Synthetic", PlatformOperatorPolicy.SyntheticAssurance, PlatformOperatorPolicy.SyntheticAssuranceMode },
        { "PlatformOperatorPolicy.Unavailable", PlatformOperatorPolicy.UnavailableAssurance, PlatformOperatorPolicy.UnavailableAssuranceMode },
        { "DPlusRecoveryApprovalVerifier.Synthetic", DPlusRecoveryApprovalVerifier.SyntheticAssurance, DPlusRecoveryApprovalVerifier.SyntheticAssuranceMode },
    };

    [Theory]
    [MemberData(nameof(AssuranceConstants))]
    public void EveryAssuranceConstantHasItsExplicitMode(string producer, string assurance, string mode)
    {
        Assert.Contains(mode, AssuranceModes.All);

        // The deprecated English still opens with the mode it explains (consistency of the two; nothing reads the English for the mode).
        Assert.True(assurance.StartsWith(mode + " (", StringComparison.Ordinal), producer);
    }

    [Fact]
    public void TheMappingIsPinned()
    {
        Assert.Equal(AssuranceModes.SyntheticDevelopment, OperatorApprovalVerifier.SyntheticAssuranceMode);
        Assert.Equal(AssuranceModes.None, OperatorApprovalVerifier.UnavailableAssuranceMode);
        Assert.Equal(AssuranceModes.SyntheticDevelopment, PlatformOperatorPolicy.SyntheticAssuranceMode);
        Assert.Equal(AssuranceModes.None, PlatformOperatorPolicy.UnavailableAssuranceMode);
        Assert.Equal(AssuranceModes.SyntheticDevelopment, DPlusRecoveryApprovalVerifier.SyntheticAssuranceMode);
        Assert.Equal(["SyntheticDevelopment", "None"], AssuranceModes.All);
    }

    [Fact]
    public void EachProducerStatesTheModeOfItsCurrentAssurance()
    {
        var unavailableVerifier = OperatorApprovalVerifier.Unavailable;
        Assert.Equal((OperatorApprovalVerifier.UnavailableAssurance, AssuranceModes.None), (unavailableVerifier.Assurance, unavailableVerifier.AssuranceMode));

        var unavailablePolicy = PlatformOperatorPolicy.Unavailable;
        Assert.Equal((PlatformOperatorPolicy.UnavailableAssurance, AssuranceModes.None), (unavailablePolicy.Assurance, unavailablePolicy.AssuranceMode));

        var syntheticPolicy = PlatformOperatorPolicy.Create(new PlatformOperatorOptions { Mode = PlatformOperatorPolicy.SyntheticMode }, "Testing");
        Assert.Equal((PlatformOperatorPolicy.SyntheticAssurance, AssuranceModes.SyntheticDevelopment), (syntheticPolicy.Assurance, syntheticPolicy.AssuranceMode));
    }
}
