using System.Security.Claims;
using AuthorizationAuthority.Application.Common;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace AuthorizationAuthority.Api.Composition;

/// <summary>
/// Service-to-service authentication for the internal contract (TRUST_AUTHORITY_ARCHITECTURE.md §5):
/// (1) a workload bearer credential identifying the business API deployment, (2) a separate operator credential for
/// the operator plane, and (3) independent validation of the delegated end-user assertion carried in
/// <c>X-Delegated-User-Assertion</c>. The authority never trusts a user id in JSON from the business API.
/// Stage A uses HS256 shared credentials issued through deployment configuration (synthetic in Compose); production
/// requires mTLS + Entra workload identity and Entra user tokens (PB-08) — the TestIdentityProvider is refused there.
/// </summary>
public static class InternalAuthentication
{
    public const string WorkloadScheme = "Workload";
    public const string OperatorScheme = "Operator";
    public const string WorkloadPolicy = "WorkloadCaller";
    public const string OperatorPolicy = "OperatorCaller";

    /// <summary>
    /// Phase C7 OD-1: the separate field-protection verifier workload (privileged organization-wide migration catalogue). Its
    /// own credential, scheme and role; the business API's workload credential can never satisfy it. Unconfigured ⇒ no scheme
    /// is registered and the policy denies everything (fail closed).
    /// </summary>
    public const string VerifierScheme = "Verifier";
    public const string VerifierPolicy = "VerifierCaller";
    public const string VerifierRole = "field-protection-verifier";

    /// <summary>
    /// Phase C8 AC-9 (D8-12): the business Worker's team-membership reconciler. Its own credential, scheme and role; it satisfies
    /// only the read-only outcome lookup, and no other credential satisfies that endpoint. Unconfigured ⇒ no scheme is
    /// registered and the policy denies everything (fail closed), as for the verifier.
    /// </summary>
    public const string ReconcilerScheme = "Reconciler";
    public const string ReconcilerPolicy = "ReconcilerCaller";
    public const string ReconcilerRole = "business-projection-reconciler";
    /// <summary>
    /// C8 M2 Stage 1 (D8-33): the Platform Console workload. Its own credential, scheme and role; it satisfies only the platform
    /// plane (<c>/internal/v1/platform/*</c>), always together with a Platform Operator assertion. Unconfigured => no scheme is
    /// registered and the policy denies everything (fail closed). The business workload and operator credentials never satisfy it.
    /// </summary>
    public const string PlatformConsoleScheme = "PlatformConsole";
    public const string PlatformConsolePolicy = "PlatformConsoleCaller";
    public const string PlatformConsoleRole = "platform-console";

    /// <summary>
    /// IX-2 (IX-D6, OD-1 pattern): the search-index builder workload. Its own credential, scheme and role; it satisfies only the
    /// builder plane (<c>/internal/v1/search-index-builder/*</c>), carries no user assertion, and no other credential satisfies
    /// that plane. Unconfigured => no scheme is registered and the policy denies everything (fail closed).
    /// </summary>
    public const string SearchIndexBuilderScheme = "SearchIndexBuilder";
    public const string SearchIndexBuilderPolicy = "SearchIndexBuilderCaller";
    public const string SearchIndexBuilderRole = "search-index-builder";

    /// <summary>
    /// Phase C16 (C16-AIR-01): the business Worker's retention purge workload. Its own credential, scheme and role; it alone satisfies the
    /// retention disposition routes (record purge, field history, attachment versions, authorization read). The business API's workload
    /// credential never does. Unconfigured => no scheme is registered and the policy denies everything (purges fail closed).
    /// </summary>
    public const string RetentionWorkerScheme = "RetentionWorker";
    public const string RetentionWorkerPolicy = "RetentionWorkerCaller";
    public const string RetentionWorkerRole = "business-retention-worker";

    /// <summary>The signed-in Platform Operator, asserted by the Platform Console with its own key (never the business user-assertion key).</summary>
    public const string OperatorAssertionHeader = "X-Platform-Operator-Assertion";
    public const string UserAssertionHeader = "X-Delegated-User-Assertion";
    public const string CorrelationHeader = "X-Correlation-Id";

    /// <summary>Phase C15: base64 SHA-256 digest of the caller's session secret (record challenge unlock binding); never an identity.</summary>
    public const string DelegatedSessionDigestHeader = "X-Delegated-Session-Digest";

