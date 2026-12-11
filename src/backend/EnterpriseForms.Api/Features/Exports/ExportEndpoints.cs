using EnterpriseForms.Api.Composition;
using EnterpriseForms.Api.Features.FormDefinitions;
using EnterpriseForms.Application.Features.Exports;
using EnterpriseForms.Application.Features.Exports.Download;
using EnterpriseForms.Application.Features.Exports.Generation;
using EnterpriseForms.Contracts.Features;
using Microsoft.AspNetCore.Http.HttpResults;

namespace EnterpriseForms.Api.Features.Exports;

/// <summary>
/// Phase C12 WP2/WP3 (WP-0 §3.2, §3.5, §3.6, §3.8.1, §3.9, §5; PG-068, PG-026): personal export jobs, owned by Exports. Every decision about
/// scope, export permission, step-up, session binding, publication and download authorization is the Authority's; another user's,
/// another organization's and an absent job all answer the same 404 <c>EXPORT_NOT_FOUND</c>.
/// </summary>
public static class ExportEndpoints
{
    public const string OwnerName = "Exports";

    public static IEndpointRouteBuilder MapExportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var exports = endpoints.MapGroup(ApiVersions.V1Prefix + "/exports").WithTags(OwnerName).WithFeatureOwner(OwnerName).RequireAuthorization(BusinessAuthentication.Policy);

