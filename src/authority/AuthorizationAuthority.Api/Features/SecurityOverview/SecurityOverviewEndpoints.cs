using AuthorizationAuthority.Api.Composition;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Application.Features.SecurityOverview;
using AuthorizationAuthority.Contracts.V1;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AuthorizationAuthority.Api.Features.SecurityOverview;

/// <summary>
/// C8 M4-4 (AC-8.4, AC-8.5; PHASE_C8_M4_AC8_SECURITY_CONTRACT.md §5.4, §5.5): the Security Home reads. Business workload plus
/// delegated user; the Authority binds the user to the organization and authorizes with the Effective-edge rule in one read-only
/// snapshot. Anyone not authorized for the section — unbound, disabled, another organization — gets the same 404. Responses are
/// no-store. Coverage is a separate user-plane route; the verifier route <c>/verifier/protection-coverage</c> is unchanged.
/// </summary>
public static class SecurityOverviewEndpoints
{
    public const string OverviewRoute = InternalApi.Prefix + "/organizations/security-overview";

    public const string CoverageRoute = InternalApi.Prefix + "/field-protection/coverage";

    public const string IntegrityIncidentsRoute = InternalApi.Prefix + "/integrity-incidents";

    public static IEndpointRouteBuilder MapSecurityOverviewEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(OverviewRoute, static async Task<Ok<SecurityOverviewResponse>> (string? section, SecurityOverviewRequest request, HttpContext context, SecurityOverviewService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                var actor = InternalAuthentication.RequireActor(context, validator);
                var response = await service.ReadAsync(actor, section, request, cancellationToken).ConfigureAwait(false);
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(response);
            })
            .WithTags("SecurityOverview")
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization(InternalAuthentication.WorkloadPolicy)
            .WithName("ReadSecurityOverview")
            .WithSummary("AC-8.4: one section (gate, commands, archive or trust) of the organization's security overview for the delegated user. Authorized by the Effective-edge rule (enabled binding, current organization role edge, Effective granting command) in one REPEATABLE READ READ ONLY snapshot, without SpiceDB, so it answers while the gate is closed: gate, commands and trust (Phase C16: signing provider, key versions, quarantined-record and integrity-failure counts) need system_administrator; archive needs system_administrator or security_auditor. Counts, codes, kinds, revisions and times only; no payload, target or free text. Otherwise 404.");

        endpoints.MapPost(CoverageRoute, static async Task<Ok<SecurityCoverageResponse>> (SecurityCoverageRequest request, HttpContext context, SecurityCoverageService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                var actor = InternalAuthentication.RequireActor(context, validator);
                var response = await service.ReadAsync(actor, request, cancellationToken).ConfigureAwait(false);
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(response);
            })
            .WithTags("SecurityOverview")
            .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization(InternalAuthentication.WorkloadPolicy)
            .WithName("ReadProtectionCoverage")
            .WithSummary("AC-8.5 (DR-C7-5): every current field protection decision of the organization with its latest Authority attestation, as counts and identifiers, for a delegated Security Administrator (Effective-edge rule, system_administrator only; otherwise 404). Computed from Authority protection resources and attestations in one read-only snapshot: no record ids, no record enumeration, no SpiceDB call, no verifier route. Missing when a decision has no attestation; StaleOrganizationWide when the organization's content-integrity revision advanced after the attestation (an organization-wide comparison, not a per-form verification).");

        // Phase C16 (SD-1): journal-sourced integrity incidents and journaled incident dispositions (business workload + delegated user).
        endpoints.MapPost(IntegrityIncidentsRoute + "/query", static async Task<Ok<IntegrityIncidentPage>> (IntegrityIncidentQueryRequest request, HttpContext context, IntegrityIncidentService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                var actor = InternalAuthentication.RequireActor(context, validator);
                var response = await service.QueryAsync(actor, request, cancellationToken).ConfigureAwait(false);
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(response);
            })
            .WithTags("SecurityOverview")
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization(InternalAuthentication.WorkloadPolicy)
            .WithName("QueryIntegrityIncidents")
            .WithSummary("Phase C16 (SD-1): one page of the organization's IntegrityVerificationFailed content-journal entries, newest first (record id, accepted revision, failure code, observer, journal stream/revision, entry digest, archive state). Read-only; view_security_incidents (Security Administrators and Security Auditors), otherwise 403. No record content.");

        endpoints.MapPost(IntegrityIncidentsRoute + "/dispositions", static async Task<Ok<IncidentDispositionRecorded>> (RecordIncidentDispositionRequest request, HttpContext context, IntegrityIncidentService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                var actor = InternalAuthentication.RequireActor(context, validator);
                var response = await service.RecordDispositionAsync(actor, request, cancellationToken).ConfigureAwait(false);
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(response);
            })
            .WithTags("SecurityOverview")
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization(InternalAuthentication.WorkloadPolicy)
            .WithName("RecordIncidentDisposition")
            .WithSummary("Phase C16 (SD-1): journals one investigation disposition of a security incident (status, investigator, SHA-256 of the resolution text, incident revision, actor) in the organization's audit stream (hash-chained, archived). administer_security, otherwise 403. Changes no authorization or content state; never lifts a quarantine.");

        endpoints.MapPost(IntegrityIncidentsRoute + "/dispositions/query", static async Task<Ok<IncidentDispositionHistory>> (IncidentDispositionQueryRequest request, HttpContext context, IntegrityIncidentService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                var actor = InternalAuthentication.RequireActor(context, validator);
                var response = await service.DispositionsAsync(actor, request, cancellationToken).ConfigureAwait(false);
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(response);
            })
            .WithTags("SecurityOverview")
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)
            .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization(InternalAuthentication.WorkloadPolicy)
            .WithName("QueryIncidentDispositions")
            .WithSummary("Phase C16 (SD-1): the journaled dispositions of one security incident, newest first (at most 100). Read-only; view_security_incidents, otherwise 403.");

        return endpoints;
    }

    public static IServiceCollection AddSecurityOverview(this IServiceCollection services)
    {
        services.AddSingleton<SecurityOverviewService>();
        services.AddSingleton<IntegrityIncidentService>(); // Phase C16 (SD-1)
        services.AddSingleton<SecurityCoverageService>();
        return services;
    }
}