    /// <summary>
    /// Phase C17: the governance export authorization a content read is made for (FullTenantAuthorized/MigrationPackage generation,
    /// publication and download re-verification). A reference only: the Authority releases content through it only when that authorization
    /// is the caller's own, live, and its data-governance grant is executed and unrevoked (GovernanceExportBasis).
    /// </summary>
    public const string GovernanceExportAuthorizationHeader = "X-Governance-Export-Authorization";

    public static IServiceCollection AddInternalAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<IdentityOptions>(configuration.GetSection(IdentityOptions.SectionName));
        services.AddSingleton<DelegatedUserAssertionValidator>();
        services.AddSingleton<PlatformOperatorAssertionValidator>();
        services.AddHostedService<IdentityPolicyStartupGuard>();

        var identity = configuration.GetSection(IdentityOptions.SectionName).Get<IdentityOptions>() ?? new IdentityOptions();
        var authentication = services.AddAuthentication(WorkloadScheme)
            .AddJwtBearer(WorkloadScheme, options => Configure(options, identity.Workload))
            .AddJwtBearer(OperatorScheme, options => Configure(options, identity.Operator));
        var verifierConfigured = identity.Verifier.IsConfigured;
        if (verifierConfigured)
        {
            authentication.AddJwtBearer(VerifierScheme, options => Configure(options, identity.Verifier));
        }

        var reconcilerConfigured = identity.Reconciler.IsConfigured;
        if (reconcilerConfigured)
        {
            authentication.AddJwtBearer(ReconcilerScheme, options => Configure(options, identity.Reconciler));
        }

        var retentionConfigured = identity.RetentionWorker.IsConfigured;
        if (retentionConfigured)
        {
            authentication.AddJwtBearer(RetentionWorkerScheme, options => Configure(options, identity.RetentionWorker));
        }

        var builderConfigured = identity.SearchIndexBuilder.IsConfigured;
        if (builderConfigured)
        {
            authentication.AddJwtBearer(SearchIndexBuilderScheme, options => Configure(options, identity.SearchIndexBuilder));
        }

        var consoleConfigured = identity.PlatformConsole.IsConfigured && identity.OperatorAssertion.IsConfigured;
        if (consoleConfigured)
        {
            authentication.AddJwtBearer(PlatformConsoleScheme, options => Configure(options, identity.PlatformConsole));
        }

