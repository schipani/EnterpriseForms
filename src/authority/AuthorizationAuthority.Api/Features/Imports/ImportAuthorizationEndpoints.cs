using AuthorizationAuthority.Api.Composition;
using AuthorizationAuthority.Application.Features.Imports;
using AuthorizationAuthority.Contracts.V1;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AuthorizationAuthority.Api.Features.Imports;

/// <summary>
/// Phase C13 WP1 (WP-0 §3.4, §5 "Private Authority API"): the import-authorization service. Business workload credential plus the
/// delegated user assertion (revoke and evidence also accept the business workload alone). No route is a security command and no route
/// changes the organization authorization revision; record registration is the <c>RegisterImportedRecords</c> security command on the
/// ordinary security-command route. There is no signing route of any kind.
/// </summary>
public static class ImportAuthorizationEndpoints
{
    public static IEndpointRouteBuilder MapImportAuthorizationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(InternalApi.Prefix + "/import-authorizations").WithTags("Imports").RequireAuthorization(InternalAuthentication.WorkloadPolicy);

        group.MapPost("/approve", static async Task<Ok<ImportAuthorizationResult>> (ApproveImportRequest request, HttpContext context, ImportAuthorizationService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ApproveAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("ApproveImport")
            .WithSummary("Step-up. Binds the user, session, organization and import job to the dry-run, parts and job-seed digests, the owner subject (the importer or one of the importer's teams), every target form version with its Authority layout digest (C-188 registry; no pending publication) and the approved item set (at most 2,000 items with row number, item path, parent item path, form, version, derived record id, item candidate digest and ordered document entries). Requires import_records and create_record on every form. Once per job: an identical replay returns the authorization; other inputs 409 IMPORT_AUTHORIZATION_CONFLICT. Expires after 24 h. Journal ImportAuthorized; never advances the authorization revision.");

        group.MapPost("/permission", static async Task<Ok<ImportPermissionResult>> (CheckImportPermissionRequest request, HttpContext context, ImportAuthorizationService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.CheckPermissionAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("CheckImportPermission")
            .WithSummary("Phase C13 WP2: import_records and create_record on every named form (at most 50), for the business checks at job creation, source completion and dry run, before an approval exists. One 403 IMPORT_PERMISSION_REQUIRED for any missing permission or inactive form. Read-only: records nothing, never advances the authorization revision.");

        group.MapPost("/{importAuthorizationId:guid}/check", static async Task<Ok<ImportAuthorizationResult>> (Guid importAuthorizationId, CheckImportRequest request, HttpContext context, ImportAuthorizationService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.CheckAsync(InternalAuthentication.RequireActor(context, validator), importAuthorizationId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("CheckImport")
            .WithSummary("Every step, content commit and document Begin/Commit: the caller's own authorization from its bound live session, unrevoked and unexpired, import_records and create_record still held on every form, each form's current version and layout digest unchanged, the owner team membership still held. Returns the bound digests and up to 100 requested approved items. Records nothing.");

        group.MapPost("/{importAuthorizationId:guid}/rebind", static async Task<Ok<ImportAuthorizationResult>> (Guid importAuthorizationId, RebindImportSessionRequest request, HttpContext context, ImportAuthorizationService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.RebindAsync(InternalAuthentication.RequireActor(context, validator), importAuthorizationId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("RebindImportSession")
            .WithSummary("Step-up. Binds a live authorization to the calling session of the same user (after a new sign-in), with the Check conditions; items and digests unchanged; one bounded 24 h extension of the expiry. Journal ImportAuthorizationRebound.");

        group.MapPost("/revoke", static async Task<Ok<ImportAuthorizationRevocation>> (RevokeImportRequest request, HttpContext context, ImportAuthorizationService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.RevokeAsync(InternalAuthentication.TryActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("RevokeImport")
            .WithSummary("Revoke-only and final (cancel, failure, expiry, abandonment), by authorization or job id: the importer (user assertion) or the business workload alone (sweeper). Idempotent; afterwards content Prepare/Commit of its records without a first head is refused. reason_code is one of the reasons permitted for the revoker (importer: CANCELLED, COMPLETED, APPROVAL_NOT_BOUND, STOPPED; workload: EXPIRED, STOPPED), otherwise 422 and nothing is revoked; the Authority records EXPIRED only after its own expiry and APPROVAL_NOT_BOUND only while nothing is registered, otherwise STOPPED (C-226). Journal ImportAuthorizationRevoked.");

        group.MapPost("/evidence", static async Task<Ok<ImportEvidence>> (ImportEvidenceRequest request, HttpContext context, ImportAuthorizationService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.GetEvidenceAsync(InternalAuthentication.TryActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("GetImportEvidence")
            .WithSummary("Per approved item (ordinal order, at most 250 per page), from Authority tables only: registered or not, the accepted content head or none, whether the first head was committed under this authorization by the importer, and the attachment versions in the accepted head. The importer (user assertion) or the business workload alone. Records nothing.");

        endpoints.MapPost(InternalApi.Prefix + "/record-importers", static async Task<Ok<RecordImportersResponse>> (RecordImportersRequest request, HttpContext context, ImportAuthorizationService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.GetRecordImportersAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithTags("Imports").RequireAuthorization(InternalAuthentication.WorkloadPolicy)
            .WithName("GetRecordImporters")
            .WithSummary("Phase C13: the users holding the form's record_importer relation (desired state; users only). administer_security only (403); one 404 for an absent, foreign or inactive form. Read-only: no security command, no revision change.");

        // Phase C17 (OD-AI-16): identity mapping of a migration import. Neither route is a security command or changes the revision.
        var mappings = endpoints.MapGroup(InternalApi.Prefix + "/import-identity-mappings").WithTags("Imports").RequireAuthorization(InternalAuthentication.WorkloadPolicy);
        mappings.MapPost("/resolve", static async Task<Ok<ImportIdentityMappingResolution>> (ResolveImportIdentityMappingRequest request, HttpContext context, ImportIdentityMappingService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ResolveAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("ResolveImportIdentityMapping")
            .WithSummary("Phase C17: whether each mapped target is an active user (enabled identity binding) or Active team of the organization, and whether the caller may approve owner-type mappings (organization_owner). Read-only: records nothing, never advances the authorization revision.");
        mappings.MapPost("/approve", static async Task<Ok<ImportIdentityMappingApproval>> (ApproveImportIdentityMappingRequest request, HttpContext context, ImportIdentityMappingService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ApproveAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("ApproveImportIdentityMapping")
            .WithSummary("Phase C17 (step-up): approves a migration import's identity mapping digest. Every target must be available (422 IMPORT_IDENTITY_TARGET_UNAVAILABLE); owner-type targets require an Organization Owner (403 IMPORT_IDENTITY_OWNER_APPROVAL_REQUIRED). Journal ImportIdentityMappingApproved on the audit stream; grants nothing and never advances the authorization revision.");

        return endpoints;
    }
}
