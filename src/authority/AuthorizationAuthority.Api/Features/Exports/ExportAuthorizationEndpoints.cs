using AuthorizationAuthority.Api.Composition;
using AuthorizationAuthority.Application.Features.Exports;
using AuthorizationAuthority.Contracts.V1;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AuthorizationAuthority.Api.Features.Exports;

/// <summary>
/// Phase C12 WP1 (WP-0 §3.4): the export-authorization service. Business workload credential plus the delegated user assertion
/// (revoke also accepts the business workload alone, revoke-only). No route is a security command and no route changes the
/// organization authorization revision. There is no sign-arbitrary-bytes route: Bind signs only a statement the Authority composed
/// after validating the manifest against its own facts.
/// </summary>
public static class ExportAuthorizationEndpoints
{
    public static IEndpointRouteBuilder MapExportAuthorizationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(InternalApi.Prefix + "/export-authorizations").WithTags("Exports").RequireAuthorization(InternalAuthentication.WorkloadPolicy);

        group.MapPost("/resolve", static async Task<Ok<ExportScopeResolution>> (ExportScopeRequest request, HttpContext context, ExportAuthorizationService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ResolveAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("ResolveExportScope")
            .WithSummary("Resolves an export scope from Authority facts only (registry record-to-form binding, discover, desired-state parent edges, accepted heads): discoverability of the whole set first (one non-enumerating 404 EXPORT_SCOPE_NOT_AVAILABLE), then bounds (422 EXPORT_SCOPE_TOO_LARGE), then export_records on every form incl. child forms (403 EXPORT_PERMISSION_REQUIRED). Preview persists nothing; Submit (step-up) creates the authorization (journal ExportAuthorized); Resume (step-up) requires an unchanged scope and record set and rebinds the authorization to the calling session. Never advances the authorization revision.");

        // One route per check purpose: the purpose is server-determined by the route, never a body value (CodeQL alert #10,
        // cs/user-controlled-bypass, remediated on the C-168 precedent). Only the download route takes a download authorization id.
        group.MapPost("/{exportAuthorizationId:guid}/check/generation", static async Task<Ok<ExportAuthorizationCheckResult>> (Guid exportAuthorizationId, ExportAuthorizationCheckRequest request, HttpContext context, ExportAuthorizationService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.CheckGenerationAsync(InternalAuthentication.RequireActor(context, validator), exportAuthorizationId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("CheckExportGenerationAuthorization")
            .WithSummary("Generation step check: the caller's own authorization, live session equal to the generation binding, not revoked, before the generation deadline and scopeExpiresOn, and export_records on every form. Records nothing.");

        group.MapPost("/{exportAuthorizationId:guid}/check/publication", static async Task<Ok<ExportAuthorizationCheckResult>> (Guid exportAuthorizationId, ExportAuthorizationCheckRequest request, HttpContext context, ExportAuthorizationService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.CheckPublicationAsync(InternalAuthentication.RequireActor(context, validator), exportAuthorizationId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("CheckExportPublicationAuthorization")
            .WithSummary("Publication step check: as the generation check (session binding, generation deadline, scopeExpiresOn, export_records on every form). Records nothing.");

        group.MapPost("/{exportAuthorizationId:guid}/check/download", static async Task<Ok<ExportAuthorizationCheckResult>> (Guid exportAuthorizationId, ExportDownloadCheckRequest request, HttpContext context, ExportAuthorizationService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.CheckDownloadAsync(InternalAuthentication.RequireActor(context, validator), exportAuthorizationId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("CheckExportDownloadAuthorization")
            .WithSummary("Download re-check: the caller's own published export, live session equal to the consumed download authorization's session, not revoked, before the artifact expiry and scopeExpiresOn, and export_records on every form. Records nothing.");

        group.MapPost("/{exportAuthorizationId:guid}/check/published-read", static async Task<Ok<ExportAuthorizationCheckResult>> (Guid exportAuthorizationId, ExportAuthorizationCheckRequest request, HttpContext context, ExportAuthorizationService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.CheckPublishedReadAsync(InternalAuthentication.RequireActor(context, validator), exportAuthorizationId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("CheckExportPublishedReadAuthorization")
            .WithSummary("Published-read check (signature document): the requester's own published export from any live session of theirs, not revoked, before the artifact expiry, and export_records on every form. Records nothing.");

        group.MapPost("/{exportAuthorizationId:guid}/publication", static async Task<Ok<ExportPublication>> (Guid exportAuthorizationId, BindExportPublicationRequest request, HttpContext context, ExportAuthorizationService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.BindPublicationAsync(InternalAuthentication.RequireActor(context, validator), exportAuthorizationId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("BindExportPublication")
            .WithSummary("Receives the exact manifest.json bytes and the committed part list, computes the manifest digest, checks the manifest against Authority facts (record set, heads, Merkle roots for complete projections only, exact child links, readable and downloadable item identities, retained versions, classifications, conventions) and then signs the canonical statement (ES256, export manifest seal key). Once per job: an identical retry returns the stored statement and signature; other inputs refuse and revoke (409). A claim the Authority cannot confirm: 422 EXPORT_MANIFEST_REJECTED and revocation. Journal ExportPublished.");

        group.MapPost("/{exportAuthorizationId:guid}/download-authorizations", static async Task<Ok<ExportDownloadAuthorizationIssued>> (Guid exportAuthorizationId, IssueExportDownloadRequest request, HttpContext context, ExportAuthorizationService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.IssueDownloadAuthorizationAsync(InternalAuthentication.RequireActor(context, validator), exportAuthorizationId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("IssueExportDownloadAuthorization")
            .WithSummary("Step-up; a published, unexpired export of the caller with export_records still held: a single-use download authorization bound to the calling session (5 minutes). Journal ExportDownloadAuthorized.");

        group.MapPost("/{exportAuthorizationId:guid}/download-authorizations/{exportDownloadAuthorizationId:guid}/consume", static async Task<Ok<ExportDownloadAdmission>> (Guid exportAuthorizationId, Guid exportDownloadAuthorizationId, ConsumeExportDownloadRequest request, HttpContext context, ExportAuthorizationService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ConsumeDownloadAuthorizationAsync(InternalAuthentication.RequireActor(context, validator), exportAuthorizationId, exportDownloadAuthorizationId, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("ConsumeExportDownloadAuthorization")
            .WithSummary("Consumes the download authorization once (unused, unexpired, same session, this export) and returns the Authority-held publication (digests, part list, statement, signature) the server verifies before the first byte. Journal ExportDownloadStarted.");

        group.MapPost("/revoke", static async Task<Ok<ExportAuthorizationRevocation>> (RevokeExportAuthorizationRequest request, HttpContext context, ExportAuthorizationService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.RevokeAsync(InternalAuthentication.TryActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("RevokeExportAuthorization")
            .WithSummary("Revoke-only (cancel, invalidate, expiry), by authorization or job id: the requester (user assertion) or the business workload alone. Idempotent; journal ExportAuthorizationRevoked.");

        group.MapGet("/signing-keys", static Ok<ExportSigningKeys> (ExportAuthorizationService service) => TypedResults.Ok(service.GetSigningKeys()))
            .WithName("GetExportSigningKeys")
            .WithSummary("The pinned export manifest seal keys from Authority configuration (never a database): name, version, SubjectPublicKeyInfo, SHA-256 fingerprint and validity window. Recipients trust fingerprints obtained from release evidence and operator documentation.");

        return endpoints;
    }
}
