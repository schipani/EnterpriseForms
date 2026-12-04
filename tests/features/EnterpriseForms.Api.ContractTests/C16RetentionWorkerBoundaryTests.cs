using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AuthorizationAuthority.Api.Composition;
using EnterpriseForms.Infrastructure.Features.Organizations.Retention;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C16-AIR-R11 (C16-AIR-01): on the real Authority host pipeline, the retention disposition routes accept only the separate retention worker
/// credential. The business workload credential (with its own role or claiming the retention role), the reconciler and the verifier never pass;
/// an unconfigured retention worker means nothing passes; the genuine credential reaches no user-plane route. Both start-up guards refuse a
/// partial or reused credential. The store is unreachable, so a request that passes every check fails closed with 503, never 200.
/// </summary>
public sealed class C16RetentionWorkerBoundaryTests
{
    private const string WorkloadKey = "d29ya2xvYWQtZGV2LW9ubHktc2hhcmVkLWtleS0wMDAwMDAwMDAwMA==";
    private const string VerifierKey = "dmVyaWZpZXItdGVzdC1vbmx5LXNoYXJlZC1rZXktMDAwMDAwMDAw";
    private const string ReconcilerKey = "cmVjb25jaWxlci10ZXN0LW9ubHktc2hhcmVkLWtleS0wMDAwMDA=";
    private const string RetentionKey = "cmV0ZW50aW9uLXdvcmtlci10ZXN0LW9ubHktc2hhcmVkLWtleS0wMDAwMDA=";
    private const string RetentionIssuer = "enterpriseforms-retention-worker";
    private const string RetentionAudience = "authorization-authority-retention";
    private const string RetentionRole = InternalAuthentication.RetentionWorkerRole;

