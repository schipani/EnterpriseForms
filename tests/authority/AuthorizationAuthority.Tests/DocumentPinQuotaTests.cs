using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using Xunit;
using W = AuthorizationAuthority.Tests.DocumentPinWorld;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a re-review N2 (owner-authorized 2026-12-09): one user cannot exhaust an organization-wide PIN budget and so deny others.
/// The organization's PIN-creation ceiling (200 per hour; new Protected uploads, ProtectDocument, ChangeDocumentPin and the PIN check of their
/// idempotent replays) was counted for every request, including those the user's own cap (20 per hour) refused, and owner commands and replays
/// commit their counters even when refused. Now the user's cap is checked first and only requests within it count against the organization
/// ceiling, so one user can use at most a tenth of it. Verification has no organization-wide counter: its throttles are per user, and a user at
/// any of their limits is refused before the shared hashing gate. Synthetic data only.
/// </summary>
public sealed class DocumentPinQuotaTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// One PIN creation by <paramref name="user"/> through the shared quota, committed whatever the outcome (as a rejected owner command or a
    /// refused replay is). True when admitted.
    /// </summary>
    private static async Task<bool> CreateOnceAsync(W w, Guid user)
    {
        await using var scope = await w.Store.BeginScopeAsync(Ct);
        try
        {
            await ContentService.RequirePinCreationQuotaAsync(scope, w.Org, user, DateTimeOffset.UtcNow, Ct);
            return true;
        }
        catch (AuthorityException ex)
        {
            Assert.Equal((DocumentPinErrorCodes.PinCreationLimit, 429), (ex.ErrorCode, ex.HttpStatusCode));
            return false;
        }
        finally
        {
            await scope.CommitAsync(Ct);
        }
    }

    private static int OrganizationCount(W w) => w.Failures(DocumentPinAttemptScopes.OrganizationPinCreationWindow, Guid.Empty);

    [Fact]
    public void TheOrganizationCeilingIsFarAboveOneUsersCap() =>
        Assert.True(ContentService.PinLimits.CreationsPerOrganization >= 10 * ContentService.PinLimits.CreationsPerUser);

    [Fact]
    public async Task OneUserRefusedOwnerCommandsNeverConsumeTheOrganizationBudget()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync(); // one creation
        await w.ChangePinAsync(doc, W.OtherPin, expected: 1, key: "quota-replay-key");
        var admitted = 2;
        for (var i = 0; i < 30; i++)
        {
            try
            {
                await w.ChangePinAsync(doc, i % 2 == 0 ? W.OtherPin : W.Pin);
                admitted++;
            }
            catch (AuthorityException ex)
            {
                Assert.Equal(DocumentPinErrorCodes.PinCreationLimit, ex.ErrorCode);
            }
        }

        // The user's cap bound: 20 admitted, the refused ones recorded as rejected commands (committed) but not counted for the organization.
        Assert.Equal(ContentService.PinLimits.CreationsPerUser, admitted);
        Assert.True(w.Store.Commands.Count(c => c.RejectionReasonCode == DocumentPinErrorCodes.PinCreationLimit) >= 10);
        Assert.Equal(ContentService.PinLimits.CreationsPerUser, OrganizationCount(w));

        // Refused replays of an owner PIN command (their PIN check counts against the quota and is committed even when refused) do not
        // consume the organization budget either.
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(DocumentPinErrorCodes.PinCreationLimit, await w.RefusedAsync(() => w.ChangePinAsync(doc, W.WrongPin, expected: 1, key: "quota-replay-key")));
        }

        Assert.Equal(ContentService.PinLimits.CreationsPerUser, OrganizationCount(w));
    }

    [Fact]
    public async Task OneUserAtTheirLimitCannotBlockAnotherUsersPinCreation()
    {
        var w = await W.CreateAsync();
        var attacker = w.AddUser();
        var victim = w.AddUser();

        // Far more requests than the organization ceiling, all by one user.
        var admitted = 0;
        for (var i = 0; i < ContentService.PinLimits.CreationsPerOrganization + 50; i++)
        {
            admitted += await CreateOnceAsync(w, attacker) ? 1 : 0;
        }

        Assert.Equal(ContentService.PinLimits.CreationsPerUser, admitted);
        Assert.Equal(ContentService.PinLimits.CreationsPerUser, OrganizationCount(w));
        Assert.True(await CreateOnceAsync(w, victim));
    }

    [Fact]
    public async Task TheOrganizationCeilingStillHoldsUnderManyUsers()
    {
        var w = await W.CreateAsync();
        var users = Enumerable.Range(0, ContentService.PinLimits.CreationsPerOrganization / ContentService.PinLimits.CreationsPerUser).Select(_ => w.AddUser()).ToList();
        foreach (var user in users)
        {
            for (var i = 0; i < ContentService.PinLimits.CreationsPerUser; i++)
            {
                Assert.True(await CreateOnceAsync(w, user));
            }
        }

        Assert.Equal(ContentService.PinLimits.CreationsPerOrganization, OrganizationCount(w));
        var late = w.AddUser();
        Assert.False(await CreateOnceAsync(w, late));
        Assert.False(await CreateOnceAsync(w, users[0]));

        // The fixed window elapses: everyone may create again.
        w.ElapseWindows();
        Assert.True(await CreateOnceAsync(w, late));
    }

    [Fact]
    public async Task ConcurrentCreationsNeverExceedEitherLimit()
    {
        var w = await W.CreateAsync();
        var users = Enumerable.Range(0, 12).Select(_ => w.AddUser()).ToList();
        var attempts = users.SelectMany(u => Enumerable.Repeat(u, 25)).ToList();
        var results = await Task.WhenAll(attempts.Select(u => Task.Run(async () => (User: u, Admitted: await CreateOnceAsync(w, u)))));

        Assert.Equal(ContentService.PinLimits.CreationsPerOrganization, results.Count(r => r.Admitted));
        Assert.All(users, u => Assert.InRange(results.Count(r => r.User == u && r.Admitted), 0, ContentService.PinLimits.CreationsPerUser));
    }

    [Fact]
    public async Task AUserAtTheirVerificationLimitCannotBlockAnotherUsersVerification()
    {
        // A single evaluation slot for the organization (the smallest hashing share) makes any hold by the limited user visible.
        var w = await W.CreateAsync(hashingConcurrency: 1, verifyRequestsPerMinute: 120);
        var doc = await w.AddDocumentAsync();
        var attacker = w.AddUser();
        var colleague = w.AddUser();
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(DocumentPinErrorCodes.PinFailed, await w.RefusedAsync(() => w.VerifyAsync(doc, W.WrongPin, attacker)));
        }

        // The attacker is locked out of PIN verification; a flood of further requests, in parallel with a colleague, never reaches the
        // shared hashing gate and never changes the colleague's counters.
        var derivations = w.Derivation.Calls;
        var flood = Enumerable.Range(0, 40).Select(_ => Task.Run(async () =>
        {
            var refusal = await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(doc, W.WrongPin, attacker));
            return refusal.ErrorCode;
        })).ToList();
        var colleagueUnlock = Task.Run(() => w.VerifyAsync(doc, W.Pin, colleague));
        Assert.All(await Task.WhenAll(flood), code => Assert.Contains(code, new[] { DocumentPinErrorCodes.PinLocked, AuthorityErrorCodes.RateLimited }));
        await colleagueUnlock;
        Assert.Equal(derivations + 1, w.Derivation.Calls);
        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserDocumentWindow, colleague));
        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserOrganizationWindow, colleague));
    }

    [Fact]
    public async Task AUsersCreationWindowFollowsTheOrganizationWindow()
    {
        var w = await W.CreateAsync();
        var first = w.AddUser();
        var user = w.AddUser();
        Assert.True(await CreateOnceAsync(w, first));
        var organization = w.Store.DocumentPinAttempts.Single(a => a.AttemptScopeName == DocumentPinAttemptScopes.OrganizationPinCreationWindow);

        // The user's own row is from an expired window with a count; the organization's window is current.
        w.Store.DocumentPinAttempts.Add(new AuthorizationAuthority.Domain.Features.DocumentSecurity.DocumentPinAttempt
        {
            DocumentPinAttemptId = Guid.CreateVersion7(),
            OrganizationId = w.Org,
            AttemptScopeName = DocumentPinAttemptScopes.UserPinCreationWindow,
            AuthorityUserId = user,
            PinProtectionLineageId = Guid.Empty,
            AttemptWindowStartedOn = organization.AttemptWindowStartedOn - TimeSpan.FromHours(2),
            AttemptFailureCount = 7,
            AttemptLastFailureOn = organization.AttemptWindowStartedOn - TimeSpan.FromHours(2),
            AttemptRowModifiedOn = organization.AttemptWindowStartedOn - TimeSpan.FromHours(2),
        });
        Assert.True(await CreateOnceAsync(w, user));
        var row = w.Store.DocumentPinAttempts.Single(a => a.AttemptScopeName == DocumentPinAttemptScopes.UserPinCreationWindow && a.AuthorityUserId == user);
        Assert.Equal(organization.AttemptWindowStartedOn, row.AttemptWindowStartedOn);
        Assert.Equal(1, row.AttemptFailureCount); // counted afresh from the expired window
    }

    [Fact]
    public async Task TheFirstOrganizationCeilingRefusalInAWindowJournalsOneNonSensitiveAlert()
    {
        var w = await W.CreateAsync();
        foreach (var user in Enumerable.Range(0, ContentService.PinLimits.CreationsPerOrganization / ContentService.PinLimits.CreationsPerUser).Select(_ => w.AddUser()))
        {
            for (var i = 0; i < ContentService.PinLimits.CreationsPerUser; i++)
            {
                Assert.True(await CreateOnceAsync(w, user));
            }
        }

        Assert.Empty(w.Audit(ContentService.DocumentPinCreationCeilingAlertEvent));
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(DocumentPinErrorCodes.PinCreationLimit, await w.RefusedAsync(() => w.RegisterAsync(w.NewIntent())));
        }

        var alert = Assert.Single(w.Audit(ContentService.DocumentPinCreationCeilingAlertEvent));
        Assert.DoesNotContain(W.Pin, alert.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.Contains("creation_window_started_on", alert.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.DoesNotContain(w.Store.DocumentIntents, x => x.IntentStateName == DocumentIntentStateNames.Open);

        // A new window raises a new alert.
        w.ElapseWindows();
        foreach (var user in Enumerable.Range(0, ContentService.PinLimits.CreationsPerOrganization / ContentService.PinLimits.CreationsPerUser).Select(_ => w.AddUser()))
        {
            for (var i = 0; i < ContentService.PinLimits.CreationsPerUser; i++)
            {
                Assert.True(await CreateOnceAsync(w, user));
            }
        }

        Assert.Equal(DocumentPinErrorCodes.PinCreationLimit, await w.RefusedAsync(() => w.RegisterAsync(w.NewIntent())));
        Assert.Equal(2, w.Audit(ContentService.DocumentPinCreationCeilingAlertEvent).Count);
    }

    [Fact]
    public async Task AReplayedPinIsCheckedOnlyWithinFiveMinutesOfTheOriginalCommand()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        var first = await w.ChangePinAsync(doc, W.OtherPin, key: "window-key");
        var replay = await w.ChangePinAsync(doc, W.OtherPin, expected: 1, key: "window-key");
        Assert.Equal(first.CommandId, replay.CommandId);

        var counted = w.Failures(DocumentPinAttemptScopes.UserPinCreationWindow, w.Owner);
        var command = w.Store.Commands.Single(c => c.CommandKindName == nameof(SecurityCommandKind.ChangeDocumentPin));
        command.CommandCreatedOn -= TimeSpan.FromMinutes(6);
        Assert.Equal(AuthorityErrorCodes.IdempotencyConflict, await w.RefusedAsync(() => w.ChangePinAsync(doc, W.OtherPin, expected: 1, key: "window-key")));
        Assert.Equal(counted, w.Failures(DocumentPinAttemptScopes.UserPinCreationWindow, w.Owner));
    }
}
