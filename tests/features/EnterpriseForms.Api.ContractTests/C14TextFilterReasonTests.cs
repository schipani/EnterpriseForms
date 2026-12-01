using System.Text.RegularExpressions;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Audit.Explorer;
using EnterpriseForms.Application.Features.Dashboard;
using EnterpriseForms.Application.Features.Identity.MemberDirectory;
using EnterpriseForms.Application.Features.SecurityOperations.Incidents;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C14 (design §3.3): a <c>FILTER_VALUE_INVALID</c> refusal names its filter as a code. <see cref="ErrorReason.Code"/> drops a value
/// that is not code-shaped, so an English phrase ("form access filter") would silently lose the parameter; every list filter therefore
/// passes a camelCase filter code (handoff <c>be-text-codes.md</c>), and every literal code value in the business sources is code-shaped.
/// </summary>
public sealed partial class C14TextFilterReasonTests
{
    private static readonly RequestContext Caller = new(Guid.CreateVersion7(), Guid.CreateVersion7(), "https://issuer.test", "subject", "Caller", "assertion", Guid.CreateVersion7());

    private static void AssertFilter(BusinessException error, string filter)
    {
        Assert.Equal(("INVALID_REQUEST", "FILTER_VALUE_INVALID"), (error.ErrorCode, error.Reason?.ReasonCode));
        var parameter = Assert.Single(error.Reason!.Parameters, p => p.Name == "filter");
        Assert.Equal(filter, parameter.Value);
        Assert.Matches(ValueCodePattern(), filter);
    }

    [Theory]
    [InlineData("everything", null, "formAccess")]
    [InlineData(null, "archived", "formStatus")]
    public async Task DashboardFormFiltersNameTheirFilter(string? access, string? status, string filter)
    {
        // Validation precedes every dependency, so the handler needs none here.
        var handlers = new DashboardSectionHandlers(null!, null!, null!, null!, TimeProvider.System);
        AssertFilter(await Assert.ThrowsAsync<BusinessException>(() => handlers.FormsAsync(Caller, null, access, status, null, null, CancellationToken.None)), filter);
    }

    [Fact]
    public void TheDashboardUploadStatusFilterNamesItsFilter() =>
        AssertFilter(Assert.Throws<BusinessException>(() => DashboardSectionHandlers.StatesOfGroup("Sideways")), "uploadStatus");

    [Theory]
    [InlineData("Emperor", null, null, "role")]
    [InlineData(null, "Sometimes", null, "signInStatus")]
    [InlineData(null, null, "Frozen", "membershipState")]
    public async Task MemberDirectoryFiltersNameTheirFilter(string? role, string? signInStatus, string? membershipState, string filter)
    {
        var handler = new GetMemberDirectoryHandler(null!, null!, null!, null!);
        AssertFilter(await Assert.ThrowsAsync<BusinessException>(() => handler.GetAsync(Caller, new MemberDirectoryQuery(null, role, signInStatus, null, null, membershipState), CancellationToken.None)), filter);
    }

    [Theory]
    [InlineData("Alien", null, null, "incidentType")]
    [InlineData(null, "Apocalyptic", null, "severity")]
    [InlineData(null, null, "Forgotten", "status")]
    public void SecurityIncidentFiltersNameTheirFilter(string? type, string? severity, string? status, string filter) =>
        AssertFilter(Assert.Throws<BusinessException>(() => SecurityIncidentHandlers.Normalize(null, type, severity, status, null, null, null)), filter);

    [Theory]
    [InlineData("not an action", null, null, null, "action")]
    [InlineData(null, "Not A Word", null, null, "category")]
    [InlineData(null, null, "?", null, "outcome")]
    [InlineData(null, null, null, "Entity Type", "entityType")]
    public void AuditExplorerFiltersNameTheirFilter(string? action, string? category, string? outcome, string? entityType, string filter) =>
        AssertFilter(Assert.Throws<BusinessException>(() => AuditExplorerHandlers.Normalize(null, null, null, action, category, outcome, entityType, null, null, null, null, null)), filter);

    /// <summary>A literal value given to <c>ErrorReason.Code</c> anywhere in the business sources must be code-shaped (otherwise it is dropped).</summary>
    [Fact]
    public void EveryLiteralCodeValueIsCodeShaped()
    {
        var sources = C14TextCodeScanner.ReadSources(RepositoryPaths.Root, Path.Combine("src", "backend"));
        var literals = sources.SelectMany(s => CodeLiteral().Matches(s.Value).Select(m => (File: s.Key, Value: m.Groups["value"].Value))).ToList();
        Assert.NotEmpty(literals);
        var malformed = literals.Where(l => !ValueCodePattern().IsMatch(l.Value)).Select(l => $"{l.File}: \"{l.Value}\"").ToList();
        Assert.True(malformed.Count == 0, "ErrorReason.Code literals that are not code-shaped (they would be dropped): " + string.Join("; ", malformed));
    }

    /// <summary>The same shape as <c>ErrorReason.ValueCodePattern</c>.</summary>
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_.\\-]{0,99}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValueCodePattern();

    [GeneratedRegex("""\.Code\(\s*"[A-Za-z][A-Za-z0-9]*"\s*,\s*"(?<value>[^"]*)"\s*\)""", RegexOptions.CultureInvariant)]
    private static partial Regex CodeLiteral();
}
