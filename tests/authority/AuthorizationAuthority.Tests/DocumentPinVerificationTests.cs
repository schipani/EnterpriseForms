using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.RecordChallenges;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using AuthorizationAuthority.Domain.Features.Exports;
using Xunit;
using static AuthorizationAuthority.Tests.ContributorWriteFixtures;
using W = AuthorizationAuthority.Tests.DocumentPinWorld;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-254) PIN verification, document unlocks and the Protected release rule (§5.4, §5.5, §5.10): permission before
/// the PIN, the record challenge first, the unlock's bindings and lifetimes, generic refusals, export withholding, revocation during a
/// stream, tenant and session isolation, tampered clients and hostile Authority rows. Synthetic data only.
/// </summary>
public sealed class DocumentPinVerificationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ANewProtectedDocumentIsReleasedOnlyAfterTheCorrectPinAndOnlyInTheUnlockingSession()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();

        var registration = w.Registration(doc);
        Assert.Equal((DocumentSecurityLevels.Protected, DocumentPinProtectionStates.Active, 1L, 1L), (registration.DocumentSecurityLevel, registration.PinProtectionStateName, registration.RegistrationRevision, registration.PinCredentialRevision));
        Assert.Equal(32, registration.PinSecretVerifier!.Length);

        var before = await w.ReleaseAsync(doc);
        Assert.False(before.Released);
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, before.RefusalReasonCode);

        var unlock = await w.VerifyAsync(doc);
        Assert.InRange(unlock.UnlockExpiresOn, DateTimeOffset.UtcNow.AddMinutes(14), DateTimeOffset.UtcNow.AddMinutes(15));
        Assert.Equal(w.H.State.AuthorizationRevision, unlock.AuthorizationRevision);
        var row = Assert.Single(w.Store.DocumentUnlocks);
        Assert.Equal((w.Owner, w.SessionOf(w.Owner).AuthenticatedSessionId, w.H.State.AuthorizationRevision, 1L, 1L, 0L),
            (row.AuthorityUserId, row.AuthenticatedSessionId, row.UnlockAuthorizationRevision, row.UnlockPinCredentialRevision, row.UnlockRegistrationRevision, row.UnlockRecordChallengePolicyVersion));
        Assert.Single(w.Audit(ContentService.DocumentUnlockIssuedEvent));
        Assert.True((await w.ReleaseAsync(doc)).Released);
        Assert.True((await w.ReleaseAsync(doc, DocumentContentReleasePurposes.StreamRecheck)).Released);

        var state = await w.StateAsync(doc);
        Assert.Equal((DocumentSecurityLevels.Protected, DocumentPinProtectionStates.Active, true, false), (state.DocumentSecurityLevel, state.PinProtectionState, state.CanManagePin, state.CallerBlocked));
        Assert.Equal(unlock.UnlockExpiresOn, state.CallerUnlockExpiresOn);

        // Another live session of the same user holds no unlock (the unlock is session-bound).
        w.Sessions[w.Owner] = w.NewSession(w.Owner);
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(doc)).RefusalReasonCode);
        Assert.Null((await w.StateAsync(doc)).CallerUnlockExpiresOn);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(15)]
    [InlineData(30)]
    public async Task TheUnlockLifetimeIsOneOfTheAllowedValues(int minutes)
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        var unlock = await w.VerifyAsync(doc, lifetime: minutes);
        Assert.InRange(unlock.UnlockExpiresOn, DateTimeOffset.UtcNow.AddMinutes(minutes - 1), DateTimeOffset.UtcNow.AddMinutes(minutes));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(60)]
    [InlineData(-15)]
    public async Task AnyOtherLifetimeIsRefusedBeforeAnythingElse(int minutes)
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        var calls = w.Derivation.Calls;
        Assert.Equal(DocumentPinErrorCodes.UnlockLifetimeInvalid, await w.RefusedAsync(() => w.VerifyAsync(doc, lifetime: minutes)));
        Assert.Equal(calls, w.Derivation.Calls);
        Assert.DoesNotContain(w.Store.DocumentPinAttempts, a => a.AttemptScopeName == DocumentPinAttemptScopes.UserOrganizationVerifyRequests);
    }

    [Fact]
    public async Task AWrongPinIsRefusedGenericallyAndNothingIsIssued()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();

        var refusal = await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(doc, W.WrongPin));
        Assert.Equal((DocumentPinErrorCodes.PinFailed, 403), (refusal.ErrorCode, refusal.HttpStatusCode));
        Assert.Null(refusal.RetryAfterSeconds);
        Assert.DoesNotContain("remain", refusal.Detail ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("attempt", refusal.Detail ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(w.Store.DocumentUnlocks);
        Assert.Single(w.Audit(ContentService.DocumentPinVerificationFailedEvent));
        Assert.Equal(1, w.Failures(DocumentPinAttemptScopes.UserDocumentWindow, w.Owner));

        // The caller's view never shows a count.
        var state = await w.StateAsync(doc);
        Assert.Null(state.CallerLockedOutUntil);
        Assert.False(state.CallerBlocked);

        // Missing and over-long PINs.
        Assert.Equal(DocumentPinErrorCodes.PinMissing, await w.RefusedAsync(() => w.VerifyAsync(doc, pin: null)));
        Assert.Equal(DocumentPinErrorCodes.PinMissing, await w.RefusedAsync(() => w.VerifyAsync(doc, pin: string.Empty)));
        Assert.Equal(DocumentPinRuleCodes.Format, await w.RefusedAsync(() => w.VerifyAsync(doc, pin: new string('4', 65))));
    }

    [Fact]
    public async Task WithoutPermissionTheAnswerIs404AndThePinIsNeverEvaluatedOrCounted()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        var calls = w.Derivation.Calls;

        // The second user holds no read, share or replace permission.
        Assert.Equal(AuthorityErrorCodes.NotFound, await w.RefusedAsync(() => w.VerifyAsync(doc, W.Pin, w.Other)));
        Assert.Equal(AuthorityErrorCodes.NotFound, await w.RefusedAsync(() => w.VerifyAsync(doc, W.WrongPin, w.Other)));
        Assert.Equal(AuthorityErrorCodes.NotFound, await w.RefusedAsync(() => w.StateAsync(doc, w.Other)));
        Assert.Equal(AuthorityErrorCodes.NotFound, await w.RefusedAsync(() => w.ReleaseAsync(doc, user: w.Other)));
        // An attachment that is not a current document of the record is the same 404, for the owner too.
        Assert.Equal(AuthorityErrorCodes.NotFound, await w.RefusedAsync(() => w.VerifyAsync(Guid.CreateVersion7())));

        Assert.Equal(calls, w.Derivation.Calls);
        Assert.DoesNotContain(w.Store.DocumentPinAttempts, a => a.AuthorityUserId == w.Other);
        Assert.Empty(w.Audit(ContentService.DocumentPinVerificationFailedEvent));
        Assert.All(w.Refusals, r => Assert.Equal(404, r.HttpStatusCode));
    }

    [Fact]
    public async Task ARecordChallengeIsEnforcedBeforeThePinAndItsVersionIsBoundIntoTheUnlock()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.Challenge(1);
        var calls = w.Derivation.Calls;

        var refusal = await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(doc));
        Assert.Equal(RecordChallengeGate.ChallengeRequired, refusal.ErrorCode);
        Assert.Equal(calls, w.Derivation.Calls);
        Assert.DoesNotContain(w.Store.DocumentPinAttempts, a => a.AttemptScopeName != DocumentPinAttemptScopes.UserPinCreationWindow && a.AttemptScopeName != DocumentPinAttemptScopes.OrganizationPinCreationWindow);

        w.Challenge(1, w.Owner);
        await w.VerifyAsync(doc);
        Assert.Equal(1, Assert.Single(w.Store.DocumentUnlocks).UnlockRecordChallengePolicyVersion);
        Assert.True((await w.ReleaseAsync(doc)).Released);

        // A record challenge change (a new policy version, even with a fresh record unlock) invalidates the document unlock.
        w.Challenge(2, w.Owner);
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(doc)).RefusalReasonCode);
        await w.VerifyAsync(doc);
        Assert.True((await w.ReleaseAsync(doc)).Released);
    }

    [Fact]
    public async Task ExportAndGovernancePurposesWithholdProtectedDocumentsEvenFromAnUnlockedOwner()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        await w.VerifyAsync(doc);
        var export = Export(w);
        var governance = Export(w, governance: true);

        Assert.Equal(DocumentSecurityErrorCodes.WithheldFromExport, (await w.ReleaseAsync(doc, DocumentContentReleasePurposes.ExportCreation, export: export)).RefusalReasonCode);
        Assert.Equal(DocumentSecurityErrorCodes.WithheldFromExport, (await w.ReleaseAsync(doc, DocumentContentReleasePurposes.ExportGeneration, export: export)).RefusalReasonCode);
        Assert.Equal(DocumentSecurityErrorCodes.WithheldFromExport, (await w.ReleaseAsync(doc, DocumentContentReleasePurposes.GovernancePackage, export: governance)).RefusalReasonCode);
        Assert.True((await w.ReleaseAsync(doc)).Released);
    }

    private static Guid Export(W w, bool governance = false)
    {
        var authorization = new ExportAuthorization
        {
            ExportAuthorizationId = Guid.CreateVersion7(), OrganizationId = w.Org, ExportJobId = Guid.CreateVersion7(), RequestedByAuthorityUserId = w.Owner,
            DataGovernanceGrantId = governance ? Guid.CreateVersion7() : null,
            ResolvedRecordsJson = System.Text.Json.JsonSerializer.Serialize(new List<ExportResolvedRecord> { new(w.Record, Ids.Form, Guid.CreateVersion7(), 1, null) }, AuthorizationAuthority.Application.Common.CanonicalJson.Options),
        };
        w.Store.ExportAuthorizations.Add(authorization);
        return authorization.ExportAuthorizationId;
    }

    [Fact]
    public async Task AStreamRecheckStopsReleasingOnceTheUnlockOrThePermissionIsGone()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.Allow(w.Other);
        await w.VerifyAsync(doc, user: w.Other);
        Assert.True((await w.ReleaseAsync(doc, DocumentContentReleasePurposes.StreamRecheck, w.Other)).Released);

        // The owner changes the PIN mid-stream: the next recheck refuses.
        await w.ChangePinAsync(doc);
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(doc, DocumentContentReleasePurposes.StreamRecheck, w.Other)).RefusalReasonCode);

        // Unlocked again with the new PIN, then the read permission is revoked: the recheck is a 404.
        await w.VerifyAsync(doc, W.OtherPin, w.Other);
        Assert.True((await w.ReleaseAsync(doc, DocumentContentReleasePurposes.StreamRecheck, w.Other)).Released);
        w.Spice.Allowed.Remove(("read", w.Other.ToString("D")));
        w.Spice.Allowed.Remove(("discover", w.Other.ToString("D")));
        Assert.Equal(AuthorityErrorCodes.NotFound, await w.RefusedAsync(() => w.ReleaseAsync(doc, DocumentContentReleasePurposes.StreamRecheck, w.Other)));
    }

    [Fact]
    public async Task ASessionOfAnotherOrganizationOrAMissingSessionIsRefused()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        await w.VerifyAsync(doc);

        // The same session moved to another organization (an organization switch): not this organization's live session.
        var session = w.SessionOf(w.Owner);
        var original = session.OrganizationId;
        session.OrganizationId = Guid.CreateVersion7();
        Assert.Equal(DocumentSecurityErrorCodes.ReleaseSessionRequired, await w.RefusedAsync(() => w.VerifyAsync(doc)));
        Assert.Equal(DocumentSecurityErrorCodes.ReleaseSessionRequired, await w.RefusedAsync(() => w.ReleaseAsync(doc)));
        session.OrganizationId = original;

        // No session header at all.
        Assert.Equal(DocumentSecurityErrorCodes.ReleaseSessionRequired, await w.RefusedAsync(() =>
            w.Reader.VerifyDocumentPinAsync(ContributorWriteProtocolTests.Harness.Actor(w.Owner), new VerifyDocumentPinRequest(w.Org, w.Record, doc, W.Pin), Guid.CreateVersion7(), Ct)));
        Assert.Single(w.Store.DocumentUnlocks);
    }

    [Fact]
    public async Task AnotherOrganizationsDocumentAndOrganizationAreNotFound()
    {
        var w = await W.CreateAsync();
        var other = await W.CreateAsync();
        var foreign = await other.AddDocumentAsync();
        await w.AddDocumentAsync();

        // The other organization's attachment is not a document of this record; this organization's caller cannot name the other organization.
        Assert.Equal(AuthorityErrorCodes.NotFound, await w.RefusedAsync(() => w.VerifyAsync(foreign)));
        Assert.Equal(AuthorityErrorCodes.ResourceNotRegistered, await w.RefusedAsync(() =>
            w.Reader.VerifyDocumentPinAsync(w.Actor(), new VerifyDocumentPinRequest(other.Org, other.Record, foreign, W.Pin), Guid.CreateVersion7(), Ct)));
        Assert.DoesNotContain(other.Store.DocumentPinAttempts, a => a.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentWindow);
    }

    [Fact]
    public async Task SecuredDocumentsAreUnchanged()
    {
        var w = await W.CreateAsync();
        var secured = await w.AddDocumentAsync(DocumentSecurityLevels.Secured);

        Assert.True((await w.ReleaseAsync(secured)).Released);
        Assert.Equal(DocumentPinErrorCodes.NotProtected, await w.RefusedAsync(() => w.VerifyAsync(secured)));
        var state = await w.StateAsync(secured);
        Assert.Equal((DocumentSecurityLevels.Secured, (string?)null, (DateTimeOffset?)null), (state.DocumentSecurityLevel, state.PinProtectionState, state.CallerUnlockExpiresOn));
        Assert.Equal(0, w.Derivation.Calls);
    }

    [Fact]
    public async Task HostileAuthorityRowsFailClosed()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();

        // A tampered verifier: the correct PIN no longer verifies (nothing is released).
        var registration = w.Registration(doc);
        var original = registration.PinSecretVerifier!.ToArray();
        registration.PinSecretVerifier![0] ^= 0x01;
        Assert.Equal(DocumentPinErrorCodes.PinFailed, await w.RefusedAsync(() => w.VerifyAsync(doc)));
        registration.PinSecretVerifier = original;

        // A verifier of the wrong length, or missing material, is unavailable (fail closed), never a match.
        registration.PinSecretVerifier = [.. original, 0];
        Assert.Equal(DocumentPinErrorCodes.PinServiceUnavailable, await w.RefusedAsync(() => w.VerifyAsync(doc)));
        registration.PinSecretVerifier = null;
        Assert.Equal(DocumentPinErrorCodes.PinServiceUnavailable, await w.RefusedAsync(() => w.VerifyAsync(doc)));
        registration.PinSecretVerifier = original;

        // A Protected registration in an unknown or reset state is refused before the PIN.
        registration.PinProtectionStateName = null;
        Assert.Equal(DocumentPinErrorCodes.PinResetRequired, await w.RefusedAsync(() => w.VerifyAsync(doc)));
        registration.PinProtectionStateName = DocumentPinProtectionStates.Active;

        // An unlock whose expiry exceeds the longest lifetime is ignored.
        await w.VerifyAsync(doc);
        var unlock = Assert.Single(w.Store.DocumentUnlocks);
        Assert.True((await w.ReleaseAsync(doc)).Released);
        unlock.UnlockExpiresOn = unlock.UnlockCreatedOn.AddHours(8);
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(doc)).RefusalReasonCode);

        // An unlock copied to another user, session or document is not that user's, session's or document's.
        unlock.UnlockExpiresOn = unlock.UnlockCreatedOn.AddMinutes(15);
        unlock.FileAttachmentId = w.H.Document;
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(doc)).RefusalReasonCode);
    }

    [Fact]
    public async Task ACrashAfterTheReservationLeavesTheFailureCounted()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.Derivation.Crash = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => w.VerifyAsync(doc));
        Assert.Equal(1, w.Failures(DocumentPinAttemptScopes.UserDocumentWindow, w.Owner));
        Assert.Equal(1, w.Failures(DocumentPinAttemptScopes.UserDocumentConsecutive, w.Owner));
        Assert.Equal(1, w.Failures(DocumentPinAttemptScopes.UserOrganizationWindow, w.Owner));
        Assert.Empty(w.Store.DocumentUnlocks);

        // A later success clears the consecutive count and converts only its own reservation.
        w.Derivation.Crash = false;
        await w.VerifyAsync(doc);
        Assert.Equal(1, w.Failures(DocumentPinAttemptScopes.UserDocumentWindow, w.Owner));
        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserDocumentConsecutive, w.Owner));
    }
}