        services.AddAuthorizationBuilder()
            .AddPolicy(WorkloadPolicy, policy => policy.AddAuthenticationSchemes(WorkloadScheme).RequireAuthenticatedUser().RequireClaim("workload_role", "business-api"))
            .AddPolicy(OperatorPolicy, policy => policy.AddAuthenticationSchemes(OperatorScheme).RequireAuthenticatedUser().RequireClaim("workload_role", "authority-operator"))
            .AddPolicy(VerifierPolicy, policy =>
            {
                if (verifierConfigured)
                {
                    policy.AddAuthenticationSchemes(VerifierScheme).RequireAuthenticatedUser().RequireClaim("workload_role", VerifierRole);
                }
                else
                {
                    // No verifier credential in this deployment: nothing can ever satisfy the policy.
                    policy.AddAuthenticationSchemes(WorkloadScheme).RequireAssertion(_ => false);
                }
            })
            .AddPolicy(ReconcilerPolicy, policy =>
            {
                if (reconcilerConfigured)
                {
                    policy.AddAuthenticationSchemes(ReconcilerScheme).RequireAuthenticatedUser().RequireClaim("workload_role", ReconcilerRole);
                }
                else
                {
                    // No reconciler credential in this deployment: nothing can ever satisfy the policy.
                    policy.AddAuthenticationSchemes(WorkloadScheme).RequireAssertion(_ => false);
                }
            })
            .AddPolicy(RetentionWorkerPolicy, policy =>
            {
                if (retentionConfigured)
                {
                    policy.AddAuthenticationSchemes(RetentionWorkerScheme).RequireAuthenticatedUser().RequireClaim("workload_role", RetentionWorkerRole);
                }
                else
                {
                    // No retention worker credential in this deployment: nothing can ever satisfy the policy.
                    policy.AddAuthenticationSchemes(WorkloadScheme).RequireAssertion(_ => false);
                }
            })
            .AddPolicy(SearchIndexBuilderPolicy, policy =>
            {
                if (builderConfigured)
                {
                    policy.AddAuthenticationSchemes(SearchIndexBuilderScheme).RequireAuthenticatedUser().RequireClaim("workload_role", SearchIndexBuilderRole);
                }
                else
                {
                    // No builder credential in this deployment: nothing can ever satisfy the policy.
                    policy.AddAuthenticationSchemes(WorkloadScheme).RequireAssertion(_ => false);
                }
            })
            .AddPolicy(PlatformConsolePolicy, policy =>
            {
                if (consoleConfigured)
                {
                    policy.AddAuthenticationSchemes(PlatformConsoleScheme).RequireAuthenticatedUser().RequireClaim("workload_role", PlatformConsoleRole);
                }
                else
                {
                    // No Platform Console credential in this deployment: nothing can ever satisfy the policy.
                    policy.AddAuthenticationSchemes(WorkloadScheme).RequireAssertion(_ => false);
                }
            });
        return services;
    }

    private static void Configure(JwtBearerOptions options, CredentialOptions credential)
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = credential.Issuer ?? "unconfigured",
            ValidAudience = credential.Audience ?? "unconfigured",
            IssuerSigningKey = credential.SymmetricKey(),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            RequireSignedTokens = true,
            RequireExpirationTime = true,
        };
    }

    /// <summary>Resolves the delegated end user from the assertion header; absent/invalid ⇒ 401.</summary>
    public static VerifiedActor RequireActor(HttpContext context, DelegatedUserAssertionValidator validator)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(validator);
        var assertion = context.Request.Headers[UserAssertionHeader].ToString();
        var workload = context.User.FindFirstValue("workload_name") ?? "unknown";
        var actor = validator.Validate(assertion, workload);
        // Phase C15: the session digest travels with the actor to every service (a repeated header is ignored: fail closed, no session).
        var digests = context.Request.Headers[DelegatedSessionDigestHeader];
        actor = digests.Count == 1 && !string.IsNullOrWhiteSpace(digests[0]) ? actor with { DelegatedSessionDigestBase64 = digests[0] } : actor;
        // Phase C17: a repeated or malformed governance header is ignored (the read then uses the caller's own access only).
        var governance = context.Request.Headers[GovernanceExportAuthorizationHeader];
        return governance.Count == 1 && Guid.TryParseExact(governance[0], "D", out var exportAuthorizationId) && exportAuthorizationId != Guid.Empty
            ? actor with { GovernanceExportAuthorizationId = exportAuthorizationId }
            : actor;
    }

    /// <summary>Like <see cref="RequireActor"/> but returns null when no assertion header is present (workload-only operations that carry their own authorization reference). An invalid assertion is still rejected.</summary>
    public static VerifiedActor? TryActor(HttpContext context, DelegatedUserAssertionValidator validator)
    {
        ArgumentNullException.ThrowIfNull(context);
        return string.IsNullOrWhiteSpace(context.Request.Headers[UserAssertionHeader].ToString()) ? null : RequireActor(context, validator);
    }

    /// <summary>C8 M2: the signed-in Platform Operator from <see cref="OperatorAssertionHeader"/>; absent or invalid => 401. The registry decides whether that identity is an active operator.</summary>
    public static VerifiedActor RequireOperator(HttpContext context, PlatformOperatorAssertionValidator validator)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(validator);
        return validator.Validate(context.Request.Headers[OperatorAssertionHeader].ToString(), context.User.FindFirstValue("workload_name") ?? "platform-console");
    }

    public static Guid Correlation(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Guid.TryParse(context.Request.Headers[CorrelationHeader].ToString(), out var id) ? id : Guid.CreateVersion7();
    }

    /// <summary>
    /// E3-M2f-2 (CAP-S3/S5/S6): the business envelope capability the request declares in
    /// <see cref="AuthorizationAuthority.Application.Features.Content.ClientEnvelopeCapability.HeaderName"/>. Every header instance is
    /// passed to the parser, so a repeated header is level 1; nothing is echoed or logged here.
    /// </summary>
    public static AuthorizationAuthority.Application.Features.Content.ClientEnvelopeCapability EnvelopeCapability(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return AuthorizationAuthority.Application.Features.Content.ClientEnvelopeCapability.FromHeaderValues(
            context.Request.Headers[AuthorizationAuthority.Application.Features.Content.ClientEnvelopeCapability.HeaderName]);
    }
}

