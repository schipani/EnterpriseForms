using System.Text.Json;
using AuthorizationAuthority.Contracts.V1;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C14 phase 4 (R-CONSOLE-2, design §3.3): the Authority's and the Platform Console BFF's display statements carry codes — consequence and
/// warning items, key custody detail codes, the attestation coverage code, assurance modes and the BFF notice codes — and every code is
/// listed in the handoff file with an English meaning.
/// </summary>
public sealed class C14TextAuthorityCodesTests
{
    private const string Section = "## Authority and Platform Console text codes (phase 4, R-CONSOLE-2)";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static readonly string[] BffCodes = ["DEVELOPMENT_OPERATORS_SYNTHETIC"];

    private static readonly string[] AttestationReasons =
    [
        AuthorizationAuthority.Domain.Features.Catalogue.ProtectionAttestationReasons.Quarantined, AuthorizationAuthority.Domain.Features.Catalogue.ProtectionAttestationReasons.Unverified,
        AuthorizationAuthority.Domain.Features.Catalogue.ProtectionAttestationReasons.NotYetCensused, AuthorizationAuthority.Domain.Features.Catalogue.ProtectionAttestationReasons.OldFormRemaining,
        AuthorizationAuthority.Domain.Features.Catalogue.ProtectionAttestationReasons.EnvelopeIssues, AuthorizationAuthority.Domain.Features.Catalogue.ProtectionAttestationReasons.SearchApprovalActive,
    ];

    [Fact]
    public void EveryAuthorityAndConsoleCodeIsListedWithAnEnglishMeaning()
    {
        var listed = Rows().Where(r => r.Count >= 5 && r[3].Length > 0).Select(r => r[0]).ToHashSet(StringComparer.Ordinal);
        var expected = AuthorityTextCodes.All.Concat([AssuranceModes.SyntheticDevelopment, AssuranceModes.None]).Concat(BffCodes).Concat(AttestationReasons).ToList();
        var missing = expected.Where(c => !listed.Contains(c)).ToList();
        Assert.True(missing.Count == 0, "missing from the handoff section: " + string.Join(", ", missing));
        Assert.Equal(AuthorityTextCodes.All.Count, AuthorityTextCodes.All.Distinct(StringComparer.Ordinal).Count());
        Assert.All(AuthorityTextCodes.All, c => Assert.True(C14TextCodeScanner.IsCode(c), c));
    }

    [Fact]
    public void AssuranceModesAndCodedItemsAreSerializedBesideTheEnglish()
    {
        var profile = new PlatformOperatorProfile(null!, "SyntheticDevelopment", "SyntheticDevelopment (development-only operator keys; not two-human approval evidence)", [], 2, null!, Guid.Empty,
            EvidenceAssuranceMode: AssuranceModes.SyntheticDevelopment);
        Assert.Contains("\"evidenceAssuranceMode\":\"SyntheticDevelopment\"", JsonSerializer.Serialize(profile, WebJson), StringComparison.Ordinal);

        var item = CodedText.Of(AuthorityTextCodes.FewerThanRecommendedOwners, ("count", 2), ("recommended", 3));
        Assert.Equal("{\"code\":\"FEWER_THAN_RECOMMENDED_OWNERS\",\"parameters\":{\"count\":2,\"recommended\":3}}", JsonSerializer.Serialize(item, WebJson));

        var custody = new OrganizationOnboardingKeyCustody("org-key", "Unavailable", "the signing provider cannot be reached", AuthorityTextCodes.SigningProviderUnreachable);
        Assert.Contains("\"detailCode\":\"SIGNING_PROVIDER_UNREACHABLE\"", JsonSerializer.Serialize(custody, WebJson), StringComparison.Ordinal);

        // The BFF reads the mode the Authority stated from its JSON (a constructor value, never recomputed from the English).
        var roundTrip = JsonSerializer.Deserialize<PlatformOperatorProfile>(JsonSerializer.Serialize(profile, WebJson), WebJson)!;
        Assert.Equal("SyntheticDevelopment", roundTrip.EvidenceAssuranceMode);
        var unstated = JsonSerializer.Deserialize<PlatformOperatorProfile>(JsonSerializer.Serialize(profile with { EvidenceAssuranceMode = null }, WebJson), WebJson)!;
        Assert.Null(unstated.EvidenceAssuranceMode);
    }

