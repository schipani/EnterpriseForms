using System.Net;
using System.Text;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Infrastructure.Authority;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Documents UX fix: a PIN the Authority refuses by rule (400, e.g. DOCUMENT_PIN_SEQUENTIAL for 123456) is the person's input error. It
/// reaches the browser as that 400 and code, not as 503 AUTHORITY_UNAVAILABLE (which made a weak PIN look like an outage and was retried
/// as transient). Every other unlisted Authority status still fails closed as a 503.
/// </summary>
public sealed class DocumentPinRuleRefusalClientTests
{
    private const string WorkloadKey = "d29ya2xvYWQtZGV2LW9ubHktc2hhcmVkLWtleS0wMDAwMDAwMDAwMA==";
    private static readonly Guid Organization = Guid.CreateVersion7();
    private static readonly DelegatedUserContext User = new("https://issuer.invalid", "subject", Organization, "the-user-assertion");

    private sealed class Answer(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/problem+json") });
    }

    private static AuthorityHttpClient Client(HttpMessageHandler handler)
    {
        var services = new ServiceCollection();
        services.AddHttpClient(AuthorityHttpClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler);
        var factory = services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
        return new AuthorityHttpClient(factory, Options.Create(new AuthorityClientOptions { BaseAddress = "http://authority.invalid:8080", WorkloadIssuer = "enterpriseforms-business-api", WorkloadAudience = "authorization-authority", WorkloadSharedKeyBase64 = WorkloadKey }), TimeProvider.System);
    }

    private static Task<AuthorityClientException> RefusalOf(HttpStatusCode status, string code) =>
        Assert.ThrowsAsync<AuthorityClientException>(() => Client(new Answer(status, $$"""{"error_code":"{{code}}","retryable":false,"detail":"refused"}"""))
            .GetDocumentPinStateAsync(User, Organization, Guid.CreateVersion7(), Guid.CreateVersion7(), CancellationToken.None));

    [Theory]
    [InlineData("DOCUMENT_PIN_FORMAT_INVALID")]
    [InlineData("DOCUMENT_PIN_ALL_SAME_DIGITS")]
    [InlineData("DOCUMENT_PIN_SEQUENTIAL")]
    [InlineData("DOCUMENT_PIN_REPEATED_PATTERN")]
    [InlineData("DOCUMENT_PIN_DATE_SHAPED")]
    [InlineData("DOCUMENT_PIN_TOO_COMMON")]
    public async Task APinRuleRefusalKeepsItsBadRequestAndCodeEndToEnd(string code)
    {
        var refusal = await RefusalOf(HttpStatusCode.BadRequest, code);
        Assert.Equal(400, refusal.HttpStatusCode);
        Assert.Equal(code, refusal.ErrorCode);
        Assert.False(refusal.Retryable);

        var business = Assert.IsType<BusinessException>(DocumentSecurityRefusals.ToBusiness(refusal));
        Assert.Equal(400, business.HttpStatusCode);
        Assert.Equal(code, business.ErrorCode);
    }

    [Fact]
    public async Task AnyOtherBadRequestStillFailsClosedAsUnavailable()
    {
        var refusal = await RefusalOf(HttpStatusCode.BadRequest, "SOME_CONTRACT_ERROR");
        Assert.Equal(503, refusal.HttpStatusCode);
        var business = Assert.IsType<BusinessException>(DocumentSecurityRefusals.ToBusiness(refusal));
        Assert.Equal("AUTHORITY_UNAVAILABLE", business.ErrorCode);
    }

    [Fact]
    public void TheBusinessListMirrorsTheAuthorityRuleCodesExactly() =>
        Assert.Equal(AuthorizationAuthority.Contracts.V1.DocumentPinRuleCodes.All.OrderBy(c => c, StringComparer.Ordinal), DocumentSecurityErrorCodes.PinRuleRefusals.OrderBy(c => c, StringComparer.Ordinal));
}
