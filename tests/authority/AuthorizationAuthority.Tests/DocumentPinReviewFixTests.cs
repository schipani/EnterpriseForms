using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.RecordChallenges;
using AuthorizationAuthority.Infrastructure.Signing;
using Xunit;
using W = AuthorizationAuthority.Tests.DocumentPinWorld;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a lane A, fixes of the first AI review (M-1, m-1 to m-7, deviations 1 and 5): in-flight reservations never become a false
/// block, the unlock binds the record gate (ancestor challenges, record security policies), a lost or recreated K_pin never counts a correct
/// PIN as a failure, the lazy re-computation is applied only to the verifier it evaluated, a re-computation that cannot be signed leaves a
/// trace, a PIN change records a crashed tenth failure as a block, credential revisions come from the lineage maximum, and an idempotent
/// replay re-checks the PIN. Synthetic data only.
/// </summary>
public sealed class DocumentPinReviewFixTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Nine consecutive failures of <paramref name="user"/> (windows elapsed in between, so no window lockout stands).</summary>
    private static async Task NineFailuresAsync(W w, Guid doc, Guid user)
    {
        for (var i = 0; i < 9; i++)
        {
            Assert.Equal(DocumentPinErrorCodes.PinFailed, await w.RefusedAsync(() => w.VerifyAsync(doc, W.WrongPin, user)));
            if (i % 4 == 3)
            {
                w.ElapseWindows();
            }
        }

        w.ElapseWindows();
        Assert.Equal(9, w.Failures(DocumentPinAttemptScopes.UserDocumentConsecutive, user));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting for the held evaluation");
            await Task.Delay(10, Ct);
        }
    }

    // ---- M-1 ----

    [Fact]
    public async Task TwoConcurrentReservationsAtCountNineNeverRecordAFalseBlock()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.Allow(w.Other);
        await NineFailuresAsync(w, doc, w.Other);

        // A double submit of the correct PIN: the first reservation brings the count to ten and is evaluated.
        var calls = w.Derivation.Calls;
        using var hold = new SemaphoreSlim(0);
        w.Derivation.Hold = hold;
        var first = Task.Run(() => w.VerifyAsync(doc, W.Pin, w.Other));
        await WaitUntilAsync(() => w.Derivation.Calls == calls + 1);
        Assert.Equal(10, w.Failures(DocumentPinAttemptScopes.UserDocumentConsecutive, w.Other));

        // The second request sees ten with a reservation in flight: busy (retryable), nothing recorded, never a block.
        var second = await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(doc, W.Pin, w.Other));
        Assert.Equal((DocumentPinErrorCodes.PinServiceBusy, 503, true), (second.ErrorCode, second.HttpStatusCode, second.Retryable));
        Assert.Empty(w.Audit(ContentService.DocumentPinUserBlockedEvent));
        Assert.False((await w.StateAsync(doc, w.Other)).CallerBlocked);
        Assert.Equal(calls + 1, w.Derivation.Calls);

        hold.Release();
        await first;
        w.Derivation.Hold = null;
        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserDocumentConsecutive, w.Other));
        Assert.Empty(w.Audit(ContentService.DocumentPinUserBlockedEvent));
        Assert.True((await w.ReleaseAsync(doc, user: w.Other)).Released);
    }

    [Fact]
    public async Task AConcurrentWrongTenthPinStillBlocksOnceItSettles()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.Allow(w.Other);
        await NineFailuresAsync(w, doc, w.Other);

        var calls = w.Derivation.Calls;
        using var hold = new SemaphoreSlim(0);
        w.Derivation.Hold = hold;
        var tenth = Task.Run(() => w.VerifyAsync(doc, W.WrongPin, w.Other));
        await WaitUntilAsync(() => w.Derivation.Calls == calls + 1);
        Assert.Equal(DocumentPinErrorCodes.PinServiceBusy, await w.RefusedAsync(() => w.VerifyAsync(doc, W.Pin, w.Other)));

        hold.Release();
        Assert.Equal(DocumentPinErrorCodes.PinFailed, (await Assert.ThrowsAsync<AuthorityException>(() => tenth)).ErrorCode);
        w.Derivation.Hold = null;
        Assert.Single(w.Audit(ContentService.DocumentPinUserBlockedEvent));
        Assert.Equal(DocumentPinErrorCodes.PinUserBlocked, await w.RefusedAsync(() => w.VerifyAsync(doc, W.Pin, w.Other)));
    }

    [Fact]
    public async Task ABusyReleaseWithAConcurrentRequestBlocksNobody()
    {
        var w = await W.CreateAsync(hashingConcurrency: 2, hashingWaitMilliseconds: 1500);
        var doc = await w.AddDocumentAsync();
        w.Allow(w.Other);
        await NineFailuresAsync(w, doc, w.Other);
        Assert.Equal(1, w.HashingGate.OrganizationShare);

        // The owner's evaluation holds the organization's whole hashing share.
        var calls = w.Derivation.Calls;
        using var hold = new SemaphoreSlim(0);
        w.Derivation.Hold = hold;
        var owner = Task.Run(() => w.VerifyAsync(doc));
        await WaitUntilAsync(() => w.Derivation.Calls == calls + 1);

        // The other user's first request reserves (count ten) and waits for the share; it will be refused busy and released.
        var waiting = Task.Run(() => w.VerifyAsync(doc, W.Pin, w.Other));
        await WaitUntilAsync(() => w.Failures(DocumentPinAttemptScopes.UserDocumentConsecutive, w.Other) == 10);

        // A concurrent request meanwhile: busy, never a crash block.
        Assert.Equal(DocumentPinErrorCodes.PinServiceBusy, await w.RefusedAsync(() => w.VerifyAsync(doc, W.Pin, w.Other)));
        Assert.Equal(DocumentPinErrorCodes.PinServiceBusy, (await Assert.ThrowsAsync<AuthorityException>(() => waiting)).ErrorCode);
        Assert.Equal(9, w.Failures(DocumentPinAttemptScopes.UserDocumentConsecutive, w.Other));
        Assert.Empty(w.Audit(ContentService.DocumentPinUserBlockedEvent));

        hold.Release();
        await owner;
        w.Derivation.Hold = null;
        await w.VerifyAsync(doc, W.Pin, w.Other);
        Assert.False((await w.StateAsync(doc, w.Other)).CallerBlocked);
    }

    [Fact]
    public async Task ACrashedTenthAttemptBecomesABlockOnlyOnceItCanNoLongerBeInFlight()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.Allow(w.Other);
        await NineFailuresAsync(w, doc, w.Other);
        w.Derivation.Crash = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => w.VerifyAsync(doc, W.Pin, w.Other));
        w.Derivation.Crash = false;

        // Within the evaluation bound the crashed reservation is indistinguishable from one in flight: busy, not blocked.
        Assert.Equal(DocumentPinErrorCodes.PinServiceBusy, await w.RefusedAsync(() => w.VerifyAsync(doc, W.Pin, w.Other)));
        Assert.False((await w.StateAsync(doc, w.Other)).CallerBlocked);

        // Past the bound it is a crashed tenth failure: recorded as a block (fail closed).
        var consecutive = w.Store.DocumentPinAttempts.Single(a => a.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentConsecutive && a.AuthorityUserId == w.Other);
        consecutive.AttemptLastFailureOn -= ContentService.PinLimits.MaximumEvaluationTime + TimeSpan.FromSeconds(1);
        Assert.True((await w.StateAsync(doc, w.Other)).CallerBlocked);
        Assert.Equal(DocumentPinErrorCodes.PinUserBlocked, await w.RefusedAsync(() => w.VerifyAsync(doc, W.Pin, w.Other)));
        Assert.Single(w.Audit(ContentService.DocumentPinUserBlockedEvent));
    }

    // ---- m-1, m-2 ----

    [Fact]
    public async Task RotatingAnAncestorsChallengeEndsTheDocumentUnlock()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        var parent = Guid.CreateVersion7();
        w.H.Edge(ResourceTypeNames.FormRecord, w.Record, "parent", ResourceTypeNames.FormRecord, parent);
        var challenge = new RecordAccessChallenge
        {
            RecordAccessChallengeId = Guid.CreateVersion7(), OrganizationId = w.Org, FormRecordId = parent, ChallengeSecretHash = new byte[32], ChallengeHashSalt = new byte[16],
            ChallengeHashParametersVersion = 1, IsChallengeEnabled = true, UnlockLifetimeMinutes = 15, ChallengePolicyVersion = 1,
        };
        w.Store.RecordChallenges.Add(challenge);
        void UnlockParent(long version) => w.Store.RecordUnlocks.Add(new RecordAccessUnlock
        {
            RecordAccessUnlockId = Guid.CreateVersion7(), OrganizationId = w.Org, FormRecordId = parent, AuthorityUserId = w.Owner, AuthenticatedSessionId = w.SessionOf(w.Owner).AuthenticatedSessionId,
            ChallengePolicyVersion = version, UnlockAuthorizationRevision = w.H.State.AuthorizationRevision, UnlockIssuedOn = DateTimeOffset.UtcNow, UnlockExpiresOn = DateTimeOffset.UtcNow.AddMinutes(15),
        });
        UnlockParent(1);

        await w.VerifyAsync(doc);
        Assert.True((await w.ReleaseAsync(doc)).Released);

        // The ancestor's challenge is rotated (and the caller unlocks the ancestor again): the document unlock no longer matches.
        challenge.ChallengePolicyVersion = 2;
        UnlockParent(2);
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(doc)).RefusalReasonCode);
        Assert.Null((await w.StateAsync(doc)).CallerUnlockExpiresOn);
        await w.VerifyAsync(doc);
        Assert.True((await w.ReleaseAsync(doc)).Released);
    }

    [Fact]
    public async Task ARecordSecurityPolicyChangeEndsTheDocumentUnlock()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        await w.VerifyAsync(doc);
        Assert.True((await w.ReleaseAsync(doc)).Released);

        // A new organization record security policy (no requirement change that would lock the record itself).
        var policy = new RecordSecurityPolicy
        {
            RecordSecurityPolicyId = Guid.CreateVersion7(), OrganizationId = w.Org, PolicyScopeName = RecordSecurityPolicyScopes.Organization,
            ChallengeRequirementName = RecordChallengeRequirements.Optional, DiscoveryModeName = RecordDiscoveryModes.AuthorizedListing, PolicyRevision = 1,
        };
        w.Store.RecordSecurityPolicies.Add(policy);
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(doc)).RefusalReasonCode);

        await w.VerifyAsync(doc);
        Assert.True((await w.ReleaseAsync(doc)).Released);

        // Any later revision of a policy ends it again.
        policy.PolicyRevision = 2;
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(doc)).RefusalReasonCode);
    }

    // ---- m-3 ----

    [Fact]
    public async Task ARecreatedLocalKeyNeverCountsACorrectPinAsAFailure()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();

        // K_pin is lost and recreated under the same name (new key bytes).
        w.PinMac.Inner = new LocalHmacProvider();
        await w.PinMac.Inner.ProvisionKeyAsync(w.Org, w.Key!.KeyPurposeName, w.Key.ProviderKeyName, Ct);

        foreach (var pin in new[] { W.Pin, W.WrongPin })
        {
            var refusal = await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(doc, pin));
            Assert.Equal((DocumentPinErrorCodes.PinServiceUnavailable, 503), (refusal.ErrorCode, refusal.HttpStatusCode));
        }

        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserDocumentWindow, w.Owner));
        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserDocumentConsecutive, w.Owner));
        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserOrganizationWindow, w.Owner));
        Assert.Empty(w.Audit(ContentService.DocumentPinVerificationFailedEvent));
        Assert.Equal(2, w.Audit(ContentService.DocumentPinKeyCheckFailedEvent).Count);
        Assert.Empty(w.Store.DocumentUnlocks);

        // No new verifier is created under a key that is not the proven one.
        Assert.Equal(DocumentPinErrorCodes.PinServiceUnavailable, await w.RefusedAsync(() => w.ChangePinAsync(doc)));
    }

    [Fact]
    public async Task AVaultStyleInvalidAnswerForTheKeyCheckIsUnavailableNotAFailedAttempt()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.PinMac.AnswerInvalid = true; // Vault Transit: valid=false for every MAC of the proven key

        Assert.Equal(DocumentPinErrorCodes.PinServiceUnavailable, await w.RefusedAsync(() => w.VerifyAsync(doc)));
        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserDocumentConsecutive, w.Owner));
        Assert.Single(w.Audit(ContentService.DocumentPinKeyCheckFailedEvent));

        // With the key check holding again, a wrong PIN is an ordinary counted failure.
        w.PinMac.AnswerInvalid = false;
        Assert.Equal(DocumentPinErrorCodes.PinFailed, await w.RefusedAsync(() => w.VerifyAsync(doc, W.WrongPin)));
        Assert.Equal(1, w.Failures(DocumentPinAttemptScopes.UserDocumentConsecutive, w.Owner));
        await w.VerifyAsync(doc);
    }

    // ---- m-4, m-5 ----

    [Fact]
    public async Task ARecomputationIsAppliedOnlyToTheVerifierItEvaluated()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.Allow(w.Other);
        w.PinMac.Inner.ProvisionKeyVersion(w.Key!.ProviderKeyName);
        w.Key.CurrentSigningKeyVersion = 2;

        var calls = w.Derivation.Calls;
        using var hold = new SemaphoreSlim(0);
        w.Derivation.Hold = hold;
        var first = Task.Run(() => w.VerifyAsync(doc));
        var second = Task.Run(() => w.VerifyAsync(doc, W.Pin, w.Other));
        await WaitUntilAsync(() => w.Derivation.Calls == calls + 2);
        hold.Release();
        await Task.WhenAny(first, second);
        hold.Release();
        await Task.WhenAll(first, second);
        w.Derivation.Hold = null;

        // Both evaluations matched under version 1 and re-computed; only the first re-computation is applied.
        Assert.Single(w.Audit(ContentService.DocumentPinVerifierRecomputedEvent));
        Assert.Equal(2, w.Registration(doc).PinProtectionKeyVersion);
        await w.VerifyAsync(doc);
    }

    [Fact]
    public async Task ARecomputationBelowARaisedMinimumIsNotApplied()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.PinMac.Inner.ProvisionKeyVersion(w.Key!.ProviderKeyName);
        w.Key.CurrentSigningKeyVersion = 2;

        var calls = w.Derivation.Calls;
        using var hold = new SemaphoreSlim(0);
        w.Derivation.Hold = hold;
        var verify = Task.Run(() => w.VerifyAsync(doc));
        await WaitUntilAsync(() => w.Derivation.Calls == calls + 1);

        // While the evaluation runs, the operator rotates again and raises the minimum to version 3 (a new catalogue entry).
        w.PinMac.Inner.ProvisionKeyVersion(w.Key.ProviderKeyName);
        var raised = new Domain.Features.Keys.IntegrityKeyRegistration
        {
            IntegrityKeyRegistrationId = w.Key.IntegrityKeyRegistrationId, OrganizationId = w.Org, KeyPurposeName = w.Key.KeyPurposeName, ProviderName = w.Key.ProviderName,
            ProviderKeyName = w.Key.ProviderKeyName, CurrentSigningKeyVersion = 3, MinimumVerificationKeyVersion = 3, KeyRegisteredOn = w.Key.KeyRegisteredOn, KeyModifiedOn = DateTimeOffset.UtcNow,
            KeyProvenOn = w.Key.KeyProvenOn,
        };
        w.Store.Keys.Remove(w.Key);
        w.Store.Keys.Add(raised);
        hold.Release();
        await verify; // the correct PIN still unlocks (it matched under the version current at phase 1)
        w.Derivation.Hold = null;

        Assert.Empty(w.Audit(ContentService.DocumentPinVerifierRecomputedEvent));
        Assert.Equal(1, w.Registration(doc).PinProtectionKeyVersion);
        Assert.Equal(DocumentPinErrorCodes.PinResetRequired, await w.RefusedAsync(() => w.VerifyAsync(doc)));
    }

    [Fact]
    public async Task ARecomputationThatCannotBeSignedLeavesATraceAndTheAttemptSucceeds()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.PinMac.Inner.ProvisionKeyVersion(w.Key!.ProviderKeyName);
        w.Key.CurrentSigningKeyVersion = 2;
        w.PinMac.SignDown = true;

        await w.VerifyAsync(doc);
        Assert.True((await w.ReleaseAsync(doc)).Released);
        Assert.Equal(1, w.Registration(doc).PinProtectionKeyVersion);
        Assert.Empty(w.Audit(ContentService.DocumentPinVerifierRecomputedEvent));
        Assert.Single(w.Audit(ContentService.DocumentPinVerifierRecomputeFailedEvent));
        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserDocumentConsecutive, w.Owner));

        w.PinMac.SignDown = false;
        await w.VerifyAsync(doc);
        Assert.Equal(2, w.Registration(doc).PinProtectionKeyVersion);
    }

    // ---- m-6, m-7 ----

    [Fact]
    public async Task APinChangeRecordsACrashedTenthFailureAsABlockBeforeResettingTheCounts()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.Allow(w.Other);
        await NineFailuresAsync(w, doc, w.Other);
        w.Derivation.Crash = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => w.VerifyAsync(doc, W.WrongPin, w.Other));
        w.Derivation.Crash = false;
        var consecutive = w.Store.DocumentPinAttempts.Single(a => a.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentConsecutive && a.AuthorityUserId == w.Other);
        consecutive.AttemptLastFailureOn -= ContentService.PinLimits.MaximumEvaluationTime + TimeSpan.FromSeconds(1);

        await w.ChangePinAsync(doc);
        Assert.NotNull(consecutive.UserDocumentBlockedOn);
        var command = w.Store.Commands.Last(c => c.CommandKindName == nameof(SecurityCommandKind.ChangeDocumentPin));
        Assert.Contains(w.Other.ToString("D"), command.CommandPayloadJson, StringComparison.Ordinal);
        Assert.Equal(DocumentPinErrorCodes.PinUserBlocked, await w.RefusedAsync(() => w.VerifyAsync(doc, W.OtherPin, w.Other)));
        await w.VerifyAsync(doc, W.OtherPin);
    }

    [Fact]
    public async Task TheNextCredentialRevisionIsAboveTheLineageMaximum()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        var registration = w.Registration(doc);
        Assert.Equal(1, registration.PinCredentialRevision);

        // A restore copy in the same lineage already holds credential revision 5.
        w.Store.DocumentRegistrations.Add(new DocumentSecurityRegistration
        {
            DocumentSecurityRegistrationId = Guid.CreateVersion7(), OrganizationId = w.Org, FormRecordId = w.Record, FileAttachmentId = Guid.CreateVersion7(),
            DocumentSecurityLevel = DocumentSecurityLevels.Protected, PinProtectionStateName = DocumentPinProtectionStateNames.Active, PinProtectionLineageId = registration.PinProtectionLineageId,
            RegistrationRevision = 1, PinCredentialRevision = 5, RegistrationCreatedOn = DateTimeOffset.UtcNow, RegistrationModifiedOn = DateTimeOffset.UtcNow,
        });

        await w.ChangePinAsync(doc);
        Assert.Equal(6, w.Registration(doc).PinCredentialRevision);
        await w.UnprotectAsync(doc);
        Assert.Equal(7, w.Registration(doc).PinCredentialRevision);
    }

    // ---- deviations 1 and 5 ----

    [Fact]
    public async Task AnIdempotentReplayWithADifferentPinIsAConflict()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        var first = await w.ChangePinAsync(doc, W.OtherPin, key: "change-replay");

        var conflict = await Assert.ThrowsAsync<AuthorityException>(() => w.ChangePinAsync(doc, W.WrongPin, expected: 1, key: "change-replay"));
        Assert.Equal((AuthorityErrorCodes.IdempotencyConflict, 409), (conflict.ErrorCode, conflict.HttpStatusCode));
        Assert.DoesNotContain(W.WrongPin, conflict.Message, StringComparison.Ordinal);

        // The same PIN replays the original outcome; the PIN never entered the digest.
        var replay = await w.ChangePinAsync(doc, W.OtherPin, expected: 1, key: "change-replay");
        Assert.Equal(first.CommandId, replay.CommandId);
        Assert.Single(w.Store.Commands, c => c.CommandKindName == nameof(SecurityCommandKind.ChangeDocumentPin));
        Assert.All(w.Store.Commands, c => Assert.DoesNotContain(W.OtherPin, Convert.ToHexString(c.CommandRequestDigest), StringComparison.Ordinal));

        // Each replay evaluation counts against the creation quota: the document's PIN, the change and the two replays.
        Assert.Equal(4, w.Failures(DocumentPinAttemptScopes.UserPinCreationWindow, w.Owner));
    }

    [Fact]
    public async Task AProtectReplayWithoutThePinIsAConflict()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync(DocumentSecurityLevels.Secured);
        await w.ProtectAsync(doc, W.Pin, key: "protect-replay");
        Assert.Equal(AuthorityErrorCodes.IdempotencyConflict, await w.RefusedAsync(() => w.ProtectAsync(doc, W.OtherPin, expected: 1, key: "protect-replay")));
        await w.ProtectAsync(doc, W.Pin, expected: 1, key: "protect-replay");
        await w.VerifyAsync(doc);
    }
}
