using AuthorizationAuthority.Api.Composition;
using AuthorizationAuthority.Application.Features.Imports;
using AuthorizationAuthority.Contracts.V1;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AuthorizationAuthority.Api.Features.Imports;

/// <summary>
/// Phase C17 (OD-AI-16): identity-mapping decisions of a migration import (resolve, approve). Business workload credential plus the delegated
/// user assertion. Neither route is a security command, signs anything or changes the organization authorization revision.
/// </summary>
public static class ImportIdentityMappingEndpoints
{
    public static IEndpointRouteBuilder MapImportIdentityMappingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Phase C17 (OD-AI-16): identity mapping of a migration import. Neither route is a security command or changes the revision.
        var mappings = endpoints.MapGroup(InternalApi.Prefix + "/import-identity-mappings").WithTags("Imports").RequireAuthorization(InternalAuthentication.WorkloadPolicy);
        mappings.MapPost("/resolve", static async Task<Ok<ImportIdentityMappingResolution>> (ResolveImportIdentityMappingRequest request, HttpContext context, ImportIdentityMappingService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ResolveAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("ResolveImportIdentityMapping")
            .WithSummary("Phase C17: whether each mapped target is an active user (enabled identity binding) or Active team of the organization, and whether the caller may approve owner-type mappings (organization_owner). Read-only: records nothing, never advances the authorization revision.");
        mappings.MapPost("/approve", static async Task<Ok<ImportIdentityMappingApproval>> (ApproveImportIdentityMappingRequest request, HttpContext context, ImportIdentityMappingService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ApproveAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("ApproveImportIdentityMapping")
            .WithSummary("Phase C17 (step-up): approves a migration import's identity mapping digest. Every target must be available (422 IMPORT_IDENTITY_TARGET_UNAVAILABLE); owner-type targets require an Organization Owner (403 IMPORT_IDENTITY_OWNER_APPROVAL_REQUIRED). The per-claim mapping is persisted, bound to the Authority-published package (422 IMPORT_IDENTITY_PACKAGE_NOT_RECOGNIZED); owner-type is classified by the Authority; a migration TransferOwnership is accepted only for an owner-type entry of it. Journal ImportIdentityMappingApproved on the audit stream; grants nothing and never advances the authorization revision.");

        return endpoints;
    }
}
