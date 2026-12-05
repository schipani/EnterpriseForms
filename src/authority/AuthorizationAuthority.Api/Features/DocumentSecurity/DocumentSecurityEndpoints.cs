using AuthorizationAuthority.Api.Composition;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.DocumentSecurity;
using AuthorizationAuthority.Contracts.V1;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AuthorizationAuthority.Api.Features.DocumentSecurity;

/// <summary>
/// BL-DOCSEC-01 DS-1: document-security intents, the content-release decision and the policy and field-settings reads (business workload
/// credential plus the delegated user assertion), and the operator-plane Phase 2 activation and intent backstop (operator credential).
/// The policy itself changes only through the <c>UpdateDocumentSecurityPolicy</c> security command. No route signs anything, returns a
/// token digest or returns protected content; every response is <c>Cache-Control: no-store</c>.
/// </summary>
public static class DocumentSecurityEndpoints
{
    public static IEndpointRouteBuilder MapDocumentSecurityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(InternalApi.Prefix).WithTags("DocumentSecurity").RequireAuthorization(InternalAuthentication.WorkloadPolicy);

        group.MapPost("/document-intents", static async Task<Ok<DocumentAttachmentIntentResult>> (RegisterDocumentIntentRequest request, HttpContext context, ContentService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.RegisterDocumentIntentAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("RegisterDocumentIntent")
            .WithSummary("BL-DOCSEC-01 DS-1: registers an intent for a new document, replacement, C16 restore or import; the Authority allocates the attachment id and returns the 256-bit content token once (interactive intents). Edit or share-Replace authorization, record challenge, no pending publication, effective settings from the Authority's own registered field entry. Protected and Sealed are unavailable.");

        group.MapPost("/document-intents/{documentAttachmentIntentId:guid}/bind", static async Task<Ok<DocumentAttachmentIntentState>> (Guid documentAttachmentIntentId, BindDocumentIntentContentRequest request, HttpContext context, ContentService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                RequireSameIntent(documentAttachmentIntentId, request.DocumentAttachmentIntentId);
                return TypedResults.Ok(await service.BindDocumentIntentContentAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("BindDocumentIntentContent")
            .WithSummary("BL-DOCSEC-01 DS-1: binds the SHA-256 of the uploaded bytes to the caller's Open intent with its token (once; the same digest again is idempotent).");

        group.MapPost("/document-intents/{documentAttachmentIntentId:guid}/abandon", static async Task<Ok<DocumentAttachmentIntentState>> (Guid documentAttachmentIntentId, AbandonDocumentIntentRequest request, HttpContext context, ContentService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                RequireSameIntent(documentAttachmentIntentId, request.DocumentAttachmentIntentId);
                return TypedResults.Ok(await service.AbandonDocumentIntentAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("AbandonDocumentIntent")
            .WithSummary("BL-DOCSEC-01 DS-1: abandons the caller's Open intent (idempotent).");

        group.MapPost("/document-security/release-decisions", static async Task<Ok<DocumentContentReleaseDecision>> (AuthorizeDocumentContentReleaseRequest request, HttpContext context, ContentService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.AuthorizeDocumentContentReleaseAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("AuthorizeDocumentContentRelease")
            .WithSummary("BL-DOCSEC-01 DS-1 (§5.5): the one content-release decision before any document content leaves the server. Order: tenant and binding; the caller's live session (X-Delegated-Session-Digest) for InteractiveDownload, StreamRecheck, ExportCreation and ExportDownload (401 DOCUMENT_RELEASE_SESSION_REQUIRED); the shared verified-read gate (permission with concealment 404, purge 410, record challenge, quarantine, delivered checkpoint receipt); the document permission; retention disposal of the version (410 DOCUMENT_VERSION_DISPOSED_BY_RETENTION); the export authorization; the level. Secured is released; Protected is refused with DOCUMENT_PIN_REQUIRED (withheld for export purposes); Sealed is refused; a post-cut-over attachment without a registration is refused with DOCUMENT_SECURITY_REGISTRATION_MISSING.");

        group.MapGet("/document-security/{organizationId:guid}/policy", static async Task<Ok<DocumentSecurityPolicyView>> (Guid organizationId, HttpContext context, ContentService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.GetDocumentSecurityPolicyAsync(InternalAuthentication.RequireActor(context, validator), organizationId, cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetDocumentSecurityPolicy")
            .WithSummary("BL-DOCSEC-01 DS-1: the organization's document security policy, revision, enforcement phase and available levels (Organization Owner).");

        group.MapPost("/document-security/{organizationId:guid}/policy/impact-preview", static async Task<Ok<DocumentSecurityPolicyImpactPreview>> (Guid organizationId, DocumentSecurityPolicyImpactRequest request, HttpContext context, ContentService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.PreviewDocumentSecurityPolicyImpactAsync(InternalAuthentication.RequireActor(context, validator), organizationId, request, cancellationToken).ConfigureAwait(false));
            })
            .WithName("PreviewDocumentSecurityPolicyImpact")
            .WithSummary("BL-DOCSEC-01 DS-1: counts only (fields whose effective settings change, fields accepting no new documents, documents below the proposed minimum); an invalid proposal is reported by code. Read-only (Organization Owner).");

        group.MapGet("/document-security/{organizationId:guid}/forms/{formDefinitionId:guid}/fields/{fieldDefinitionId:guid}", static async Task<Ok<FieldDocumentSecuritySettingsView>> (Guid organizationId, Guid formDefinitionId, Guid fieldDefinitionId, HttpContext context, ContentService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.GetFieldDocumentSecuritySettingsAsync(InternalAuthentication.RequireActor(context, validator), organizationId, formDefinitionId, fieldDefinitionId, cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetFieldDocumentSecuritySettings")
            .WithSummary("BL-DOCSEC-01 DS-1: the field's governing registered entry (the latest registered publication containing it) and its effective settings under the current policy and availability.");

        var operatorGroup = endpoints.MapGroup(InternalApi.Prefix + "/operator").WithTags("Operator").RequireAuthorization(InternalAuthentication.OperatorPolicy);

        operatorGroup.MapPost("/organizations/{organizationId:guid}/document-security/activate-enforcement", static async Task<Ok<DocumentSecurityEnforcementActivation>> (Guid organizationId, ActivateDocumentSecurityEnforcementRequest request, HttpContext context, DocumentSecurityEnforcementService service, CancellationToken cancellationToken) =>
            {
                var operatorName = context.User.FindFirst("workload_name")?.Value ?? "operator";
                return TypedResults.Ok(await service.ActivateAsync(organizationId, request, operatorName, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("ActivateDocumentSecurityEnforcement")
            .WithSummary("BL-DOCSEC-01 DS-1 (§4.3): activates Phase 2 for one organization under its lock: records the cut-over content-integrity revision and the once-only legacy set (journalled with its digest and list). Idempotent; no deactivation.");

        operatorGroup.MapPost("/document-security/intent-backstop", static async Task<Ok<DocumentIntentBackstopResult>> (int? limit, HttpContext context, ContentService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.AbandonExpiredDocumentIntentsAsync(limit ?? 500, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("RunDocumentIntentBackstop")
            .WithSummary("BL-DOCSEC-01 DS-1: abandons intents still Open 48 hours after their session lifetime (journalled per organization).");

        return endpoints;
    }

    private static void RequireSameIntent(Guid routeIntentId, Guid bodyIntentId)
    {
        if (routeIntentId != bodyIntentId)
        {
            throw AuthorityException.Invalid("the intent id of the route and the body differ");
        }
    }
}
