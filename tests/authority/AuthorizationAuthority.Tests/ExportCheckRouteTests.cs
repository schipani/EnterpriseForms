using System.Text.Json;
using AuthorizationAuthority.Api.Composition;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Exports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C12 (CodeQL alert #10, <c>cs/user-controlled-bypass</c>; remediated by code change on the C-168 precedent): the export check
/// purpose is server-determined. There is one Authority route per purpose; no request body carries a purpose, an extra <c>purpose</c>
/// property is ignored without changing behaviour, and a generation (or publication, published-read) check can never satisfy a download
/// check or be satisfied by a download authorization.
/// </summary>
public sealed class ExportCheckRouteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(ExportWorld World, Guid ExportAuthorizationId)> PublishedAsync()
    {
        var w = new ExportWorld();
        var parent = w.AddRecord(w.FormA);
        w.AddRecord(w.FormB, parent: parent.FormRecordId);
        w.AllowExport(w.FormA, w.Owner);
        w.AllowExport(w.FormB, w.Owner);
        var resolution = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.ListScope(ExportResolveModes.Submit, [parent.FormRecordId]), Guid.CreateVersion7(), Ct);
        var id = resolution.ExportAuthorizationId!.Value;
        await w.Service.BindPublicationAsync(ExportWorld.Actor(w.Owner), id, w.Bind(w.Manifest(resolution, w.Owner), w.Owner), Guid.CreateVersion7(), Ct);
        return (w, id);
    }

    [Fact]
    public void NoCheckRequestTypeCarriesAPurposeAndOnlyTheDownloadTypeCarriesADownloadAuthorization()
    {
        foreach (var type in new[] { typeof(ExportAuthorizationCheckRequest), typeof(ExportDownloadCheckRequest) })
        {
            Assert.DoesNotContain(type.GetProperties(), p => p.Name.Contains("Purpose", StringComparison.Ordinal));
        }

        Assert.DoesNotContain(typeof(ExportAuthorizationCheckRequest).GetProperties(), p => p.Name == nameof(ExportDownloadCheckRequest.ExportDownloadAuthorizationId));
        Assert.Equal(typeof(Guid), typeof(ExportDownloadCheckRequest).GetProperty(nameof(ExportDownloadCheckRequest.ExportDownloadAuthorizationId))!.PropertyType);
    }

    [Fact]
    public void TheInternalContractHasOneCheckRoutePerPurposeAndNoPurposeInAnyBody()
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(RepositoryRoot("contracts", "openapi", "authorization-authority-internal-v1.json")));
        var paths = document.RootElement.GetProperty("paths").EnumerateObject().Select(p => p.Name).Where(p => p.StartsWith("/internal/v1/export-authorizations/", StringComparison.Ordinal)).ToList();
        Assert.Equal(
            ["/check/download", "/check/generation", "/check/publication", "/check/published-read"],
            paths.Where(p => p.Contains("/check", StringComparison.Ordinal)).Select(p => p[p.IndexOf("/check", StringComparison.Ordinal)..]).Order(StringComparer.Ordinal).ToList());
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        Assert.DoesNotContain(schemas.GetProperty(nameof(ExportAuthorizationCheckRequest)).GetProperty("properties").EnumerateObject(), p => p.Name.Contains("purpose", StringComparison.Ordinal));
        Assert.DoesNotContain(schemas.GetProperty(nameof(ExportAuthorizationCheckRequest)).GetProperty("properties").EnumerateObject(), p => p.Name == "export_download_authorization_id");
        Assert.DoesNotContain(schemas.GetProperty(nameof(ExportDownloadCheckRequest)).GetProperty("properties").EnumerateObject(), p => p.Name.Contains("purpose", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnExtraPurposeInTheBodyIsIgnoredAndCannotTurnAGenerationCheckIntoADownloadCheck()
    {
        var (w, id) = await PublishedAsync();
        using var world = w;
        var actor = ExportWorld.Actor(w.Owner);
        var laterSession = w.NewSession(w.Owner);
        var download = await w.Service.IssueDownloadAuthorizationAsync(actor, id, new(w.Org, laterSession, HumanCommandStepUpGate.SyntheticStepUpEvidence), Guid.CreateVersion7(), Ct);
        await w.Service.ConsumeDownloadAuthorizationAsync(actor, id, download.ExportDownloadAuthorizationId, new(w.Org, laterSession), Guid.CreateVersion7(), Ct);

        // The download route, with its consumed download authorization from the later session: allowed.
        await w.Service.CheckDownloadAsync(actor, id, new(w.Org, laterSession, download.ExportDownloadAuthorizationId), Guid.CreateVersion7(), Ct);

        // A body claiming the download purpose, with the same download authorization, read as the generation route reads it.
        var options = new JsonSerializerOptions();
        AuthorityJson.Configure(options);
        var forged = $$"""{"organization_id":"{{w.Org}}","session_digest_base64":"{{laterSession}}","purpose":"Download","export_download_authorization_id":"{{download.ExportDownloadAuthorizationId}}"}""";
        var request = JsonSerializer.Deserialize<ExportAuthorizationCheckRequest>(forged, options)!;
        Assert.Equal(new ExportAuthorizationCheckRequest(w.Org, laterSession), request);

        // The generation and publication routes still require the generation binding: the later session (which holds only a download
        // authorization) is refused exactly as without the extra properties.
        Assert.Equal(ExportErrorCodes.ResumeRequired, (await Assert.ThrowsAsync<AuthorityException>(() => w.Service.CheckGenerationAsync(actor, id, request, Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.Equal(ExportErrorCodes.ResumeRequired, (await Assert.ThrowsAsync<AuthorityException>(() => w.Service.CheckGenerationAsync(actor, id, new(w.Org, laterSession), Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.Equal(ExportErrorCodes.ResumeRequired, (await Assert.ThrowsAsync<AuthorityException>(() => w.Service.CheckPublicationAsync(actor, id, request, Guid.CreateVersion7(), Ct))).ErrorCode);

        // An unknown purpose value is equally ignored: the bound session passes the generation check either way.
        var unknown = JsonSerializer.Deserialize<ExportAuthorizationCheckRequest>($$"""{"organization_id":"{{w.Org}}","session_digest_base64":"{{w.SessionOf(w.Owner)}}","purpose":"Anything"}""", options)!;
        await w.Service.CheckGenerationAsync(actor, id, unknown, Guid.CreateVersion7(), Ct);
    }

    [Fact]
    public async Task TheGenerationBindingCannotSatisfyADownloadCheck()
    {
        var (w, id) = await PublishedAsync();
        using var world = w;
        var actor = ExportWorld.Actor(w.Owner);
        var bound = w.SessionOf(w.Owner);

        // The generation-bound session passes the generation check, but the download route needs a consumed download authorization of
        // this export and session: none (empty), an unknown one, or an issued but unconsumed one is refused.
        await w.Service.CheckGenerationAsync(actor, id, new(w.Org, bound), Guid.CreateVersion7(), Ct);
        Assert.Equal(AuthorityErrorCodes.InvalidCommand, (await Assert.ThrowsAsync<AuthorityException>(() => w.Service.CheckDownloadAsync(actor, id, new(w.Org, bound, Guid.Empty), Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.Equal(ExportErrorCodes.DownloadAuthorizationInvalid, (await Assert.ThrowsAsync<AuthorityException>(() => w.Service.CheckDownloadAsync(actor, id, new(w.Org, bound, Guid.CreateVersion7()), Guid.CreateVersion7(), Ct))).ErrorCode);
        var issued = await w.Service.IssueDownloadAuthorizationAsync(actor, id, new(w.Org, bound, HumanCommandStepUpGate.SyntheticStepUpEvidence), Guid.CreateVersion7(), Ct);
        Assert.Equal(ExportErrorCodes.DownloadAuthorizationInvalid, (await Assert.ThrowsAsync<AuthorityException>(() => w.Service.CheckDownloadAsync(actor, id, new(w.Org, bound, issued.ExportDownloadAuthorizationId), Guid.CreateVersion7(), Ct))).ErrorCode);
    }

    private static string RepositoryRoot(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CLAUDE.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine([directory?.FullName ?? throw new InvalidOperationException("repository root not found"), .. parts]);
    }
}
