using System.Net;
using System.Text;
using System.Text.Json;
using AuthorizationAuthority.Api.Composition;
using AuthorityErrorCodes = AuthorizationAuthority.Application.Common.AuthorityErrorCodes;
using AuthorityException = AuthorizationAuthority.Application.Common.AuthorityException;
using IndexedSearchErrorCodes = AuthorizationAuthority.Contracts.V1.IndexedSearchErrorCodes;
using EnterpriseForms.Api.Composition;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Infrastructure.Authority;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C-235 (C14 residuals; AC-C14-04/-06): the Authority's refusals carry their decision-relevant facts as typed fields of the private
/// error contract — <c>condition_number</c>, <c>limit_kind</c>, <c>owned_record_count</c> — instead of in the English detail text. These
/// tests run the real Authority exception handler, the real business HTTP adapter and the real business problem handler end to end on
/// the wire format, and prove that the business side never reads the detail text: a misleading detail never changes the outcome.
/// </summary>
public sealed class C235StructuredRefusalTests
{
    private const string WorkloadKey = "d29ya2xvYWQtZGV2LW9ubHktc2hhcmVkLWtleS0wMDAwMDAwMDAwMA==";
    private const string AuthorityBase = "http://authority.invalid:8080";
    private static readonly Guid Organization = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The Authority's error body exactly as its exception handler writes it (snake_case, the host's JSON options).</summary>
    private static async Task<(int Status, string Body)> AuthorityErrorAsync(AuthorityException exception)
    {
        var services = new ServiceCollection();
        services.ConfigureHttpJsonOptions(options => AuthorityJson.Configure(options.SerializerOptions));
        var context = new DefaultHttpContext { RequestServices = services.BuildServiceProvider(), Response = { Body = new MemoryStream() } };
        Assert.True(await new AuthorityExceptionHandler().TryHandleAsync(context, exception, Ct));
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
        return (context.Response.StatusCode, await reader.ReadToEndAsync(Ct));
    }

    private sealed class Answer(int status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }

    private static AuthorityHttpClient Client(HttpMessageHandler handler)
    {
        var services = new ServiceCollection();
        services.AddHttpClient(AuthorityHttpClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler);
        var factory = services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
        return new AuthorityHttpClient(factory, Options.Create(new AuthorityClientOptions { BaseAddress = AuthorityBase, WorkloadIssuer = "enterpriseforms-business-api", WorkloadAudience = "authorization-authority", WorkloadSharedKeyBase64 = WorkloadKey }), TimeProvider.System);
    }

    /// <summary>Sends a security command through the business adapter to an Authority that answers with <paramref name="refusal"/>.</summary>
    private static async Task<AuthorityClientException> RefusedThroughTheWireAsync(AuthorityException refusal)
    {
        var (status, body) = await AuthorityErrorAsync(refusal);
        var client = Client(new Answer(status, body));
        var user = new DelegatedUserContext("https://issuer.invalid", "owner-subject", Organization, "the-user-assertion");
        var request = new SecurityCommandRequest(Organization, SecurityCommandKind.DisableIdentityBinding, new ResourceReference(ProtectedResourceKind.Organization, Organization), 4,
            JsonSerializer.SerializeToElement(new { authority_user_id = Guid.CreateVersion7() }), "left the unit");
        return await Assert.ThrowsAsync<AuthorityClientException>(() => client.SubmitSecurityCommandAsync(user, request, "member:c235-test-key", Ct));
    }

    private static async Task<JsonElement> BusinessProblemAsync(Exception exception)
    {
        var context = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        Assert.True(await new BusinessProblemHandler().TryHandleAsync(context, exception, Ct));
        context.Response.Body.Position = 0;
        using var document = await JsonDocument.ParseAsync(context.Response.Body, cancellationToken: Ct);
        return document.RootElement.Clone();
    }

    // ---- the private error contract ----

    [Fact]
    public async Task TheTypedFieldsAreWrittenOnlyWhenPresentSoEveryOtherErrorBodyIsUnchanged()
    {
        var (status, plain) = await AuthorityErrorAsync(AuthorityException.Forbidden("not allowed"));
        Assert.Equal(403, status);
        using (var document = JsonDocument.Parse(plain))
        {
            Assert.Equal(["correlation_id", "detail", "error_code", "retryable"], document.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        }

        var (_, typed) = await AuthorityErrorAsync(new AuthorityException(IndexedSearchErrorCodes.FieldNotAllowed, 422, false, "condition 3: the field cannot be searched") { ConditionNumber = 3 });
        using (var document = JsonDocument.Parse(typed))
        {
            Assert.Equal(3, document.RootElement.GetProperty("condition_number").GetInt32());
            Assert.False(document.RootElement.TryGetProperty("limit_kind", out _));
            Assert.False(document.RootElement.TryGetProperty("owned_record_count", out _));
        }
    }

    // ---- (a) indexed search: condition number and limit kind travel as typed fields ----

    [Fact]
    public void TheReasonIsBuiltFromTheTypedCountOnly()
    {
        Assert.Equal("OWNS_ACTIVE_RECORDS", AuthorityRefusalReasons.For(new AuthorityClientException("OWNS_RECORDS", 409, false) { OwnedRecordCount = 1 })!.ReasonCode);
        Assert.Null(AuthorityRefusalReasons.For(new AuthorityClientException("OWNS_RECORDS", 409, false, "the person directly owns 5 active record(s)")));
    }

    [Fact]
    public async Task TheConditionNumberAndLimitKindArriveAsTypedFieldsAndTheDetailIsNeverParsed()
    {
        // The detail deliberately names another condition and another limit: only the typed fields count.
        var field = await RefusedThroughTheWireAsync(new AuthorityException(IndexedSearchErrorCodes.FieldNotAllowed, 422, false, "condition 1: the field cannot be searched") { ConditionNumber = 4 });
        Assert.Equal(("SEARCH_FIELD_NOT_ALLOWED", 422, (int?)4), (field.ErrorCode, field.HttpStatusCode, field.ConditionNumber));
        Assert.Equal(4, ReasonNumber(Application.Features.Search.FieldSearch.FieldSearchIndexedEngine.MapSearchFailure(field), "conditionNumber"));

        var limit = await RefusedThroughTheWireAsync(new AuthorityException(IndexedSearchErrorCodes.VerificationLimit, 422, false, "time") { LimitKind = "items" });
        Assert.Equal("items", limit.LimitKind);
        Assert.Equal("items", Application.Features.Search.FieldSearch.FieldSearchIndexedEngine.MapSearchFailure(limit).LimitKind);
    }

    [Fact]
    public void WithoutTypedFieldsTheMappingFailsSafeWhateverTheDetailSays()
    {
        // An older Authority (no typed fields): the detail text is ignored; condition 1 and the "records" limit kind (never broader).
        var field = new AuthorityClientException("SEARCH_OPERATOR_NOT_SUPPORTED", 422, false, "condition 5: the operator is not supported");
        Assert.Equal(1, ReasonNumber(Application.Features.Search.FieldSearch.FieldSearchIndexedEngine.MapSearchFailure(field), "conditionNumber"));
        var outOfRange = new AuthorityClientException("SEARCH_FIELD_NOT_ALLOWED", 422, false) { ConditionNumber = 99 };
        Assert.Equal(1, ReasonNumber(Application.Features.Search.FieldSearch.FieldSearchIndexedEngine.MapSearchFailure(outOfRange), "conditionNumber"));
        var limit = new AuthorityClientException("SEARCH_VERIFICATION_LIMIT", 422, false, "discoverable");
        Assert.Equal("records", Application.Features.Search.FieldSearch.FieldSearchIndexedEngine.MapPageFailure(limit).LimitKind);
        var unknownKind = new AuthorityClientException("SEARCH_VERIFICATION_LIMIT", 422, false) { LimitKind = "everything" };
        Assert.Equal("records", Application.Features.Search.FieldSearch.FieldSearchIndexedEngine.MapSearchFailure(unknownKind).LimitKind);
    }

    // ---- item 2: the owned-record count of OWNS_RECORDS ----

    [Fact]
    public async Task AnOwnsRecordsRefusalCarriesTheCountAsAReasonParameterAndNothingElse()
    {
        var refusal = await RefusedThroughTheWireAsync(new AuthorityException(AuthorityErrorCodes.OwnsRecords, 409, false, "the person directly owns 7 active record(s); transfer their ownership before disabling the membership") { OwnedRecordCount = 3 });
        Assert.Equal(("OWNS_RECORDS", 409, (int?)3), (refusal.ErrorCode, refusal.HttpStatusCode, refusal.OwnedRecordCount));

        var problem = await BusinessProblemAsync(refusal);
        Assert.Equal("OWNS_RECORDS", problem.GetProperty("title").GetString());
        Assert.Equal(409, problem.GetProperty("status").GetInt32());
        Assert.Equal("OWNS_ACTIVE_RECORDS", problem.GetProperty("reason").GetString());
        var parameters = problem.GetProperty("reason_parameters");
        Assert.Equal(["count"], parameters.EnumerateObject().Select(p => p.Name).ToArray()); // a count only: no record ids or names
        Assert.Equal(JsonValueKind.Number, parameters.GetProperty("count").ValueKind);
        Assert.Equal(3, parameters.GetProperty("count").GetInt32()); // the typed field, not the 7 of the detail text
        Assert.False(problem.GetProperty("retryable").GetBoolean());
    }

    [Theory]
    [InlineData("OWNS_RECORDS", 409, null)] // an older Authority (no typed count): the code alone
    [InlineData("OWNS_RECORDS", 409, 0)]
    [InlineData("LAST_SECURITY_ADMINISTRATOR", 409, 2)] // the count is only ever a reason of OWNS_RECORDS
    [InlineData("OWNS_RECORDS", 503, 2)] // an unavailable Authority never passes structured fields through
    public async Task NoReasonWithoutAPositiveCountOnAnOwnsRecordsRefusal(string code, int status, int? count)
    {
        var problem = await BusinessProblemAsync(new AuthorityClientException(code, status, false, "the person directly owns 2 active record(s)") { OwnedRecordCount = count });
        Assert.False(problem.TryGetProperty("reason", out _));
        Assert.False(problem.TryGetProperty("reason_parameters", out _));
    }

    /// <summary>
    /// An idempotent replay of a rejected command surfaces through the command awaiter as 422 with <c>CommandRejected</c> and no
    /// count (AuthorityCommandAwaiter): it carries no reason, so the client shows the code's title only.
    /// </summary>
    [Fact]
    public async Task AReplayedRejectedCommandCarriesNoCount()
    {
        var replay = new AuthorityClientException("OWNS_RECORDS", 422, false, "security command rejected: OWNS_RECORDS") { CommandRejected = true };
        var problem = await BusinessProblemAsync(replay);
        Assert.Equal("OWNS_RECORDS", problem.GetProperty("title").GetString());
        Assert.False(problem.TryGetProperty("reason", out _));
        Assert.Null(AuthorityRefusalReasons.For(replay));
    }

    // ---- the not-ready reason of a closed organization gate ----

    /// <summary>
    /// C-235 (Stage B finding on ProtectionReconciliationTests): C14 made the business 5xx detail a fixed diagnostic, so the archive cause
    /// of a closed gate travels as the Authority's typed <c>not_ready_reason</c> and the business reason <c>AWAITING_ARCHIVE</c>.
    /// </summary>
    [Theory]
    [InlineData("AwaitingArchive", "AWAITING_ARCHIVE")]
    [InlineData("AwaitingProjection", "AWAITING_PROJECTION")]
    public async Task AClosedGateCarriesItsTypedReasonThroughTheWire(string gateState, string reason)
    {
        var refusal = await RefusedThroughTheWireAsync(AuthorityException.GateClosed(gateState));
        Assert.Equal(("AUTHORITY_NOT_READY", 503, true, gateState), (refusal.ErrorCode, refusal.HttpStatusCode, refusal.Retryable, refusal.NotReadyReason));

        var problem = await BusinessProblemAsync(refusal);
        Assert.Equal(503, problem.GetProperty("status").GetInt32());
        Assert.Equal("AUTHORITY_NOT_READY", problem.GetProperty("title").GetString());
        Assert.Equal("the authorization authority is unavailable; try again shortly", problem.GetProperty("detail").GetString()); // C14: fixed
        Assert.Equal(reason, problem.GetProperty("reason").GetString());
        Assert.False(problem.TryGetProperty("reason_parameters", out _));
        Assert.True(problem.GetProperty("retryable").GetBoolean());
    }

    [Fact]
    public async Task ANotReadyDetailWithoutTheTypedReasonOrAnUnknownReasonGivesNoReason()
    {
        // The Authority's detail text alone never produces a reason (an older Authority, or another not-ready cause).
        var untyped = await BusinessProblemAsync(new AuthorityClientException("AUTHORITY_NOT_READY", 503, true, "AwaitingArchive"));
        Assert.False(untyped.TryGetProperty("reason", out _));
        var unknown = await BusinessProblemAsync(new AuthorityClientException("AUTHORITY_NOT_READY", 503, true, "x") { NotReadyReason = "SomethingElse" });
        Assert.False(unknown.TryGetProperty("reason", out _));
        var elsewhere = await BusinessProblemAsync(new AuthorityClientException("SIGNING_UNAVAILABLE", 503, true) { NotReadyReason = "AwaitingArchive" });
        Assert.False(elsewhere.TryGetProperty("reason", out _));
    }

    private static long ReasonNumber(BusinessException exception, string name) =>
        Convert.ToInt64(exception.Reason!.Parameters.Single(p => p.Name == name).Value, System.Globalization.CultureInfo.InvariantCulture);
}
