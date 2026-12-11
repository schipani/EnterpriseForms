using AuthorizationAuthority.Api.Composition;
using AuthorizationAuthority.Api.Features.Audit;
using AuthorizationAuthority.Api.Features.Authorization;
using AuthorizationAuthority.Api.Features.Catalogue;
using AuthorizationAuthority.Api.Features.Content;
using AuthorizationAuthority.Api.Features.FieldSearch;
using AuthorizationAuthority.Api.Features.Health;
using AuthorizationAuthority.Api.Features.OperatorPlane;
using AuthorizationAuthority.Api.Features.SecurityCommands;
using AuthorizationAuthority.Api.Features.Sessions;
using AuthorizationAuthority.Infrastructure;

namespace AuthorizationAuthority.Api;

/// <summary>
/// Independently deployed Authorization Authority. Internal network only; never exposed through the browser API.
/// Host start fails closed unless an approved signing provider, distinct workload/operator/user-assertion credentials
/// and a permitted archive provider are configured for the environment.
/// </summary>
public sealed class Program
{
    private Program()
    {
    }

    public static int Main(string[] args)
    {
        if (ProbeCommand.TryRun(args, out var probeExitCode))
        {
            return probeExitCode;
        }

        // E3-M2f-3i: the capability-refusal evidence index, a separate privileged step (migration identity, CREATE INDEX
        // CONCURRENTLY, no EF migration, no grant re-application). It refuses --migrate and the floor command alongside it, so it
        // is dispatched first.
        if (CapabilityRefusalEvidenceIndexCommand.TryRun(args, out var evidenceIndexExitCode))
        {
            return evidenceIndexExitCode;
        }

        // C10 M1-WP10: read-only legacy lineage dry-run report (Development/Testing; one verified REPEATABLE READ, READ ONLY
        // transaction on its own connection; no write path). It accepts no other command or host argument alongside it.
        if (LegacyLineageDryRunCommand.TryRun(args, out var lineageExitCode))
        {
            return lineageExitCode;
        }

        // E3-M2b-1F: Release B only, an explicit operator action; ordinary --migrate never applies the floor, and the two are
        // never combined in one invocation (the command refuses --migrate alongside it).
        if (ContentAcceptanceFloorCommand.TryRun(args, out var floorExitCode))
        {
            return floorExitCode;
        }

        if (MigrateCommand.TryRun(args, out var migrateExitCode))
        {
            return migrateExitCode;
        }

        // IX-7 ST-PERF-7: the seal-throughput harness runs on the fully composed host (same signer, policy and pin), then exits.
        var measureSeal = SealThroughputCommand.Requested(args, out var sealCount, out var sealConcurrency, out args);
        // E-5: Development/Testing operator command, run on the composed host (same store and signing provider), then exits.
        var activateKey = IntegrityKeyActivationCommand.Requested(args, out var activation, out args);
        // SEC-BL-01 WP-3: Development/Testing baseline reconciliation, run on the composed host, then exits.
        var runBaseline = JournalBaselineCommand.Requested(args, out var baselineArguments, out args);
        // SEC-BL-01 WP-5a.1: explicit provisioning of a disposable Development/Testing archive, run on the composed host, then exits.
        var provisionArchive = ArchiveProvisioningCommand.Requested(args, out args);
        // SEC-BL-01 G14-R2: controlled audit-stream recovery command line (Development/Testing; no HTTP endpoint), then exits.
        var runRecovery = JournalRecoveryCommand.Requested(args, out var recoveryArguments, out args);
        var builder = WebApplication.CreateBuilder(args);

        builder.Services.ConfigureHttpJsonOptions(options => AuthorityJson.Configure(options.SerializerOptions));
        builder.Services.AddProblemDetails();
        builder.Services.AddExceptionHandler<AuthorityExceptionHandler>();
        builder.Services.AddOpenApi(InternalApi.DocumentName, options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info ??= new Microsoft.OpenApi.OpenApiInfo();
                document.Info.Title = "Enterprise Forms Authorization Authority (INTERNAL)";
                document.Info.Version = "internal-v1";
                document.Info.Description = "Private contract. Reachable only over the authority network path with the workload credential and a delegated user assertion. Not part of the browser-facing API.";
                document.Servers = [];
                return Task.CompletedTask;
            });
        });

        builder.Services.AddAuthorityInfrastructure(builder.Configuration, builder.Environment);
        builder.Services.AddSigningProviderConfiguration(builder.Configuration, builder.Environment);
        // IX-1 (C-126): Authority-owned search index; Disabled unless configured, Dark (no query path) only in Development/Testing.
        builder.Services.AddSearchIndex(builder.Configuration, builder.Environment);
        builder.Services.AddSearchAccessProjection(builder.Configuration, builder.Environment); // IX-5a: dark Tier 2 access projection
        // C-137 (R-37): optional phase-duration diagnostics; off unless configured, Development/Testing only.
        builder.Services.AddOperationTiming(builder.Configuration, builder.Environment);
        // Phase C5 (D10): field-scoped contributor writes; off unless the deployment sets exactly "true"; refused in Production.
        builder.Services.AddSingleton(AuthorizationAuthority.Application.Features.Content.ShareContributorWriteSwitch.Create(
            builder.Configuration[AuthorizationAuthority.Application.Features.Content.ShareContributorWriteSwitch.ConfigurationKey],
            builder.Environment.IsProduction(),
            builder.Environment.IsEnvironment("Testing")));
        // E3-M2e (OD-M2e-07): Envelope v2 acceptance; off unless the deployment sets exactly "true"; refused outside Development/Testing,
        // without Release B RequiredFloor 3, or without the data-key ledger migration. E3-M2e-1 is dark: never enabled.
        builder.Services.AddEnvelopeV2Acceptance();
        // E3-M2f-2 (§9): the business envelope capability floor; deployment floor from Content:MinimumBusinessEnvelopeCapability (absent => 1,
        // exactly "1" or "2" otherwise; anything else refuses the start). The check itself runs at the seven content entry points.
        builder.Services.AddEnvelopeCapabilityFloor();

        // E3-M2f-3b: bounded capability-refusal evidence on the organization audit stream (recorder, endpoint filter on the seven
        // capability routes, in-memory retry). Never changes a refusal; adds no endpoint, permission or configuration key.
        builder.Services.AddCapabilityRefusalEvidence();
        AuthorizationAuthority.Api.Features.Health.TestStackIdentityEndpoints.RefuseOutsideTesting(builder.Configuration, builder.Environment);
        builder.Services.AddInternalAuthentication(builder.Configuration);
        // Phase C8 AC-9: read-only outcome lookup for the business reconciler (own credential, rate limit; bad limits fail at startup).
        builder.Services.AddReconcilerLookup(builder.Configuration);
        builder.Services.AddAuditAccess(builder.Configuration); // C8 M4-2 (AC-8.3) audit-access evidence, TC-3 bounds
        AuthorizationAuthority.Api.Features.SecurityOverview.SecurityOverviewEndpoints.AddSecurityOverview(builder.Services); // C8 M4-4 (AC-8.4/8.5)
        // Phase C7 M2 (OD-7): AC-6 approvals are unavailable unless the development-only synthetic step-up path is configured;
        // Create refuses that path outside Development/Testing or without the synthetic TestIdentityProvider (startup failure).
        builder.Services.AddSingleton(AuthorizationAuthority.Application.Features.SecurityCommands.FieldSearchApprovalGate.Create(
            builder.Configuration[AuthorizationAuthority.Application.Features.SecurityCommands.FieldSearchApprovalGate.ConfigurationKey],
            builder.Environment.EnvironmentName,
            builder.Configuration["Identity:UserAssertion:ProviderKind"])
            // C-188 (D-H18): retained-field approvals are off unless FieldSearch:RetainedFieldApprovals=Enabled; an unknown value refuses startup.
            .WithRetainedFieldApprovals(builder.Configuration[AuthorizationAuthority.Application.Features.SecurityCommands.FieldSearchApprovalGate.RetainedFieldApprovalsKey]));
        // G27: Human commands (CreateShare, RevokeShare, TransferOwnership) require step-up assurance (PB-08), which is not available.
        // The synthetic path is accepted only in Development/Testing with the synthetic TestIdentityProvider.
        builder.Services.AddSingleton(AuthorizationAuthority.Application.Features.SecurityCommands.HumanCommandStepUpGate.Create(
            builder.Configuration[AuthorizationAuthority.Application.Features.SecurityCommands.HumanCommandStepUpGate.ConfigurationKey],
            builder.Environment.EnvironmentName,
            builder.Configuration["Identity:UserAssertion:ProviderKind"]));
        // C-191: an Abandoned resolution of a pending form publication needs the business publication coordinator's attestation, signed with
        // this dedicated key (distinct from every other credential; absent => no abandonment is ever accepted and the publication stays pending).
        builder.Services.AddSingleton(AuthorizationAuthority.Application.Features.SecurityCommands.FormPublicationAbandonmentVerifier.Create(
            builder.Configuration[AuthorizationAuthority.Application.Features.SecurityCommands.FormPublicationAbandonmentVerifier.ConfigurationKey],
            AuthorizationAuthority.Application.Features.SecurityCommands.FormPublicationAbandonmentVerifier.OtherCredentialSections
                .Select(name => builder.Configuration[$"Identity:{name}:SharedKeyBase64"])));
        // DR-C7-3: dual-controlled operator approvals for first/recovery Security Administrators. Unavailable unless configured;
        // Create refuses the development-only synthetic approver keys outside Development/Testing (startup failure).
        builder.Services.AddSingleton(AuthorizationAuthority.Application.Features.OperatorPlane.OperatorApprovalVerifier.Create(
            builder.Configuration.GetSection(AuthorizationAuthority.Application.Features.OperatorPlane.OperatorApprovalOptions.SectionName).Get<AuthorizationAuthority.Application.Features.OperatorPlane.OperatorApprovalOptions>(),
            builder.Environment.EnvironmentName));
        // C8 M2 Stages 1-2: Platform Operators. Unavailable unless configured; Create refuses the development-only synthetic mode
        // outside Development/Testing (startup failure). Production stays closed until PB-08, PIM and an independent review.
        builder.Services.AddSingleton(AuthorizationAuthority.Application.Features.PlatformOperators.PlatformOperatorPolicy.Create(
            builder.Configuration.GetSection(AuthorizationAuthority.Application.Features.PlatformOperators.PlatformOperatorOptions.SectionName).Get<AuthorizationAuthority.Application.Features.PlatformOperators.PlatformOperatorOptions>(),
            builder.Environment.EnvironmentName));
        // C8 onboarding (C-104): approved owner issuers and the legacy fixture bootstrap switch; both refused outside Development/Testing.
        builder.Services.AddSingleton(AuthorizationAuthority.Application.Features.OrganizationOnboarding.OrganizationOnboardingPolicy.Create(
            builder.Configuration.GetSection(AuthorizationAuthority.Application.Features.OrganizationOnboarding.OrganizationOnboardingOptions.SectionName).Get<AuthorizationAuthority.Application.Features.OrganizationOnboarding.OrganizationOnboardingOptions>(),
            builder.Environment.EnvironmentName));
        // C17: offboarding deletion deadlines are configuration (section OrganizationOffboarding); nothing is assumed when unset.
        builder.Services.AddSingleton(builder.Configuration.GetSection(AuthorizationAuthority.Application.Features.OrganizationOffboarding.OrganizationOffboardingOptions.SectionName)
            .Get<AuthorizationAuthority.Application.Features.OrganizationOffboarding.OrganizationOffboardingOptions>() ?? new AuthorizationAuthority.Application.Features.OrganizationOffboarding.OrganizationOffboardingOptions());
        // Phase C7 M1 (AC-5): provisional catalogue limits (section Catalogue, C-56 D4); a bad value fails at startup.
        var catalogueOptions = builder.Configuration.GetSection(AuthorizationAuthority.Application.Features.Catalogue.CatalogueOptions.SectionName).Get<AuthorizationAuthority.Application.Features.Catalogue.CatalogueOptions>() ?? new AuthorizationAuthority.Application.Features.Catalogue.CatalogueOptions();
        AuthorizationAuthority.Application.Features.Catalogue.CatalogueOptionsValidation.Validate(catalogueOptions);
        builder.Services.AddSingleton(catalogueOptions);
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Features.Catalogue.SearchCatalogueService>();
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Features.Catalogue.ProtectionReconciliationService>();
        // Phase C12 WP1: the export-authorization service (no security command, no revision change) and its separate manifest seal
        // (Exports:ManifestSeal; LocalDevelopment/VaultTransit in Development/Testing only, Unavailable elsewhere; startup refuses a shared key).
        builder.Services.AddExportAuthorization(builder.Configuration, builder.Environment);
        // Phase C13 WP1: the import-authorization service (no security command, no revision change; Imports section validated at startup).
        var importOptions = builder.Configuration.GetSection(AuthorizationAuthority.Application.Features.Imports.ImportAuthorizationOptions.SectionName).Get<AuthorizationAuthority.Application.Features.Imports.ImportAuthorizationOptions>()
                            ?? new AuthorizationAuthority.Application.Features.Imports.ImportAuthorizationOptions();
        AuthorizationAuthority.Application.Features.Imports.ImportAuthorizationOptions.Validate(importOptions);
        builder.Services.AddSingleton(importOptions);
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Features.Imports.ImportAuthorizationService>();
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Features.Imports.ImportIdentityMappingService>(); // Phase C17 (OD-AI-16)
        // Phase C16: two-person import operator approvals (audit stream only) and record-registration abandonment (OD-AI-10).
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Features.Imports.ImportOperatorApprovalService>();
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Features.Imports.RecordRegistrationAbandonmentService>();
        // Phase C14b: organization catalogue heads (no security command, no revision change, no signing).
        // CM-2: trust-on-first-use bootstrap only when the Authority itself runs in Development or Testing (never configurable by a request).
        builder.Services.AddSingleton(AuthorizationAuthority.Application.Features.OrganizationCatalogs.OrganizationCatalogOptions.ForEnvironment(builder.Environment.EnvironmentName));
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Features.OrganizationCatalogs.OrganizationCatalogService>();
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Features.OrganizationCatalogs.OrganizationLanguageEntitlementService>(); // BL-LANG-01
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Features.OrganizationCatalogs.OrganizationCatalogReconciliationService>();
        // Phase C15: record access challenges (Authority-held passphrase hashes, unlocks and throttling; no security command, no revision change).
        builder.Services.AddSingleton<AuthorizationAuthority.Infrastructure.Signing.Argon2idChallengeSecretHasher>();
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Common.Ports.IChallengeSecretHasher>(sp => sp.GetRequiredService<AuthorizationAuthority.Infrastructure.Signing.Argon2idChallengeSecretHasher>());
        // BL-DOCSEC-01 DS-2a: the document PIN derivation is the same Argon2id implementation (its own salt and parameters version).
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Common.Ports.IDocumentPinSecretDerivation>(sp => sp.GetRequiredService<AuthorizationAuthority.Infrastructure.Signing.Argon2idChallengeSecretHasher>());
        // C15 review M2: process-wide Argon2id concurrency bound and per-user verify rate limit (section RecordChallenges; validated at start-up).
        var recordChallengeOptions = builder.Configuration.GetSection(AuthorizationAuthority.Application.Features.RecordChallenges.RecordChallengeOptions.SectionName)
            .Get<AuthorizationAuthority.Application.Features.RecordChallenges.RecordChallengeOptions>() ?? new AuthorizationAuthority.Application.Features.RecordChallenges.RecordChallengeOptions();
        recordChallengeOptions.Validate();
        builder.Services.AddSingleton(recordChallengeOptions);
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Features.RecordChallenges.RecordChallengeHashingLimiter>();
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Features.RecordChallenges.IRecordChallengeVerifyRateLimiter, AuthorizationAuthority.Api.Features.RecordChallenges.RecordChallengeVerifyRateLimiter>();
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Features.RecordChallenges.RecordChallengeService>();
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Features.RecordChallenges.RecordSecurityPolicyService>(); // Phase C15 outstanding
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Features.RecordChallenges.RecordChallengeRecoveryService>();
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Features.Retention.RetentionPurgeService>(); // Phase C16
        // BL-DOCSEC-01 DS-2a: document PIN hashing shares the C15 Argon2id concurrency bound (with a per-organization share); K_pin through the
        // configured IIntegrityMacProvider; the operator-plane K_pin ceremony and runbook unlock revocation.
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Features.DocumentSecurity.DocumentPinHashingGate>();
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Features.DocumentSecurity.DocumentPinCrypto>();
        builder.Services.AddSingleton<AuthorizationAuthority.Application.Features.DocumentSecurity.DocumentPinOperatorService>();
        builder.Services.AddSingleton<SpiceDbSchemaInitializer>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<SpiceDbSchemaInitializer>());
        // SEC-BL-01 WP-5a.1: refuse to start before the work loop when D+ would have no durable finding store (Development/Testing).
        builder.Services.AddDPlusStartupValidation();
        builder.Services.AddHostedService<AuthorityWorkLoop>();
        // C-150 R56-B: every instance listens for committed authorization changes (any instance's commit wakes all loops).
        var authorityWork = builder.Configuration.GetSection(AuthorizationAuthority.Application.Common.AuthorityWorkOptions.SectionName).Get<AuthorizationAuthority.Application.Common.AuthorityWorkOptions>() ?? new AuthorizationAuthority.Application.Common.AuthorityWorkOptions();
        if (authorityWork.CommitWakeupEnabled && builder.Configuration.GetConnectionString("AuthorityDb") is { Length: > 0 } workListenerConnection)
        {
            builder.Services.AddHostedService(sp => new AuthorityWorkNotificationListener(workListenerConnection, sp.GetRequiredService<AuthorizationAuthority.Application.Common.AuthorityWorkSignal>(),
                sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<AuthorityWorkNotificationListener>>()));
        }
        // C8 M4 S1 (S2): periodic projection-integrity check; it complements, never replaces, the decision-time protocol.
        builder.Services.AddSingleton(builder.Configuration.GetSection(ProjectionIntegrityOptions.SectionName).Get<ProjectionIntegrityOptions>() ?? new ProjectionIntegrityOptions());
        builder.Services.AddHostedService<ProjectionIntegrityMonitorLoop>();
        // SEC-BL-01 WP-3/WP-4: baseline and alert-only scheduled journal verifier; Development/Testing only, off unless configured.
        builder.Services.AddJournalVerification(builder.Configuration, builder.Environment);
        if (builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing"))
        {
            // C10 M1-WP6: expiry convergence is enabled only in Development/Testing in M1 (access-time enforcement does not depend on it).
            builder.Services.AddSingleton<ShareExpiryLoop>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<ShareExpiryLoop>());
        }

        var app = builder.Build();
        if (measureSeal)
        {
            return SealThroughputCommand.Run(app.Services, app.Environment, sealCount, sealConcurrency);
        }

        if (activateKey)
        {
            return IntegrityKeyActivationCommand.Run(app.Services, app.Environment, activation);
        }

        if (runBaseline)
        {
            return JournalBaselineCommand.Run(app.Services, app.Environment, baselineArguments);
        }

        if (provisionArchive)
        {
            return ArchiveProvisioningCommand.Run(app.Services, app.Environment, app.Configuration);
        }

        if (runRecovery)
        {
            return JournalRecoveryCommand.Run(app.Services, app.Environment, recoveryArguments);
        }


        app.UseMiddleware<ReconcilerLookupRefusalMiddleware>(); // outermost: observes the final status of AC-9 refusals
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        if (app.Environment.IsEnvironment("Testing"))
        {
            AuthorizationAuthority.Api.Features.Health.SpiceDbCallCountingEndpoints.UseSpiceDbCallAttribution(app); // C-149 P-2 (when enabled)
        }

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
        }

        app.MapHealthEndpoints();
        if (app.Environment.IsEnvironment("Testing"))
        {
            app.MapTestStackIdentityEndpoints();
            AuthorizationAuthority.Api.Features.SearchIndex.IndexedSearchEndpoints.MapIndexedSearchTestingEndpoints(app); // IX-3 plan-shape test
            AuthorizationAuthority.Api.Features.SearchIndex.SearchAccessTestingEndpoints.MapSearchAccessTestingEndpoints(app); // IX-5a
            AuthorizationAuthority.Api.Features.Health.SpiceDbCallCountingEndpoints.MapSpiceDbCallCountingEndpoints(app); // C-149 P-2
            AuthorizationAuthority.Api.Features.Health.AuthorityWorkTestingEndpoints.MapAuthorityWorkTestingEndpoints(app); // C-150 R56-B
        }

        app.MapAuthorizationEndpoints();
        app.MapFormAccessEndpoints();
        app.MapShareDetailsEndpoints();
        app.MapSecurityCommandEndpoints();
        app.MapSecurityCommandOutcomeEndpoints();
        AuthorizationAuthority.Api.Features.Audit.AuditAccessEndpoints.MapAuditAccessEndpoints(app);
        AuthorizationAuthority.Api.Features.SecurityOverview.SecurityOverviewEndpoints.MapSecurityOverviewEndpoints(app); // C8 M4-4
        app.MapContentEndpoints();
        AuthorizationAuthority.Api.Features.DocumentSecurity.DocumentSecurityEndpoints.MapDocumentSecurityEndpoints(app); // BL-DOCSEC-01 DS-1
        app.MapCatalogueEndpoints();
        AuthorizationAuthority.Api.Features.Exports.ExportAuthorizationEndpoints.MapExportAuthorizationEndpoints(app); // Phase C12 WP1
        AuthorizationAuthority.Api.Features.Imports.ImportAuthorizationEndpoints.MapImportAuthorizationEndpoints(app); // Phase C13 WP1
        AuthorizationAuthority.Api.Features.Imports.ImportIdentityMappingEndpoints.MapImportIdentityMappingEndpoints(app); // Phase C17 (OD-AI-16)
        AuthorizationAuthority.Api.Features.Imports.ImportOperatorEndpoints.MapImportOperatorEndpoints(app); // Phase C16
        AuthorizationAuthority.Api.Features.OrganizationCatalogs.OrganizationCatalogEndpoints.MapOrganizationCatalogEndpoints(app); // Phase C14b
        AuthorizationAuthority.Api.Features.OrganizationCatalogs.OrganizationLanguageEntitlementEndpoints.MapOrganizationLanguageEntitlementEndpoints(app); // BL-LANG-01
        AuthorizationAuthority.Api.Features.RecordChallenges.RecordChallengeEndpoints.MapRecordChallengeEndpoints(app); // Phase C15
        AuthorizationAuthority.Api.Features.Retention.RetentionEndpoints.MapRetentionEndpoints(app); // Phase C16
        app.MapOperatorEndpoints();
        AuthorizationAuthority.Api.Features.PlatformOperators.PlatformEndpoints.MapPlatformEndpoints(app);
        AuthorizationAuthority.Api.Features.PlatformOperators.OrganizationOnboardingEndpoints.MapOrganizationOnboardingEndpoints(app);
        AuthorizationAuthority.Api.Features.PlatformOperators.OwnerRecoveryEndpoints.MapOwnerRecoveryEndpoints(app);
        AuthorizationAuthority.Api.Features.PlatformOperators.OrganizationOffboardingEndpoints.MapOrganizationOffboardingEndpoints(app); // C17
        app.MapSessionEndpoints();
        app.MapFieldSearchEndpoints();
        AuthorizationAuthority.Api.Features.SearchIndex.SearchIndexBuilderEndpoints.MapSearchIndexBuilderEndpoints(app);
        AuthorizationAuthority.Api.Features.SearchIndex.IndexedSearchEndpoints.MapIndexedSearchEndpoints(app); // IX-3
        AuthorizationAuthority.Api.Features.Membership.MembershipEndpoints.MapMembershipEndpoints(app);

        app.Run();
        return 0;
    }
}
