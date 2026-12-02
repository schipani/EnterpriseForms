namespace EnterpriseForms.Application.Common.Authority;

/// <summary>
/// C-235: the C14 reason (<c>reason</c>, <c>reason_parameters</c>) of an Authority refusal the business API passes through, built only
/// from the refusal's typed fields — never from its detail text. Null when the refusal has no structured reason.
/// </summary>
public static class AuthorityRefusalReasons
{
    /// <summary>The refusal code of a member who still directly owns active records (AuthorityErrorCodes.OwnsRecords).</summary>
    public const string OwnsRecordsCode = "OWNS_RECORDS";

    /// <summary>
    /// <c>OWNS_RECORDS</c> with the Authority's <c>owned_record_count</c>: the number of active records the person directly owns, as
    /// the plural <c>count</c> parameter. The Authority computes it only after it has established that the caller is an enabled
    /// organization owner allowed to administer that member (owner actor, not self, step-up), and returns a count only — never record
    /// identifiers, names or other metadata. A missing or non-positive count yields no reason (the client shows the code's title).
    /// </summary>
    public static ErrorReason? For(AuthorityClientException refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return refusal.ErrorCode == OwnsRecordsCode && refusal.OwnedRecordCount is { } owned && owned > 0
            ? ErrorReason.Of("OWNS_ACTIVE_RECORDS").Number("count", owned)
            : null;
    }
}
