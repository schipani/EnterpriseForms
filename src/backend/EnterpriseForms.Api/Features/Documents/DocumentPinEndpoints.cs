using System.Globalization;
using EnterpriseForms.Api.Composition;
using EnterpriseForms.Api.Features.FormDefinitions;
using EnterpriseForms.Api.Features.Organizations;
using EnterpriseForms.Application.Features.Documents.Pins;
using EnterpriseForms.Contracts.Features;
using Microsoft.AspNetCore.Http.HttpResults;

namespace EnterpriseForms.Api.Features.Documents;

/// <summary>
/// BL-DOCSEC-01 DS-2b: the PIN of Protected documents (docs/architecture/BL_DOCSEC_01_DS2B_API_CONTRACT.md). Every decision is the Authority's; a PIN is
/// accepted only in a request body and every response is <c>no-store</c>. State and commands answer with the registration revision as the ETag.
/// </summary>
public static class DocumentPinEndpoints
{
    public static IEndpointRouteBuilder MapDocumentPinEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var pin = endpoints.MapGroup(ApiVersions.V1Prefix + "/form-records/{formRecordId:guid}/documents/{fileAttachmentId:guid}/pin")
            .WithTags(DocumentEndpoints.OwnerName).WithFeatureOwner(DocumentEndpoints.OwnerName).RequireAuthorization(BusinessAuthentication.Policy);

        pin.MapGet("/state", static async Task<Ok<DocumentPinStateResponse>> (Guid formRecordId, Guid fileAttachmentId, HttpContext http, DocumentPinHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var response = await handlers.GetStateAsync(BusinessAuthentication.RequireContext(http), formRecordId, fileAttachmentId, cancellationToken).ConfigureAwait(false);
                http.Response.Headers.ETag = Etag(response.RegistrationRevision);
                return TypedResults.Ok(response);
            })
            .WithName("GetDocumentPinState")
            .WithSummary("The caller's view of a document's PIN protection (404 unless the caller may download or replace it). ETag carries the registration revision.");

        pin.MapPost("/verify", static async Task<Ok<DocumentUnlockResponse>> (Guid formRecordId, Guid fileAttachmentId, VerifyDocumentPinBody body, HttpContext http, DocumentPinHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.VerifyAsync(BusinessAuthentication.RequireContext(http), formRecordId, fileAttachmentId, body, cancellationToken).ConfigureAwait(false));
            })
            .WithName("VerifyDocumentPin")
            .WithSummary("Verifies the PIN of a Protected document and opens a session-bound unlock (the PIN is never kept; remaining attempts are never disclosed).");

        pin.MapPost("/protect", static (Guid formRecordId, Guid fileAttachmentId, SetDocumentPinRequest request, HttpContext http, DocumentPinHandlers handlers, CancellationToken cancellationToken) =>
                Command(http, (context, expected, key) => handlers.ProtectAsync(context, formRecordId, fileAttachmentId, request, expected, key, cancellationToken)))
            .WithName("ProtectDocumentWithPin")
            .WithSummary("Secured to Protected (ProtectDocument security command; Idempotency-Key; If-Match with the registration revision; step-up).");

        pin.MapPost("/change", static (Guid formRecordId, Guid fileAttachmentId, SetDocumentPinRequest request, HttpContext http, DocumentPinHandlers handlers, CancellationToken cancellationToken) =>
                Command(http, (context, expected, key) => handlers.ChangeAsync(context, formRecordId, fileAttachmentId, request, expected, key, cancellationToken)))
            .WithName("ChangeDocumentPin")
            .WithSummary("Changes the PIN of a Protected document (ChangeDocumentPin security command; Idempotency-Key; If-Match; step-up).");

        pin.MapPost("/remove", static (Guid formRecordId, Guid fileAttachmentId, RemoveDocumentPinRequest request, HttpContext http, DocumentPinHandlers handlers, CancellationToken cancellationToken) =>
                Command(http, (context, expected, key) => handlers.RemoveAsync(context, formRecordId, fileAttachmentId, request, expected, key, cancellationToken)))
            .WithName("RemoveDocumentPin")
            .WithSummary("Protected to Secured (UnprotectDocument security command; Idempotency-Key; If-Match; step-up).");

        pin.MapPost("/readmit", static (Guid formRecordId, Guid fileAttachmentId, ReadmitDocumentPinUserRequest request, HttpContext http, DocumentPinHandlers handlers, CancellationToken cancellationToken) =>
                Command(http, (context, expected, key) => handlers.ReadmitAsync(context, formRecordId, fileAttachmentId, request, expected, key, cancellationToken)))
            .WithName("ReadmitDocumentPinUser")
            .WithSummary("Readmits a user blocked from a Protected document (ReadmitDocumentPinUser security command; Idempotency-Key; If-Match; step-up).");

        return endpoints;
    }

    private static async Task<Ok<DocumentPinStateResponse>> Command(HttpContext http, Func<EnterpriseForms.Application.Common.RequestContext, long, string, Task<DocumentPinStateResponse>> run)
    {
        http.Response.Headers.CacheControl = "no-store";
        var response = await run(BusinessAuthentication.RequireContext(http), OrganizationDocumentSecurityEndpoints.RequireIfMatch(http), FormDefinitionEndpoints.RequireIdempotencyKey(http)).ConfigureAwait(false);
        http.Response.Headers.ETag = Etag(response.RegistrationRevision);
        return TypedResults.Ok(response);
    }

    private static string Etag(long revision) => "\"" + revision.ToString(CultureInfo.InvariantCulture) + "\"";
}
