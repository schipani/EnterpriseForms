using EnterpriseForms.Application.Common;

namespace EnterpriseForms.Application.Features.Search.FieldSearch;

/// <summary>
/// A typed search failure (ADR-PB-004). The host adds <c>retryable</c> and, when present, <c>unavailable_reason</c> /
/// <c>limit_kind</c> problem extensions. Details identify a condition by its position only and never carry a predicate value.
/// </summary>
public sealed class SearchException(string errorCode, int httpStatusCode, string detail, bool retryable, string? unavailableReason = null, string? limitKind = null)
    : BusinessException(errorCode, httpStatusCode, detail)
{
    public bool Retryable { get; } = retryable;

    public string? UnavailableReason { get; } = unavailableReason;

    public string? LimitKind { get; } = limitKind;

    /// <summary>A malformed search request; <paramref name="reason"/> names which rule it broke (C14).</summary>
    public static SearchException RequestInvalid(string detail, ErrorReason? reason = null) => new(SearchErrorCodes.RequestInvalid, 422, detail, retryable: false) { Reason = reason };

    /// <summary>AC-6 (D5): any field the caller may not query — unknown, hidden, encrypted, unapproved or of another form — gets this one response.</summary>
    public static SearchException FieldNotAllowed(int conditionNumber) =>
        new(SearchErrorCodes.FieldNotAllowed, 422, $"condition {conditionNumber}: the field cannot be searched", retryable: false) { Reason = ErrorReason.Of("CONDITION_FIELD_NOT_ALLOWED").Number("conditionNumber", conditionNumber) };

    public static SearchException OperatorNotSupported(int conditionNumber) =>
        new(SearchErrorCodes.OperatorNotSupported, 422, $"condition {conditionNumber}: the operator is not supported for this value type", retryable: false) { Reason = ErrorReason.Of("CONDITION_OPERATOR_NOT_SUPPORTED").Number("conditionNumber", conditionNumber) };

    /// <summary>D3/D4: the eligible scope cannot be verified within the limit (records, bytes or time); nothing partial. C14: the limit kind is also the reason parameter.</summary>
    public static SearchException VerificationLimit(string limitKind) =>
        new(SearchErrorCodes.VerificationLimit, 422, "the search scope is too large to verify completely; narrow it", retryable: false, limitKind: limitKind) { Reason = ErrorReason.Of("VERIFICATION_LIMIT_REACHED").Code("limitKind", limitKind) };

    /// <summary>Authorization or content moved while the scope was verified (or since its snapshot): restart from the beginning.</summary>
    public static SearchException SnapshotChanged() =>
        new(SearchErrorCodes.SnapshotChanged, 409, "records or access changed while the search was verified; run it again", retryable: true);

    /// <summary>D3: a record in scope could not be authenticated, or the Authority could not verify right now; never shown as no matches. C14: the unavailable reason is also the error reason.</summary>
    public static SearchException VerificationUnavailable(string reason, bool retryable) =>
        new(SearchErrorCodes.VerificationUnavailable, 503, "the records in scope could not all be verified; no result is returned", retryable, reason) { Reason = ReasonForUnavailable(reason) };

    /// <summary>M0 gate: well-formed requests are refused because trusted execution does not exist; never an empty 200.</summary>
    /// <summary>C-188 BF-1: the form's latest publication awaits registration with the Authority; nothing on the form is searchable until it is resolved.</summary>
    public static SearchException FormPublicationPending() =>
        new(SearchErrorCodes.VerificationUnavailable, 503, "field search on this form is unavailable until its latest published version is registered with the Authority", retryable: false, SearchUnavailableReasons.FormPublicationPending) { Reason = ReasonForUnavailable(SearchUnavailableReasons.FormPublicationPending) };

    public static SearchException TrustedSearchNotEnabled() =>
        new(SearchErrorCodes.VerificationUnavailable, 503, "advanced field-value search is not available: trusted, independently verified execution has not been enabled", retryable: false, SearchUnavailableReasons.TrustedSearchNotEnabled) { Reason = ReasonForUnavailable(SearchUnavailableReasons.TrustedSearchNotEnabled) };

    /// <summary>
    /// C14: the reason of a <see cref="SearchErrorCodes.VerificationUnavailable"/> failure, one literal per known
    /// <c>unavailable_reason</c> (the coverage scan reads each); an unknown value gets no reason (the code alone).
    /// </summary>
    public static ErrorReason? ReasonForUnavailable(string? unavailableReason) => unavailableReason switch
    {
        "TRUSTED_SEARCH_NOT_ENABLED" => ErrorReason.Of("TRUSTED_SEARCH_NOT_ENABLED"),
        "FORM_PUBLICATION_PENDING" => ErrorReason.Of("FORM_PUBLICATION_PENDING"),
        "SEARCH_CAPACITY_EXCEEDED" => ErrorReason.Of("SEARCH_CAPACITY_EXCEEDED"),
        "RECORD_VERIFICATION_FAILED" => ErrorReason.Of("RECORD_VERIFICATION_FAILED"),
        "RECORD_NOT_VERIFIED" => ErrorReason.Of("RECORD_NOT_VERIFIED"),
        "RECORD_QUARANTINED" => ErrorReason.Of("RECORD_QUARANTINED"),
        "AWAITING_ARCHIVE" => ErrorReason.Of("AWAITING_ARCHIVE"),
        "AUTHORITY_UNAVAILABLE" => ErrorReason.Of("AUTHORITY_UNAVAILABLE"),
        "AUTHORITY_GATE_CLOSED" => ErrorReason.Of("AUTHORITY_GATE_CLOSED"),
        "EXECUTION_EVIDENCE_UNAVAILABLE" => ErrorReason.Of("EXECUTION_EVIDENCE_UNAVAILABLE"),
        "PREDICATE_VALUE_ENCRYPTED" => ErrorReason.Of("PREDICATE_VALUE_ENCRYPTED"),
        "SEARCH_INDEX_NOT_READY" => ErrorReason.Of("SEARCH_INDEX_NOT_READY"),
        "SEARCH_INDEX_INCONSISTENT" => ErrorReason.Of("SEARCH_INDEX_INCONSISTENT"),
        "SEARCH_INDEX_VERIFICATION_OVERDUE" => ErrorReason.Of("SEARCH_INDEX_VERIFICATION_OVERDUE"),
        _ => null,
    };
}
