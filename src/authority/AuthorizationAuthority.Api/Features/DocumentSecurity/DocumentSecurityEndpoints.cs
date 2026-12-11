using AuthorizationAuthority.Api.Composition;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.DocumentSecurity;
using AuthorizationAuthority.Contracts.V1;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AuthorizationAuthority.Api.Features.DocumentSecurity;

/// <summary>
/// BL-DOCSEC-01 DS-1 and DS-2a: document-security intents, PIN verification and state, the content-release decision and the policy and field-settings reads (business workload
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

        group.MapPost("/document-security/pin-verifications", static async Task<Ok<DocumentUnlockResult>> (VerifyDocumentPinRequest request, HttpContext context, ContentService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.VerifyDocumentPinAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("VerifyDocumentPin")
            .WithSummary("BL-DOCSEC-01 DS-2a (§5.4): verifies a Protected document's PIN and issues a short unlock (5, 15 or 30 minutes; default 15) bound to the user, the live session, the authorization revision, the credential and registration revisions, the record challenge policy version and the record gate (the challenges of the record's ancestor chain and the record security policies). Order: Download or Replace permission on the document (otherwise 404 before any PIN evaluation), the record challenge, the atomic attempt reservation (503 DOCUMENT_PIN_SERVICE_BUSY releases it), the verification. A wrong PIN is 403 DOCUMENT_PIN_FAILED; the remaining attempts are never disclosed. A PIN that can no longer be verified is 409 DOCUMENT_PIN_RESET_REQUIRED. The PIN is never logged, journalled or echoed.");

        group.MapGet("/document-security/{organizationId:guid}/records/{formRecordId:guid}/documents/{fileAttachmentId:guid}/pin-state", static async Task<Ok<DocumentPinState>> (Guid organizationId, Guid formRecordId, Guid fileAttachmentId, HttpContext context, ContentService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(await service.GetDocumentPinStateAsync(InternalAuthentication.RequireActor(context, validator), organizationId, formRecordId, fileAttachmentId, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("GetDocumentPinState")
            .WithSummary("BL-DOCSEC-01 DS-2a: a document's level, PIN state, revisions and the caller's own unlock expiry and block (Download or Replace on the document; otherwise 404). No attempt counts are disclosed.");

        var operatorGroup = endpoints.MapGroup(InternalApi.Prefix + "/operator").WithTags("Operator").RequireAuthorization(InternalAuthentication.OperatorPolicy);

        operatorGroup.MapPost("/organizations/{organizationId:guid}/document-security/activate-enforcement", static async Task<Ok<DocumentSecurityEnforcementActivation>> (Guid organizationId, ActivateDocumentSecurityEnforcementRequest request, HttpContext context, DocumentSecurityEnforcementService service, CancellationToken cancellationToken) =>
            {
                var operatorName = context.User.FindFirst("workload_name")?.Value ?? "operator";
                return TypedResults.Ok(await service.ActivateAsync(organizationId, request, operatorName, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("ActivateDocumentSecurityEnforcement")
            .WithSummary("BL-DOCSEC-01 DS-1 (§4.3): activates Phase 2 for one organization under its lock: records the cut-over content-integrity revision and the once-only legacy set (journalled with its digest and list). Idempotent; no deactivation.");

        operatorGroup.MapPost("/organizations/{organizationId:guid}/document-security/pin-key", static async Task<Ok<DocumentPinKeyProvisioningResult>> (Guid organizationId, ProvisionDocumentPinKeyRequest request, HttpContext context, DocumentPinOperatorService service, CancellationToken cancellationToken) =>
            {
                var operatorName = context.User.FindFirst("workload_name")?.Value ?? "operator";
                return TypedResults.Ok(await service.ProvisionKeyAsync(organizationId, request, operatorName, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("ProvisionDocumentPinKey")
            .WithSummary("BL-DOCSEC-01 DS-2a (§5.9.1): the idempotent K_pin ceremony for one organization: provisions the document-pin-verifier-v1 key through the configured signing provider when absent, inspects and probes it, and records it as proven (journalled). Protected becomes available to the organization only once its K_pin is proven.");

        operatorGroup.MapPost("/organizations/{organizationId:guid}/document-security/revoke-unlocks", static async Task<Ok<RevokeDocumentUnlocksResult>> (Guid organizationId, RevokeDocumentUnlocksRequest request, HttpContext context, DocumentPinOperatorService service, CancellationToken cancellationToken) =>
            {
                var operatorName = context.User.FindFirst("workload_name")?.Value ?? "operator";
                return TypedResults.Ok(await service.RevokeAllUnlocksAsync(organizationId, request, operatorName, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("RevokeDocumentUnlocks")
            .WithSummary("BL-DOCSEC-01 DS-2a (§5.10): the recovery runbook step that revokes every live document unlock of one organization (journalled with the count).");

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
