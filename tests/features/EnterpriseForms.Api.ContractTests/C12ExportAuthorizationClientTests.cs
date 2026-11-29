using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Application.Features.Search.FieldSearchPolicy;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Infrastructure.Authority;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C12 WP1: the business side of the export permission and the export-authorization port. The handler relays
/// <c>UpdateRecordExporters</c> (users only, administer_security pre-check, step-up marker only on request) and audits counts only; the
/// HTTP adapter calls the private Authority routes with the user's assertion, except workload revocation and the signing keys.
/// </summary>
public sealed class C12ExportAuthorizationClientTests
{
    private static readonly Guid Organization = Guid.CreateVersion7();
    private static readonly Guid Form = Guid.CreateVersion7();
    private static readonly Guid Administrator = Guid.CreateVersion7();
    private static readonly RequestContext Context = new(Organization, Administrator, "https://issuer.invalid", "subject", "Admin", "the-user-assertion", Guid.CreateVersion7());
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static T Create<T>(Func<MethodInfo, object?[], object?> handler)
        where T : class
    {
        var proxy = DispatchProxy.Create<T, Forwarder<T>>();
        ((Forwarder<T>)(object)proxy).Handler = handler;
        return proxy;
    }

    private static (FieldSearchPolicyHandlers Handlers, List<SecurityCommandRequest> Commands, List<AuditEvent> Audit) Handlers(bool administerSecurity)
    {
        var commands = new List<SecurityCommandRequest>();
        var audit = new List<AuditEvent>();
        var authority = Create<IAuthorizationAuthorityClient>((method, args) => method.Name switch
        {
            nameof(IAuthorizationAuthorityClient.CheckPermissionAsync) => Task.FromResult(new PermissionDecision(administerSecurity && ((PermissionCheckRequest)args[1]!).RequestedAction == ProtectedAction.AdministerSecurity, null, 11, 11, null, Guid.CreateVersion7())),
            nameof(IAuthorizationAuthorityClient.SubmitSecurityCommandAsync) => Submitted(commands, (SecurityCommandRequest)args[1]!),
            _ => throw new NotSupportedException(method.Name),
        });
        var store = Create<IBusinessStore>((method, _) => method.Name == nameof(IBusinessStore.BeginScopeAsync)
            ? Task.FromResult(Create<IBusinessScope>((m, args) => m.Name switch
            {
                nameof(IBusinessScope.AddAuditEvent) => Capture(audit, (AuditEvent)args[0]!),
                nameof(IBusinessScope.CommitAsync) => Task.CompletedTask,
                nameof(IAsyncDisposable.DisposeAsync) => ValueTask.CompletedTask,
                _ => throw new NotSupportedException(m.Name),
            }))
            : throw new NotSupportedException(method.Name));
        var policy = Create<IFieldSearchPolicyAuthority>((method, _) => throw new NotSupportedException(method.Name));
        return (new FieldSearchPolicyHandlers(store, authority, policy, new AuthorityCommandAwaiter(authority, TimeProvider.System), TimeProvider.System), commands, audit);
    }

    private static Task<SecurityCommandResult> Submitted(List<SecurityCommandRequest> sink, SecurityCommandRequest request)
    {
        sink.Add(request);
        return Task.FromResult(new SecurityCommandResult(Guid.CreateVersion7(), SecurityCommandStatus.Effective, 12, 12, "Ready", null, Guid.CreateVersion7()));
    }

    private static object? Capture(List<AuditEvent> sink, AuditEvent entry)
    {
        sink.Add(entry);
        return null;
    }

