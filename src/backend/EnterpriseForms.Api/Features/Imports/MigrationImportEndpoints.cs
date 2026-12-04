using EnterpriseForms.Api.Composition;
using EnterpriseForms.Api.Features.FormDefinitions;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Imports.Migration;
using EnterpriseForms.Contracts.Features;
using Microsoft.AspNetCore.Http.HttpResults;

namespace EnterpriseForms.Api.Features.Imports;

/// <summary>
/// Phase C17 (OD-AI-15, OD-AI-16; PG-076 package source): personal migration imports, owned by Imports. Another user's, another organization's
/// and an absent job all answer the same 404 <c>MIGRATION_IMPORT_NOT_FOUND</c>. Every form, version, record, revision and ownership change goes
/// through the normal designer, record and Authority command paths under the importer's own authority; processing advances only through the
/// importer's own requests.
/// </summary>
public static class MigrationImportEndpoints
{
    public static IEndpointRouteBuilder MapMigrationImportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(ApiVersions.V1Prefix + "/migration-imports").WithTags(ImportEndpoints.OwnerName).WithFeatureOwner(ImportEndpoints.OwnerName).RequireAuthorization(BusinessAuthentication.Policy);

        group.MapPost("/", static async Task<Created<MigrationImportJobResponse>> (HttpContext http, MigrationImportService service, CancellationToken cancellationToken) =>
            {
                var response = await service.CreateAsync(Context(http), FormDefinitionEndpoints.RequireIdempotencyKey(http), cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = response.ETag;
                return TypedResults.Created($"{ApiVersions.V1Prefix}/migration-imports/{response.MigrationImportJobId:D}", response);
            })
            .WithName("CreateMigrationImport")
            .WithSummary("Creates a migration import of a signed MigrationPackage or full organization archive (Idempotency-Key required). Requires the designer role (403 MIGRATION_IMPORT_DESIGN_PERMISSION_REQUIRED). At most 2 open migration imports per user (429 IMPORT_LIMIT_REACHED).")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapPut("/{migrationImportJobId:guid}/package/chunks/{chunkNumber:int}", static async Task<Ok<MigrationPackageChunkReceiptResponse>> (Guid migrationImportJobId, int chunkNumber, HttpContext http, MigrationImportService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.AcceptChunkAsync(Context(http), migrationImportJobId, chunkNumber, await ReadChunkAsync(http, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false)))
            .Accepts<Stream>("application/octet-stream")
            .DisableAntiforgery()
            .WithName("UploadMigrationPackageChunk")
            .WithSummary("One acknowledged package chunk (1-based; 4 MiB except the last), encrypted at rest under import-staging. A chunk already received is acknowledged again, never replaced.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/{migrationImportJobId:guid}/package/complete", static async Task<Ok<MigrationImportJobResponse>> (Guid migrationImportJobId, CompleteMigrationPackageRequest request, HttpContext http, MigrationImportService service, CancellationToken cancellationToken) =>
                Ok(http, await service.CompleteAsync(Context(http), migrationImportJobId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("CompleteMigrationPackage")
            .WithSummary("Completes the upload and verifies the package: the ES256 statement against the pinned Authority keys, a governance intent, the manifest and every entry, and the organization binding (another organization's package only when its signed grant names this organization and this organization approved it; 422 MIGRATION_PACKAGE_TARGET_MISMATCH or MIGRATION_PACKAGE_CROSS_ORGANIZATION_NOT_APPROVED). The signature confers nothing.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/{migrationImportJobId:guid}/identity-mapping", static async Task<Ok<MigrationIdentityMappingResponse>> (Guid migrationImportJobId, HttpContext http, MigrationImportService service, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var response = await service.GetMappingAsync(Context(http), migrationImportJobId, cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = response.ETag;
                return TypedResults.Ok(response);
            })
            .WithName("GetMigrationIdentityMapping")
            .WithSummary("The package's user and team claims (read from the importer's own staged package; never stored as text), their usages and the saved mapping with the Authority's availability of each target. Importer only; no-store.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut("/{migrationImportJobId:guid}/identity-mapping", static async Task<Ok<MigrationImportJobResponse>> (Guid migrationImportJobId, UpdateMigrationIdentityMappingRequest request, HttpContext http, MigrationImportService service, CancellationToken cancellationToken) =>
                Ok(http, await service.UpdateMappingAsync(Context(http), migrationImportJobId, request, http.Request.Headers.IfMatch.ToString(), cancellationToken).ConfigureAwait(false)))
            .WithName("UpdateMigrationIdentityMapping")
            .WithSummary("Saves the complete identity mapping (If-Match): every claim mapped to an active user or team of this organization of the same kind, or ignored (null). The Authority decides availability (422 IMPORT_IDENTITY_TARGET_UNAVAILABLE). A saved mapping needs a new approval.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/{migrationImportJobId:guid}/approve", static async Task<Ok<MigrationImportJobResponse>> (Guid migrationImportJobId, ApproveMigrationImportRequest request, HttpContext http, MigrationImportService service, CancellationToken cancellationToken) =>
                Ok(http, await service.ApproveAsync(Context(http), migrationImportJobId, request, http.Request.Headers.IfMatch.ToString(), cancellationToken).ConfigureAwait(false)))
            .WithName("ApproveMigrationImport")
            .WithSummary("Approves the saved mapping with the Authority (step-up; If-Match). Owner mappings need an Organization Owner (403 IMPORT_IDENTITY_OWNER_APPROVAL_REQUIRED). Approval grants nothing: the Authority persists the mapping, bound to the package it published, and later accepts ownership transfers only for its owner-type entries.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/{migrationImportJobId:guid}/advance", static async Task<Ok<MigrationImportJobResponse>> (Guid migrationImportJobId, HttpContext http, MigrationImportService service, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return Ok(http, await service.AdvanceAsync(Context(http), migrationImportJobId, cancellationToken).ConfigureAwait(false));
            })
            .WithName("AdvanceMigrationImport")
            .WithSummary("Runs one bounded step under the importer's own authority (at most 25 operations or about 10 s): form definitions and published versions through the normal designer path, records and their history as successive content revisions through the normal create and update paths (imported-provenance recorded), then approved owners as ownership transfers. Idempotent; 423 when the staged package changed.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/{migrationImportJobId:guid}/cancel", static async Task<Ok<MigrationImportJobResponse>> (Guid migrationImportJobId, HttpContext http, MigrationImportService service, CancellationToken cancellationToken) =>
                Ok(http, await service.CancelAsync(Context(http), migrationImportJobId, cancellationToken).ConfigureAwait(false)))
            .WithName("CancelMigrationImport")
            .WithSummary("Cancels the migration import; nothing already committed is rolled back.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/", static async Task<Ok<MigrationImportJobPageResponse>> (HttpContext http, MigrationImportService service, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.ListAsync(Context(http), cancellationToken).ConfigureAwait(false));
            })
            .WithName("ListMigrationImports")
            .WithSummary("The caller's own migration imports, newest first (at most 50).");

        group.MapGet("/{migrationImportJobId:guid}", static async Task<Ok<MigrationImportJobResponse>> (Guid migrationImportJobId, HttpContext http, MigrationImportService service, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return Ok(http, await service.GetAsync(Context(http), migrationImportJobId, cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetMigrationImport")
            .WithSummary("One of the caller's migration imports: state, package counts, progress counts and issues (source identifiers and codes only).")
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    private static RequestContext Context(HttpContext http) => Search.SearchTestingSession.Context(http);

    private static Ok<MigrationImportJobResponse> Ok(HttpContext http, MigrationImportJobResponse response)
    {
        http.Response.Headers.ETag = response.ETag;
        return TypedResults.Ok(response);
    }

    private static async Task<ReadOnlyMemory<byte>> ReadChunkAsync(HttpContext http, CancellationToken cancellationToken)
    {
        var limit = MigrationPackageStore.ChunkBytes + 1;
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
