using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using AuthorityCodes = EnterpriseForms.Application.Common.Authority.OrganizationCatalogErrorCodes;
using Codes = EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions.OrganizationCatalogErrorCodes;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues;

/// <summary>
/// Phase C14b: the code-keyed refusals of the catalogue feature (RFC 9457 titles rendered by the client from its C14 catalogues). Details are
/// developer text only; no label, value, hidden field or other organization is ever named.
/// </summary>
public static class CatalogueErrors
{
    public static BusinessException IntegrityUnverified(string headKey) =>
        new(Codes.CatalogIntegrityUnverified, 503, "the catalogue could not be verified; nothing that depends on it is served or changed") { Reason = ErrorReason.Of("CATALOG_TYPE").Code("catalogTypeKey", headKey) };

    public static BusinessException PolicyPending(string headKey) =>
        new(Codes.CatalogPolicyPending, 409, "another change to this catalogue is still being applied; retry shortly") { Reason = ErrorReason.Of("CATALOG_TYPE").Code("catalogTypeKey", headKey) };

    public static BusinessException PolicyChanged() =>
        new(Codes.CatalogPolicyChanged, 409, "a catalogue the change validated against changed; revalidate and retry");

    public static BusinessException EntryUnavailable() =>
        new(Codes.CatalogEntryUnavailable, 422, "a catalogue entry is unknown or not available to the caller");

    public static BusinessException TypeUnknown() =>
        new("INVALID_REQUEST", 422, "unknown catalogue type") { Reason = ErrorReason.Of("CATALOG_TYPE_UNKNOWN") };

    public static BusinessException Forbidden() => new("FORBIDDEN", 403, "organization owner role required");

    public static BusinessException HeadRevisionStale() => new("PRECONDITION_FAILED", 412, "the catalogue was changed by someone else; reload");

    /// <summary>
    /// Maps an Authority refusal of a catalogue command to the business code. Unknown codes keep the Authority's status class; never a
    /// success. A lost response is the caller's concern (it reads the command state).
    /// </summary>
    public static BusinessException FromAuthority(AuthorityClientException exception, string? headKey = null)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.ErrorCode switch
        {
            AuthorityCodes.CommandPending or AuthorityCodes.PolicyPending => PolicyPending(headKey ?? "UNKNOWN"),
            AuthorityCodes.HeadRevisionStale => HeadRevisionStale(),
            AuthorityCodes.PolicyChanged => PolicyChanged(),
            AuthorityCodes.RecoveryBlocked or AuthorityCodes.HeadMissing or AuthorityCodes.IntegrityUnverified => IntegrityUnverified(headKey ?? "UNKNOWN"),
            AuthorityCodes.PermissionRequired => Forbidden(),
            AuthorityCodes.EntryUnavailable => EntryUnavailable(),
            AuthorityCodes.DefaultDisabled => new(Codes.OrganizationDefaultDisabled, 422, "an organization default would be disabled without a replacement"),
            AuthorityCodes.FallbackLanguageRequired => new(Codes.FallbackLanguageRequired, 422, "English is the translation fallback and stays enabled"),
            AuthorityCodes.DependencyCycle => new(Codes.DependencyCycle, 422, "the dependencies would form a cycle"),
            AuthorityCodes.NoChange => new(Codes.CatalogNoChange, 422, "the change does not change anything"),
            _ when exception.HttpStatusCode == 403 => Forbidden(),
            _ when exception.HttpStatusCode is 409 => PolicyPending(headKey ?? "UNKNOWN"),
            _ when exception.HttpStatusCode is >= 400 and < 500 => new BusinessException("INVALID_REQUEST", 422, "the Authority refused the catalogue change") { Reason = ErrorReason.Of("CATALOG_COMMAND_REFUSED") },
            _ => IntegrityUnverified(headKey ?? "UNKNOWN"),
        };
    }
}