        exports.MapPost("/preview", static async Task<Ok<ExportPreviewResponse>> (ExportScopeRequest request, HttpContext http, ExportJobHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.PreviewAsync(Context(http), request, cancellationToken).ConfigureAwait(false));
            })
            .WithName("PreviewExport")
            .WithSummary("Resolves the complete scope at the Authority (requires export_records on every form; one 404 EXPORT_SCOPE_NOT_AVAILABLE for any inaccessible id) and verifies the items of every record, not their values: record and document counts, the field picker with Authority-held classification badges and whether the bounds hold. Creates no job, decrypts nothing, needs no step-up. CSV: one form only (422 otherwise).")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        exports.MapPost("/", static async Task<Accepted<ExportJobResponse>> (CreateExportRequest request, HttpContext http, ExportJobHandlers handlers, CancellationToken cancellationToken) =>
            {
                var response = await handlers.SubmitAsync(Context(http), request, FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = ExportETag(response);
                return TypedResults.Accepted($"{ApiVersions.V1Prefix}/exports/{response.ExportJobId:D}", response);
            })
            .WithName("CreateExport")
            .WithSummary("Submits an export of the caller's authorized projection (Idempotency-Key required; step-up: useDevelopmentStepUp is the synthetic Development/Testing path, PB08_STEP_UP_NOT_AVAILABLE elsewhere). 202 with Location; generation advances only through the caller's own requests (POST /exports/{id}/advance). At most 3 open exports per user (429 EXPORT_LIMIT_REACHED). A refused scope creates no job.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        exports.MapGet("/{exportJobId:guid}", static async Task<Ok<ExportJobResponse>> (Guid exportJobId, HttpContext http, ExportJobHandlers handlers, CancellationToken cancellationToken) =>
            {
                var response = await handlers.GetAsync(Context(http), exportJobId, cancellationToken).ConfigureAwait(false);
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers.ETag = ExportETag(response);
                return TypedResults.Ok(response);
            })
            .WithName("GetExport")
            .WithSummary("One of the caller's exports (ETag \"{id}:{revision}\"). Another user's, another organization's and an absent id answer the same 404 EXPORT_NOT_FOUND. withheldDocumentCount, withheldDocuments (at most 500, withheldDocumentsTruncated when there are more) and fullFidelity are non-authoritative display hints of the business runtime: the signed manifest (withheldDocuments, fidelity; re-verified by the Authority before signing) is authoritative, and a download refuses a job whose hint differs from it.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        exports.MapPost("/{exportJobId:guid}/advance", static async Task<Ok<ExportJobResponse>> (Guid exportJobId, AdvanceExportRequest request, HttpContext http, ExportGenerationService service, CancellationToken cancellationToken) =>
            {
                var response = await service.AdvanceAsync(Context(http), exportJobId, request, cancellationToken).ConfigureAwait(false);
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers.ETag = ExportETag(response);
                return TypedResults.Ok(response);
            })
            .WithName("AdvanceExport")
            .WithSummary("Runs one bounded step (at most 25 records, 64 MiB or 10 s; publication: 50 records per step) under the caller's own authorization. 409 EXPORT_RESUME_REQUIRED from a session other than the job's binding (resumeInThisSession with step-up rebinds it); 409 EXPORT_STEP_IN_PROGRESS while another step holds the lease; 503 (retryable) on a transient outage; 409 EXPORT_INVALIDATED when access, scope or content changed.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        exports.MapPost("/{exportJobId:guid}/cancel", static async Task<Ok<ExportJobResponse>> (Guid exportJobId, HttpContext http, ExportJobHandlers handlers, CancellationToken cancellationToken) =>
            {
                var response = await handlers.CancelAsync(Context(http), exportJobId, http.Request.Headers.IfMatch.ToString(), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = ExportETag(response);
                return TypedResults.Ok(response);
            })
            .WithName("CancelExport")
            .WithSummary("Cancels an export that is in progress or Ready (If-Match required). The Authority revokes its authorization at once; the artifact is purged by the sweeper.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        exports.MapPost("/{exportJobId:guid}/retry", static async Task<Ok<ExportJobResponse>> (Guid exportJobId, HttpContext http, ExportJobHandlers handlers, CancellationToken cancellationToken) =>
            {
                var response = await handlers.RetryAsync(Context(http), exportJobId, http.Request.Headers.IfMatch.ToString(), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = ExportETag(response);
                return TypedResults.Ok(response);
            })
            .WithName("RetryExport")
            .WithSummary("Continues a Failed export with a retryable failure code from its last committed part (If-Match required).")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        exports.MapPost("/{exportJobId:guid}/download-authorizations", static async Task<Ok<ExportDownloadAuthorizationResponse>> (Guid exportJobId, CreateExportDownloadAuthorizationRequest request, HttpContext http, ExportDownloadHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.AuthorizeAsync(Context(http), exportJobId, request, cancellationToken).ConfigureAwait(false));
            })
            .WithName("AuthorizeExportDownload")
            .WithSummary("Issues a single-use Authority download authorization (5 minutes, bound to this session) for a Ready export. Step-up (useDevelopmentStepUp: the synthetic Development/Testing path). 410 EXPORT_EXPIRED; 409 EXPORT_NOT_READY or EXPORT_INVALIDATED.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone);

        exports.MapGet("/{exportJobId:guid}/content", static async Task (Guid exportJobId, Guid downloadAuthorizationId, HttpContext http, ExportDownloadHandlers handlers, CancellationToken cancellationToken) =>
            {
                var content = await handlers.DownloadAsync(Context(http), exportJobId, downloadAuthorizationId, cancellationToken).ConfigureAwait(false);
                http.Response.StatusCode = StatusCodes.Status200OK;
                http.Response.ContentType = content.ContentType;
                http.Response.ContentLength = content.Length;
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers.ContentDisposition = new System.Net.Mime.ContentDisposition { DispositionType = "attachment", FileName = content.FileName }.ToString();
                http.Response.Headers.XContentTypeOptions = "nosniff";
                // As for documents (CONS-23): a buffering proxy must not take the plaintext ahead of the client and its re-checks.
                http.Response.Headers["X-Accel-Buffering"] = "no";
                await content.WriteTo(http.Response.Body, cancellationToken).ConfigureAwait(false);
            })
            .Produces(StatusCodes.Status200OK, contentType: "application/zip")
            .WithName("DownloadExport")
            .WithSummary("Browser-native download of a Ready export with a download authorization of this session (consumed once). Before the first byte every part, entry, the manifest, its Authority digest and ES256 signature and every exported record are verified; while streaming, the session, the Authority, the job and scopeExpiresOn are re-checked at most every 5 s. A server-generated file name (export-{yyyyMMdd-HHmm}-{8 hex}.zip or .lossy.csv), attachment disposition, nosniff, no-store.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone);

        exports.MapGet("/{exportJobId:guid}/manifest-signature", static async Task<Ok<ExportManifestSignatureDocument>> (Guid exportJobId, HttpContext http, ExportDownloadHandlers handlers, CancellationToken cancellationToken, Guid? downloadAuthorizationId = null) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.ManifestSignatureAsync(Context(http), exportJobId, downloadAuthorizationId, cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetExportManifestSignature")
            .WithSummary("manifest.signature.json of a Ready export, assembled from the Authority-held statement and ES256 signature (CSV exports: verify contentSha256 against the downloaded file). From another session than the job's binding, pass the consumed downloadAuthorizationId.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        exports.MapGet("/signing-keys", static async Task<Ok<ExportSigningKeysResponse>> (HttpContext http, ExportDownloadHandlers handlers, CancellationToken cancellationToken) =>
            {
                _ = Context(http);
                return TypedResults.Ok(await handlers.ListSealKeysAsync(cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetExportSigningKeys")
            .WithSummary("The Authority's pinned export manifest seal keys: name, version, SubjectPublicKeyInfo, SHA-256 fingerprint and validity window (applied to publishedOn). Fingerprints are also published with release evidence (PB-12).");

        var mine = endpoints.MapGroup(ApiVersions.V1Prefix + "/me/export-jobs").WithTags(OwnerName).WithFeatureOwner(OwnerName).RequireAuthorization(BusinessAuthentication.Policy);
        mine.MapGet("/", static async Task<Ok<ExportJobPageResponse>> (HttpContext http, ExportJobHandlers handlers, CancellationToken cancellationToken, string? cursor = null) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.ListAsync(Context(http), cursor, cancellationToken).ConfigureAwait(false));
            })
            .WithName("ListMyExportJobs")
            .WithSummary("The caller's own exports, newest first (keyset, 25 per page). Each carries withheldDocumentCount and fullFidelity (non-authoritative display hints; the signed manifest is authoritative), never the withheld list (GET /api/v1/exports/{id} returns it).");

        // Phase C17 (OD-AI-15): data-governance grants of the FullTenantAuthorized and MigrationPackage intents (decisions are the Authority's).
        var grants = endpoints.MapGroup(ApiVersions.V1Prefix + "/data-governance-grants").WithTags(OwnerName).WithFeatureOwner(OwnerName).RequireAuthorization(BusinessAuthentication.Policy);

        grants.MapGet("/", static async Task<Ok<DataGovernanceGrantListResponse>> (HttpContext http, Application.Features.Exports.Governance.DataGovernanceGrantHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.ListAsync(Context(http), cancellationToken).ConfigureAwait(false));
            })
            .WithName("ListDataGovernanceGrants")
            .WithSummary("The organization's data-governance grants (as source, or as the target of a cross-organization migration package), newest first. Organization owners and security administrators only (403 otherwise).")
            .ProducesProblem(StatusCodes.Status403Forbidden);

        grants.MapPost("/", static async Task<Ok<DataGovernanceGrantResponse>> (CreateDataGovernanceGrantRequest request, HttpContext http, Application.Features.Exports.Governance.DataGovernanceGrantHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.RequestAsync(Context(http), request, cancellationToken).ConfigureAwait(false));
            })
            .WithName("RequestDataGovernanceGrant")
            .WithSummary("An organization owner (step-up) requests independent data-governance approval of a FullTenantAuthorized or MigrationPackage export (scope Organization or Form; MigrationPackage may name a target organization and include record history; reason 10..500). Expires 24 h after the request unless executed.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        foreach (var decision in new[] { "approve", "approve-target", "reject", "withdraw", "revoke" })
        {
            grants.MapPost("/{dataGovernanceGrantId:guid}/" + decision, async Task<Ok<DataGovernanceGrantResponse>> (Guid dataGovernanceGrantId, DecideDataGovernanceGrantRequest request, HttpContext http, Application.Features.Exports.Governance.DataGovernanceGrantHandlers handlers, CancellationToken cancellationToken) =>
                {
                    http.Response.Headers.CacheControl = "no-store";
                    return TypedResults.Ok(await handlers.DecideAsync(Context(http), dataGovernanceGrantId, decision, request, cancellationToken).ConfigureAwait(false));
                })
                .WithName(decision switch
                {
                    "approve" => "ApproveDataGovernanceGrant",
                    "approve-target" => "ApproveDataGovernanceGrantAsTarget",
                    "reject" => "RejectDataGovernanceGrant",
                    "withdraw" => "WithdrawDataGovernanceGrant",
                    _ => "RevokeDataGovernanceGrant",
                })
                .WithSummary("Data-governance decision (route-fixed): approve or reject (a different owner or security administrator, step-up; self-approval 403 DATA_GOVERNANCE_GRANT_SELF_APPROVAL), approve-target (an owner of the target organization, step-up), withdraw (requester), revoke (requester or approver role; an export it authorized can no longer be published or retrieved).")
                .ProducesProblem(StatusCodes.Status403Forbidden)
                .ProducesProblem(StatusCodes.Status404NotFound)
                .ProducesProblem(StatusCodes.Status409Conflict);
        }

        return endpoints;
    }

    /// <summary>
    /// The caller's context. Exports need a browser session (the Authority binds generation and downloads to it); in the <c>Testing</c>
    /// environment only, the integration harness names an Authority session of the same identity with <c>X-Testing-Session-Digest</c>
    /// (the IX-4 rule of <see cref="Search.SearchTestingSession"/>; ignored everywhere else).
    /// </summary>
    private static Application.Common.RequestContext Context(HttpContext http) => Search.SearchTestingSession.Context(http);

    private static string ExportETag(ExportJobResponse response) => "\"" + response.ExportJobId.ToString("D") + ":" + response.JobRevision.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"";
}
