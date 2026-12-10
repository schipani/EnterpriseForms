using AuthorizationAuthority.Api.Composition;
using AuthorizationAuthority.Api.Features.SecurityCommands;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.OrganizationOffboarding;
using AuthorizationAuthority.Contracts.V1;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AuthorizationAuthority.Api.Features.PlatformOperators;

/// <summary>
/// C17 organization offboarding (PB-13, OD-AI-17). Business plane (workload credential + the delegated owner's assertion): request,
/// withdraw, status and receipt. Retention worker identity alone (never a user assertion): the disposition queue and the count-only
/// disposition report. Platform plane (Platform Console credential + an active operator's assertion): queue, detail and stage decisions, each with the
/// operator's own evidence. The business plane cannot approve, freeze, revoke or complete anything.
/// </summary>
public static class OrganizationOffboardingEndpoints
{
    public static IEndpointRouteBuilder MapOrganizationOffboardingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var business = endpoints.MapGroup(InternalApi.Prefix + "/organization-offboarding").WithTags("OrganizationOffboarding").RequireAuthorization(InternalAuthentication.WorkloadPolicy);

        business.MapPost("/request", static async Task<Ok<OffboardingStatusResponse>> (OffboardingRequestInput request, HttpContext context, OrganizationOffboardingService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.RequestAsync(InternalAuthentication.RequireActor(context, validator), request, SecurityCommandEndpoints.RequireIdempotencyKey(context), InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("RequestOrganizationOffboarding")
            .WithSummary("C17: an enabled Organization Owner requests offboarding of the organization (fresh step-up, Idempotency-Key). Changes nothing else; platform operators verify and approve it. 409 OFFBOARDING_CASE_EXISTS.");

        business.MapPost("/withdraw", static async Task<Ok<OffboardingStatusResponse>> (OffboardingWithdrawInput request, HttpContext context, OrganizationOffboardingService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.WithdrawAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("WithdrawOrganizationOffboarding")
            .WithSummary("C17: any enabled owner withdraws the case before the organization is frozen (fresh step-up). 409 OFFBOARDING_IRREVERSIBLE once frozen.");

        business.MapPost("/status", static async Task<Ok<OffboardingStatusResponse>> (OffboardingStatusQuery request, HttpContext context, OrganizationOffboardingService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.GetStatusAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetOrganizationOffboardingStatus")
            .WithSummary("C17: the organization's latest case for an enabled owner or an owner named on the case (who keeps this view after revocation); not found for anyone else.");

        business.MapPost("/receipt", static async Task<Ok<OffboardingReceipt>> (OffboardingReceiptQuery request, HttpContext context, OrganizationOffboardingService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.GetReceiptAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetOrganizationOffboardingReceipt")
            .WithSummary("C17: the operator-signed receipt of a completed case (retained classes and statuses, no record content). Every read and every refused read is recorded on the organization's audit stream (PB13-26).");

        // C17 fix (C16-AIR-01 reconciliation): the disposition queue and report are the retention worker's own workload identity only (the
        // credential that alone may dispose); the business API's workload credential cannot reach them.
        var worker = endpoints.MapGroup(InternalApi.Prefix + "/organization-offboarding/dispositions").WithTags("OrganizationOffboarding").RequireAuthorization(InternalAuthentication.RetentionWorkerPolicy);

        worker.MapPost("/pending", static async Task<Ok<OffboardingDispositionPending>> (OffboardingDispositionPendingQuery request, HttpContext context, OrganizationOffboardingService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.GetPendingDispositionsAsync(WorkloadOnly(request, context, validator), InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("GetPendingOffboardingDispositions")
            .WithSummary("C17 (retention worker identity only): cases whose disposition two operators authorized and no complete report was recorded.");

        worker.MapPost("/{caseId:guid}/report", static async Task<Ok<OffboardingDispositionReportResult>> (Guid caseId, OffboardingDispositionReportInput request, HttpContext context, OrganizationOffboardingService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ReportDispositionAsync(caseId, WorkloadOnly(request, context, validator), InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("ReportOffboardingDisposition")
            .WithSummary("C17 (retention worker identity only): the retention purge engine's count-only disposition report. The Authority verifies it against its own facts (C17-M3): a mismatch moves the case to Failed (recorded false); otherwise Disposed or Retained once. 422 OFFBOARDING_DISPOSITION_REPORT_INVALID.");

        var platform = endpoints.MapGroup(InternalApi.Prefix + "/platform").WithTags("Platform").RequireAuthorization(InternalAuthentication.PlatformConsolePolicy);

        platform.MapPost("/offboarding/search", static async Task<Ok<OffboardingPage>> (OffboardingSearchRequest request, HttpContext context, PlatformOperatorAssertionValidator assertions, OrganizationOffboardingService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.SearchAsync(InternalAuthentication.RequireOperator(context, assertions), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("SearchOrganizationOffboardingCases")
            .WithSummary("C17: offboarding cases, newest first (15 per page by default, at most 50), optionally of one state.");

        platform.MapGet("/offboarding/{caseId:guid}", static async Task<Ok<OffboardingCaseDetail>> (Guid caseId, Guid? exportJobId, HttpContext context, PlatformOperatorAssertionValidator assertions, OrganizationOffboardingService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.GetDetailAsync(InternalAuthentication.RequireOperator(context, assertions), caseId, InternalAuthentication.Correlation(context), cancellationToken, exportJobId).ConfigureAwait(false)))
            .WithName("GetOrganizationOffboardingCase")
            .WithSummary("C17: the case, its stage approvals, revocation counts, disposition report and receipt digest. Recorded on the organization's audit stream before it is returned. BL-DOCSEC-01 DS-2a (C-255): while Verify or Freeze is open, the current exclusion preview; while Export is open and exportJobId names the export, the binding inventory it would bind.");

        platform.MapPost("/offboarding/{caseId:guid}/decisions", static async Task<Ok<OffboardingDecisionResponse>> (Guid caseId, OffboardingDecisionRequest request, HttpContext context, PlatformOperatorAssertionValidator assertions, OrganizationOffboardingService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.DecideAsync(InternalAuthentication.RequireOperator(context, assertions), caseId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("DecideOrganizationOffboarding")
            .WithSummary("C17: approve the awaited stage (Approve, Freeze, Revoke, AuthorizeDisposition and Complete need two distinct operators), withdraw an own approval, pause, resume, fail or cancel (before revocation only). dry_run returns the statement to sign.");

        return endpoints;
    }

    /// <summary>The disposition is a business workload operation, never a user's (as the catalogue integrity outcomes).</summary>
    private static T WorkloadOnly<T>(T value, HttpContext context, DelegatedUserAssertionValidator validator)
    {
        if (InternalAuthentication.TryActor(context, validator) is not null)
        {
            throw AuthorityException.Forbidden("the offboarding disposition is a business workload operation, never a user's");
        }

        return value;
    }
}
