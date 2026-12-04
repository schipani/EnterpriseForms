using EnterpriseForms.Api.Composition;
using EnterpriseForms.Application.Features.SecurityOperations.Incidents;
using EnterpriseForms.Application.Features.SecurityOperations.Operations;
using EnterpriseForms.Contracts.Features;
using Microsoft.AspNetCore.Http.HttpResults;

namespace EnterpriseForms.Api.Features.SecurityOperations;

/// <summary>
/// PG-056 security incidents: reads need the Authority's view_security_incidents (Security Administrators and Security Auditors,
/// Phase C16 SD-3); changes need administer_security and are journaled by the Authority (SD-1); 403 otherwise. Phase C16 also maps the
/// counts-only security summary (SD-2, view_security_summary) and the PG-059 job-queue view (administer_security).
/// </summary>
public static class SecurityIncidentEndpoints
{
    public const string OwnerName = "SecurityOperations";

    public static IEndpointRouteBuilder MapSecurityIncidentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(ApiVersions.V1Prefix + "/security/incidents").WithTags(OwnerName).WithFeatureOwner(OwnerName).RequireAuthorization(BusinessAuthentication.Policy);

        group.MapGet("/", static async Task<Ok<SecurityIncidentPageResponse>> (string? q, string? type, string? severity, string? status, DateTimeOffset? from, DateTimeOffset? before, int? pageSize, string? continuationToken, HttpContext http, SecurityIncidentHandlers handlers, CancellationToken cancellationToken, bool assignedToMe = false) =>
                TypedResults.Ok(await handlers.ListAsync(BusinessAuthentication.RequireContext(http), SecurityIncidentHandlers.Normalize(q, type, severity, status, from, before, pageSize, assignedToMe), continuationToken, cancellationToken).ConfigureAwait(false)))
            .WithName("ListSecurityIncidents")
            .WithSummary("A page of the organization's security incidents, most recently detected first. q is an incident reference (INC-…), a record reference (REC-…, discoverable records only) or a full identifier.");

        group.MapGet("/summary", static async Task<Ok<SecurityIncidentSummaryResponse>> (int? periodDays, string? timeZone, HttpContext http, SecurityIncidentHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.SummaryAsync(BusinessAuthentication.RequireContext(http), periodDays, timeZone, cancellationToken).ConfigureAwait(false)))
            .WithName("GetSecurityIncidentSummary")
            .WithSummary("Incident counts by status, severity and detection date. Zero incidents is not evidence that data was verified.");

        group.MapGet("/journal", static async Task<Ok<JournalIntegrityIncidentPageResponse>> (long? before, int? pageSize, HttpContext http, SecurityIncidentHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.JournalIncidentsAsync(BusinessAuthentication.RequireContext(http), before, pageSize, cancellationToken).ConfigureAwait(false)))
            .WithName("ListJournalIntegrityIncidents")
            .WithSummary("Phase C16 (SD-1): the Authorization Authority's journaled integrity failures (hash-chained, archived), newest first, linked to the triage incident of the same request when one exists. Includes detections made without a business request (census, index builds). Record identifiers only for discoverable records. Security Administrators and Security Auditors.");

        group.MapGet("/{securityIncidentId:guid}", static async Task<Ok<SecurityIncidentDetailResponse>> (Guid securityIncidentId, HttpContext http, SecurityIncidentHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.GetAsync(BusinessAuthentication.RequireContext(http), securityIncidentId, cancellationToken).ConfigureAwait(false)))
            .WithName("GetSecurityIncident")
            .WithSummary("Incident metadata, detection history, notes and audit trail (audited: SECURITY_INCIDENT_VIEWED). No record content.");

        group.MapPatch("/{securityIncidentId:guid}", static async Task<Ok<SecurityIncidentDetailResponse>> (Guid securityIncidentId, UpdateSecurityIncidentRequest request, HttpContext http, SecurityIncidentHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.UpdateAsync(BusinessAuthentication.RequireContext(http), securityIncidentId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("UpdateSecurityIncident")
            .WithSummary("Change status or investigator (audited, Security Administrators). The Authority journals the disposition first (status, investigator, SHA-256 of the resolution text); 503 AUTHORITY_UNAVAILABLE and no change when it cannot. 409 INCIDENT_MODIFIED_CONCURRENTLY when expectedIncidentRevision is stale. Closing never restores record visibility.");

        group.MapPost("/{securityIncidentId:guid}/notes", static async Task<Ok<SecurityIncidentDetailResponse>> (Guid securityIncidentId, AddSecurityIncidentNoteRequest request, HttpContext http, SecurityIncidentHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.AddNoteAsync(BusinessAuthentication.RequireContext(http), securityIncidentId, request, cancellationToken).ConfigureAwait(false)))
            .WithName("AddSecurityIncidentNote")
            .WithSummary("Append an investigation note (audited without its text).");

        var security = endpoints.MapGroup(ApiVersions.V1Prefix + "/security").WithTags(OwnerName).WithFeatureOwner(OwnerName).RequireAuthorization(BusinessAuthentication.Policy);

        security.MapGet("/summary", static async Task<Ok<SecuritySummaryResponse>> (HttpContext http, SecurityIncidentHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.OrganizationSummaryAsync(BusinessAuthentication.RequireContext(http), cancellationToken).ConfigureAwait(false)))
            .WithName("GetSecuritySummary")
            .WithSummary("Phase C16 (SD-2): security incident counts for Organization Owners and Security Administrators (Authority view_security_summary). Counts only: no incident list, record identifier or investigator. Zero incidents is not evidence that data was verified.");

        security.MapGet("/operations/{queue}", static async Task<Ok<JobQueueResponse>> (string queue, HttpContext http, SecurityJobQueueHandlers handlers, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handlers.ReadAsync(BusinessAuthentication.RequireContext(http), SecurityJobQueueHandlers.Normalize(queue), cancellationToken).ConfigureAwait(false)))
            .WithName("ReadJobQueue")
            .WithSummary("Phase C16 (PG-059): one durable job queue of the organization (documents, exports or imports): per-state job counts, the age of the oldest job and, where kept, retried jobs. Read-only, Security Administrators only (403 SECURITY_ADMINISTRATION_FORBIDDEN otherwise); 404 for an unknown queue. No payload, file name, record id or error text.");

        return endpoints;
    }
}
