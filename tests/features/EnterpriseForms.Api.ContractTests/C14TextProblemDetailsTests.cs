using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Api.Composition;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Search.FieldSearch;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C14 (OD-C14-12 B, AC-C14-04, design §3.3): the Problem Details <c>reason</c> extension with typed safe parameters, the stable
/// codes of framework-produced problems, and the guarantee that an unhandled exception's message, type and stack trace never
/// reach the response. Handler-level tests call <see cref="BusinessProblemHandler"/> directly; pipeline tests run the real host
/// (stores and the Authority on closed ports, so nothing can be read or written).
/// </summary>
public sealed class C14TextProblemDetailsTests
{
    private const string Sentinel = "C14-SENTINEL-4471 secret value";

    // ---- reason serialization (business errors) ----

    [Fact]
    public async Task AReasonIsSerializedWithTypedParametersBesideTheUnchangedCode()
    {
        var option = Guid.CreateVersion7();
        var exception = new BusinessException("VALIDATION_FAILED", 422, "the label exceeds 200 characters")
        {
            FieldKeys = ["given_name"],
            Reason = ErrorReason.Of("LABEL_TOO_LONG").Key("fieldKey", "given_name").Number("maxLength", 200).Boolean("required", true).Code("languageCode", "fr-CA").Identifier("fieldOptionId", option),
        };

        var (status, body) = await HandleAsync(exception);

        Assert.Equal(422, status);
        Assert.Equal("VALIDATION_FAILED", body.GetProperty("title").GetString());
        Assert.Equal(422, body.GetProperty("status").GetInt32());
        Assert.Equal("https://enterpriseforms.invalid/problems/validation-failed", body.GetProperty("type").GetString());
        Assert.Equal("LABEL_TOO_LONG", body.GetProperty("reason").GetString());
        var parameters = body.GetProperty("reason_parameters");
        Assert.Equal(JsonValueKind.String, parameters.GetProperty("fieldKey").ValueKind);
        Assert.Equal("given_name", parameters.GetProperty("fieldKey").GetString());
        Assert.Equal(JsonValueKind.Number, parameters.GetProperty("maxLength").ValueKind);
        Assert.Equal(200, parameters.GetProperty("maxLength").GetInt64());
        Assert.Equal(JsonValueKind.True, parameters.GetProperty("required").ValueKind);
        Assert.Equal("fr-CA", parameters.GetProperty("languageCode").GetString());
        Assert.Equal(option.ToString("D"), parameters.GetProperty("fieldOptionId").GetString());
        Assert.Equal(["fieldKey", "fieldOptionId", "languageCode", "maxLength", "required"], parameters.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(["given_name"], body.GetProperty("field_keys").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.True(body.TryGetProperty("correlation_id", out _));
    }

    [Fact]
    public async Task WithoutAReasonTheExistingProblemShapeIsUnchanged()
    {
        var (status, body) = await HandleAsync(new BusinessException("RECORD_NOT_EDITABLE", 423, "the record is locked"));
        Assert.Equal(423, status);
        Assert.Equal(["correlation_id", "detail", "status", "title", "type"], body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("the record is locked", body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task AReasonWithoutParametersHasNoParametersObject()
    {
        var (_, body) = await HandleAsync(new BusinessException("INVALID_REQUEST", 422, "x") { Reason = ErrorReason.Of("PAGE_SIZE_OUT_OF_RANGE") });
        Assert.Equal("PAGE_SIZE_OUT_OF_RANGE", body.GetProperty("reason").GetString());
        Assert.False(body.TryGetProperty("reason_parameters", out _));
    }

    [Fact]
    public async Task ASearchFailureCarriesItsReasonBesideItsOwnExtensions()
    {
        var exception = new SearchException("SEARCH_REQUEST_INVALID", 422, "condition 2: the field cannot be searched", retryable: false) { Reason = ErrorReason.Of("CONDITION_FIELD_NOT_ALLOWED").Number("conditionNumber", 2) };
        var (_, body) = await HandleAsync(exception);
        Assert.Equal("CONDITION_FIELD_NOT_ALLOWED", body.GetProperty("reason").GetString());
        Assert.Equal(2, body.GetProperty("reason_parameters").GetProperty("conditionNumber").GetInt32());
        Assert.False(body.GetProperty("retryable").GetBoolean());
    }

    [Theory]
    [InlineData("John Smith")] // free text (space)
    [InlineData("<script>alert(1)</script>")]
    [InlineData("123 Main Street")]
    [InlineData("")]
    [InlineData("C14-SENTINEL-4471 secret value")]
    public async Task AStringParameterThatIsNotOfItsTypesShapeIsNeverEmitted(string unsafeValue)
    {
        var reason = ErrorReason.Of("REQUIRED_VALUE_MISSING").Key("fieldKey", unsafeValue).Code("languageCode", unsafeValue).Number("position", 3);
        Assert.Equal(["position"], reason.Parameters.Select(p => p.Name).ToArray());
        var (_, body) = await HandleAsync(new BusinessException("VALIDATION_FAILED", 422, "x") { Reason = reason });
        var text = body.GetRawText();
        Assert.DoesNotContain(Sentinel, text, StringComparison.Ordinal);
        Assert.DoesNotContain("script", text, StringComparison.Ordinal);
        Assert.Equal(["position"], body.GetProperty("reason_parameters").EnumerateObject().Select(p => p.Name).ToArray());
    }

    [Fact]
    public void AKeyLongerThanTheLimitIsDroppedAndAKeyPathIsKept()
    {
        Assert.Empty(ErrorReason.Of("UNKNOWN_FIELD").Key("fieldKey", new string('a', 201)).Parameters);
        Assert.Equal("people[2].person_name", ErrorReason.Of("UNKNOWN_FIELD").Key("fieldKey", "people[2].person_name").Parameters[0].Value);
    }

    [Theory]
    [InlineData("label_too_long")]
    [InlineData("LABEL__TOO_LONG")]
    [InlineData("_LABEL")]
    [InlineData("LABEL TOO LONG")]
    [InlineData("X")]
    public void AReasonCodeMustBeUpperSnakeCase(string code) => Assert.Throws<ArgumentException>(() => ErrorReason.Of(code));

    [Theory]
    [InlineData("FieldKey")]
    [InlineData("field_key")]
    [InlineData("field key")]
    [InlineData("")]
    public void AParameterNameMustBeCamelCaseEvenWhenTheValueIsDropped(string name)
    {
        Assert.Throws<ArgumentException>(() => ErrorReason.Of("UNKNOWN_FIELD").Number(name, 1));
        Assert.Throws<ArgumentException>(() => ErrorReason.Of("UNKNOWN_FIELD").Key(name, "not a key"));
    }

    [Fact]
    public void ParametersAreUniqueAndBoundedAndTheReasonIsImmutable()
    {
        var start = ErrorReason.Of("UNKNOWN_FIELD");
        var one = start.Number("a", 1);
        Assert.Empty(start.Parameters);
        Assert.Throws<ArgumentException>(() => one.Number("a", 2));
        var full = Enumerable.Range(0, ErrorReason.MaximumParameters).Aggregate(start, (r, i) => r.Number("p" + i, i));
        Assert.Throws<ArgumentException>(() => full.Number("extra", 1));
    }

    [Fact]
    public async Task WrappingABusinessFailureKeepsItsReason()
    {
        // CandidateBuilder re-addresses field keys inside repeating entries and must keep the reason (C14 infrastructure).
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "src", "backend", "EnterpriseForms.Application", "Features", "FormRecords", "Staging", "CandidateBuilder.cs"));
        Assert.Contains("Reason = ex.Reason", source, StringComparison.Ordinal);
        var (_, body) = await HandleAsync(new BusinessException("VALIDATION_FAILED", 422, "x") { Reason = ErrorReason.Of("UNKNOWN_FIELD").Key("fieldKey", "people[1].x") });
        Assert.Equal("people[1].x", body.GetProperty("reason_parameters").GetProperty("fieldKey").GetString());
    }

    // ---- exceptions mapped by the business handler ----

    [Fact]
    public async Task AnUnavailableAuthorityNeverEchoesTheTransportExceptionText()
    {
        var (status, body) = await HandleAsync(new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true, "authority unreachable: " + Sentinel));
        Assert.Equal(503, status);
        Assert.Equal("AUTHORITY_UNAVAILABLE", body.GetProperty("title").GetString());
        Assert.DoesNotContain(Sentinel, body.GetRawText(), StringComparison.Ordinal);
        Assert.True(body.GetProperty("retryable").GetBoolean());
    }

    [Fact]
    public async Task AnAuthorityRefusalPassesItsCodeAndAuthoredDetailThrough()
    {
        var (status, body) = await HandleAsync(new AuthorityClientException("OWNER_APPROVAL_REQUIRED", 409, false, "a second owner must approve"));
        Assert.Equal((409, "OWNER_APPROVAL_REQUIRED", "a second owner must approve"), (status, body.GetProperty("title").GetString(), body.GetProperty("detail").GetString()));
    }

    [Theory]
    [InlineData(StatusCodes.Status413PayloadTooLarge, "REQUEST_TOO_LARGE")]
    [InlineData(StatusCodes.Status415UnsupportedMediaType, "UNSUPPORTED_MEDIA_TYPE")]
    [InlineData(StatusCodes.Status400BadRequest, "INVALID_REQUEST")]
    [InlineData(StatusCodes.Status408RequestTimeout, "INVALID_REQUEST")]
    public async Task ABadRequestExceptionGetsAStableCodeAndNoExceptionText(int exceptionStatus, string code)
    {
        var (status, body) = await HandleAsync(new BadHttpRequestException(Sentinel, exceptionStatus));
        Assert.Equal(code, body.GetProperty("title").GetString());
        Assert.Equal(code == "INVALID_REQUEST" ? 422 : exceptionStatus, status); // 422 INVALID_REQUEST is the existing mapping
        Assert.DoesNotContain(Sentinel, body.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAntiforgeryFailureIsTheCsrfCodeWith400()
    {
        var (status, body) = await HandleAsync(new AntiforgeryValidationException(Sentinel));
        Assert.Equal((400, "CSRF_TOKEN_INVALID"), (status, body.GetProperty("title").GetString()));
        Assert.DoesNotContain(Sentinel, body.GetRawText(), StringComparison.Ordinal);

        var context = NewContext();
        context.Features.Set<IAntiforgeryValidationFeature>(new InvalidAntiforgery());
        var (featureStatus, featureBody) = await HandleAsync(new BadHttpRequestException("Invalid anti-forgery token found", 400), context);
        Assert.Equal((400, "CSRF_TOKEN_INVALID"), (featureStatus, featureBody.GetProperty("title").GetString()));
    }

    [Fact]
    public async Task AnUnknownExceptionIsLeftToTheFrameworkPath()
    {
        var context = NewContext();
        Assert.False(await new BusinessProblemHandler().TryHandleAsync(context, new InvalidOperationException(Sentinel), TestContext.Current.CancellationToken));
        Assert.Equal(0, context.Response.Body.Length);
    }

    // ---- framework problems: the customization ----

    public static TheoryData<int, string> FrameworkStatuses => new()
    {
        { 400, "INVALID_REQUEST" },
        { 401, "UNAUTHORIZED" },
        { 403, "FORBIDDEN" },
        { 404, "NOT_FOUND" },
        { 405, "METHOD_NOT_ALLOWED" },
        { 409, "CONFLICT" },
        { 412, "PRECONDITION_FAILED" },
        { 413, "REQUEST_TOO_LARGE" },
        { 415, "UNSUPPORTED_MEDIA_TYPE" },
        { 422, "INVALID_REQUEST" },
        { 428, "PRECONDITION_REQUIRED" },
        { 429, "RATE_LIMITED" },
        { 500, "INTERNAL_ERROR" },
        { 502, "INTERNAL_ERROR" },
        { 503, "SERVICE_UNAVAILABLE" },
        { 418, "REQUEST_REFUSED" },
    };

    [Theory]
    [MemberData(nameof(FrameworkStatuses))]
    public void EveryFrameworkStatusGetsAStableCodeAndAGenericDetail(int status, string code)
    {
        var context = NewContext();
        context.Response.StatusCode = status;
        var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails { Status = status, Title = Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(status), Detail = Sentinel, Instance = "/x" };
        problem.Extensions["traceId"] = "00-trace";
        problem.Extensions["exception"] = Sentinel;
        FrameworkProblemDetails.Customize(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem });
        Assert.Equal(code, problem.Title);
        Assert.Equal(FrameworkProblemDetails.TypeOf(code), problem.Type);
        Assert.Equal(FrameworkProblemDetails.For(status).Detail, problem.Detail);
        Assert.Null(problem.Instance);
        Assert.Equal(["correlation_id", "traceId"], problem.Extensions.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Contains(code, FrameworkProblemDetails.AllCodes);
    }

    [Fact]
    public void AnExceptionWrittenByTheFrameworkLosesEverythingButTheCode()
    {
        var context = NewContext();
        context.Response.StatusCode = 500;
        var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails { Status = 500, Title = "Custom " + Sentinel, Detail = Sentinel + new InvalidOperationException(Sentinel) };
        problem.Extensions["exception"] = new { Details = Sentinel };
        FrameworkProblemDetails.Customize(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem, Exception = new InvalidOperationException(Sentinel) });
        Assert.Equal(("INTERNAL_ERROR", "the request could not be processed"), (problem.Title, problem.Detail));
        Assert.Equal(["correlation_id"], problem.Extensions.Keys.ToArray());
    }

    [Fact]
    public void AnEndpointAuthoredProblemIsLeftAsWritten()
    {
        var context = NewContext();
        var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails { Status = 503, Title = "Not ready", Detail = "database: unreachable", Type = "https://enterpriseforms.invalid/problems/dependency-unavailable" };
        FrameworkProblemDetails.Customize(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem });
        Assert.Equal(("Not ready", "database: unreachable"), (problem.Title, problem.Detail));
    }

    [Fact]
    public void AFormBoundAntiforgeryFailureIsTheCsrfCode()
    {
        var context = NewContext();
        context.Response.StatusCode = 400;
        context.Features.Set<IAntiforgeryValidationFeature>(new InvalidAntiforgery());
        var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails { Status = 400, Title = "Bad Request" };
        FrameworkProblemDetails.Customize(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem });
        Assert.Equal("CSRF_TOKEN_INVALID", problem.Title);
    }

    [Fact]
    public void TheCorrelationIdFollowsTheRequestHeader()
    {
        var context = NewContext();
        var correlation = Guid.CreateVersion7();
        context.Request.Headers[BusinessAuthentication.CorrelationHeader] = correlation.ToString();
        context.Response.StatusCode = 404;
        var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails { Status = 404 };
        FrameworkProblemDetails.Customize(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem });
        Assert.Equal(correlation, problem.Extensions["correlation_id"]);
        Assert.Equal(correlation.ToString(), context.Response.Headers[BusinessAuthentication.CorrelationHeader].ToString());
    }

