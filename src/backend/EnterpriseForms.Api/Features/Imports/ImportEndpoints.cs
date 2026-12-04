using EnterpriseForms.Api.Composition;
using EnterpriseForms.Api.Features.FormDefinitions;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Imports;
using EnterpriseForms.Application.Features.Imports.DryRun;
using EnterpriseForms.Application.Features.Imports.Execution;
using EnterpriseForms.Application.Features.Imports.Operations;
using EnterpriseForms.Application.Features.Imports.RecordImporters;
using EnterpriseForms.Contracts.Features;
using Microsoft.AspNetCore.Http.HttpResults;

namespace EnterpriseForms.Api.Features.Imports;

/// <summary>
/// Phase C13 WP2/WP3 (WP-0 §3.2–§3.12, §5; PG-076, PG-026): personal import jobs, owned by Imports. Every permission decision, the approval
/// binding, registration and the evidence are the Authority's; another user's, another organization's and an absent job all answer the same
/// 404 <c>IMPORT_NOT_FOUND</c>. Processing advances only through the importer's own requests and pauses when every tab is closed.
/// </summary>
public static class ImportEndpoints
{
    public const string OwnerName = "Imports";

    public static IEndpointRouteBuilder MapImportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var imports = endpoints.MapGroup(ApiVersions.V1Prefix + "/imports").WithTags(OwnerName).WithFeatureOwner(OwnerName).RequireAuthorization(BusinessAuthentication.Policy);

