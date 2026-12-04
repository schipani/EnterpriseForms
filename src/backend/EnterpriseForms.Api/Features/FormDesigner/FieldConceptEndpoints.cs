using EnterpriseForms.Api.Composition;
using EnterpriseForms.Application.Features.FormDesigner.FieldConcepts;
using EnterpriseForms.Contracts.Features;
using Microsoft.AspNetCore.Http.HttpResults;

namespace EnterpriseForms.Api.Features.FormDesigner;

/// <summary>Phase C16 (CLAUDE.md §2.2): organization field concepts and the designer mapping of a field to a concept (owner FormDesigner).</summary>
public static class FieldConceptEndpoints
{
    public static IEndpointRouteBuilder MapFieldConceptEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var concepts = endpoints.MapGroup(ApiVersions.V1Prefix + "/field-concepts").WithTags(FormDesignerEndpoints.OwnerName).WithFeatureOwner(FormDesignerEndpoints.OwnerName).RequireAuthorization(BusinessAuthentication.Policy);

        concepts.MapGet("/", static async Task<Ok<FieldConceptCatalogueResponse>> (Guid? formDefinitionId, HttpContext http, FieldConceptHandlers handlers, CancellationToken cancellationToken) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await handlers.GetCatalogueAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetFieldConcepts")
            .WithSummary("The organization's field concepts (organization designers; 403 otherwise). With formDefinitionId: also the concept of each field of that form, for designers of the form (404 otherwise). Concepts are search metadata only: they confer no search or read permission.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        concepts.MapPost("/", static async Task<Created<FieldConceptResponse>> (CreateFieldConceptRequest request, HttpContext http, FieldConceptHandlers handlers, CancellationToken cancellationToken) =>
            {
                var response = await handlers.CreateAsync(BusinessAuthentication.RequireContext(http), request, cancellationToken).ConfigureAwait(false);
                return TypedResults.Created($"{ApiVersions.V1Prefix}/field-concepts/{response.FieldConceptId:D}", response);
            })
            .WithName("CreateFieldConcept")
            .WithSummary("Creates an organization field concept: permanent snake_case key, display name, optional description and a storage type (String, Integer, Decimal, Date, DateTime or Boolean). Organization designers only; audited (FIELD_CONCEPT_CHANGED).")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        concepts.MapPatch("/{fieldConceptId:guid}", static async Task<Ok<FieldConceptResponse>> (Guid fieldConceptId, UpdateFieldConceptRequest request, HttpContext http, FieldConceptHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.UpdateAsync(BusinessAuthentication.RequireContext(http), fieldConceptId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("UpdateFieldConcept")
            .WithSummary("Renames, describes, retires or reactivates a concept (expected revision required; key and data type are permanent). A retired concept keeps its mappings and is not offered for search. Organization designers only; audited.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        var fields = endpoints.MapGroup(ApiVersions.V1Prefix + "/form-definitions/{formDefinitionId:guid}/fields/{fieldDefinitionId:guid}").WithTags(FormDesignerEndpoints.OwnerName).WithFeatureOwner(FormDesignerEndpoints.OwnerName).RequireAuthorization(BusinessAuthentication.Policy);
        fields.MapPut("/concept", static async Task<Ok<FieldConceptMappingResponse>> (Guid formDefinitionId, Guid fieldDefinitionId, SetFieldConceptRequest request, HttpContext http, FieldConceptHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.SetFieldConceptAsync(BusinessAuthentication.RequireContext(http), formDefinitionId, fieldDefinitionId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("SetFieldConcept")
            .WithSummary("Maps a field to an Active concept of the same storage type, or clears the mapping (fieldConceptId null). Designers of the form only (404 otherwise); expected field revision required (409 FIELD_REVISION_CONFLICT). A Confidential/Restricted or encrypted field is refused (422 FIELD_CONCEPT_NOT_COMPATIBLE, FIELD_CONCEPT_FIELD_PROTECTED), as is a type mismatch or a retired concept. Audited (FIELD_CONCEPT_CHANGED).")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        return endpoints;
    }
}