    [Fact]
    public async Task RecordExportersAreRelayedAsAUserOnlyCommandWithStepUpOnlyWhenRequested()
    {
        var (handlers, commands, audit) = Handlers(administerSecurity: true);
        var exporter = Guid.CreateVersion7();
        var revoked = Guid.CreateVersion7();
        await handlers.UpdateRecordExportersAsync(Context, Form, new UpdateRecordExportersRequest([exporter], [revoked], UseDevelopmentStepUp: true), Ct);
        await handlers.UpdateRecordExportersAsync(Context, Form, new UpdateRecordExportersRequest([exporter], null), Ct);

        Assert.Equal(2, commands.Count);
        var withStepUp = commands[0];
        Assert.Equal(SecurityCommandKind.UpdateRecordExporters, withStepUp.CommandKind);
        Assert.Equal(new ResourceReference(ProtectedResourceKind.FormDefinition, Form), withStepUp.Resource);
        Assert.Equal(11, withStepUp.ExpectedAuthorizationRevision);
        var payload = withStepUp.CommandPayload;
        Assert.Equal(Form, payload.GetProperty("form_definition_id").GetGuid());
        Assert.Equal([exporter], payload.GetProperty("grant_user_ids").EnumerateArray().Select(e => e.GetGuid()));
        Assert.Equal([revoked], payload.GetProperty("revoke_user_ids").EnumerateArray().Select(e => e.GetGuid()));
        Assert.Equal("synthetic-development-step-up", payload.GetProperty("step_up_evidence").GetString());
        Assert.False(payload.TryGetProperty("grant_team_ids", out _));
        Assert.False(commands[1].CommandPayload.TryGetProperty("step_up_evidence", out _));
        Assert.Empty(commands[1].CommandPayload.GetProperty("revoke_user_ids").EnumerateArray());

        var entry = audit[0];
        Assert.Equal(AuditActions.RecordExportersChanged, entry.EventAction);
        Assert.Contains("\"grantUsers\":1", entry.EventMetadataJson, StringComparison.Ordinal);
        Assert.Contains("\"revokeUsers\":1", entry.EventMetadataJson, StringComparison.Ordinal);
        Assert.DoesNotContain(exporter.ToString("D"), entry.EventMetadataJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OnlySecurityAdministratorsReachTheCommand()
    {
        var (handlers, commands, audit) = Handlers(administerSecurity: false);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => handlers.UpdateRecordExportersAsync(Context, Form, new UpdateRecordExportersRequest([Guid.CreateVersion7()], [], true), Ct));
        Assert.Equal(403, refused.HttpStatusCode);
        Assert.Empty(commands);
        Assert.Empty(audit);
    }

    /// <summary>C12 review finding 15: the current exporters come from the Authority (users only), with display names from the directory; 403 and one 404.</summary>
    [Fact]
    public async Task RecordExportersAreListedFromTheAuthorityForSecurityAdministratorsOnly()
    {
        var exporter = Guid.CreateVersion7();
        var unknown = Guid.CreateVersion7();
        Func<RecordExportersQuery, AuthorityRecordExporters> answer = q => new AuthorityRecordExporters(q.FormDefinitionId, [exporter, unknown], 12, Guid.CreateVersion7());
        var queries = new List<RecordExportersQuery>();
        var exporters = Create<IRecordExportersAuthority>((method, args) =>
        {
            queries.Add((RecordExportersQuery)args[1]!);
            return Task.FromResult(answer((RecordExportersQuery)args[1]!));
        });
        var store = Create<IBusinessStore>((method, _) => method.Name == nameof(IBusinessStore.BeginScopeAsync)
            ? Task.FromResult(Create<IBusinessScope>((m, _) => m.Name switch
            {
                nameof(IBusinessScope.GetUsersAsync) => Task.FromResult(new List<Domain.Features.Identity.User> { new() { UserId = exporter, TenantId = Organization, DisplayName = "Erin Exporter" } }),
                nameof(IAsyncDisposable.DisposeAsync) => ValueTask.CompletedTask,
                _ => throw new NotSupportedException(m.Name),
            }))
            : throw new NotSupportedException(method.Name));
        var authority = Create<IAuthorizationAuthorityClient>((method, _) => throw new NotSupportedException(method.Name));
        var handlers = new FieldSearchPolicyHandlers(store, authority, Create<IFieldSearchPolicyAuthority>((method, _) => throw new NotSupportedException(method.Name)),
            new AuthorityCommandAwaiter(authority, TimeProvider.System), TimeProvider.System, exporters);

        var listed = await handlers.GetRecordExportersAsync(Context, Form, Ct);
        Assert.Equal(Form, listed.FormDefinitionId);
        Assert.Equal([("User", exporter, "Erin Exporter"), ("User", unknown, unknown.ToString("D"))], listed.Exporters.Select(e => (e.SubjectKind, e.SubjectId, e.DisplayName)));
        Assert.Equal(new RecordExportersQuery(Organization, Form), queries.Single());

        answer = _ => throw new AuthorityClientException("FORBIDDEN", 403, false);
        Assert.Equal(403, (await Assert.ThrowsAsync<BusinessException>(() => handlers.GetRecordExportersAsync(Context, Form, Ct))).HttpStatusCode);
        answer = _ => throw new AuthorityClientException("NOT_FOUND", 404, false);
        Assert.Equal(("NOT_FOUND", 404), await Assert.ThrowsAsync<BusinessException>(() => handlers.GetRecordExportersAsync(Context, Guid.CreateVersion7(), Ct)) is { } missing ? (missing.ErrorCode, missing.HttpStatusCode) : default);

        // The HTTP adapter calls the private route with the user's assertion.
        var handler = new Recorder(_ => $$"""{"form_definition_id":"{{Form}}","user_ids":["{{exporter}}"],"authorization_revision":12,"correlation_id":"{{Guid.CreateVersion7()}}"}""");
        var client = Client(handler);
        Assert.IsAssignableFrom<IRecordExportersAuthority>(client);
        Assert.Equal([exporter], (await client.GetRecordExportersAsync(Context.ToDelegatedUser(), new RecordExportersQuery(Organization, Form), Ct)).UserIds);
        Assert.Equal((HttpMethod.Post, "/internal/v1/record-exporters", true), handler.Requests.Select(r => (r.Method, r.Path, r.Assertion)).Single());
    }

    // ---- the HTTP adapter ----

    private const string WorkloadKey = "d29ya2xvYWQtZGV2LW9ubHktc2hhcmVkLWtleS0wMDAwMDAwMDAwMA==";
    private const string AuthorityBase = "http://authority.invalid:8080";

    private sealed class Recorder(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, bool Assertion, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, request.RequestUri!.AbsolutePath, request.Headers.Contains("X-Delegated-User-Assertion"), body));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(respond(request), Encoding.UTF8, "application/json") };
        }
    }

    private static AuthorityHttpClient Client(HttpMessageHandler handler)
    {
        var services = new ServiceCollection();
        services.AddHttpClient(AuthorityHttpClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler);
        var factory = services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
        return new AuthorityHttpClient(factory, Options.Create(new AuthorityClientOptions { BaseAddress = AuthorityBase, WorkloadIssuer = "enterpriseforms-business-api", WorkloadAudience = "authorization-authority", WorkloadSharedKeyBase64 = WorkloadKey }), TimeProvider.System);
    }

    [Fact]
    public async Task TheExportPortCallsThePrivateRoutesWithTheAssertionExceptForWorkloadCalls()
    {
        var job = Guid.CreateVersion7();
        var authorization = Guid.CreateVersion7();
        var download = Guid.CreateVersion7();
        var record = Guid.CreateVersion7();
        var handler = new Recorder(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p.EndsWith("/resolve", StringComparison.Ordinal) => $$"""{"mode":"Submit","export_authorization_id":"{{authorization}}","export_job_id":"{{job}}","records":[{"form_record_id":"{{record}}","form_definition_id":"{{Form}}","committed_operation_id":"{{Guid.CreateVersion7()}}","committed_content_revision":3,"parent_form_record_id":null}],"form_definition_ids":["{{Form}}"],"fields":[],"scope_digest_hex":"{{new string('a', 64)}}","record_set_digest_hex":"{{new string('b', 64)}}","scope_expires_on":null,"generation_deadline_on":"2026-11-29T00:00:00Z","authorization_revision":7,"correlation_id":"{{Guid.CreateVersion7()}}"}""",
            var p when p.EndsWith("/signing-keys", StringComparison.Ordinal) => """{"algorithm":"ES256","domain":"EnterpriseForms/ExportManifestSeal/v1","signing_available":false,"keys":[]}""",
            var p when p.EndsWith("/revoke", StringComparison.Ordinal) => $$"""{"export_authorization_id":"{{authorization}}","export_job_id":"{{job}}","revoked_on":"2026-11-28T00:00:00Z","reason_code":"EXPIRED","already_revoked":false,"correlation_id":"{{Guid.CreateVersion7()}}"}""",
            _ => "{}",
        });
        var client = Client(handler);
        Assert.IsAssignableFrom<IExportAuthorizationAuthority>(client);
        var user = Context.ToDelegatedUser();
        var session = Convert.ToBase64String(new byte[32]);

        var resolution = await client.ResolveAsync(user, new AuthorityExportScopeRequest(Organization, session, AuthorityExportResolveModes.Submit, job, "AuthorizedProjection", "JsonArchive", "Form", Form, null, false, true, null, "America/Toronto", "synthetic-development-step-up"), Ct);
        Assert.Equal(authorization, resolution.ExportAuthorizationId);
        Assert.Equal(record, Assert.Single(resolution.Records).FormRecordId);
        await IgnoreAsync(() => client.CheckAsync(user, authorization, new AuthorityExportCheckRequest(Organization, session, AuthorityExportCheckPurposes.Generation), Ct));
        await IgnoreAsync(() => client.BindPublicationAsync(user, authorization, new AuthorityBindExportPublicationRequest(Organization, session, "e30=", [new AuthorityExportArtifactPart(1, Guid.CreateVersion7(), new string('c', 64))]), Ct));
        await IgnoreAsync(() => client.IssueDownloadAuthorizationAsync(user, authorization, new AuthorityIssueExportDownloadRequest(Organization, session), Ct));
        await IgnoreAsync(() => client.ConsumeDownloadAuthorizationAsync(user, authorization, download, new AuthorityConsumeExportDownloadRequest(Organization, session), Ct));
        await client.RevokeAsync(user, new AuthorityRevokeExportRequest(Organization, authorization, null, "CANCELLED"), Ct);
        var workload = await client.RevokeAsWorkloadAsync(new AuthorityRevokeExportRequest(Organization, null, job, "EXPIRED"), Ct);
        Assert.Equal("EXPIRED", workload.ReasonCode);
        Assert.False((await client.GetSigningKeysAsync(Ct)).SigningAvailable);

        var prefix = "/internal/v1/export-authorizations";
        Assert.Equal(
            [
                (HttpMethod.Post, prefix + "/resolve", true),
                (HttpMethod.Post, $"{prefix}/{authorization:D}/check/generation", true),
                (HttpMethod.Post, $"{prefix}/{authorization:D}/publication", true),
                (HttpMethod.Post, $"{prefix}/{authorization:D}/download-authorizations", true),
                (HttpMethod.Post, $"{prefix}/{authorization:D}/download-authorizations/{download:D}/consume", true),
                (HttpMethod.Post, prefix + "/revoke", true),
                (HttpMethod.Post, prefix + "/revoke", false),
                (HttpMethod.Get, prefix + "/signing-keys", false),
            ],
            handler.Requests.Select(r => (r.Method, r.Path, r.Assertion)));
        using var body = JsonDocument.Parse(handler.Requests[0].Body);
        Assert.Equal("America/Toronto", body.RootElement.GetProperty("presentation_iana_time_zone_id").GetString());
        Assert.Equal("Submit", body.RootElement.GetProperty("mode").GetString());
        Assert.Equal(job, body.RootElement.GetProperty("export_job_id").GetGuid());
    }

    /// <summary>
    /// CodeQL alert #10 (C-168 precedent): the business client chooses the Authority check route from its own trusted purpose; the body
    /// never carries a purpose, and only the download route carries the download authorization id.
    /// </summary>
    [Fact]
    public async Task EachCheckPurposeUsesItsOwnAuthorityRouteAndNoBodyCarriesAPurpose()
    {
        var authorization = Guid.CreateVersion7();
        var download = Guid.CreateVersion7();
        var handler = new Recorder(_ => "{}");
        var client = Client(handler);
        var user = Context.ToDelegatedUser();
        var session = Convert.ToBase64String(new byte[32]);

        await IgnoreAsync(() => client.CheckAsync(user, authorization, new AuthorityExportCheckRequest(Organization, session, AuthorityExportCheckPurposes.Generation), Ct));
        await IgnoreAsync(() => client.CheckAsync(user, authorization, new AuthorityExportCheckRequest(Organization, session, AuthorityExportCheckPurposes.Publication), Ct));
        await IgnoreAsync(() => client.CheckAsync(user, authorization, new AuthorityExportCheckRequest(Organization, session, AuthorityExportCheckPurposes.PublishedRead), Ct));
        await IgnoreAsync(() => client.CheckAsync(user, authorization, new AuthorityExportCheckRequest(Organization, session, AuthorityExportCheckPurposes.Download, download), Ct));

        var prefix = $"/internal/v1/export-authorizations/{authorization:D}/check/";
        Assert.Equal([prefix + "generation", prefix + "publication", prefix + "published-read", prefix + "download"], handler.Requests.Select(r => r.Path));
        Assert.All(handler.Requests, r => Assert.True(r.Assertion));
        for (var i = 0; i < handler.Requests.Count; i++)
        {
            using var body = JsonDocument.Parse(handler.Requests[i].Body);
            var names = body.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(i == 3 ? ["export_download_authorization_id", "organization_id", "session_digest_base64"] : ["organization_id", "session_digest_base64"], names);
            Assert.Equal(Organization, body.RootElement.GetProperty("organization_id").GetGuid());
            if (i == 3)
            {
                Assert.Equal(download, body.RootElement.GetProperty("export_download_authorization_id").GetGuid());
            }
        }

        // Inconsistent purposes are refused before any request: a download check without its authorization id, another check with one,
        // and an unknown purpose.
        handler.Requests.Clear();
        await Assert.ThrowsAsync<ArgumentException>(() => client.CheckAsync(user, authorization, new AuthorityExportCheckRequest(Organization, session, AuthorityExportCheckPurposes.Download), Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => client.CheckAsync(user, authorization, new AuthorityExportCheckRequest(Organization, session, AuthorityExportCheckPurposes.Generation, download), Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => client.CheckAsync(user, authorization, new AuthorityExportCheckRequest(Organization, session, "Anything"), Ct));
        Assert.Empty(handler.Requests);
    }

    private static async Task IgnoreAsync(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (Exception ex) when (ex is JsonException or AuthorityClientException or NullReferenceException)
        {
            // The stub answers "{}"; only the outgoing request is asserted here.
        }
    }
}