    [Fact]
    public void ProducersEmitTheCodesBesideTheirEnglish()
    {
        static string Source(params string[] path) => File.ReadAllText(Path.Combine([RepositoryPaths.Root, .. path]));
        var membership = Source("src", "authority", "AuthorizationAuthority.Application", "Features", "Membership", "MembershipProvisioningService.cs");
        Assert.Contains("ConsequenceItems(state, request, RegisteredApproversRequirement(", membership, StringComparison.Ordinal);
        Assert.Contains("MembershipProvisioningService.ConsequenceItems(", Source("src", "authority", "AuthorizationAuthority.Application", "Features", "PlatformOperators", "PlatformMembershipApprovalService.cs"), StringComparison.Ordinal);
        Assert.Contains("correlationId, consequenceItems);", Source("src", "authority", "AuthorizationAuthority.Application", "Features", "OperatorPlane", "SecurityAdministratorProvisioningService.cs"), StringComparison.Ordinal);
        var onboarding = Source("src", "authority", "AuthorizationAuthority.Application", "Features", "OrganizationOnboarding", "OrganizationOnboardingService.cs");
        Assert.Equal(3, CountOf(onboarding, "correlationId, warningItems);"));
        Assert.Contains("inspection.Detail, inspection.DetailCode)", onboarding, StringComparison.Ordinal);
        Assert.Equal(3, CountOf(Source("src", "authority", "AuthorizationAuthority.Application", "Features", "OrganizationOnboarding", "OwnerRecoveryService.cs"), "correlationId, warningItems);"));
        // Assurance modes are stated by their producer (design §3.3 invariant 2), including on the records whose mode parameter is optional.
        var platformFeatures = new[] { "src", "authority", "AuthorizationAuthority.Application", "Features", "PlatformOperators" };
        Assert.Contains("correlationId, EvidenceAssuranceMode: policy.AssuranceMode);", Source([.. platformFeatures, "PlatformOperatorRegistryService.cs"]), StringComparison.Ordinal);
        var approvals = Source([.. platformFeatures, "PlatformMembershipApprovalService.cs"]);
        Assert.Equal(2, CountOf(approvals, "policy.Assurance, correlationId, EvidenceAssuranceMode: policy.AssuranceMode);")); // request page and decision
        Assert.Contains("EvidenceAssuranceMode: policy.AssuranceMode,", approvals, StringComparison.Ordinal);
        Assert.Contains("(\"assuranceMode\", policy.AssuranceMode)", approvals, StringComparison.Ordinal);
        Assert.Contains("(\"assuranceMode\", assuranceMode)", membership, StringComparison.Ordinal);
        var authoritySources = Directory.EnumerateFiles(Path.Combine(RepositoryPaths.Root, "src", "authority"), "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(RepositoryPaths.Root, "src", "platform-console"), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        Assert.DoesNotContain(authoritySources, f => File.ReadAllText(f).Contains("AssuranceModes.Of(", StringComparison.Ordinal));

        var session = Source("src", "platform-console", "EnterpriseForms.PlatformConsole", "Features", "Session", "SessionEndpoints.cs");
        Assert.Contains("profile.EvidenceAssurance, profile.EvidenceAssuranceMode,", session, StringComparison.Ordinal);
        Assert.Contains("EnvironmentNoticeCode = \"DEVELOPMENT_OPERATORS_SYNTHETIC\"", session, StringComparison.Ordinal);
        Assert.Contains("AuthenticationModeCode = \"SyntheticDevelopment\"", session, StringComparison.Ordinal);
    }

    private static int CountOf(string text, string needle) => (text.Length - text.Replace(needle, string.Empty, StringComparison.Ordinal).Length) / needle.Length;

    private static List<List<string>> Rows()
    {
        var lines = File.ReadAllLines(Path.Combine(RepositoryPaths.Root, "docs", "architecture", "c14-handoff", "be-text-codes.md"));
        var start = Array.FindIndex(lines, l => l.TrimEnd() == Section);
        Assert.True(start >= 0, "the handoff file has no Authority section");
        var rows = new List<List<string>>();
        for (var i = start + 1; i < lines.Length && !lines[i].StartsWith("## ", StringComparison.Ordinal); i++)
        {
            var line = lines[i].Trim();
            if (line.StartsWith("| `", StringComparison.Ordinal))
            {
                rows.Add(line.Trim('|').Split('|').Select(c => c.Trim().Trim('`').Trim()).ToList());
            }
        }

        return rows;
    }
}
