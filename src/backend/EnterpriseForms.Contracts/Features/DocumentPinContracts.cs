namespace EnterpriseForms.Contracts.Features;

// BL-DOCSEC-01 DS-2b: the business API of Protected document PINs (docs/architecture/BL_DOCSEC_01_DS2B_API_CONTRACT.md). A PIN appears only in a
// request body and is never part of ToString, a log, a persisted row or an idempotency digest. The Authority decides every rule; the business
// runtime passes its stable codes through as Problem Details.

/// <summary>The caller's view of one document's PIN protection. <c>RegistrationRevision</c> is the ETag a PIN command names in <c>If-Match</c>.</summary>
public sealed record DocumentPinStateResponse(
    string DocumentSecurityLevel,
    string? PinProtectionState,
    long RegistrationRevision,
    bool CanManagePin,
    DateTimeOffset? CallerUnlockExpiresOn,
    DateTimeOffset? CallerLockedOutUntil,
    bool CallerBlocked);

/// <summary>Verify a PIN. <c>UnlockLifetimeMinutes</c> is 5, 15 or 30 (default 15); anything else is refused by the Authority.</summary>
public sealed record VerifyDocumentPinBody(string? DocumentPin, int? UnlockLifetimeMinutes = null)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("DocumentPin = [redacted], UnlockLifetimeMinutes = ").Append(UnlockLifetimeMinutes);
        return true;
    }
}

/// <summary>The session-bound unlock: only its expiry is returned.</summary>
public sealed record DocumentUnlockResponse(DateTimeOffset UnlockExpiresOn);

/// <summary>Protect a Secured document, or change the PIN of a Protected one.</summary>
public sealed record SetDocumentPinRequest(string? DocumentPin, string? ChangeReason = null, bool UseDevelopmentStepUp = false)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("DocumentPin = [redacted], UseDevelopmentStepUp = ").Append(UseDevelopmentStepUp);
        return true;
    }
}

/// <summary>Remove PIN protection (Protected becomes Secured).</summary>
public sealed record RemoveDocumentPinRequest(string? ChangeReason = null, bool UseDevelopmentStepUp = false);

/// <summary>Readmit a user the Authority blocked from the document after repeated failures.</summary>
public sealed record ReadmitDocumentPinUserRequest(Guid UserId, string? ChangeReason = null, bool UseDevelopmentStepUp = false);