    private static string Token(string keyBase64, string issuer, string audience, string role) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = new Dictionary<string, object> { ["sub"] = "c16-retention-test", ["workload_role"] = role, ["workload_name"] = "c16-retention-test" },
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Convert.FromBase64String(keyBase64)), SecurityAlgorithms.HmacSha256),
        });

    private static string Genuine() => Token(RetentionKey, RetentionIssuer, RetentionAudience, RetentionRole);

    private static WebApplicationFactory<AuthorizationAuthority.Api.Program> Authority(bool retentionConfigured) =>
        new WebApplicationFactory<AuthorizationAuthority.Api.Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseSetting("ConnectionStrings:AuthorityDb", "Host=127.0.0.1;Port=9;Database=none;Username=none;Password=none;Timeout=2");
            b.UseSetting("Identity:Verifier:Issuer", "enterpriseforms-field-protection-verifier");
            b.UseSetting("Identity:Verifier:Audience", "authorization-authority-verifier");
            b.UseSetting("Identity:Verifier:SharedKeyBase64", VerifierKey);
            if (retentionConfigured)
            {
                b.UseSetting("Identity:RetentionWorker:Issuer", RetentionIssuer);
                b.UseSetting("Identity:RetentionWorker:Audience", RetentionAudience);
                b.UseSetting("Identity:RetentionWorker:SharedKeyBase64", RetentionKey);
            }
        });

    private static readonly (HttpMethod Method, string Path)[] WorkerRoutes =
    [
        (HttpMethod.Post, $"/internal/v1/retention-purge-authorizations/{Guid.CreateVersion7():D}/purge-record"),
        (HttpMethod.Post, $"/internal/v1/retention-purge-authorizations/{Guid.CreateVersion7():D}/dispose-field-history"),
        (HttpMethod.Post, $"/internal/v1/retention-purge-authorizations/{Guid.CreateVersion7():D}/dispose-attachment-version"),
        (HttpMethod.Get, $"/internal/v1/retention-purge-authorizations/{Guid.CreateVersion7():D}?organization_id={Guid.CreateVersion7():D}"),
        (HttpMethod.Get, $"/internal/v1/retention-purge-authorizations/{Guid.CreateVersion7():D}/active-legal-holds?organization_id={Guid.CreateVersion7():D}"),
    ];

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, HttpMethod method, string path, string? bearer)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = method == HttpMethod.Post ? JsonContent.Create(new { organization_id = Guid.CreateVersion7(), form_record_id = Guid.CreateVersion7(), category_name = "ArchivedRecords" }) : null,
        };
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        request.Headers.Add("X-Correlation-Id", Guid.CreateVersion7().ToString("D"));
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    [Fact]
    public async Task OnlyTheRetentionWorkerCredentialReachesTheDispositionRoutes()
    {
        using var authority = Authority(retentionConfigured: true);
        using var client = authority.CreateClient();
        var refused = new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden };
        foreach (var (method, path) in WorkerRoutes)
        {
            // The business API's workload credential (its own role, or claiming the retention role), the reconciler and the verifier: refused.
            Assert.Contains(await StatusAsync(client, method, path, Token(WorkloadKey, "enterpriseforms-business-api", "authorization-authority", "business-api")), refused);
            Assert.Contains(await StatusAsync(client, method, path, Token(WorkloadKey, "enterpriseforms-business-api", "authorization-authority", RetentionRole)), refused);
            Assert.Contains(await StatusAsync(client, method, path, Token(ReconcilerKey, "enterpriseforms-team-membership-reconciler", "authorization-authority-reconciler", RetentionRole)), refused);
            Assert.Contains(await StatusAsync(client, method, path, Token(VerifierKey, "enterpriseforms-field-protection-verifier", "authorization-authority-verifier", RetentionRole)), refused);
            // The retention key with another role or audience, and no token: refused.
            Assert.Contains(await StatusAsync(client, method, path, Token(RetentionKey, RetentionIssuer, RetentionAudience, "business-api")), refused);
            Assert.Contains(await StatusAsync(client, method, path, Token(RetentionKey, RetentionIssuer, "authorization-authority", RetentionRole)), refused);
            Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(client, method, path, null));
            // The genuine credential passes authorization; the unreachable store then fails closed, never 200.
            Assert.NotEqual(HttpStatusCode.OK, await StatusAsync(client, method, path, Genuine()));
            Assert.DoesNotContain(await StatusAsync(client, method, path, Genuine()), refused);
        }

        // The retention credential reaches no user-plane route (proposals, decisions, legal holds).
        Assert.Contains(await StatusAsync(client, HttpMethod.Post, "/internal/v1/retention-purge-authorizations/", Genuine()), refused);
        Assert.Contains(await StatusAsync(client, HttpMethod.Post, "/internal/v1/retention-legal-holds/", Genuine()), refused);
        // C16-AIR2-N05: nor the user-plane reads (the approved scope and the legal-hold list).
        Assert.Contains(await StatusAsync(client, HttpMethod.Get, $"/internal/v1/retention-purge-authorizations/{Guid.CreateVersion7():D}/approved-scope?organization_id={Guid.CreateVersion7():D}", Genuine()), refused);
        Assert.Contains(await StatusAsync(client, HttpMethod.Get, $"/internal/v1/retention-legal-holds/?organization_id={Guid.CreateVersion7():D}", Genuine()), refused);
    }

    [Fact]
    public async Task WithoutARetentionWorkerCredentialNothingReachesTheDispositionRoutes()
    {
        using var authority = Authority(retentionConfigured: false);
        using var client = authority.CreateClient();
        foreach (var (method, path) in WorkerRoutes)
        {
            Assert.Contains(await StatusAsync(client, method, path, Genuine()), new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
        }
    }

    [Theory]
    [InlineData("partial")]
    [InlineData("workload-key")]
    [InlineData("reconciler-key")]
    [InlineData("workload-issuer")]
    public void TheAuthorityRefusesAPartialOrReusedRetentionWorkerCredential(string variant)
    {
        var identity = new IdentityOptions
        {
            Workload = new CredentialOptions { Issuer = "enterpriseforms-business-api", Audience = "authorization-authority", SharedKeyBase64 = WorkloadKey },
            Reconciler = new CredentialOptions { Issuer = "enterpriseforms-team-membership-reconciler", Audience = "authorization-authority-reconciler", SharedKeyBase64 = ReconcilerKey },
            RetentionWorker = new CredentialOptions
            {
                Issuer = variant == "workload-issuer" ? "enterpriseforms-business-api" : RetentionIssuer,
                Audience = variant == "partial" ? null : RetentionAudience,
                SharedKeyBase64 = variant switch { "workload-key" => WorkloadKey, "reconciler-key" => ReconcilerKey, "partial" => null, _ => RetentionKey },
            },
        };
        var failure = Assert.Throws<InvalidOperationException>(() => IdentityPolicyStartupGuard.ValidateRetentionWorker(identity));
        Assert.Contains(variant == "partial" ? "configured completely" : "own key and issuer", failure.Message, StringComparison.Ordinal);

        identity.RetentionWorker = new CredentialOptions { Issuer = RetentionIssuer, Audience = RetentionAudience, SharedKeyBase64 = RetentionKey };
        IdentityPolicyStartupGuard.ValidateRetentionWorker(identity); // its own key and issuer
        IdentityPolicyStartupGuard.ValidateRetentionWorker(new IdentityOptions()); // absent: nothing reaches the routes
    }

    [Theory]
    [InlineData("partial")]
    [InlineData("workload-key")]
    [InlineData("workload-issuer")]
    [InlineData("reconciler-key")]
    public void TheBusinessWorkerRefusesAPartialOrReusedRetentionWorkerCredential(string variant)
    {
        var settings = new Dictionary<string, string?>
        {
            ["TrustAuthority:WorkloadIssuer"] = "enterpriseforms-business-api",
            ["TrustAuthority:WorkloadSharedKeyBase64"] = WorkloadKey,
            ["TeamMembershipReconciler:Issuer"] = "enterpriseforms-team-membership-reconciler",
            ["TeamMembershipReconciler:Audience"] = "authorization-authority-reconciler",
            ["TeamMembershipReconciler:SharedKeyBase64"] = ReconcilerKey,
            ["RetentionWorker:Issuer"] = variant == "workload-issuer" ? "enterpriseforms-business-api" : RetentionIssuer,
            ["RetentionWorker:Audience"] = variant == "partial" ? null : RetentionAudience,
            ["RetentionWorker:SharedKeyBase64"] = variant switch { "workload-key" => WorkloadKey, "reconciler-key" => ReconcilerKey, "partial" => null, _ => RetentionKey },
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var failure = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddRetention(configuration));
        Assert.Contains(variant == "partial" ? "configured completely" : "own key and issuer", failure.Message, StringComparison.Ordinal);

        settings["RetentionWorker:Issuer"] = RetentionIssuer;
        settings["RetentionWorker:Audience"] = RetentionAudience;
        settings["RetentionWorker:SharedKeyBase64"] = RetentionKey;
        new ServiceCollection().AddRetention(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
    }
}
