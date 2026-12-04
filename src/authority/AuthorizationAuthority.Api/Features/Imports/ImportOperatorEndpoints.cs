using AuthorizationAuthority.Api.Composition;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Imports;
using AuthorizationAuthority.Contracts.V1;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AuthorizationAuthority.Api.Features.Imports;

/// <summary>
/// Phase C16 (C13 WP-0 §18 R4, R14; OD-AI-10): two-person import operator approvals (business workload credential plus the delegated user
/// assertion) and record-registration abandonment (business workload alone). No approval route is a security command or changes the
/// authorization revision; abandonment records one AbandonRecordRegistration command per abandoned record. No signing route, no key route.
/// </summary>
public static class ImportOperatorEndpoints
{
    public static IEndpointRouteBuilder MapImportOperatorEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(InternalApi.Prefix + "/import-operator-approvals").WithTags("Imports").RequireAuthorization(InternalAuthentication.WorkloadPolicy);

        group.MapPost("/", static async Task<Ok<ImportOperatorApprovalState>> (RequestImportOperatorApprovalRequest request, HttpContext context, ImportOperatorApprovalService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.RequestAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("RequestImportOperatorApproval")
            .WithSummary("Phase C16, step-up. A Security Administrator or Organization Owner requests a two-person approval: ReleaseImportSourceKeys (an import job) or RotateImportDuplicateMacKey (the current MAC key version). Reason 10..500 characters. One open approval per action and job (409 IMPORT_OPERATOR_APPROVAL_CONFLICT). Expires 24 h after the request. Journal ImportOperatorApprovalRequested.");

        group.MapPost("/list", static async Task<Ok<ImportOperatorApprovalList>> (ImportOperatorApprovalsQuery query, HttpContext context, ImportOperatorApprovalService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ListAsync(InternalAuthentication.RequireActor(context, validator), query, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("ListImportOperatorApprovals")
            .WithSummary("Phase C16: the organization's import operator approvals (open only by default; newest first, at most 200), for Security Administrators and Organization Owners only (403). Records nothing.");

        group.MapPost("/{importOperatorApprovalId:guid}/state", static async Task<Ok<ImportOperatorApprovalState>> (Guid importOperatorApprovalId, DecideImportOperatorApprovalRequest request, HttpContext context, ImportOperatorApprovalService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.GetAsync(InternalAuthentication.RequireActor(context, validator), importOperatorApprovalId, request.OrganizationId, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("GetImportOperatorApproval")
            .WithSummary("Phase C16: one approval (404 for another organization's or none). Security Administrators and Organization Owners only. Records nothing.");

        group.MapPost("/{importOperatorApprovalId:guid}/approve", static async Task<Ok<ImportOperatorApprovalState>> (Guid importOperatorApprovalId, DecideImportOperatorApprovalRequest request, HttpContext context, ImportOperatorApprovalService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ApproveAsync(InternalAuthentication.RequireActor(context, validator), importOperatorApprovalId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("ApproveImportOperatorApproval")
            .WithSummary("Phase C16, step-up. A different Security Administrator or Organization Owner approves a Requested, unexpired approval (the requester: 403 IMPORT_OPERATOR_APPROVAL_NOT_ALLOWED). Journal ImportOperatorApprovalApproved.");

        group.MapPost("/{importOperatorApprovalId:guid}/reject", static async Task<Ok<ImportOperatorApprovalState>> (Guid importOperatorApprovalId, DecideImportOperatorApprovalRequest request, HttpContext context, ImportOperatorApprovalService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.RejectAsync(InternalAuthentication.RequireActor(context, validator), importOperatorApprovalId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("RejectImportOperatorApproval")
            .WithSummary("Phase C16, step-up. A different Security Administrator or Organization Owner rejects a Requested approval. Journal ImportOperatorApprovalRejected.");

        group.MapPost("/{importOperatorApprovalId:guid}/withdraw", static async Task<Ok<ImportOperatorApprovalState>> (Guid importOperatorApprovalId, DecideImportOperatorApprovalRequest request, HttpContext context, ImportOperatorApprovalService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.WithdrawAsync(InternalAuthentication.RequireActor(context, validator), importOperatorApprovalId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("WithdrawImportOperatorApproval")
            .WithSummary("Phase C16: the requester withdraws an open approval. Journal ImportOperatorApprovalWithdrawn.");

        group.MapPost("/{importOperatorApprovalId:guid}/complete", static async Task<Ok<ImportOperatorApprovalState>> (Guid importOperatorApprovalId, CompleteImportOperatorApprovalRequest request, HttpContext context, ImportOperatorApprovalService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.CompleteAsync(InternalAuthentication.RequireActor(context, validator), importOperatorApprovalId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("CompleteImportOperatorApproval")
            .WithSummary("Phase C16: the business reports the execution of an Approved, unexpired approval (requester or approver; counts only). Idempotent. Journal ImportOperatorApprovalCompleted.");

        endpoints.MapPost(InternalApi.Prefix + "/record-registrations/abandon", static async Task<Ok<AbandonRecordRegistrationsResult>> (AbandonRecordRegistrationsRequest request, HttpContext context, RecordRegistrationAbandonmentService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                if (InternalAuthentication.TryActor(context, validator) is not null)
                {
                    throw AuthorityException.Forbidden("record-registration abandonment is a business workload operation");
                }

                return TypedResults.Ok(await service.AbandonAsync(request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithTags("Imports").RequireAuthorization(InternalAuthentication.WorkloadPolicy)
            .WithName("AbandonRecordRegistrations")
            .WithSummary("Phase C16 (OD-AI-10): the business workload alone nominates up to 100 record ids; the Authority abandons only Active form_record registrations without accepted content (revision 0), registered at least Imports:RegistrationAbandonmentMinimumAgeHours ago, without children or shares, and (import-registered) whose import authorization is revoked or expired. One AbandonRecordRegistration security command per record (edges removed, registry Abandoned, journal RecordRegistrationAbandoned); later content Prepare/Commit 409 RECORD_REGISTRATION_ABANDONED. Idempotent per record.");

        return endpoints;
    }
}
