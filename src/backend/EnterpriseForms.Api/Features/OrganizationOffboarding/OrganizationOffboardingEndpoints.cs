using EnterpriseForms.Api.Composition;
using EnterpriseForms.Api.Features.FormDefinitions;
using EnterpriseForms.Application.Features.OrganizationOffboarding;
using EnterpriseForms.Contracts.Features;
using Microsoft.AspNetCore.Http.HttpResults;

namespace EnterpriseForms.Api.Features.OrganizationOffboarding;

/// <summary>
/// C17 organization offboarding (ADR-PB-013, PB-13; feature owner <c>OrganizationOffboarding</c>): the owner's request, withdrawal, status
/// and receipt. Every state is the Authority's; refusals pass through as Problem Details (<c>OFFBOARDING_CASE_EXISTS</c> 409,
/// <c>OFFBOARDING_IRREVERSIBLE</c> 409, <c>STEP_UP_REQUIRED</c>, <c>FORBIDDEN</c> for a member who is not an owner). Responses are
/// <c>no-store</c>; session-cookie callers need the CSRF token on the unsafe methods. There is no route that approves, freezes, revokes,
/// disposes or completes anything: those are two-person platform-operator stages.
/// </summary>
public static class OrganizationOffboardingEndpoints
{
    public const string OwnerName = "OrganizationOffboarding";

    public static IEndpointRouteBuilder MapOrganizationOffboardingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(ApiVersions.V1Prefix + "/organization/offboarding").WithTags(OwnerName).WithFeatureOwner(OwnerName).RequireAuthorization(BusinessAuthentication.Policy);

        group.MapGet("/", static async Task<Ok<OrganizationOffboardingStatusResponse>> (HttpContext http, OrganizationOffboardingHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.GetStatusAsync(BusinessAuthentication.RequireContext(http), cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetOrganizationOffboarding")
            .WithSummary("The organization's latest offboarding case as the Authority reports it (state, stage awaited, stage times, whether it can still be withdrawn, receipt availability), and whether the caller may request offboarding. Owners only (and owners named on the case after revocation); no case for anyone else.");

        group.MapPost("/", static async Task<Ok<OrganizationOffboardingStatusResponse>> (RequestOrganizationOffboardingRequest request, HttpContext http, OrganizationOffboardingHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.RequestAsync(BusinessAuthentication.RequireContext(http), request, FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false));
            })
            .WithName("RequestOrganizationOffboarding")
            .WithSummary("Requests offboarding of the organization (enabled Organization Owner, step-up, explanation of 10 to 500 characters, Idempotency-Key). Nothing changes until two platform operators approve; the owners can withdraw until the organization is frozen.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/{caseId:guid}/withdraw", static async Task<Ok<OrganizationOffboardingStatusResponse>> (Guid caseId, WithdrawOrganizationOffboardingRequest request, HttpContext http, OrganizationOffboardingHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.WithdrawAsync(BusinessAuthentication.RequireContext(http), caseId, request, cancellationToken).ConfigureAwait(false));
            })
            .WithName("WithdrawOrganizationOffboarding")
            .WithSummary("Withdraws the case (any enabled owner, step-up, explanation) while the organization is not frozen; 409 OFFBOARDING_IRREVERSIBLE afterwards.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/{caseId:guid}/receipt", static async Task<Ok<OrganizationOffboardingReceiptResponse>> (Guid caseId, HttpContext http, OrganizationOffboardingHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.GetReceiptAsync(BusinessAuthentication.RequireContext(http), caseId, cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetOrganizationOffboardingReceipt")
            .WithSummary("The operator-signed receipt of a completed case: retained and disposed classes with their PB-13 statuses and scheduled deletion dates, the receipt SHA-256 and the operator attestations. No record content. Every read and every refused read is recorded by the Authority; 404 for anyone else.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }
}