public class CredentialOptions
{
    public string? Issuer { get; set; }

    public string? Audience { get; set; }

    /// <summary>Base64 of a ≥32-byte random secret, from deployment secret configuration. Never committed.</summary>
    public string? SharedKeyBase64 { get; set; }

    public SymmetricSecurityKey SymmetricKey()
    {
        var bytes = string.IsNullOrWhiteSpace(SharedKeyBase64) ? new byte[32] : Convert.FromBase64String(SharedKeyBase64);
        return new SymmetricSecurityKey(bytes.Length >= 32 ? bytes : new byte[32]);
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Issuer) && !string.IsNullOrWhiteSpace(Audience) && !string.IsNullOrWhiteSpace(SharedKeyBase64) && Convert.FromBase64String(SharedKeyBase64).Length >= 32;
}

public sealed class UserAssertionOptions : CredentialOptions
{
    /// <summary>TestIdentityProvider (Development/Testing only) or EntraId (not implemented in Stage A ⇒ refused at startup, fail closed).</summary>
    public string ProviderKind { get; set; } = "Unconfigured";
}

public sealed class IdentityOptions
{
    public const string SectionName = "Identity";

    public CredentialOptions Workload { get; set; } = new();

    public CredentialOptions Operator { get; set; } = new();

    /// <summary>Optional (Phase C7 OD-1): the field-protection verifier workload credential; absent ⇒ the migration catalogue is unreachable.</summary>
    public CredentialOptions Verifier { get; set; } = new();

    /// <summary>Optional (Phase C8 AC-9): the team-membership reconciler credential; absent ⇒ the outcome lookup is unreachable.</summary>
    public CredentialOptions Reconciler { get; set; } = new();

    /// <summary>Optional (IX-2): the search-index builder workload credential; absent => the builder plane is unreachable.</summary>
    public CredentialOptions SearchIndexBuilder { get; set; } = new();

    /// <summary>Phase C16 (C16-AIR-01): the business Worker's retention purge credential.</summary>
    public CredentialOptions RetentionWorker { get; set; } = new();

    /// <summary>Optional (C8 M2): the Platform Console workload credential; absent => the platform plane is unreachable.</summary>
    public CredentialOptions PlatformConsole { get; set; } = new();

    /// <summary>Optional (C8 M2): the key the Platform Console signs operator assertions with; required together with <see cref="PlatformConsole"/>.</summary>
    public CredentialOptions OperatorAssertion { get; set; } = new();

    public UserAssertionOptions UserAssertion { get; set; } = new();
}

public sealed class DelegatedUserAssertionValidator(IOptions<IdentityOptions> options)
{
    private readonly JsonWebTokenHandler handler = new();

    public VerifiedActor Validate(string assertion, string workloadName)
    {
        var settings = options.Value.UserAssertion;
        if (string.IsNullOrWhiteSpace(assertion) || !settings.IsConfigured)
        {
            throw new AuthorityException(AuthorityErrorCodes.Unauthorized, 401, false, "delegated user assertion missing");
        }

        var result = handler.ValidateTokenAsync(assertion, new TokenValidationParameters
        {
            ValidIssuer = settings.Issuer,
            ValidAudience = settings.Audience,
            IssuerSigningKey = settings.SymmetricKey(),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            RequireSignedTokens = true,
            RequireExpirationTime = true,
        }).GetAwaiter().GetResult();
        if (!result.IsValid)
        {
            throw new AuthorityException(AuthorityErrorCodes.Unauthorized, 401, false, "delegated user assertion invalid");
        }

        var subject = result.Claims.TryGetValue("sub", out var sub) ? sub?.ToString() : null;
        var issuer = result.Claims.TryGetValue("iss", out var iss) ? iss?.ToString() : null;
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(issuer))
        {
            throw new AuthorityException(AuthorityErrorCodes.Unauthorized, 401, false, "delegated user assertion lacks iss/sub");
        }

        return new VerifiedActor(issuer, subject, workloadName);
    }
}

