using EnterpriseForms.Api.Composition;
using EnterpriseForms.Application.Features.Organizations.Retention;
using EnterpriseForms.Contracts.Features;
using Microsoft.AspNetCore.Http.HttpResults;

namespace EnterpriseForms.Api.Features.Organizations;

/// <summary>
/// Phase C16 (OD-AI-9, PG-067): retention policies, legal holds, eligibility preview and the two-person purge workflow. Organization Owner or
/// Security Administrator (decided by the Authority on every call); retention periods by the Organization Owner only. Responses are
/// <c>Cache-Control: no-store</c> and carry counts, identifiers and states only.
/// </summary>
public static class RetentionEndpoints
{
    public static IEndpointRouteBuilder MapRetentionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(ApiVersions.V1Prefix + "/organizations/current/retention").WithTags(OrganizationEndpoints.OwnerName)
            .WithFeatureOwner(OrganizationEndpoints.OwnerName).RequireAuthorization(BusinessAuthentication.Policy);

        group.MapGet("/", static async Task<Ok<RetentionOverviewResponse>> (HttpContext http, RetentionHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.GetOverviewAsync(BusinessAuthentication.RequireContext(http), cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetRetentionOverview")
            .WithSummary("Phase C16: retention policies per category, legal holds, purge proposals and runs (Organization Owner or Security Administrator).");

        group.MapPut("/policies/{retentionCategoryName}", static async Task<Ok<RetentionPolicyResponse>> (string retentionCategoryName, UpdateRetentionPolicyRequest request, HttpContext http, RetentionHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.UpdatePolicyAsync(BusinessAuthentication.RequireContext(http), retentionCategoryName, request, cancellationToken).ConfigureAwait(false));
            })
            .WithName("UpdateRetentionPolicy")
            .WithSummary("Phase C16: sets or disables a category's retention period (Organization Owner only). No policy or a disabled one = retain indefinitely. 409 RETENTION_REVISION_CONFLICT; 422 RETENTION_PERIOD_INVALID.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/holds", static async Task<Ok<LegalHoldResponse>> (PlaceLegalHoldRequest request, HttpContext http, RetentionHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.PlaceHoldAsync(BusinessAuthentication.RequireContext(http), request, cancellationToken).ConfigureAwait(false));
            })
            .WithName("PlaceLegalHold")
            .WithSummary("Phase C16: places a legal hold on the organization, a form or a record; nothing in its scope can be purged while active (checked at execution).")
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/holds/{legalHoldId:guid}/release", static async Task<Ok<LegalHoldResponse>> (Guid legalHoldId, ReleaseLegalHoldRequest request, HttpContext http, RetentionHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.ReleaseHoldAsync(BusinessAuthentication.RequireContext(http), legalHoldId, request, cancellationToken).ConfigureAwait(false));
            })
            .WithName("ReleaseLegalHold")
            .WithSummary("Phase C16: releases an active legal hold (reason required; 409 RETENTION_REVISION_CONFLICT when stale).")
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/eligibility", static async Task<Ok<RetentionEligibilityResponse>> (RetentionEligibilityRequest request, HttpContext http, RetentionHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.PreviewAsync(BusinessAuthentication.RequireContext(http), request, cancellationToken).ConfigureAwait(false));
            })
            .WithName("PreviewRetentionEligibility")
            .WithSummary("Phase C16: eligible and held item counts per category under the current policies (no change).");

        group.MapPost("/proposals", static async Task<Ok<RetentionPurgeProposalResponse>> (ProposeRetentionPurgeRequest request, HttpContext http, RetentionHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.ProposeAsync(BusinessAuthentication.RequireContext(http), request, cancellationToken).ConfigureAwait(false));
            })
            .WithName("ProposeRetentionPurge")
            .WithSummary("Phase C16: proposes a purge; the cut-offs are frozen from the enabled policies. 422 RETENTION_POLICY_REQUIRED when no enabled policy covers the categories.")
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/proposals/{retentionPurgeProposalId:guid}/decide", static async Task<Ok<RetentionPurgeProposalResponse>> (Guid retentionPurgeProposalId, DecideRetentionPurgeRequest request, HttpContext http, RetentionHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.DecideAsync(BusinessAuthentication.RequireContext(http), retentionPurgeProposalId, request, cancellationToken).ConfigureAwait(false));
            })
            .WithName("DecideRetentionPurge")
            .WithSummary("Phase C16: approves (step-up) or rejects a proposal; the proposer cannot decide (403 RETENTION_PURGE_SELF_APPROVAL_REFUSED). Approval queues the purge run.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/proposals/{retentionPurgeProposalId:guid}/authority-scope", static async Task<Ok<RetentionAuthorityScopeResponse>> (Guid retentionPurgeProposalId, HttpContext http, RetentionHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.GetAuthorityScopeAsync(BusinessAuthentication.RequireContext(http), retentionPurgeProposalId, cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetRetentionPurgeAuthorityScope")
            .WithSummary("Phase C16 (C16-AIR-R04): the scope the Authority holds for the proposal (kind, form, categories and cut-offs) and whether it matches the proposal; shown to the approver before deciding.");

        group.MapPost("/proposals/{retentionPurgeProposalId:guid}/withdraw", static async Task<Ok<RetentionPurgeProposalResponse>> (Guid retentionPurgeProposalId, HttpContext http, RetentionHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.WithdrawAsync(BusinessAuthentication.RequireContext(http), retentionPurgeProposalId, cancellationToken).ConfigureAwait(false));
            })
            .WithName("WithdrawRetentionPurge")
            .WithSummary("Phase C16: the proposer withdraws an undecided proposal.");

        group.MapGet("/runs/{retentionPurgeRunId:guid}", static async Task<Ok<RetentionRunReportResponse>> (Guid retentionPurgeRunId, HttpContext http, RetentionHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.GetRunReportAsync(BusinessAuthentication.RequireContext(http), retentionPurgeRunId, cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetRetentionRunReport")
            .WithSummary("Phase C16: a purge run with its per-category counts and the per-item disposition report (identifiers and outcomes only).");

        return endpoints;
    }
}
