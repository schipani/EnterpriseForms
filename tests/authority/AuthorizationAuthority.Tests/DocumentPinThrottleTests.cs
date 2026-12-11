using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using Xunit;
using W = AuthorizationAuthority.Tests.DocumentPinWorld;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a throttling (§5.4): the atomic reservation before Argon2id, 5 failures → 15-minute lockout, 10 consecutive → a per-user
/// block lifted only by owner re-admission, no document-wide lockout (an alert only), the busy refusal that releases its reservation, the
/// verify-request rate and the PIN-creation quotas. Concurrency is made deterministic by holding derivations (the in-memory store has no
/// organization lock; atomicity under real concurrency is covered by the PostgreSQL tests).
/// </summary>
public sealed class DocumentPinThrottleTests
{
    [Fact]
    public async Task FiveFailuresLockTheUserOutOfTheDocumentWithRetryAfterEvenForTheCorrectPin()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(DocumentPinErrorCodes.PinFailed, await w.RefusedAsync(() => w.VerifyAsync(doc, W.WrongPin)));
        }

        var calls = w.Derivation.Calls;
        var locked = await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(doc));
        Assert.Equal((DocumentPinErrorCodes.PinLocked, 429), (locked.ErrorCode, locked.HttpStatusCode));
        Assert.InRange(locked.RetryAfterSeconds!.Value, 14 * 60, 15 * 60);
        Assert.Equal(calls, w.Derivation.Calls);
        Assert.Empty(w.Store.DocumentUnlocks);
        var state = await w.StateAsync(doc);
        Assert.NotNull(state.CallerLockedOutUntil);
        Assert.False(state.CallerBlocked);

        // After the lockout elapses the correct PIN works and clears the consecutive count.
        w.ElapseWindows();
        await w.VerifyAsync(doc);
        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserDocumentConsecutive, w.Owner));
    }

    [Fact]
    public async Task TenConsecutiveFailuresBlockOneUserOnlyAndOnlyAnOwnerReadmitsThem()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.Allow(w.Other);
        for (var round = 0; round < 2; round++)
        {
            for (var i = 0; i < 5; i++)
            {
                Assert.Equal(DocumentPinErrorCodes.PinFailed, await w.RefusedAsync(() => w.VerifyAsync(doc, W.WrongPin, w.Other)));
            }

            w.ElapseWindows();
        }

        var blocked = Assert.Single(w.Audit(ContentService.DocumentPinUserBlockedEvent));
        Assert.Contains(w.Other.ToString("D"), blocked.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.Equal(DocumentPinErrorCodes.PinUserBlocked, await w.RefusedAsync(() => w.VerifyAsync(doc, W.Pin, w.Other)));
        Assert.True((await w.StateAsync(doc, w.Other)).CallerBlocked);
        Assert.False((await w.StateAsync(doc, w.Other)).CanManagePin);

        // No document-wide lockout: the owner (another user) still unlocks the document.
        await w.VerifyAsync(doc);
        Assert.True((await w.ReleaseAsync(doc)).Released);

        // Only the record owner re-admits; the block, the consecutive count and the window are lifted for that one user.
        Assert.Equal(AuthorityErrorCodes.Forbidden, await w.RefusedAsync(() => w.ReadmitAsync(doc, w.Other, user: w.Other)));
        Assert.Equal(DocumentPinErrorCodes.UserNotBlocked, await w.RefusedAsync(() => w.ReadmitAsync(doc, w.Owner)));
        await w.ReadmitAsync(doc, w.Other);
        Assert.Equal(DocumentUnlockRevocationReasons.UserReadmitted, Assert.Single(w.Store.DocumentUnlocks).UnlockRevocationReason);
        Assert.False((await w.StateAsync(doc, w.Other)).CallerBlocked);
        await w.VerifyAsync(doc, W.Pin, w.Other);
        Assert.True((await w.ReleaseAsync(doc, user: w.Other)).Released);
    }

    [Fact]
    public async Task ABlockIsPerDocumentLineageAndSurvivesAPinChange()
    {
        var w = await W.CreateAsync();
        var first = await w.AddDocumentAsync(fill: 5);
        var second = await w.AddDocumentAsync(fill: 6);
        w.Allow(w.Other);
        for (var round = 0; round < 2; round++)
        {
            for (var i = 0; i < 5; i++)
            {
                await w.RefusedAsync(() => w.VerifyAsync(first, W.WrongPin, w.Other));
            }

            w.ElapseWindows();
        }

        // The block is for the first document only; the second document is unaffected for the same user.
        await w.VerifyAsync(second, W.Pin, w.Other);

        // A PIN change resets counts and lockouts but never lifts a block (§5.6).
        await w.ChangePinAsync(first);
        Assert.Equal(DocumentPinErrorCodes.PinUserBlocked, await w.RefusedAsync(() => w.VerifyAsync(first, W.OtherPin, w.Other)));
    }

    [Fact]
    public async Task ConcurrentGuessesNeverExceedTheBudgetBecauseEachIsReservedBeforeEvaluation()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.Allow(w.Other);
        var calls = w.Derivation.Calls;
        using var hold = new SemaphoreSlim(0);
        w.Derivation.Hold = hold;
        var inFlight = new List<Task<DocumentUnlockResult>>();
        for (var i = 0; i < 5; i++)
        {
            inFlight.Add(Task.Run(() => w.VerifyAsync(doc, W.WrongPin, w.Other)));
            await WaitUntilAsync(() => w.Derivation.Calls == calls + i + 1);
        }

        // Five evaluations in flight, each already counted: a sixth guess (even the correct PIN) is locked before any evaluation.
        Assert.Equal(5, w.Failures(DocumentPinAttemptScopes.UserDocumentWindow, w.Other));
        Assert.Equal(DocumentPinErrorCodes.PinLocked, await w.RefusedAsync(() => w.VerifyAsync(doc, W.Pin, w.Other)));
        Assert.Equal(calls + 5, w.Derivation.Calls);

        // Release the evaluations one at a time (so the in-memory store sees one writer at a time).
        while (inFlight.Count > 0)
        {
            hold.Release();
            var done = await Task.WhenAny(inFlight);
            inFlight.Remove(done);
            Assert.Equal(DocumentPinErrorCodes.PinFailed, (await Assert.ThrowsAsync<AuthorityException>(() => done)).ErrorCode);
        }

        w.Derivation.Hold = null;
        Assert.Equal(5, w.Failures(DocumentPinAttemptScopes.UserDocumentWindow, w.Other));
        Assert.Equal(5, w.Failures(DocumentPinAttemptScopes.UserDocumentConsecutive, w.Other));
        Assert.Equal(DocumentPinErrorCodes.PinLocked, await w.RefusedAsync(() => w.VerifyAsync(doc, W.Pin, w.Other)));
        Assert.Empty(w.Store.DocumentUnlocks);
    }

    [Fact]
    public async Task ABusyHashingShareRefusesWith503AndReleasesTheReservation()
    {
        var w = await W.CreateAsync(hashingConcurrency: 2, hashingWaitMilliseconds: 50);
        var doc = await w.AddDocumentAsync();
        w.Allow(w.Other);
        Assert.Equal(1, w.HashingGate.OrganizationShare);
        var calls = w.Derivation.Calls;
        using var hold = new SemaphoreSlim(0);
        w.Derivation.Hold = hold;
        var owner = Task.Run(() => w.VerifyAsync(doc));
        await WaitUntilAsync(() => w.Derivation.Calls == calls + 1);

        var busy = await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(doc, W.WrongPin, w.Other));
        Assert.Equal((DocumentPinErrorCodes.PinServiceBusy, 503, 1), (busy.ErrorCode, busy.HttpStatusCode, busy.RetryAfterSeconds));
        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserDocumentWindow, w.Other));
        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserDocumentConsecutive, w.Other));
        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserOrganizationWindow, w.Other));
        Assert.Empty(w.Audit(ContentService.DocumentPinVerificationFailedEvent));

        hold.Release();
        await owner;
        w.Derivation.Hold = null;
        Assert.True((await w.ReleaseAsync(doc)).Released);
    }

    [Fact]
    public async Task TheVerifyRequestRateIsLimitedPerUser()
    {
        var w = await W.CreateAsync(verifyRequestsPerMinute: 3);
        var doc = await w.AddDocumentAsync();
        for (var i = 0; i < 3; i++)
        {
            await w.VerifyAsync(doc);
        }

        var calls = w.Derivation.Calls;
        var limited = await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(doc));
        Assert.Equal((AuthorityErrorCodes.RateLimited, 429), (limited.ErrorCode, limited.HttpStatusCode));
        Assert.NotNull(limited.RetryAfterSeconds);
        Assert.Equal(calls, w.Derivation.Calls);

        // Another user has their own rate.
        w.Allow(w.Other);
        await w.VerifyAsync(doc, W.Pin, w.Other);
    }

    [Fact]
    public async Task TheOrganizationWindowLocksAUserAcrossDocuments()
    {
        var w = await W.CreateAsync();
        var docs = new List<Guid>();
        for (var i = 0; i < 7; i++)
        {
            docs.Add(await w.AddDocumentAsync(fill: (byte)(20 + i)));
        }

        w.Allow(w.Other);
        var failures = 0;
        foreach (var doc in docs)
        {
            for (var i = 0; i < 5 && failures < 30; i++, failures++)
            {
                Assert.Equal(DocumentPinErrorCodes.PinFailed, await w.RefusedAsync(() => w.VerifyAsync(doc, W.WrongPin, w.Other)));
            }
        }

        // Thirty failures across documents within the hour: the user is locked out of every Protected document of the organization.
        Assert.Equal(DocumentPinErrorCodes.PinLocked, await w.RefusedAsync(() => w.VerifyAsync(docs[^1], W.Pin, w.Other)));
        await w.VerifyAsync(docs[^1]);
    }

    [Fact]
    public async Task ManyUsersGuessingOneDocumentRaiseAnAlertButNeverLockTheDocument()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        var users = new[] { w.AddUser(), w.AddUser(), w.AddUser() };
        foreach (var user in users)
        {
            for (var i = 0; i < 5; i++)
            {
                await w.RefusedAsync(() => w.VerifyAsync(doc, W.WrongPin, user));
            }
        }

        w.ElapseWindows();
        for (var i = 0; i < 5; i++)
        {
            await w.RefusedAsync(() => w.VerifyAsync(doc, W.WrongPin, users[0]));
        }

        Assert.Single(w.Audit(ContentService.DocumentPinGuessingAlertEvent));
        await w.VerifyAsync(doc);
        Assert.True((await w.ReleaseAsync(doc)).Released);
    }

    [Fact]
    public async Task PinCreationIsLimitedPerUserAndPerOrganization()
    {
        var w = await W.CreateAsync();
        for (var i = 0; i < 20; i++)
        {
            await w.RegisterAsync(w.NewIntent());
        }

        var calls = w.Derivation.Calls;
        var limited = await Assert.ThrowsAsync<AuthorityException>(() => w.RegisterAsync(w.NewIntent()));
        Assert.Equal((DocumentPinErrorCodes.PinCreationLimit, 429), (limited.ErrorCode, limited.HttpStatusCode));
        Assert.NotNull(limited.RetryAfterSeconds);
        Assert.Equal(calls, w.Derivation.Calls);

        // The organization quota (200 per hour) applies to every user.
        var org = await W.CreateAsync();
        org.Store.DocumentPinAttempts.Add(new DocumentPinAttempt
        {
            DocumentPinAttemptId = Guid.CreateVersion7(), OrganizationId = org.Org, AttemptScopeName = DocumentPinAttemptScopes.OrganizationPinCreationWindow, AuthorityUserId = Guid.Empty,
            PinProtectionLineageId = Guid.Empty, AttemptWindowStartedOn = DateTimeOffset.UtcNow, AttemptFailureCount = 200, AttemptRowModifiedOn = DateTimeOffset.UtcNow,
        });
        Assert.Equal(DocumentPinErrorCodes.PinCreationLimit, await org.RefusedAsync(() => org.RegisterAsync(org.NewIntent())));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting for the held evaluations");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}
