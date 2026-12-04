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

        group.MapGet("/{retentionPurgeAuthorizationId:guid}", static async Task<Ok<RetentionPurgeAuthorizationState>> (Guid retentionPurgeAuthorizationId, [FromQuery(Name = "organization_id")] Guid organizationId, HttpContext context, RetentionPurgeService service, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.GetAsync(organizationId, retentionPurgeAuthorizationId, cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetRetentionPurgeAuthorization")
            .WithSummary("Phase C16: the state of a purge authorization (workload read for the retention worker).");

        group.MapPost("/{retentionPurgeAuthorizationId:guid}/purge-record", static async Task<Ok<PurgeRecordContentResult>> (Guid retentionPurgeAuthorizationId, PurgeRecordContentRequest request, HttpContext context, RetentionPurgeService service, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.PurgeRecordContentAsync(retentionPurgeAuthorizationId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("PurgeRecordContent")
            .WithSummary("Phase C16: marks a record's content purged under an Approved authorization (idempotent), deletes its search index entry and journals RecordContentPurged. Later reads answer 410 RECORD_PURGED; 409 RETENTION_RECORD_QUARANTINED for a quarantined record.");

        group.MapPost("/{retentionPurgeAuthorizationId:guid}/dispose-field-history", static async Task<Ok<DisposeFieldHistoryResult>> (Guid retentionPurgeAuthorizationId, DisposeFieldHistoryRequest request, HttpContext context, RetentionPurgeService service, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.DisposeFieldHistoryAsync(retentionPurgeAuthorizationId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("DisposeFieldHistory")
            .WithSummary("Phase C16 (DR-C7-4): records that the field's values of every accepted revision before the current head may be absent (idempotent) and journals RecordFieldHistoryDisposed.");

        return endpoints;
    }
}