        imports.MapPost("/", static async Task<Created<ImportJobResponse>> (CreateImportRequest request, HttpContext http, ImportJobHandlers handlers, CancellationToken cancellationToken) =>
            {
                var response = await handlers.CreateAsync(Context(http), request, FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = response.ETag;
                return TypedResults.Created($"{ApiVersions.V1Prefix}/imports/{response.ImportJobId:D}", response);
            })
            .WithName("CreateImport")
            .WithSummary("Creates an import job for a target form (Idempotency-Key required). Requires the import permission and record creation on the form (403 IMPORT_PERMISSION_REQUIRED). At most 3 open imports per user (429 IMPORT_LIMIT_REACHED).")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        imports.MapPut("/{importJobId:guid}/source/chunks/{chunkNumber:int}", static async Task<Ok<ImportSourceChunkReceiptResponse>> (Guid importJobId, int chunkNumber, HttpContext http, ImportJobHandlers handlers, CancellationToken cancellationToken) =>
            {
                var content = await ReadChunkAsync(http, cancellationToken).ConfigureAwait(false);
                return TypedResults.Ok(await handlers.AcceptChunkAsync(Context(http), importJobId, chunkNumber, content, cancellationToken).ConfigureAwait(false));
            })
            .Accepts<Stream>("application/octet-stream")
            .DisableAntiforgery()
            .WithName("UploadImportSourceChunk")
            .WithSummary("One acknowledged source chunk (1-based; 4 MiB except the last), encrypted at rest under import-staging. A chunk already received is acknowledged again, never replaced.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        imports.MapPost("/{importJobId:guid}/source/complete", static async Task<Ok<ImportJobResponse>> (Guid importJobId, CompleteImportSourceRequest request, HttpContext http, ImportJobHandlers handlers, CancellationToken cancellationToken) =>
                Ok(http, await handlers.CompleteSourceAsync(Context(http), importJobId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("CompleteImportSource")
            .WithSummary("Completes the source: identifies the format from content (CSV, JSON enterpriseforms.import.records.v1 or a same-organization JsonArchive) and binds the parts digest.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        imports.MapPut("/{importJobId:guid}/mapping", static async Task<Ok<ImportJobResponse>> (Guid importJobId, UpdateImportMappingRequest request, HttpContext http, ImportJobHandlers handlers, CancellationToken cancellationToken) =>
                Ok(http, await handlers.UpdateMappingAsync(Context(http), importJobId, request, http.Request.Headers.IfMatch.ToString(), cancellationToken).ConfigureAwait(false)))
            .WithName("UpdateImportMapping")
            .WithSummary("Stores the mapping (If-Match): CSV columns by index (Field, DoNotImport, SourceRecordKey), exclusions, parsing presets, the owner (the importer or one of the importer's teams) and duplicate detection. Owner, team, share and role columns can only be marked Do not import.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        imports.MapPost("/{importJobId:guid}/dry-run", static async Task<Accepted<ImportJobResponse>> (Guid importJobId, HttpContext http, ImportDryRunService service, CancellationToken cancellationToken) =>
            {
                var response = await service.RunAsync(Context(http), importJobId, cancellationToken).ConfigureAwait(false);
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers.ETag = response.ETag;
                return TypedResults.Accepted($"{ApiVersions.V1Prefix}/imports/{importJobId:D}", response);
            })
            .WithName("RunImportDryRun")
            .WithSummary("The no-write dry run: scans and parses the source, maps and validates every item with the shared record validator (errors are collected per row, codes only), and binds the dry-run digest. Writes no record, command, edge, upload session, document job or ledger entry. 503 IMPORT_SCAN_PENDING when the scanner is unavailable (retryable).")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        imports.MapPost("/{importJobId:guid}/duplicates", static async Task<Ok<ImportJobResponse>> (Guid importJobId, ResolveImportDuplicatesRequest request, HttpContext http, ImportDryRunService service, CancellationToken cancellationToken) =>
                Ok(http, await service.ResolveDuplicatesAsync(Context(http), importJobId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("ResolveImportDuplicates")
            .WithSummary("The explicit choice for every duplicate collision group (Exclude or ImportAsNew); never a silent merge. The choices are bound into the approved item set.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        imports.MapPost("/{importJobId:guid}/approve", static async Task<Ok<ImportJobResponse>> (Guid importJobId, ApproveImportRequest request, HttpContext http, ImportExecutionService service, CancellationToken cancellationToken) =>
                Ok(http, await service.ApproveAsync(Context(http), importJobId, request, http.Request.Headers.IfMatch.ToString(), cancellationToken).ConfigureAwait(false)))
            .WithName("ApproveImport")
            .WithSummary("Approves the dry run (step-up; If-Match). The Authority binds the dry-run digest, parts digest, form versions and layout digests, owner, seed digest and the approved item set to this job, user and session (24 h). 409 IMPORT_DRY_RUN_STALE when the dry run no longer matches.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        imports.MapPost("/{importJobId:guid}/rebind", static async Task<Ok<ImportJobResponse>> (Guid importJobId, RebindImportRequest request, HttpContext http, ImportExecutionService service, CancellationToken cancellationToken) =>
                Ok(http, await service.RebindAsync(Context(http), importJobId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("RebindImport")
            .WithSummary("Rebinds the approval to this session after a new sign-in (step-up); items and digests are unchanged, with one bounded 24 h extension.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        imports.MapPost("/{importJobId:guid}/advance", static async Task<Ok<ImportJobResponse>> (Guid importJobId, AdvanceImportRequest request, HttpContext http, ImportExecutionService service, CancellationToken cancellationToken) =>
            {
                var response = await service.AdvanceAsync(Context(http), importJobId, request, cancellationToken).ConfigureAwait(false);
                http.Response.Headers.CacheControl = "no-store";
                return Ok(http, response);
            })
            .WithName("AdvanceImport")
            .WithSummary("Runs one bounded step under the importer's own authorization (at most 25 items, 64 MiB or 10 s): registration batches of approved items, per-record content commits through the create path, and document versions in order. 409 IMPORT_STEP_IN_PROGRESS while another step holds the lease; 409 IMPORT_RESUME_REQUIRED from another session (rebind); 503 when paused by an outage (retryable); 423 on a security or integrity failure (the job failed).")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        imports.MapPost("/{importJobId:guid}/cancel", static async Task<Ok<ImportJobResponse>> (Guid importJobId, HttpContext http, ImportExecutionService service, CancellationToken cancellationToken) =>
                Ok(http, await service.CancelAsync(Context(http), importJobId, cancellationToken).ConfigureAwait(false)))
            .WithName("CancelImport")
            .WithSummary("Cancels at the next item boundary: the Authority revokes the approval at once; the report lists committed, registered-only and not-started items from Authority evidence. Nothing is rolled back.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status423Locked);

        imports.MapGet("/", static async Task<Ok<ImportJobPageResponse>> (HttpContext http, ImportJobHandlers handlers, CancellationToken cancellationToken, string? cursor = null) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.ListAsync(Context(http), cursor, cancellationToken).ConfigureAwait(false));
            })
            .WithName("ListImports")
            .WithSummary("The caller's own import jobs, newest first (keyset cursor).")
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        imports.MapGet("/{importJobId:guid}", static async Task<Ok<ImportJobResponse>> (Guid importJobId, HttpContext http, ImportJobHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return Ok(http, await handlers.GetAsync(Context(http), importJobId, cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetImport")
            .WithSummary("One of the caller's imports (ETag \"{id}:{revision}\"): state, counts from Authority evidence, row issues (codes only), collision groups and the saved mapping (its structure only: columns by index, exclusions as field ids or a count, presets, owner and duplicate detection; never a value or header).")
            .ProducesProblem(StatusCodes.Status404NotFound);

        imports.MapGet("/{importJobId:guid}/reports/{reportKind}", static async Task (Guid importJobId, string reportKind, HttpContext http, ImportJobHandlers handlers, CancellationToken cancellationToken) =>
            {
                var (fileName, content) = await handlers.DownloadReportAsync(Context(http), importJobId, reportKind, cancellationToken).ConfigureAwait(false);
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers.XContentTypeOptions = "nosniff";
                http.Response.Headers.ContentDisposition = new System.Net.Mime.ContentDisposition { DispositionType = "attachment", FileName = fileName }.ToString();
                http.Response.ContentType = "text/csv; charset=utf-8";
                http.Response.ContentLength = content.Length;
                await http.Response.Body.WriteAsync(content, cancellationToken).ConfigureAwait(false);
            })
            .WithName("DownloadImportReport")
            .WithSummary("The dry-run or execution report as CSV (codes, row numbers, item paths, target field keys, source columns by index; no values). Importer only; session and permission rechecked; no-store, attachment.")
            .Produces(StatusCodes.Status200OK, contentType: "text/csv")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // Phase C16 (C13 WP-0 §18 R4, R14): the operator workflow of Security Administrators and Organization Owners. The Authority decides the
        // role, step-up and the two-person rule; a non-operator gets its 403 IMPORT_OPERATOR_APPROVAL_NOT_ALLOWED before anything is read.
        var operations = endpoints.MapGroup(ApiVersions.V1Prefix + "/import-operations").WithTags(OwnerName).WithFeatureOwner(OwnerName).RequireAuthorization(BusinessAuthentication.Policy);
        operations.MapGet("/", static async Task<Ok<ImportOperationsResponse>> (HttpContext http, ImportOperatorService service, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.GetAsync(Context(http), cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetImportOperations")
            .WithSummary("Phase C16: ended imports of the organization that may still hold source keys (provisional outcomes, unreconciled duplicate ledger, reconciliation stopped on an integrity failure), the import operator approvals and the duplicate-ledger MAC key versions (never key material). Security Administrators and Organization Owners only (403).")
            .ProducesProblem(StatusCodes.Status403Forbidden);
        operations.MapPost("/jobs/{importJobId:guid}/release-requests", static async Task<Ok<ImportOperatorApprovalResponse>> (Guid importJobId, RequestImportKeyReleaseRequest request, HttpContext http, ImportOperatorService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.RequestReleaseAsync(Context(http), importJobId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("RequestImportKeyRelease")
            .WithSummary("Phase C16 (R4), step-up: requests a two-person release of an ended import's held source keys (reason 10..500 characters). A different Security Administrator or Organization Owner must approve; the release is then executed from the Authority's evidence only.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        operations.MapPost("/mac-key-rotations", static async Task<Ok<ImportOperatorApprovalResponse>> (RequestImportMacKeyRotationRequest request, HttpContext http, ImportOperatorService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.RequestMacKeyRotationAsync(Context(http), request, cancellationToken).ConfigureAwait(false)))
            .WithName("RequestImportMacKeyRotation")
            .WithSummary("Phase C16 (R14), step-up: requests a two-person rotation of the organization's duplicate-ledger MAC key, bound to the current version (reason 10..500 characters).")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        operations.MapPost("/approvals/{importOperatorApprovalId:guid}/approve", static async Task<Ok<ImportOperatorApprovalResponse>> (Guid importOperatorApprovalId, DecideImportOperatorApprovalRequest request, HttpContext http, ImportOperatorService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ApproveAsync(Context(http), importOperatorApprovalId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("ApproveImportOperatorApproval")
            .WithSummary("Phase C16, step-up: a different Security Administrator or Organization Owner approves; the action is executed at once (release from the Authority's evidence; rotation by one idempotent insert of the next key version) and reported completed.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        operations.MapPost("/approvals/{importOperatorApprovalId:guid}/reject", static async Task<Ok<ImportOperatorApprovalResponse>> (Guid importOperatorApprovalId, DecideImportOperatorApprovalRequest request, HttpContext http, ImportOperatorService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.RejectAsync(Context(http), importOperatorApprovalId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("RejectImportOperatorApproval")
            .WithSummary("Phase C16, step-up: a different Security Administrator or Organization Owner rejects an import operator approval.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        operations.MapPost("/approvals/{importOperatorApprovalId:guid}/withdraw", static async Task<Ok<ImportOperatorApprovalResponse>> (Guid importOperatorApprovalId, HttpContext http, ImportOperatorService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.WithdrawAsync(Context(http), importOperatorApprovalId, cancellationToken).ConfigureAwait(false)))
            .WithName("WithdrawImportOperatorApproval")
            .WithSummary("Phase C16: the requester withdraws an open import operator approval.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        operations.MapPost("/approvals/{importOperatorApprovalId:guid}/execute", static async Task<Ok<ImportOperatorApprovalResponse>> (Guid importOperatorApprovalId, HttpContext http, ImportOperatorService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ExecuteAsync(Context(http), importOperatorApprovalId, cancellationToken).ConfigureAwait(false)))
            .WithName("ExecuteImportOperatorApproval")
            .WithSummary("Phase C16: executes an Approved, unexpired approval again after an interruption (the requester or the approver; idempotent).")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        var designer = endpoints.MapGroup(ApiVersions.V1Prefix + "/form-definitions/{formDefinitionId:guid}").WithTags(OwnerName).WithFeatureOwner(OwnerName).RequireAuthorization(BusinessAuthentication.Policy);
        designer.MapGet("/record-importers", static async Task<Ok<RecordImportersResponse>> (Guid formDefinitionId, HttpContext http, RecordImportersHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.GetAsync(Context(http), formDefinitionId, cancellationToken).ConfigureAwait(false)))
            .WithName("GetRecordImporters")
            .WithSummary("The users holding the form's record import permission (security administrators only).")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        designer.MapPut("/record-importers", static async Task<NoContent> (Guid formDefinitionId, UpdateRecordImportersRequest request, HttpContext http, RecordImportersHandlers handlers, CancellationToken cancellationToken) =>
            {
                await handlers.UpdateAsync(Context(http), formDefinitionId, request, cancellationToken).ConfigureAwait(false);
                return TypedResults.NoContent();
            })
            .WithName("UpdateRecordImporters")
            .WithSummary("Grants or revokes the form's record import permission (security administrators; step-up; users only; direct and indirect self-grant refused). Confers no record creation, ownership or field permission.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        return endpoints;
    }

    /// <summary>
    /// The caller's context. Imports need a browser session (the Authority binds the approval and every step to it); in the <c>Testing</c>
    /// environment only, the integration harness names an Authority session of the same identity with <c>X-Testing-Session-Digest</c>
    /// (the IX-4 rule of <see cref="Search.SearchTestingSession"/>, as the export endpoints use it; ignored everywhere else).
    /// </summary>
    private static RequestContext Context(HttpContext http) => Search.SearchTestingSession.Context(http);

    private static Ok<ImportJobResponse> Ok(HttpContext http, ImportJobResponse response)
    {
        http.Response.Headers.ETag = response.ETag;
        return TypedResults.Ok(response);
    }

    /// <summary>Reads one chunk body into memory (at most 4 MiB + 1 bytes are read; Kestrel bounds the body at 5 MiB).</summary>
    private static async Task<ReadOnlyMemory<byte>> ReadChunkAsync(HttpContext http, CancellationToken cancellationToken)
    {
        var limit = Application.Features.Imports.Staging.ImportSourceStore.ChunkBytes + 1;
        using var buffer = new MemoryStream();
        var block = new byte[81920];
        int read;
        while ((read = await http.Request.Body.ReadAsync(block, cancellationToken).ConfigureAwait(false)) > 0)
        {
            buffer.Write(block, 0, read);
            if (buffer.Length > limit)
            {
                break;
            }
        }

        return buffer.ToArray();
    }
}
