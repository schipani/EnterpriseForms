using EnterpriseForms.Api.Composition;
using EnterpriseForms.Api.Features.Audit;
using EnterpriseForms.Api.Features.Dashboard;
using EnterpriseForms.Api.Features.Documents;
using EnterpriseForms.Api.Features.FormDefinitions;
using EnterpriseForms.Api.Features.FormDesigner;
using EnterpriseForms.Api.Features.FormRecords;
using EnterpriseForms.Api.Features.Identity;
using EnterpriseForms.Api.Features.Organizations;
using EnterpriseForms.Api.Features.Platform;
using EnterpriseForms.Api.Features.RelatedForms;
using EnterpriseForms.Api.Features.Search;
using EnterpriseForms.Api.Features.SecurityOperations;
using EnterpriseForms.Api.Features.Notifications;
using EnterpriseForms.Api.Features.Sharing;
using EnterpriseForms.Api.Features.Teams;
using EnterpriseForms.Infrastructure;

namespace EnterpriseForms.Api;

/// <summary>Business API/BFF composition root. Feature endpoints register themselves under <c>/api/v1</c>.</summary>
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

        if (MigrateCommand.TryRun(args, out var migrateExitCode))
        {
            return migrateExitCode;
        }

        var builder = WebApplication.CreateBuilder(args);
        EnterpriseForms.Api.Features.Platform.TestStackIdentityEndpoints.RefuseOutsideTesting(builder.Configuration, builder.Environment);

        // C14 (OD-C14-12 B): framework-produced problems (binding, 401/403/404/405/413/415/429, unhandled 500) get stable codes.
        builder.Services.AddProblemDetails(FrameworkProblemDetails.Configure);
        builder.Services.AddExceptionHandler<BusinessProblemHandler>();
        builder.Services.AddOpenApi(ApiVersions.V1DocumentName, options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info ??= new Microsoft.OpenApi.OpenApiInfo();
                document.Info.Title = "Enterprise Forms Business API";
                document.Info.Version = "v1";
                document.Info.Description = "Browser-facing business API generated from compiled feature endpoints (ADR-PB-006). The Authorization Authority contract is private and published separately.";
                document.Servers = [];
                return Task.CompletedTask;
            });
            options.AddReasonExtensions(); // C14: reason and reason_parameters in the ProblemDetails schema
        });

        builder.Services.AddTrustAuthorityReadinessProbe(builder.Configuration);
        builder.Services.AddBusinessInfrastructure(builder.Configuration);
        // E3-M2b-2 (D-5): business required-migration guard, evaluated at start and every 30 s; /health/ready reports it.
        EnterpriseForms.Infrastructure.Persistence.BusinessSchemaGuardRegistration.AddBusinessSchemaGuard(builder.Services);
        builder.Services.AddHostedService<BusinessSchemaMonitor>();
        // Phase C8 (D8-16): the team-membership timing options are validated at startup in the API as in the Worker.
        var membershipReconciliation = builder.Configuration.GetSection(EnterpriseForms.Application.Features.Teams.MembershipReconciliation.TeamMembershipReconciliationOptions.SectionName).Get<EnterpriseForms.Application.Features.Teams.MembershipReconciliation.TeamMembershipReconciliationOptions>() ?? new();
        if (!Composition.HostExecutionMode.IsOpenApiDocumentGeneration)
        {
            membershipReconciliation.Validate(builder.Environment.EnvironmentName, builder.Configuration.GetValue("TrustAuthority:TimeoutSeconds", 10));
        }

        builder.Services.AddSingleton(membershipReconciliation);
        // Phase C6 AC-2 tests: Testing-only bypass of the business lifecycle lock on the contributor path; refuses to start elsewhere.
        builder.Services.AddSingleton(EnterpriseForms.Application.Features.FormRecords.Lifecycle.LifecycleTestingHooks.FromConfiguration(
            builder.Configuration.GetValue<bool>(EnterpriseForms.Application.Features.FormRecords.Lifecycle.LifecycleTestingHooks.ConfigurationKey), builder.Environment.EnvironmentName));
        builder.Services.AddBusinessAuthentication(builder.Configuration, builder.Environment);
        builder.Services.AddWriteFaultInjection(builder.Configuration, builder.Environment);
        // C-137 (R-37): optional phase-duration diagnostics of record creation; off unless configured, Development/Testing only.
        builder.Services.AddOperationTiming(builder.Configuration, builder.Environment);
        builder.Services.AddBusinessDataProtection(builder.Configuration);
        // My Records cursors (C-29) use the host's Data Protection key ring, like the session cookie; only the API serves lists.
        builder.Services.AddSingleton<EnterpriseForms.Application.Common.IOpaqueCursorProtector, DataProtectionCursorProtector>();
        // IX-6 (IX-D12): My Records engine (configuration RecordList; Indexed is refused outside Development/Testing at startup).
        var recordList = builder.Configuration.GetSection(EnterpriseForms.Application.Features.FormRecords.ListRecords.RecordListOptions.SectionName).Get<EnterpriseForms.Application.Features.FormRecords.ListRecords.RecordListOptions>() ?? new EnterpriseForms.Application.Features.FormRecords.ListRecords.RecordListOptions();
        recordList.Validate(builder.Environment.EnvironmentName);
        // C12 review finding 12: outside Development/Testing the API refuses to start without its own trusted export seal fingerprints.
        if (!Composition.HostExecutionMode.IsOpenApiDocumentGeneration)
        {
            (builder.Configuration.GetSection(EnterpriseForms.Application.Features.Exports.ExportOptions.SectionName).Get<EnterpriseForms.Application.Features.Exports.ExportOptions>()
             ?? new EnterpriseForms.Application.Features.Exports.ExportOptions()).ValidateEnvironment(builder.Environment.EnvironmentName);
        }

        builder.Services.AddSingleton(recordList);
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.FormRecords.ListRecords.IRecordListEngineObserver, EnterpriseForms.Api.Features.FormRecords.RecordListEngineLogging>();
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.FormRecords.ListRecords.RecordListIndexedEngine>();
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.FormRecords.ListRecords.ListRecordsHandler>();
        // Dashboard sections and security incident lists page with the same opaque cursors (API only; the Worker serves no lists).
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.Dashboard.DashboardSectionHandlers>();
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.Identity.MemberDirectory.GetMemberDirectoryHandler>();
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.Identity.MemberDirectory.GetApprovalsHandler>();
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.Identity.Profile.UserProfileHandlers>();
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.Identity.Presence.PresenceHandlers>();
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.SecurityOperations.Incidents.SecurityIncidentHandlers>();
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.SecurityOperations.Operations.SecurityJobQueueHandlers>(); // Phase C16 (PG-059)
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.Audit.Explorer.AuditExplorerHandlers>(); // C8 M4-2 PG-054/055
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.Audit.Explorer.SecurityCommandTimelineHandler>(); // C8 M4-3 (AC-8.2)
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.Audit.Overview.SecurityOverviewHandler>(); // C8 M4-4 (AC-8.4/8.5)
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.FormRecords.History.RecordHistoryHandler>();
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.FormRecords.History.RestoredDocumentWriter>(); // Phase C16 FR-C6-05
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.FormRecords.History.RecordRestoreHandler>();
        // Phase C7 D4: provisional field-search limits (configuration FieldSearch); a bad value fails at startup.
        var fieldSearchLimits = builder.Configuration.GetSection(EnterpriseForms.Application.Features.Search.FieldSearch.FieldSearchLimits.SectionName).Get<EnterpriseForms.Application.Features.Search.FieldSearch.FieldSearchLimits>() ?? new EnterpriseForms.Application.Features.Search.FieldSearch.FieldSearchLimits();
        fieldSearchLimits.Validate();
        fieldSearchLimits.ValidateEnvironment(builder.Environment.EnvironmentName);
        builder.Services.AddSingleton(fieldSearchLimits);
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.Search.FieldSearch.FieldSearchAdmission>();
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.Search.FieldSearch.IFieldSearchShadowObserver, EnterpriseForms.Api.Features.Search.FieldSearchShadowLogging>();
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.Search.FieldSearch.FieldSearchShadowComparer>(); // IX-3 (inactive unless Engine=Shadow)
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.Search.FieldSearch.IFieldSearchEngineObserver, EnterpriseForms.Api.Features.Search.FieldSearchEngineLogging>();
        // C-150 R56-A: bounded jittered backoff for transient Authority search refusals (shared by the handler and the indexed engine).
        builder.Services.AddSingleton(sp => new EnterpriseForms.Application.Features.Search.FieldSearch.FieldSearchRetryPolicy(
            sp.GetRequiredService<EnterpriseForms.Application.Features.Search.FieldSearch.FieldSearchLimits>(), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<EnterpriseForms.Application.Features.Search.FieldSearch.IFieldSearchEngineObserver>()));
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.Search.FieldSearch.FieldSearchIndexedEngine>(); // IX-4 (inactive unless Engine=Indexed)
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.Search.FieldSearch.FieldSearchHandler>();
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.Search.CrossFormSearch.CrossFormSearchHandler>(); // Phase C16 (§11 #13)
        builder.Services.AddSingleton<EnterpriseForms.Application.Features.Search.Verification.TrustedScopeVerifier>();
        builder.Services.Configure<DocumentProcessingHostOptions>(builder.Configuration.GetSection(DocumentProcessingHostOptions.SectionName));
        builder.Services.AddHostedService<DocumentProviderStartupGuard>();
        builder.Services.AddHostedService<DocumentProcessingHostedService>();
        builder.Services.AddHostedService<FieldProtectionMigrationHostedService>();
        builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 5L * 1024 * 1024); // one 4 MiB chunk (+ framing); never whole files

        var app = builder.Build();

        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseSecurityHeaders();
        app.UseAuthentication();
        app.UseSessionCsrfProtection();
        app.UseAuthorization();

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
        }

        app.MapPlatformEndpoints();
        app.MapIdentityEndpoints();
        app.MapSessionEndpoints();
        app.MapFormDefinitionEndpoints();
        app.MapFormDesignerEndpoints();
        app.MapFormRecordEndpoints();
        app.MapRelatedFormsEndpoints();
        app.MapDocumentEndpoints();
        app.MapSharingEndpoints();
        app.MapNotificationEndpoints();
        app.MapTeamEndpoints();
        app.MapDashboardEndpoints();
        app.MapOrganizationEndpoints();
        EnterpriseForms.Api.Features.Organizations.RetentionEndpoints.MapRetentionEndpoints(app); // Phase C16 (OD-AI-9, PG-067)
        app.MapSearchEndpoints();
        app.MapSecurityIncidentEndpoints();
        app.MapAuditExplorerEndpoints();
        app.MapSecurityOverviewEndpoints();
        EnterpriseForms.Api.Features.Exports.ExportEndpoints.MapExportEndpoints(app);
        EnterpriseForms.Api.Features.Imports.ImportEndpoints.MapImportEndpoints(app);
        EnterpriseForms.Api.Features.OrganizationOffboarding.OrganizationOffboardingEndpoints.MapOrganizationOffboardingEndpoints(app); // C17
        EnterpriseForms.Api.Features.Imports.MigrationImportEndpoints.MapMigrationImportEndpoints(app); // Phase C17 (OD-AI-15/16)
        if (app.Environment.IsEnvironment("Testing"))
        {
            // Phase C7 M1: real-stack proof of the AC-5 verification path. Never mapped outside the isolated Testing stack.
            app.MapSearchTestingEndpoints();
            // C7 M4 incident correction: isolated-stack identity for the browser-test guard.
            app.MapTestStackIdentityEndpoints();
        }

        app.Run();
        return 0;
    }
}
