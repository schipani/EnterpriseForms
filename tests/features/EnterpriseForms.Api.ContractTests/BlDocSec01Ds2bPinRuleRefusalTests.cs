using System.Net;
using System.Text;
using AuthorizationAuthority.Api.Composition;
using AuthorityException = AuthorizationAuthority.Application.Common.AuthorityException;
using DocumentPinRuleCodes = AuthorizationAuthority.Contracts.V1.DocumentPinRuleCodes;
using EnterpriseForms.Api.Composition;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Infrastructure.Authority;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// BL-DOCSEC-01 DS-2b: a PIN that breaks the PIN rules answers its own 400 problem code, end to end through the real Authority exception
/// handler, the real business HTTP adapter, the document-security refusal mapping and the business problem handler. Only a genuine Authority
/// outage (5xx, unreachable) is the fixed 503 AUTHORITY_UNAVAILABLE; an unrelated 400 stays fail-closed 503. The PIN is never in a response.
/// </summary>
public sealed class BlDocSec01Ds2bPinRuleRefusalTests
{
    private const string WorkloadKey = "d29ya2xvYWQtZGV2LW9ubHktc2hhcmVkLWtleS0wMDAwMDAwMDAwMA==";
    private const string Pin = "123456";
    private static readonly Guid Organization = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

    private sealed class Unreachable : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw new HttpRequestException("connection refused");
    }

    private static AuthorityHttpClient Client(HttpMessageHandler handler)
    {
        var services = new ServiceCollection();
        services.AddHttpClient(AuthorityHttpClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler);
        var factory = services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
        return new AuthorityHttpClient(factory, Options.Create(new AuthorityClientOptions { BaseAddress = "http://authority.invalid:8080", WorkloadIssuer = "enterpriseforms-business-api", WorkloadAudience = "authorization-authority", WorkloadSharedKeyBase64 = WorkloadKey }), TimeProvider.System);
    }

    /// <summary>The begin-upload registration with a PIN, answered by <paramref name="handler"/>, mapped as the upload handler maps it.</summary>
    private static async Task<(int Status, string Code, string Body)> BeginUploadAsync(HttpMessageHandler handler)
    {
        var user = new DelegatedUserContext("https://issuer.invalid", "clerk", Organization, "assertion");
        var request = new RegisterDocumentIntentRequest(Organization, Guid.CreateVersion7(), Guid.CreateVersion7(), DocumentIntentKinds.NewDocument, 10, "upload-session:x", "Protected", DocumentPin: Pin);
        var refusal = await Assert.ThrowsAsync<AuthorityClientException>(() => Client(handler).RegisterDocumentIntentAsync(user, request, Ct));
        var business = DocumentSecurityRefusals.ToBusiness(refusal);
        var context = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        Assert.True(await new BusinessProblemHandler().TryHandleAsync(context, business, Ct));
        context.Response.Body.Position = 0;
        var body = await new StreamReader(context.Response.Body, Encoding.UTF8).ReadToEndAsync(Ct);
        return (context.Response.StatusCode, business is EnterpriseForms.Application.Common.BusinessException b ? b.ErrorCode : string.Empty, body);
    }

    [Fact]
    public void EveryPinRuleCodeIsPassedThroughAndNothingElseAt400()
    {
        foreach (var code in DocumentPinRuleCodes.All)
        {
            Assert.True(AuthorityHttpClient.IsDocumentPinRefusal(400, code), code);
            Assert.False(AuthorityHttpClient.IsDocumentPinRefusal(500, code), code);
        }

        Assert.True(AuthorityHttpClient.IsDocumentPinRefusal(400, "DOCUMENT_PIN_MISSING"));
        Assert.True(AuthorityHttpClient.IsDocumentPinRefusal(400, "DOCUMENT_UNLOCK_LIFETIME_INVALID"));
        Assert.False(AuthorityHttpClient.IsDocumentPinRefusal(400, "AUTHORITY_ERROR"));
        Assert.False(AuthorityHttpClient.IsDocumentPinRefusal(400, "INVALID_REQUEST"));
    }

    [Theory]
    [InlineData(DocumentPinRuleCodes.Format)]
    [InlineData(DocumentPinRuleCodes.AllSameDigits)]
    [InlineData(DocumentPinRuleCodes.SequentialRun)]
    [InlineData(DocumentPinRuleCodes.RepeatedPattern)]
    [InlineData(DocumentPinRuleCodes.DateShaped)]
    [InlineData(DocumentPinRuleCodes.Common)]
    public async Task APinRuleFailureIsA400WithItsOwnCodeAndNeverEchoesThePin(string rule)
    {
        var (status, body) = await AuthorityErrorAsync(new AuthorityException(rule, 400, false, "the PIN does not satisfy the PIN rules"));
        Assert.Equal(400, status);
        var (businessStatus, code, problem) = await BeginUploadAsync(new Answer(status, body));
        Assert.Equal(400, businessStatus);
        Assert.Equal(rule, code);
        Assert.Contains(rule, problem, StringComparison.Ordinal);
        Assert.DoesNotContain(Pin, problem, StringComparison.Ordinal);
        Assert.DoesNotContain("AUTHORITY_UNAVAILABLE", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AGenuineAuthorityOutageIsStill503AuthorityUnavailable()
    {
        var (status, _, body) = await BeginUploadAsync(new Answer(503, """{"error_code":"AUTHORITY_UNAVAILABLE","retryable":true}"""));
        Assert.Equal(503, status);
        Assert.Contains("AUTHORITY_UNAVAILABLE", body, StringComparison.Ordinal);

        var (unreachable, _, unreachableBody) = await BeginUploadAsync(new Unreachable());
        Assert.Equal(503, unreachable);
        Assert.Contains("AUTHORITY_UNAVAILABLE", unreachableBody, StringComparison.Ordinal);

        var (internalError, _, _) = await BeginUploadAsync(new Answer(500, """{"error_code":"DOCUMENT_PIN_FORMAT_INVALID"}"""));
        Assert.Equal(503, internalError);
    }

    [Fact]
    public async Task AnUnrelated400FromTheAuthorityStaysFailClosed()
    {
        var (status, _, body) = await BeginUploadAsync(new Answer(400, """{"error_code":"INVALID_REQUEST","detail":"x"}"""));
        Assert.Equal(503, status);
        Assert.Contains("AUTHORITY_UNAVAILABLE", body, StringComparison.Ordinal);
    }
}