    // ---- framework problems through the real pipeline ----

    public static TheoryData<bool> BindingModes => new() { true, false };

    [Fact]
    public async Task AnUnknownRouteIsNotFoundWithTheStableCode()
    {
        using var api = Host(throwOnBadRequest: true);
        using var client = api.CreateClient();
        var (status, body) = await SendAsync(client, HttpMethod.Get, "/api/v1/c14-no-such-route");
        AssertFramework(status, body, HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Fact]
    public async Task AWrongMethodIsMethodNotAllowedWithTheStableCode()
    {
        using var api = Host(throwOnBadRequest: true);
        using var client = api.CreateClient();
        var (status, body) = await SendAsync(client, HttpMethod.Patch, "/api/v1/session");
        AssertFramework(status, body, HttpStatusCode.MethodNotAllowed, "METHOD_NOT_ALLOWED");
    }

    [Fact]
    public async Task AnUnauthenticatedCallIsUnauthorizedWithTheStableCode()
    {
        using var api = Host(throwOnBadRequest: true);
        using var client = api.CreateClient();
        var (status, body) = await SendAsync(client, HttpMethod.Get, "/api/v1/me/ui-preferences");
        AssertFramework(status, body, HttpStatusCode.Unauthorized, "UNAUTHORIZED");
    }

    [Theory]
    [MemberData(nameof(BindingModes))]
    public async Task AMalformedJsonBodyIsInvalidRequestWithoutParserText(bool throwOnBadRequest)
    {
        using var api = Host(throwOnBadRequest);
        using var client = api.CreateClient();
        var (status, body) = await SendAsync(client, HttpMethod.Put, "/api/v1/me/ui-preferences", new StringContent("{\"textScalePreferenceMode\": " + Sentinel, Encoding.UTF8, "application/json"), SessionTestSupport.MintAssertion(api));
        // Development throws (existing mapping: 422); production-style binding answers 400. Both carry the stable code.
        Assert.Equal(throwOnBadRequest ? HttpStatusCode.UnprocessableEntity : HttpStatusCode.BadRequest, status);
        Assert.Equal("INVALID_REQUEST", body.GetProperty("title").GetString());
        Assert.DoesNotContain("SENTINEL", body.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("JsonException", body.GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(BindingModes))]
    public async Task ANonJsonBodyIsUnsupportedMediaTypeWithTheStableCode(bool throwOnBadRequest)
    {
        using var api = Host(throwOnBadRequest);
        using var client = api.CreateClient();
        var (status, body) = await SendAsync(client, HttpMethod.Put, "/api/v1/me/ui-preferences", new StringContent(Sentinel, Encoding.UTF8, "text/plain"), SessionTestSupport.MintAssertion(api));
        AssertFramework(status, body, HttpStatusCode.UnsupportedMediaType, "UNSUPPORTED_MEDIA_TYPE");
    }

    [Theory]
    [InlineData("Development", "application/json")]
    [InlineData("Development", null)]
    [InlineData("Development", "application/problem+json")]
    public async Task AnInjectedUnhandledExceptionYieldsInternalErrorWithoutItsMessageTypeOrStackTrace(string environment, string? accept)
    {
        using var api = Host(throwOnBadRequest: true, environment, s => s.AddSingleton<IBrowserSessionStateAuthority>(new ThrowingSessionStateAuthority()));
        using var client = api.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/session");
        request.Headers.Add("Cookie", SessionTestSupport.Issue(api, null).Cookie);
        if (accept is not null)
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        }

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("SENTINEL", text, StringComparison.Ordinal);
        Assert.DoesNotContain("InvalidOperationException", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ThrowingSessionStateAuthority", text, StringComparison.Ordinal);
        Assert.DoesNotContain(" at ", text, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(text);
        var body = document.RootElement;
        Assert.Equal("INTERNAL_ERROR", body.GetProperty("title").GetString());
        Assert.Equal("the request could not be processed", body.GetProperty("detail").GetString());
        Assert.Empty(body.EnumerateObject().Select(p => p.Name).Except(["type", "title", "status", "detail", "traceId", "correlation_id"], StringComparer.Ordinal));
    }

    private static void AssertFramework(HttpStatusCode status, JsonElement body, HttpStatusCode expectedStatus, string code)
    {
        Assert.Equal(expectedStatus, status);
        Assert.Equal(code, body.GetProperty("title").GetString());
        Assert.Equal((int)expectedStatus, body.GetProperty("status").GetInt32());
        Assert.Equal(FrameworkProblemDetails.TypeOf(code), body.GetProperty("type").GetString());
        Assert.Equal(FrameworkProblemDetails.For((int)expectedStatus).Detail, body.GetProperty("detail").GetString());
        Assert.True(body.TryGetProperty("correlation_id", out _));
        Assert.DoesNotContain("SENTINEL", body.GetRawText(), StringComparison.Ordinal);
    }

    private static WebApplicationFactory<Program> Host(bool throwOnBadRequest, string environment = "Development", Action<IServiceCollection>? services = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment);
            b.UseSetting("ConnectionStrings:BusinessDb", "Host=127.0.0.1;Port=9;Database=none;Username=none;Password=none;Timeout=2");
            b.UseSetting("TrustAuthority:BaseAddress", "http://127.0.0.1:9");
            b.ConfigureTestServices(s =>
            {
                s.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = throwOnBadRequest);
                services?.Invoke(s);
            });
        });

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpClient client, HttpMethod method, string path, HttpContent? content = null, string? bearer = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(text);
        return (response.StatusCode, document.RootElement.Clone());
    }

    private static DefaultHttpContext NewContext() => new() { Response = { Body = new MemoryStream() } };

    private static Task<(int Status, JsonElement Body)> HandleAsync(Exception exception) => HandleAsync(exception, NewContext());

    private static async Task<(int Status, JsonElement Body)> HandleAsync(Exception exception, DefaultHttpContext context)
    {
        Assert.True(await new BusinessProblemHandler().TryHandleAsync(context, exception, TestContext.Current.CancellationToken));
        context.Response.Body.Position = 0;
        using var document = await JsonDocument.ParseAsync(context.Response.Body, cancellationToken: TestContext.Current.CancellationToken);
        return (context.Response.StatusCode, document.RootElement.Clone());
    }

    private sealed class InvalidAntiforgery : IAntiforgeryValidationFeature
    {
        public bool IsValid => false;

        public Exception? Error => new AntiforgeryValidationException(Sentinel);
    }

    /// <summary>Injects an unhandled exception (not an Authority refusal) into session validation.</summary>
    private sealed class ThrowingSessionStateAuthority : IBrowserSessionStateAuthority
    {
        public Task<BrowserSessionState> CreateSessionAsync(DelegatedUserContext user, string sessionDigestBase64, DateTimeOffset absoluteExpiresOn, string? replacedSessionDigestBase64, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(Sentinel);

        public Task<BrowserSessionState> ValidateSessionAsync(DelegatedUserContext user, string sessionDigestBase64, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(Sentinel);

        public Task<BrowserSessionState> RevokeSessionAsync(DelegatedUserContext user, string sessionDigestBase64, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(Sentinel);
    }
}
