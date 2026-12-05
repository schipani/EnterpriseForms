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
        new(Codes.CatalogIntegrityUnverified, 503, "the catalogue could not be verified; nothing that depends on it is served or changed");

    public static BusinessException PolicyPending(string headKey) =>
        new(Codes.CatalogPolicyPending, 409, "another change to this catalogue is still being applied; retry shortly");

    public static BusinessException PolicyChanged() =>
        new(Codes.CatalogPolicyChanged, 409, "a catalogue the change validated against changed; revalidate and retry");

    public static BusinessException EntryUnavailable() =>
        new(Codes.CatalogEntryUnavailable, 422, "a catalogue entry is unknown or not available to the caller");

    /// <summary>BL-LANG-01: the language is not permitted for the organization (422; one code for enabling, the default and a stored choice).</summary>
    public static BusinessException LanguageNotPermitted() =>
        new(Codes.LanguageNotPermittedForOrganization, 422, "the language is not permitted for this organization");

    public static BusinessException TypeUnknown() =>
        new("INVALID_REQUEST", 422, "unknown catalogue type") { Reason = ErrorReason.Of("CATALOG_TYPE_UNKNOWN") };

    public static BusinessException Forbidden() => new("FORBIDDEN", 403, "organization owner role required");

    public static BusinessException HeadRevisionStale() => new("PRECONDITION_FAILED", 412, "the catalogue was changed by someone else; reload");

    /// <summary>Review minor: an Authority outage is not an integrity failure (no incident; retryable).</summary>
    public static BusinessException AuthorityUnavailable() =>
        new("AUTHORITY_UNAVAILABLE", 503, "the authorization authority is unavailable; nothing was changed or served; retry shortly");

    /// <summary>PD-1: a transient business store failure while staging a change (nothing took effect; retryable).</summary>
    public static BusinessException StoreUnavailable() =>
        new("STORE_UNAVAILABLE", 503, "business store unavailable");

    /// <summary>
    /// PD-1: an unexpected (deterministic) business store failure of a catalogue command. A server failure with a nonsensitive incident,
    /// never <c>CATALOG_POLICY_PENDING</c>; the existing unhandled-failure code and a fixed detail (no constraint names or values).
    /// </summary>
    public static BusinessException StoreFailure() =>
        new("INTERNAL_ERROR", 500, "the request could not be processed");

    /// <summary>The organization's catalogues are not ready yet (for example a new organization whose rows are still being materialized).</summary>
    public static BusinessException AuthorityNotReady() =>
        new("AUTHORITY_NOT_READY", 503, "the organization's catalogues are being set up; retry shortly");

    /// <summary>
    /// Review B-2: the Authority commit's outcome could not be read back. The change is left as it is (never abandoned locally); the recovery
    /// reconciler resolves it from the Authority's command state. Retryable: an identical retry replays the outcome once it is known.
    /// </summary>
    public static BusinessException CommitOutcomeUnknown() =>
        new("AUTHORITY_UNAVAILABLE", 503, "the outcome of the catalogue change is not known yet; retry the identical request shortly");

    /// <summary>Review M-1: the same Idempotency-Key was used for a different request (not retryable with this key).</summary>
    public static BusinessException IdempotencyConflict() =>
        new("IDEMPOTENCY_CONFLICT", 409, "this idempotency key was already used for a different catalogue change");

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
            AuthorityCodes.HeadRevisionStale or AuthorityCodes.LanguageEntitlementRevisionStale => HeadRevisionStale(),
            AuthorityCodes.LanguageNotPermitted => LanguageNotPermitted(),
            AuthorityCodes.PolicyChanged => PolicyChanged(),
            AuthorityCodes.RecoveryBlocked or AuthorityCodes.HeadMissing or AuthorityCodes.IntegrityUnverified or AuthorityCodes.JournalBodyMismatch or AuthorityCodes.InitialDefaultsRequired => IntegrityUnverified(headKey ?? "UNKNOWN"),
            AuthorityCodes.PermissionRequired => Forbidden(),
            AuthorityCodes.EntryUnavailable => EntryUnavailable(),
            AuthorityCodes.DefaultDisabled => new(Codes.OrganizationDefaultDisabled, 422, "an organization default would be disabled without a replacement"),
            AuthorityCodes.FallbackLanguageRequired => new(Codes.FallbackLanguageRequired, 422, "English is the translation fallback and stays enabled"),
            AuthorityCodes.DependencyCycle => new(Codes.DependencyCycle, 422, "the dependencies would form a cycle"),
            AuthorityCodes.NoChange => new(Codes.CatalogNoChange, 422, "the change does not change anything"),
            "IDEMPOTENCY_CONFLICT" => IdempotencyConflict(),
            "AUTHORITY_NOT_READY" => AuthorityNotReady(),
            "AUTHORITY_UNAVAILABLE" => AuthorityUnavailable(),
            _ when exception.HttpStatusCode == 403 => Forbidden(),
            _ when exception.HttpStatusCode is 409 => PolicyPending(headKey ?? "UNKNOWN"),
            _ when exception.HttpStatusCode is >= 400 and < 500 and not 408 => new BusinessException("INVALID_REQUEST", 422, "the Authority refused the catalogue change") { Reason = ErrorReason.Of("CATALOG_COMMAND_REFUSED") },
            // Review minor: an outage (5xx, timeout, unreachable) is AUTHORITY_UNAVAILABLE, never CATALOG_INTEGRITY_UNVERIFIED.
            _ => AuthorityUnavailable(),
        };
    }
}
