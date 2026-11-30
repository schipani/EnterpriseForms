using System.Net;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Infrastructure.Authority;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13 WP1: the business side of the import-authorization port. The HTTP adapter calls the private Authority routes with the user's
/// assertion, except the sweeper's workload revocation and evidence; bodies are snake_case and mirror the Authority contract; the two
/// import security commands exist on the business command-kind enum.
/// </summary>
public sealed class C13ImportAuthorizationClientTests
{
    private static readonly Guid Organization = Guid.CreateVersion7();
    private static readonly Guid Importer = Guid.CreateVersion7();
    private static readonly RequestContext Context = new(Organization, Importer, "https://issuer.invalid", "subject", "Importer", "the-user-assertion", Guid.CreateVersion7());
    private static readonly CancellationToken Ct = CancellationToken.None;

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
    public async Task TheImportPortCallsThePrivateRoutesWithTheAssertionExceptForWorkloadCalls()
    {
        var job = Guid.CreateVersion7();
        var authorization = Guid.CreateVersion7();
        var form = Guid.CreateVersion7();
        var version = Guid.CreateVersion7();
        var record = Guid.CreateVersion7();
        var digest = new string('a', 64);
        var result = $$"""{"import_authorization_id":"{{authorization}}","import_job_id":"{{job}}","dry_run_digest_hex":"{{digest}}","parts_digest_hex":"{{digest}}","job_seed_digest_hex":"{{digest}}","approved_item_set_digest_hex":"{{digest}}","owner_subject_kind":"User","owner_team_id":null,"form_versions":[{"form_definition_id":"{{form}}","form_version_id":"{{version}}","layout_digest_hex":"{{digest}}"}],"approved_item_count":1,"approved_document_entry_count":0,"approved_on":"2026-11-29T00:00:00Z","expires_on":"2026-11-30T00:00:00Z","session_rebind_count":0,"authorization_revision":7,"items":[{"item_ordinal":0,"row_number":1,"item_path":"r/1","parent_item_path":null,"form_definition_id":"{{form}}","form_version_id":"{{version}}","form_record_id":"{{record}}","parent_form_record_id":null,"form_relationship_definition_id":null,"item_candidate_digest_hex":"{{digest}}","document_entries":[],"registered":true}],"correlation_id":"{{Guid.CreateVersion7()}}"}""";
        var revocation = $$"""{"import_authorization_id":"{{authorization}}","import_job_id":"{{job}}","revoked_on":"2026-11-29T00:00:00Z","reason_code":"CANCELLED","already_revoked":false,"correlation_id":"{{Guid.CreateVersion7()}}"}""";
        var evidence = $$"""{"import_authorization_id":"{{authorization}}","import_job_id":"{{job}}","requested_by_user_id":"{{Importer}}","expires_on":"2026-11-30T00:00:00Z","revoked_on":null,"revocation_reason_code":null,"approved_item_count":1,"registered_item_count":1,"first_content_committed_item_count":1,"items":[{"item_ordinal":0,"row_number":1,"item_path":"r/1","form_record_id":"{{record}}","registered":true,"registered_by_security_command_id":"{{Guid.CreateVersion7()}}","committed_content_revision":2,"committed_operation_id":"{{Guid.CreateVersion7()}}","first_content_committed_under_import":true,"first_content_operation_id":"{{Guid.CreateVersion7()}}","content_head_quarantined":false,"attachment_versions":[{"attachment_version_item_id":"{{Guid.CreateVersion7()}}","attachment_version_number":2}],"approved_document_entry_count":1}],"next_offset":null,"authorization_revision":8,"content_integrity_revision":3,"correlation_id":"{{Guid.CreateVersion7()}}"}""";
        var handler = new Recorder(request => request.RequestUri!.AbsolutePath switch
        {
            var p when p.EndsWith("/revoke", StringComparison.Ordinal) => revocation,
            var p when p.EndsWith("/evidence", StringComparison.Ordinal) => evidence,
            var p when p.EndsWith("/record-importers", StringComparison.Ordinal) => $$"""{"form_definition_id":"{{form}}","user_ids":["{{Importer}}"],"authorization_revision":7,"correlation_id":"{{Guid.CreateVersion7()}}"}""",
            _ => result,
        });
        var client = Client(handler);
        Assert.IsAssignableFrom<IImportAuthorizationAuthority>(client);
        var user = Context.ToDelegatedUser();
        var session = Convert.ToBase64String(new byte[32]);

        var approved = await client.ApproveAsync(user, new AuthorityApproveImportRequest(Organization, session, job, digest, digest, digest, AuthorityImportOwnerSubjectKinds.User, null,
            [new AuthorityImportFormVersion(form, version, digest)], [new AuthorityImportApprovedItem(1, "r/1", null, form, version, record, null, digest, [new AuthorityImportDocumentEntry(0, 1, Guid.CreateVersion7(), digest, 10)])],
            "synthetic-development-step-up"), Ct);
        Assert.Equal(authorization, approved.ImportAuthorizationId);
        Assert.True(Assert.Single(approved.Items).Registered);
        await client.CheckAsync(user, authorization, new AuthorityCheckImportRequest(Organization, session, ["r/1"]), Ct);
        await client.RebindAsync(user, authorization, new AuthorityRebindImportRequest(Organization, session, "synthetic-development-step-up"), Ct);
        await client.RevokeAsync(user, new AuthorityRevokeImportRequest(Organization, authorization, null, "CANCELLED"), Ct);
        await client.RevokeAsWorkloadAsync(new AuthorityRevokeImportRequest(Organization, null, job, "EXPIRED"), Ct);
        var read = await client.GetEvidenceAsync(user, new AuthorityImportEvidenceRequest(Organization, job), Ct);
        Assert.Equal((2L, true, 2, (int?)1), (read.Items[0].CommittedContentRevision, read.Items[0].FirstContentCommittedUnderImport, read.Items[0].AttachmentVersions[0].AttachmentVersionNumber,
            read.Items[0].ApprovedDocumentEntryCount));
        await client.GetEvidenceAsWorkloadAsync(new AuthorityImportEvidenceRequest(Organization, job, 0, 100), Ct);
        Assert.Equal([Importer], (await client.GetRecordImportersAsync(user, new RecordImportersQuery(Organization, form), Ct)).UserIds);

        var prefix = "/internal/v1/import-authorizations";
        Assert.Equal(
            [
                (HttpMethod.Post, prefix + "/approve", true),
                (HttpMethod.Post, $"{prefix}/{authorization:D}/check", true),
                (HttpMethod.Post, $"{prefix}/{authorization:D}/rebind", true),
                (HttpMethod.Post, prefix + "/revoke", true),
                (HttpMethod.Post, prefix + "/revoke", false),
                (HttpMethod.Post, prefix + "/evidence", true),
                (HttpMethod.Post, prefix + "/evidence", false),
                (HttpMethod.Post, "/internal/v1/record-importers", true),
            ],
            handler.Requests.Select(r => (r.Method, r.Path, r.Assertion)));

        using var body = JsonDocument.Parse(handler.Requests[0].Body);
        var root = body.RootElement;
        Assert.Equal(job, root.GetProperty("import_job_id").GetGuid());
        Assert.Equal("User", root.GetProperty("owner_subject_kind").GetString());
        var item = root.GetProperty("items")[0];
        Assert.Equal("r/1", item.GetProperty("item_path").GetString());
        Assert.Equal(digest, item.GetProperty("item_candidate_digest_hex").GetString());
        Assert.Equal(10, item.GetProperty("document_entries")[0].GetProperty("document_size_bytes").GetInt64());
        Assert.Equal(digest, root.GetProperty("form_versions")[0].GetProperty("layout_digest_hex").GetString());

        // Eighth AI review 2: an Authority that omits the approved document entry count is read as null (never 0), which keeps the evidence
        // incomplete.
        evidence = evidence.Replace(",\"approved_document_entry_count\":1", string.Empty, StringComparison.Ordinal);
        Assert.Null((await client.GetEvidenceAsync(user, new AuthorityImportEvidenceRequest(Organization, job), Ct)).Items[0].ApprovedDocumentEntryCount);
    }

    [Fact]
    public void TheImportCommandsAndTheirPayloadsMirrorTheAuthorityContract()
    {
        Assert.True(Enum.IsDefined(SecurityCommandKind.UpdateRecordImporters));
        Assert.True(Enum.IsDefined(SecurityCommandKind.RegisterImportedRecords));
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        var payload = JsonSerializer.SerializeToElement(new AuthorityRegisterImportedRecordsPayload(Guid.CreateVersion7(), 2, "c2Vzc2lvbg==",
            [new AuthorityImportedRecordRegistration("r/1", Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), new string('b', 64))]), options);
        Assert.Equal(["attempt_number", "import_authorization_id", "items", "session_digest_base64"], payload.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["form_definition_id", "form_record_id", "form_relationship_definition_id", "form_version_id", "item_candidate_digest_hex", "item_path", "owner_team_id", "parent_form_record_id"],
            payload.GetProperty("items")[0].EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        var importers = JsonSerializer.SerializeToElement(new AuthorityUpdateRecordImportersPayload(Guid.CreateVersion7(), [Guid.CreateVersion7()], []), options);
        Assert.Equal(["form_definition_id", "grant_user_ids", "revoke_user_ids", "step_up_evidence"], importers.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }
}
