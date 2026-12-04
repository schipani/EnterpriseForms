using AuthorizationAuthority.Api.Composition;
using AuthorizationAuthority.Application.Features.Retention;
using AuthorizationAuthority.Contracts.V1;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace AuthorizationAuthority.Api.Features.Retention;

/// <summary>
/// Phase C16 (OD-AI-9): retention purge authorizations (proposal, decision and withdrawal with the delegated user) and the content
/// dispositions of the retention worker (business workload without a user; an Approved authorization of the same organization is
/// required). Every response is <c>Cache-Control: no-store</c>; none returns record content.
/// </summary>
public static class RetentionEndpoints
{
    public static IEndpointRouteBuilder MapRetentionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(InternalApi.Prefix + "/retention-purge-authorizations").WithTags("Retention").RequireAuthorization(InternalAuthentication.WorkloadPolicy);

        group.MapPost("/", static async Task<Ok<RetentionPurgeAuthorizationState>> (ProposeRetentionPurgeRequest request, HttpContext context, RetentionPurgeService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.ProposeAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("ProposeRetentionPurge")
            .WithSummary("Phase C16: proposes a retention purge (Organization Owner or Security Administrator). Idempotent per id for the same proposer and scope digest; 409 RETENTION_PURGE_AUTHORIZATION_CONFLICT otherwise.");

        group.MapPost("/{retentionPurgeAuthorizationId:guid}/decide", static async Task<Ok<RetentionPurgeAuthorizationState>> (Guid retentionPurgeAuthorizationId, DecideRetentionPurgeRequest request, HttpContext context, RetentionPurgeService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.DecideAsync(InternalAuthentication.RequireActor(context, validator), retentionPurgeAuthorizationId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("DecideRetentionPurge")
            .WithSummary("Phase C16: approves (step-up) or rejects a proposed purge. Two-person rule: 403 RETENTION_PURGE_SELF_APPROVAL_REFUSED for the proposer.");

        group.MapPost("/{retentionPurgeAuthorizationId:guid}/withdraw", static async Task<Ok<RetentionPurgeAuthorizationState>> (Guid retentionPurgeAuthorizationId, WithdrawRetentionPurgeRequest request, HttpContext context, RetentionPurgeService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.WithdrawAsync(InternalAuthentication.RequireActor(context, validator), retentionPurgeAuthorizationId, request, cancellationToken).ConfigureAwait(false));
            })
            .WithName("WithdrawRetentionPurge")
            .WithSummary("Phase C16: the proposer withdraws a proposed purge.");

        group.MapGet("/{retentionPurgeAuthorizationId:guid}/approved-scope", static async Task<Ok<RetentionPurgeAuthorizationState>> (Guid retentionPurgeAuthorizationId, [FromQuery(Name = "organization_id")] Guid organizationId, HttpContext context, RetentionPurgeService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.GetForActorAsync(InternalAuthentication.RequireActor(context, validator), organizationId, retentionPurgeAuthorizationId, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetRetentionPurgeApprovedScope")
            .WithSummary("Phase C16 (C16-AIR-R04): the authorization and its Authority-held structured scope, for the approval screen (Organization Owner or Security Administrator).");

        // C16-AIR-01: the disposition routes (and the authorization read the worker uses) are the retention worker's own workload identity only.
        var worker = endpoints.MapGroup(InternalApi.Prefix + "/retention-purge-authorizations").WithTags("Retention").RequireAuthorization(InternalAuthentication.RetentionWorkerPolicy);

        worker.MapGet("/{retentionPurgeAuthorizationId:guid}", static async Task<Ok<RetentionPurgeAuthorizationState>> (Guid retentionPurgeAuthorizationId, [FromQuery(Name = "organization_id")] Guid organizationId, HttpContext context, RetentionPurgeService service, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.GetAsync(organizationId, retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetRetentionPurgeAuthorization")
            .WithSummary("Phase C16: the state and approved scope of a purge authorization (retention worker identity only).");

        worker.MapGet("/{retentionPurgeAuthorizationId:guid}/active-legal-holds", static async Task<Ok<IReadOnlyList<RetentionLegalHoldState>>> (Guid retentionPurgeAuthorizationId, [FromQuery(Name = "organization_id")] Guid organizationId, HttpContext context, RetentionPurgeService service, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.GetActiveLegalHoldsAsync(organizationId, retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetRetentionActiveLegalHolds")
            .WithSummary("Phase C16 (C16-AIR-01): the organization's Active Authority-held legal holds, for the retention worker's metadata categories (retention worker identity only).");

        worker.MapPost("/{retentionPurgeAuthorizationId:guid}/purge-record", static async Task<Ok<PurgeRecordContentResult>> (Guid retentionPurgeAuthorizationId, PurgeRecordContentRequest request, HttpContext context, RetentionPurgeService service, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.PurgeRecordContentAsync(retentionPurgeAuthorizationId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("PurgeRecordContent")
            .WithSummary("Phase C16: marks a record's content purged under an Approved authorization (idempotent), deletes its search index entry and journals RecordContentPurged. Later reads answer 410 RECORD_PURGED; 409 RETENTION_RECORD_QUARANTINED for a quarantined record.");

        worker.MapPost("/{retentionPurgeAuthorizationId:guid}/dispose-field-history", static async Task<Ok<DisposeFieldHistoryResult>> (Guid retentionPurgeAuthorizationId, DisposeFieldHistoryRequest request, HttpContext context, RetentionPurgeService service, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.DisposeFieldHistoryAsync(retentionPurgeAuthorizationId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("DisposeFieldHistory")
            .WithSummary("Phase C16 (DR-C7-4): records that the field's values of every accepted revision before the current head may be absent (idempotent) and journals RecordFieldHistoryDisposed.");

        worker.MapPost("/{retentionPurgeAuthorizationId:guid}/dispose-attachment-version", static async Task<Ok<DisposeAttachmentVersionResult>> (Guid retentionPurgeAuthorizationId, DisposeAttachmentVersionRequest request, HttpContext context, RetentionPurgeService service, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.DisposeAttachmentVersionAsync(retentionPurgeAuthorizationId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("DisposeAttachmentVersion")
            .WithSummary("Phase C16 (C16-AIR-02): records the disposal of one attachment version that left the record before the authorized cut-off (never a version of the current head), journaled as RecordAttachmentVersionDisposed. Retention worker identity only.");

        // C16-AIR-01: Authority-held legal holds (Organization Owner or Security Administrator, step-up; journaled on the audit stream).
        var holds = endpoints.MapGroup(InternalApi.Prefix + "/retention-legal-holds").WithTags("Retention").RequireAuthorization(InternalAuthentication.WorkloadPolicy);

        holds.MapGet("/", static async Task<Ok<IReadOnlyList<RetentionLegalHoldState>>> ([FromQuery(Name = "organization_id")] Guid organizationId, HttpContext context, RetentionPurgeService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.GetLegalHoldsAsync(InternalAuthentication.RequireActor(context, validator), organizationId, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetRetentionLegalHolds")
            .WithSummary("Phase C16: the organization's legal holds (Organization Owner or Security Administrator).");

        holds.MapPost("/", static async Task<Ok<RetentionLegalHoldState>> (PlaceRetentionLegalHoldRequest request, HttpContext context, RetentionPurgeService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.PlaceLegalHoldAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("PlaceRetentionLegalHold")
            .WithSummary("Phase C16 (C16-AIR-01): places an Authority-held legal hold on the organization, a form or a record (step-up; idempotent per id). Every later disposition in its scope is refused with 409 RETENTION_LEGAL_HOLD_ACTIVE.");

        holds.MapPost("/{retentionLegalHoldId:guid}/release", static async Task<Ok<RetentionLegalHoldState>> (Guid retentionLegalHoldId, ReleaseRetentionLegalHoldRequest request, HttpContext context, RetentionPurgeService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.ReleaseLegalHoldAsync(InternalAuthentication.RequireActor(context, validator), retentionLegalHoldId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("ReleaseRetentionLegalHold")
            .WithSummary("Phase C16 (C16-AIR-01): releases an Authority-held legal hold (step-up; idempotent).");

        return endpoints;
    }
}
