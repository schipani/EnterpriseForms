using AuthorizationAuthority.Api.Composition;
using AuthorizationAuthority.Application.Features.FieldSearch;
using AuthorizationAuthority.Contracts.V1;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AuthorizationAuthority.Api.Features.FieldSearch;

/// <summary>Phase C7 M2 (AC-6): field search capabilities and configuration. Approvals, withdrawals and query grants are security commands.</summary>
public static class FieldSearchEndpoints
{
    public static IEndpointRouteBuilder MapFieldSearchEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(InternalApi.Prefix).WithTags("FieldSearch").RequireAuthorization(InternalAuthentication.WorkloadPolicy);

        group.MapPost("/field-search/capabilities", static async Task<Ok<FieldSearchCapabilitiesResponse>> (FieldSearchCapabilitiesRequest request, HttpContext context, FieldSearchCapabilityService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                var actor = InternalAuthentication.RequireActor(context, validator);
                return TypedResults.Ok(await service.GetAsync(actor, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetFieldSearchCapabilities")
            .WithSummary("Searchable fields of a form for the delegated user (query_fields + active AC-6 approvals; labels and options from the approval snapshot) and, for designers and security administrators only, the search configuration of the latest registered published version. Identical empty answer for no access and unknown forms.");

        group.MapPost("/field-search/searchable-forms", static async Task<Ok<SearchableFormsResponse>> (SearchableFormsRequest request, HttpContext context, FieldSearchCapabilityService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                var actor = InternalAuthentication.RequireActor(context, validator);
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.SearchableFormsAsync(actor, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetSearchableForms")
            .WithSummary("Phase C16 (C16-AIR-06): the live forms of the organization with an Active field-search approval on which the delegated user holds query_fields, while plaintext search is permitted, at one authorization revision (503 AUTHORITY_NOT_READY if it moved). Search across forms takes its candidate forms only from this list. Ids only.");

        group.MapPost("/field-search/administration", static async Task<Ok<FieldSearchAdministrationResponse>> (FieldSearchAdministrationRequest request, HttpContext context, FieldSearchCapabilityService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                var actor = InternalAuthentication.RequireActor(context, validator);
                return TypedResults.Ok(await service.AdministerAsync(actor, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetFieldSearchAdministration")
            .WithSummary("Phase C7 M3: forms of the caller's organization with an Authority-registered published version (title, version, field and approval counts) for search-approval administration. administer_security only; no Designer or record access needed or granted.");

        group.MapPost("/record-exporters", static async Task<Ok<RecordExportersResponse>> (RecordExportersRequest request, HttpContext context, FieldSearchCapabilityService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                var actor = InternalAuthentication.RequireActor(context, validator);
                return TypedResults.Ok(await service.GetRecordExportersAsync(actor, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetRecordExporters")
            .WithSummary("Phase C12 (review finding 15): the users holding the form's record_exporter relation (desired state; users only). administer_security only (403); one 404 for an absent, foreign or inactive form. Read-only: no security command, no revision change.");

        group.MapPost("/security-administrators", static async Task<Ok<SecurityAdministratorRoster>> (SecurityAdministratorRosterRequest request, HttpContext context, SecurityAdministratorRosterService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                var actor = InternalAuthentication.RequireActor(context, validator);
                return TypedResults.Ok(await service.GetAsync(actor, request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetSecurityAdministrators")
            .WithSummary("The organization's Security Administrators (system_administrator) with their verified identities and appointing command; candidates (enabled identities) only for Security Administrators. Organization owners see the roster read-only; anyone else gets 404. Appointment and removal are GrantSystemRole / RevokeSystemRole security commands.");

        return endpoints;
    }
}