/// <summary>Fail closed: all three credentials configured; TestIdentityProvider only in Development/Testing; Production needs EntraId (unimplemented ⇒ refuse).</summary>
public sealed class IdentityPolicyStartupGuard(IOptions<IdentityOptions> options, IHostEnvironment environment, IConfiguration configuration) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (HostExecutionMode.IsOpenApiDocumentGeneration)
        {
            return Task.CompletedTask;
        }

        var identity = options.Value;
        if (!identity.Workload.IsConfigured || !identity.Operator.IsConfigured || !identity.UserAssertion.IsConfigured)
        {
            throw new InvalidOperationException("Identity:Workload, Identity:Operator and Identity:UserAssertion must be configured with ≥256-bit secrets (fail closed).");
        }

        if (identity.Workload.SharedKeyBase64 == identity.Operator.SharedKeyBase64 || identity.Workload.SharedKeyBase64 == identity.UserAssertion.SharedKeyBase64)
        {
            throw new InvalidOperationException("Workload, operator and user-assertion credentials must be distinct.");
        }

        var verifier = identity.Verifier;
        var verifierPartlyConfigured = !string.IsNullOrWhiteSpace(verifier.Issuer) || !string.IsNullOrWhiteSpace(verifier.Audience) || !string.IsNullOrWhiteSpace(verifier.SharedKeyBase64);
        if (verifierPartlyConfigured && !verifier.IsConfigured)
        {
            throw new InvalidOperationException("Identity:Verifier must be configured completely (issuer, audience, ≥256-bit key) or not at all.");
        }

        if (verifier.IsConfigured && (verifier.SharedKeyBase64 == identity.Workload.SharedKeyBase64 || verifier.SharedKeyBase64 == identity.Operator.SharedKeyBase64 || verifier.SharedKeyBase64 == identity.UserAssertion.SharedKeyBase64
                                      || verifier.Issuer == identity.Workload.Issuer || verifier.Issuer == identity.Operator.Issuer))
        {
            throw new InvalidOperationException("The verifier credential must have its own key and issuer, distinct from the workload, operator and user-assertion credentials (OD-1).");
        }

        ValidateReconciler(identity, environment, configuration);
        ValidateRetentionWorker(identity);
        ValidatePlatformConsole(identity, environment, configuration);
        ValidateSearchIndexBuilder(identity, environment, configuration);

        var provider = identity.UserAssertion.ProviderKind;
        var testProviderAllowed = environment.IsDevelopment() || environment.IsEnvironment("Testing");
        if (string.Equals(provider, "TestIdentityProvider", StringComparison.Ordinal) && !testProviderAllowed)
        {
            throw new InvalidOperationException("TestIdentityProvider user assertions are permitted only in Development/Testing (PB-08).");
        }

        if (!string.Equals(provider, "TestIdentityProvider", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Identity:UserAssertion:ProviderKind '{provider}' is not implemented in Stage A; Entra ID validation (PB-08) is required before Staging/Production. Refusing to start.");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// C8 M2 Stage 1: the Platform Console credential and the operator-assertion key are configured together or not at all, each
    /// with its own key and issuer, distinct from every other credential (with HS256 the key separates callers). Outside
    /// Development/Testing a configured console requires client certificates, as for the reconciler; the platform plane itself
    /// stays Unavailable there until PB-08.
    /// </summary>
    public static void ValidatePlatformConsole(IdentityOptions identity, IHostEnvironment environment, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(configuration);
        static bool Partly(CredentialOptions c) => !string.IsNullOrWhiteSpace(c.Issuer) || !string.IsNullOrWhiteSpace(c.Audience) || !string.IsNullOrWhiteSpace(c.SharedKeyBase64);
        var console = identity.PlatformConsole;
        var assertion = identity.OperatorAssertion;
        if ((Partly(console) && !console.IsConfigured) || (Partly(assertion) && !assertion.IsConfigured) || console.IsConfigured != assertion.IsConfigured)
        {
            throw new InvalidOperationException("Identity:PlatformConsole and Identity:OperatorAssertion must both be configured completely (issuer, audience, >=256-bit key) or both be absent.");
        }

        if (!console.IsConfigured)
        {
            return;
        }

        var others = new[] { identity.Workload, identity.Operator, identity.UserAssertion, identity.Verifier, identity.Reconciler };
        foreach (var mine in new[] { console, assertion })
        {
            if (others.Any(o => !string.IsNullOrWhiteSpace(o.SharedKeyBase64) && o.SharedKeyBase64 == mine.SharedKeyBase64) || others.Any(o => !string.IsNullOrWhiteSpace(o.Issuer) && o.Issuer == mine.Issuer))
            {
                throw new InvalidOperationException("The Platform Console credential and the operator-assertion key must each have their own key and issuer, distinct from the workload, operator, user-assertion, verifier and reconciler credentials.");
            }
        }

        if (console.SharedKeyBase64 == assertion.SharedKeyBase64 || console.Issuer == assertion.Issuer)
        {
            throw new InvalidOperationException("The Platform Console credential and the operator-assertion key must differ from each other.");
        }

        var syntheticEnvironment = environment.IsDevelopment() || environment.IsEnvironment("Testing");
        if (!syntheticEnvironment && !string.Equals(configuration["Kestrel:EndpointDefaults:ClientCertificateMode"], "RequireCertificate", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Outside Development/Testing the Platform Console policy requires the server to demand client certificates (Kestrel:EndpointDefaults:ClientCertificateMode = RequireCertificate).");
        }
    }

    /// <summary>
    /// IX-2: the search-index builder credential is complete or absent, and has its own key and issuer, distinct from every other
    /// credential (with HS256 the key, not the role claim, separates callers). Outside Development/Testing a configured builder
    /// requires the server to demand client certificates, as for the reconciler.
    /// </summary>
    public static void ValidateSearchIndexBuilder(IdentityOptions identity, IHostEnvironment environment, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(configuration);
        var builder = identity.SearchIndexBuilder;
        var partlyConfigured = !string.IsNullOrWhiteSpace(builder.Issuer) || !string.IsNullOrWhiteSpace(builder.Audience) || !string.IsNullOrWhiteSpace(builder.SharedKeyBase64);
        if (partlyConfigured && !builder.IsConfigured)
        {
            throw new InvalidOperationException("Identity:SearchIndexBuilder must be configured completely (issuer, audience, >=256-bit key) or not at all.");
        }

        if (!builder.IsConfigured)
        {
            return;
        }

        var others = new[] { identity.Workload, identity.Operator, identity.UserAssertion, identity.Verifier, identity.Reconciler, identity.PlatformConsole, identity.OperatorAssertion };
        if (others.Any(o => !string.IsNullOrWhiteSpace(o.SharedKeyBase64) && o.SharedKeyBase64 == builder.SharedKeyBase64)
            || others.Any(o => !string.IsNullOrWhiteSpace(o.Issuer) && o.Issuer == builder.Issuer))
        {
            throw new InvalidOperationException("The search-index builder credential must have its own key and issuer, distinct from every other workload, operator and assertion credential.");
        }

        var syntheticEnvironment = environment.IsDevelopment() || environment.IsEnvironment("Testing");
        if (!syntheticEnvironment && !string.Equals(configuration["Kestrel:EndpointDefaults:ClientCertificateMode"], "RequireCertificate", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Outside Development/Testing the search-index builder policy requires the server to demand client certificates (Kestrel:EndpointDefaults:ClientCertificateMode = RequireCertificate).");
        }
    }

    /// <summary>
    /// Phase C8 AC-9. C-2: the reconciler credential is complete or absent, and has its own key and issuer, distinct from the
    /// workload, operator, user-assertion and verifier credentials (with HS256 the key, not the role claim, separates callers).
    /// C-1: outside Development/Testing a configured reconciler requires the server to demand client certificates.
    /// </summary>
    public static void ValidateReconciler(IdentityOptions identity, IHostEnvironment environment, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(configuration);
        var reconciler = identity.Reconciler;
        var partlyConfigured = !string.IsNullOrWhiteSpace(reconciler.Issuer) || !string.IsNullOrWhiteSpace(reconciler.Audience) || !string.IsNullOrWhiteSpace(reconciler.SharedKeyBase64);
        if (partlyConfigured && !reconciler.IsConfigured)
        {
            throw new InvalidOperationException("Identity:Reconciler must be configured completely (issuer, audience, ≥256-bit key) or not at all (C-2).");
        }

        if (!reconciler.IsConfigured)
        {
            return;
        }

        var others = new[] { identity.Workload, identity.Operator, identity.UserAssertion, identity.Verifier };
        if (others.Any(o => !string.IsNullOrWhiteSpace(o.SharedKeyBase64) && o.SharedKeyBase64 == reconciler.SharedKeyBase64)
            || others.Any(o => !string.IsNullOrWhiteSpace(o.Issuer) && o.Issuer == reconciler.Issuer))
        {
            throw new InvalidOperationException("The reconciler credential must have its own key and issuer, distinct from the workload, operator, user-assertion and verifier credentials (C-2).");
        }

        var syntheticEnvironment = environment.IsDevelopment() || environment.IsEnvironment("Testing");
        if (!syntheticEnvironment && !string.Equals(configuration["Kestrel:EndpointDefaults:ClientCertificateMode"], "RequireCertificate", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Outside Development/Testing the reconciler policy requires the server to demand client certificates (Kestrel:EndpointDefaults:ClientCertificateMode = RequireCertificate, C-1).");
        }
    }
    /// <summary>
    /// C16-AIR-01: the retention worker credential is complete or absent, and has its own key and issuer (distinct from every other workload
    /// credential), so no other caller — the business API's workload credential above all — can mint a retention-worker token.
    /// </summary>
    public static void ValidateRetentionWorker(IdentityOptions identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var worker = identity.RetentionWorker;
        var partlyConfigured = !string.IsNullOrWhiteSpace(worker.Issuer) || !string.IsNullOrWhiteSpace(worker.Audience) || !string.IsNullOrWhiteSpace(worker.SharedKeyBase64);
        if (partlyConfigured && !worker.IsConfigured)
        {
            throw new InvalidOperationException("Identity:RetentionWorker must be configured completely (issuer, audience, ≥256-bit key) or not at all.");
        }

        if (!worker.IsConfigured)
        {
            return;
        }

        var others = new[] { identity.Workload, identity.Operator, identity.UserAssertion, identity.Verifier, identity.Reconciler, identity.SearchIndexBuilder, identity.PlatformConsole, identity.OperatorAssertion };
        if (others.Any(o => !string.IsNullOrWhiteSpace(o.SharedKeyBase64) && o.SharedKeyBase64 == worker.SharedKeyBase64)
            || others.Any(o => !string.IsNullOrWhiteSpace(o.Issuer) && o.Issuer == worker.Issuer))
        {
            throw new InvalidOperationException("The retention worker credential must have its own key and issuer, distinct from every other workload credential (C16-AIR-01).");
        }
    }
}

/// <summary>
/// C8 M2 Stage 1: validates the Platform Operator assertion the Platform Console attaches to every platform-plane call (HS256 with the
/// dedicated <c>Identity:OperatorAssertion</c> key; production: the operator's Entra token, PB-08). Yields the asserted identity only;
/// whether it is an active operator is decided by the registry, and the evidence of every decision is verified separately.
/// </summary>
public sealed class PlatformOperatorAssertionValidator(IOptions<IdentityOptions> options)
{
    private readonly JsonWebTokenHandler handler = new();

    public VerifiedActor Validate(string assertion, string workloadName)
    {
        var settings = options.Value.OperatorAssertion;
        if (string.IsNullOrWhiteSpace(assertion) || !settings.IsConfigured)
        {
            throw new AuthorityException(AuthorityErrorCodes.Unauthorized, 401, false, "platform operator assertion missing");
        }

        var result = handler.ValidateTokenAsync(assertion, new TokenValidationParameters
        {
            ValidIssuer = settings.Issuer,
            ValidAudience = settings.Audience,
            IssuerSigningKey = settings.SymmetricKey(),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            RequireSignedTokens = true,
            RequireExpirationTime = true,
        }).GetAwaiter().GetResult();
        if (!result.IsValid)
        {
            throw new AuthorityException(AuthorityErrorCodes.Unauthorized, 401, false, "platform operator assertion invalid");
        }

        var subject = result.Claims.TryGetValue("sub", out var sub) ? sub?.ToString() : null;
        var issuer = result.Claims.TryGetValue("iss", out var iss) ? iss?.ToString() : null;
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(issuer))
        {
            throw new AuthorityException(AuthorityErrorCodes.Unauthorized, 401, false, "platform operator assertion lacks iss/sub");
        }

        return new VerifiedActor(issuer, subject, workloadName);
    }
}
