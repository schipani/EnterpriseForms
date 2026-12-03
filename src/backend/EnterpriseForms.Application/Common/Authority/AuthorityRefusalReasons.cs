namespace EnterpriseForms.Application.Common.Authority;

/// <summary>
/// C-235: the C14 reason (<c>reason</c>, <c>reason_parameters</c>) of an Authority refusal the business API passes through, built only
/// from the refusal's typed fields — never from its detail text. Null when the refusal has no structured reason. Reasons carry codes and
/// counts only: the owned-record count of <c>OWNS_RECORDS</c> (4xx) and the not-ready reason of <c>AUTHORITY_NOT_READY</c> (503).
/// </summary>
public static class AuthorityRefusalReasons
{
    /// <summary>The refusal code of a member who still directly owns active records (AuthorityErrorCodes.OwnsRecords).</summary>
    public const string OwnsRecordsCode = "OWNS_RECORDS";

    /// <summary>The Authority's not-ready code (AuthorityErrorCodes.AuthorityNotReady), 503 and retryable.</summary>
    public const string NotReadyCode = "AUTHORITY_NOT_READY";

    /// <summary>
    /// <c>OWNS_RECORDS</c> with the Authority's <c>owned_record_count</c>: the number of active records the person directly owns, as
    /// the plural <c>count</c> parameter. The Authority computes it only after it has established that the caller is an enabled
    /// organization owner allowed to administer that member (owner actor, not self, step-up), and returns a count only — never record
    /// identifiers, names or other metadata. A missing or non-positive count yields no reason (the client shows the code's title).
    /// </summary>
    /// <param name="now">
    /// Phase C15: the time of the answer, for a <c>RECORD_CHALLENGE_LOCKED</c> refusal that carries no lockout end (the documented
    /// 15-minute lockout is assumed from now). Without it such a refusal has no reason.
    /// </param>
    public static ErrorReason? For(AuthorityClientException refusal, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        if (refusal.ErrorCode == RecordChallengeErrorCodes.Locked)
        {
            // Phase C15: the end of the lockout (the client cannot read Retry-After through the request coordinator).
            var until = refusal.LockedOutUntil ?? now?.Add(RecordChallengeLockout.DefaultDuration);
            return until is { } end ? ErrorReason.Of("RECORD_CHALLENGE_LOCKED_UNTIL").Instant("lockedOutUntil", end) : null;
        }

        if (refusal.ErrorCode == OwnsRecordsCode)
        {
            return refusal.HttpStatusCode < 500 && refusal.OwnedRecordCount is { } owned && owned > 0 ? ErrorReason.Of("OWNS_ACTIVE_RECORDS").Number("count", owned) : null;
        }

        if (refusal.ErrorCode == NotReadyCode && refusal.HttpStatusCode == 503)
        {
            // C-235: why access is being updated, from the Authority's typed not_ready_reason (an unknown value gives no reason).
            return refusal.NotReadyReason switch
            {
                "AwaitingArchive" => ErrorReason.Of("AWAITING_ARCHIVE"),
                "AwaitingProjection" => ErrorReason.Of("AWAITING_PROJECTION"),
                _ => null,
            };
        }

        return null;
    }
}
