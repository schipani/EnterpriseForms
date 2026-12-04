using EnterpriseForms.Application.Common.Authority;

namespace EnterpriseForms.Application.Common;

/// <summary>
/// The authenticated request context: verified (issuer, subject), the asserted organization and the raw user assertion
/// to forward. The business API treats <see cref="OrganizationId"/> as an assertion; the authority binds the principal
/// to the organization independently on every call. <see cref="LocalUserId"/> is the authority user id carried in the
/// assertion (<c>authority_user_id</c> claim) used only to label local projections.
/// </summary>
public sealed record RequestContext(Guid OrganizationId, Guid LocalUserId, string IssuerUri, string SubjectIdentifier, string DisplayName, string RawAssertion, Guid CorrelationId)
{
    public DelegatedUserContext ToDelegatedUser() => new(IssuerUri, SubjectIdentifier, OrganizationId, RawAssertion, SessionDigestBase64) { GovernanceExportAuthorizationId = GovernanceExportAuthorizationId };

    /// <summary>
    /// Phase C17: set only by governance export generation, publication and download re-verification (FullTenantAuthorized,
    /// MigrationPackage): the Authority export authorization the content reads serve. The Authority decides whether it confers a complete
    /// read of a record of that export's resolved set; it is never derived from a request body.
    /// </summary>
    public Guid? GovernanceExportAuthorizationId { get; init; }

    /// <summary>
    /// IX-3: SHA-256 (base64) of the browser session secret when the request is authenticated by the session cookie; null for bearer
    /// callers. The Authority binds indexed-search result snapshots to that session (design §18.4); without one there is none.
    /// </summary>
    public string? SessionDigestBase64 { get; init; }
}

/// <summary>Application-level failure mapped to RFC 9457 Problem Details by the host.</summary>
public class BusinessException(string errorCode, int httpStatusCode, string? detail = null) : Exception(detail ?? errorCode)
{
    public string ErrorCode { get; } = errorCode;

    public int HttpStatusCode { get; } = httpStatusCode;

    /// <summary>
    /// Record fields the failure is about, as the record form addresses them: a field key, or <c>groupKey[n].fieldKey</c>
    /// for entry n (1-based) of a repeating section (C-31). Returned to the client as the <c>field_keys</c> problem extension.
    /// </summary>
    public IReadOnlyList<string> FieldKeys { get; init; } = [];

    /// <summary>
    /// C14 (OD-C14-12 B): the stable sub-code of this failure with its typed safe parameters, returned to the client as the
    /// <c>reason</c> and <c>reason_parameters</c> problem extensions; the client renders it from its catalogs. Null when the
    /// failure has no sub-code yet. Wrapping a business failure in another must carry this along.
    /// </summary>
    public ErrorReason? Reason { get; init; }
}
