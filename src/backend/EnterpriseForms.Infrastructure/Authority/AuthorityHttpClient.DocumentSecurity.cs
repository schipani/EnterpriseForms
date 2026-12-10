using EnterpriseForms.Application.Common.Authority;

namespace EnterpriseForms.Infrastructure.Authority;

/// <summary>
/// BL-DOCSEC-01 DS-1: the document-security routes of the private Authority contract (intents, the content-release decision and the
/// policy reads). Every call carries the delegated user assertion; the Authority decides everything. The intent token travels only in
/// request and response bodies over the authenticated internal channel; nothing here logs it.
/// </summary>
public sealed partial class AuthorityHttpClient
{
    public Task<DocumentAttachmentIntentResult> RegisterDocumentIntentAsync(DelegatedUserContext user, RegisterDocumentIntentRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(request);
        return SendAsync<DocumentAttachmentIntentResult>(HttpMethod.Post, "internal/v1/document-intents", user, request, null, cancellationToken);
    }

    public Task<DocumentAttachmentIntentState> BindDocumentIntentContentAsync(DelegatedUserContext user, BindDocumentIntentContentRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(request);
        return SendAsync<DocumentAttachmentIntentState>(HttpMethod.Post, $"internal/v1/document-intents/{request.DocumentAttachmentIntentId:D}/bind", user, request, null, cancellationToken);
    }

    public Task<DocumentAttachmentIntentState> AbandonDocumentIntentAsync(DelegatedUserContext user, AbandonDocumentIntentRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(request);
        return SendAsync<DocumentAttachmentIntentState>(HttpMethod.Post, $"internal/v1/document-intents/{request.DocumentAttachmentIntentId:D}/abandon", user, request, null, cancellationToken);
    }

    public Task<DocumentContentReleaseDecision> AuthorizeDocumentContentReleaseAsync(DelegatedUserContext user, AuthorizeDocumentContentReleaseRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(request);
        return SendAsync<DocumentContentReleaseDecision>(HttpMethod.Post, "internal/v1/document-security/release-decisions", user, request, null, cancellationToken);
    }

    public Task<DocumentSecurityPolicyView> GetDocumentSecurityPolicyAsync(DelegatedUserContext user, Guid organizationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<DocumentSecurityPolicyView>(HttpMethod.Get, $"internal/v1/document-security/{organizationId:D}/policy", user, null, null, cancellationToken);
    }

    public Task<DocumentSecurityPolicyImpactPreview> PreviewDocumentSecurityPolicyImpactAsync(DelegatedUserContext user, Guid organizationId, DocumentSecurityPolicyImpactRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(request);
        return SendAsync<DocumentSecurityPolicyImpactPreview>(HttpMethod.Post, $"internal/v1/document-security/{organizationId:D}/policy/impact-preview", user, request, null, cancellationToken);
    }
    public Task<DocumentUnlockResult> VerifyDocumentPinAsync(DelegatedUserContext user, VerifyDocumentPinRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(request);
        return SendAsync<DocumentUnlockResult>(HttpMethod.Post, "internal/v1/document-security/pin-verifications", user, request, null, cancellationToken);
    }

    public Task<DocumentPinState> GetDocumentPinStateAsync(DelegatedUserContext user, Guid organizationId, Guid formRecordId, Guid fileAttachmentId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return SendAsync<DocumentPinState>(HttpMethod.Get, $"internal/v1/document-security/{organizationId:D}/records/{formRecordId:D}/documents/{fileAttachmentId:D}/pin-state", user, null, null, cancellationToken);
    }
}
