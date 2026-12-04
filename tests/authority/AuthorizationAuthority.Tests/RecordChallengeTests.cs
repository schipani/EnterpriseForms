using System.Security.Cryptography;
using System.Text;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Authorization;
using AuthorizationAuthority.Application.Features.RecordChallenges;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.RecordChallenges;
using AuthorizationAuthority.Infrastructure.Signing;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C15 (CLAUDE.md §4C.5, §4C.9; SEC-16, SIM-31/32): record access challenges — Argon2id hashing, passphrase rules, owner-only
/// management with step-up, concealment before evaluation, durable throttling, session/policy/revision-bound unlocks and the content gate
/// in the permission check, projection verification, history, prepare and exports.
/// </summary>
public sealed class RecordChallengeTests
{
    private const string Secret = "correct horse battery staple";
    private const string OtherSecret = "another long passphrase";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- hashing and rules ----

    [Fact]
    public void Argon2idHashesWithRandomSaltVersionedParametersAndConstantTimeVerification()
    {
        var hasher = new Argon2idChallengeSecretHasher();
        var first = hasher.Hash(Secret);
        var second = hasher.Hash(Secret);

        Assert.Equal((32, 16, 1), (first.SecretHash.Length, first.HashSalt.Length, first.ParametersVersion));
        Assert.NotEqual(first.HashSalt, second.HashSalt);
        Assert.NotEqual(first.SecretHash, second.SecretHash);
        Assert.True(hasher.Verify(Secret, first.SecretHash, first.HashSalt, 1));
        Assert.False(hasher.Verify(OtherSecret, first.SecretHash, first.HashSalt, 1));
        Assert.False(hasher.Verify(Secret, first.SecretHash, first.HashSalt, 2)); // unknown parameter version: never a match
        Assert.False(hasher.Verify(Secret, first.SecretHash.AsSpan(0, 31).ToArray(), first.HashSalt, 1)); // malformed stored hash
    }

    [Fact]
    public void PassphraseRulesNormalizeToNfcAndBoundTheLength()
    {
        Assert.Null(RecordChallengeSecretRules.NormalizeValid(null));
        Assert.Null(RecordChallengeSecretRules.NormalizeValid(new string('a', 11)));
        Assert.NotNull(RecordChallengeSecretRules.NormalizeValid(new string('a', 12)));
        Assert.NotNull(RecordChallengeSecretRules.NormalizeValid(new string('a', 256)));
        Assert.Null(RecordChallengeSecretRules.NormalizeValid(new string('a', 257)));
        Assert.Null(RecordChallengeSecretRules.NormalizeValid(new string(' ', 12)));
        Assert.Null(RecordChallengeSecretRules.NormalizeValid("\uD800" + new string('a', 20))); // lone surrogate
        var decomposed = string.Concat(Enumerable.Repeat("é", 12));
        var composed = string.Concat(Enumerable.Repeat("é", 12));
        Assert.Equal(composed, RecordChallengeSecretRules.NormalizeValid(decomposed));
        Assert.Equal(composed, RecordChallengeSecretRules.NormalizePresented(decomposed));
        Assert.Null(RecordChallengeSecretRules.NormalizePresented(new string('a', RecordChallengeSecretRules.MaximumPresentedLength + 1)));
    }

    [Fact]
    public void RequestRecordsNeverPrintThePassphrase()
    {
        var configure = new ConfigureRecordChallengeRequest(Guid.CreateVersion7(), RecordChallengeActions.Enable, Secret, 15, null, "marker");
        var verify = new VerifyRecordChallengeRequest(Guid.CreateVersion7(), Secret);
        Assert.DoesNotContain(Secret, configure.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, verify.ToString(), StringComparison.Ordinal);
    }

    // ---- management ----

    [Fact]
    public async Task C17AFrozenOrganizationRefusesChallengeChangesButStillVerifiesAndAnotherOrganizationsFreezeChangesNothing()
    {
        using var w = new World();
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        w.W.State.OrganizationWriteFenceEnabled = true; // the offboarding freeze of this organization
        Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, (await Assert.ThrowsAsync<AuthorityException>(() => w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Rotate, "another long enough passphrase", expected: 1))).ErrorCode);
        Assert.Equal(AuthorityErrorCodes.OrganizationWriteFrozen, (await Assert.ThrowsAsync<AuthorityException>(() => w.Service.RevokeUnlocksAsync(w.Actor(w.W.Owner), w.Record, new RevokeRecordUnlocksRequest(w.W.Org, HumanCommandMarker), Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.NotNull(await w.VerifyAsync(w.W.Owner, Secret)); // verification is a read gate, never fenced

        // Only the organization's own fence counts: another organization's freeze leaves this one writable.
        w.W.State.OrganizationWriteFenceEnabled = false;
        w.W.Store.Organizations.Single(o => o.OrganizationId == w.W.OtherOrg).OrganizationWriteFenceEnabled = true;
        Assert.False((await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Disable, null, expected: 1)).IsChallengeEnabled);
    }

    [Fact]
    public async Task OnlyTheOwnerWithStepUpManagesTheChallengeAndNothingSecretIsStoredOrJournaled()
    {
        using var w = new World();
        w.W.Allow(ResourceTypeNames.FormRecord, w.Record, "discover", w.W.Reader);

        var stranger = await Assert.ThrowsAsync<AuthorityException>(() => w.ConfigureAsync(w.W.Other, RecordChallengeActions.Enable, Secret));
        Assert.Equal((AuthorityErrorCodes.NotFound, 404), (stranger.ErrorCode, stranger.HttpStatusCode));
        var reader = await Assert.ThrowsAsync<AuthorityException>(() => w.ConfigureAsync(w.W.Reader, RecordChallengeActions.Enable, Secret));
        Assert.Equal((AuthorityErrorCodes.Forbidden, 403), (reader.ErrorCode, reader.HttpStatusCode));
        var noStepUp = await Assert.ThrowsAsync<AuthorityException>(() => w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret, stepUp: null));
        Assert.Equal(AuthorityErrorCodes.StepUpRequired, noStepUp.ErrorCode);
        var weak = await Assert.ThrowsAsync<AuthorityException>(() => w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, "too short"));
        Assert.Equal((RecordChallengeErrorCodes.SecretInvalid, 422), (weak.ErrorCode, weak.HttpStatusCode));
        Assert.DoesNotContain("too short", weak.Message, StringComparison.Ordinal);
        Assert.Empty(w.W.Store.RecordChallenges);

        var state = await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        Assert.True(state.IsChallengeEnabled);
        Assert.Equal((RecordChallengeTypes.Passphrase, 1L, 15, true), (state.ChallengeTypeName, state.ChallengePolicyVersion, state.UnlockLifetimeMinutes, state.CanManageChallenge));

        var stored = Assert.Single(w.W.Store.RecordChallenges);
        Assert.Equal((32, 16, 1), (stored.ChallengeSecretHash.Length, stored.ChallengeHashSalt.Length, stored.ChallengeHashParametersVersion));
        var secretBytes = Encoding.UTF8.GetBytes(Secret);
        Assert.False(Contains(stored.ChallengeSecretHash, secretBytes) || Contains(stored.ChallengeHashSalt, secretBytes) || Contains(stored.LastConfigureRequestDigest!, secretBytes));
        Assert.DoesNotContain(Secret, stored.LastConfigureIdempotencyKey!, StringComparison.Ordinal);
        Assert.Contains(w.W.Store.Journal, j => j.JournalEventKind == RecordChallengeJournalKinds.Enabled);
        Assert.All(w.W.Store.Journal, j =>
        {
            Assert.DoesNotContain(Secret, j.JournalEventBodyJson, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToBase64String(stored.ChallengeSecretHash), j.JournalEventBodyJson, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToBase64String(stored.ChallengeHashSalt), j.JournalEventBodyJson, StringComparison.Ordinal);
        });
        Assert.Equal(7, w.W.State.AuthorizationRevision); // never a security command
    }

    [Fact]
    public async Task ConfigureReplaysDeterministicallyAndRefusesConflicts()
    {
        using var w = new World();
        var enabled = await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret, key: "enable-key-1");

        var replay = await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret, key: "enable-key-1");
        Assert.Equal(enabled.ChallengePolicyVersion, replay.ChallengePolicyVersion);
        var otherSecret = await Assert.ThrowsAsync<AuthorityException>(() => w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, OtherSecret, key: "enable-key-1"));
        Assert.Equal(AuthorityErrorCodes.IdempotencyConflict, otherSecret.ErrorCode);
        var again = await Assert.ThrowsAsync<AuthorityException>(() => w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret, key: "enable-key-2"));
        Assert.Equal((RecordChallengeErrorCodes.VersionConflict, 409), (again.ErrorCode, again.HttpStatusCode));
        var stale = await Assert.ThrowsAsync<AuthorityException>(() => w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Rotate, OtherSecret, expected: 0));
        Assert.Equal(RecordChallengeErrorCodes.VersionConflict, stale.ErrorCode);

        await w.VerifyAsync(w.W.Owner, Secret); // C15 outstanding (OD-AI-4): changing the passphrase needs the caller's unlock
        var rotated = await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Rotate, OtherSecret, expected: 1, lifetime: 30);
        Assert.Equal((2L, 30), (rotated.ChallengePolicyVersion, rotated.UnlockLifetimeMinutes));
        await w.VerifyAsync(w.W.Owner, OtherSecret);
        var disabled = await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Disable, null, expected: 2);
        Assert.False(disabled.IsChallengeEnabled);
        Assert.Equal(3, disabled.ChallengePolicyVersion);
        var stored = Assert.Single(w.W.Store.RecordChallenges);
        Assert.Empty(stored.ChallengeSecretHash); // the old hash is not retained after Disable
        Assert.Empty(stored.ChallengeHashSalt);
    }

    // ---- verification ----

    [Fact]
    public async Task VerifyWithoutAccessIsConcealedAndNeverEvaluatesThePassphrase()
    {
        using var w = new World();
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        var calls = w.Hasher.Calls;

        var refused = await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Other, Secret));

        Assert.Equal((AuthorityErrorCodes.NotFound, 404), (refused.ErrorCode, refused.HttpStatusCode));
        Assert.Equal(calls, w.Hasher.Calls);
        Assert.Empty(w.W.Store.RecordChallengeAttempts);
    }

    [Fact]
    public async Task VerifyWithoutALiveSessionFailsGenericallyWithoutHashing()
    {
        using var w = new World();
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        var calls = w.Hasher.Calls;

        var noSession = await Assert.ThrowsAsync<AuthorityException>(() => w.Service.VerifyAsync(ExportWorld.Actor(w.W.Owner), w.Record, new VerifyRecordChallengeRequest(w.W.Org, Secret), Guid.CreateVersion7(), Ct));
        Assert.Equal((RecordChallengeErrorCodes.Failed, 403), (noSession.ErrorCode, noSession.HttpStatusCode));
        w.SessionOf(w.W.Owner).SessionRevokedOn = w.Clock.GetUtcNow();
        var revoked = await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Owner, Secret));
        Assert.Equal(RecordChallengeErrorCodes.Failed, revoked.ErrorCode);
        Assert.Equal(calls, w.Hasher.Calls);
        Assert.Empty(w.W.Store.RecordUnlocks);
    }

    [Fact]
    public async Task FiveFailuresLockTheUserOnTheRecordUntilTheLockoutExpires()
    {
        using var w = new World();
        w.W.Allow(ResourceTypeNames.FormRecord, w.Record, "discover", w.W.Reader); // a share recipient reaches the record through discover
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(RecordChallengeErrorCodes.Failed, (await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Reader, OtherSecret))).ErrorCode);
        }

        var calls = w.Hasher.Calls;
        var locked = await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Reader, Secret));
        Assert.Equal((RecordChallengeErrorCodes.Locked, 429, true), (locked.ErrorCode, locked.HttpStatusCode, locked.Retryable));
        Assert.InRange(locked.RetryAfterSeconds!.Value, 1, 900);
        Assert.Equal(calls, w.Hasher.Calls); // a locked attempt is never evaluated
        Assert.NotNull((await w.StateAsync(w.W.Reader)).CallerLockedOutUntil);
        Assert.Contains(w.W.Store.Journal, j => j.JournalEventKind == RecordChallengeJournalKinds.LockedOut);

        // The owner is a different user: not locked by the reader's failures.
        Assert.NotNull(await w.VerifyAsync(w.W.Owner, Secret));

        w.Clock.Advance(RecordChallengeService.LockoutDuration + TimeSpan.FromSeconds(1));
        var unlocked = await w.VerifyAsync(w.W.Reader, Secret);
        Assert.True(unlocked.UnlockExpiresOn > w.Clock.GetUtcNow());
    }

    [Fact]
    public async Task ASuccessResetsTheUsersCounter()
    {
        using var w = new World();
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        for (var i = 0; i < 4; i++)
        {
            await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Owner, OtherSecret));
        }

        await w.VerifyAsync(w.W.Owner, Secret);
        Assert.Equal(0, w.W.Store.RecordChallengeAttempts.Single(a => a.AttemptScopeName == RecordChallengeAttemptScopes.UserRecord).FailedAttemptCount);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(RecordChallengeErrorCodes.Failed, (await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Owner, OtherSecret))).ErrorCode);
        }

        Assert.NotNull(await w.VerifyAsync(w.W.Owner, Secret));
    }

    [Fact]
    public async Task TwentyFailuresOnARecordLockEveryoneOutOfIt()
    {
        using var w = new World();
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        var users = Enumerable.Range(0, 5).Select(_ => Guid.CreateVersion7()).ToList();
        foreach (var user in users)
        {
            w.W.AddUser(w.W.Org, user);
            w.W.Allow(ResourceTypeNames.FormRecord, w.Record, "discover", user);
        }

        foreach (var user in users.Take(4))
        {
            for (var i = 0; i < 5; i++)
            {
                await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(user, OtherSecret));
            }
        }

        var locked = await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(users[4], Secret));
        Assert.Equal(RecordChallengeErrorCodes.Locked, locked.ErrorCode);
        Assert.Equal(RecordChallengeErrorCodes.Locked, (await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Owner, Secret))).ErrorCode);
        w.Clock.Advance(RecordChallengeService.LockoutDuration + TimeSpan.FromSeconds(1));
        Assert.NotNull(await w.VerifyAsync(users[4], Secret));
    }

    [Fact]
    public async Task TheRealArgon2idPathAcceptsTheNfcEquivalentPassphrase()
    {
        using var w = new World(new Argon2idChallengeSecretHasher());
        var composed = "café au lait très chaud";
        var decomposed = "café au lait très chaud";
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, composed);

        Assert.NotNull(await w.VerifyAsync(w.W.Owner, decomposed));
        Assert.Equal(RecordChallengeErrorCodes.Failed, (await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Owner, "cafe au lait tres chaud"))).ErrorCode);
    }

    // ---- the gate in the permission check ----

    [Fact]
    public async Task ContentActionsNeedTheCallersOwnUnlockInTheSameSessionAfterThePermissionWasAllowed()
    {
        using var w = new World();
        var item = w.Facts.Items[0].ItemId;
        w.W.Allow(ResourceTypeNames.FormRecord, w.Record, "edit", w.W.Owner);
        w.W.Allow(ResourceTypeNames.FieldItem, item, "read", w.W.Owner);
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);

        Assert.Equal(RecordChallengeGate.ChallengeRequired, (await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, w.Record, RequestedAction.Read)).DenialReasonCode);
        Assert.Equal(RecordChallengeGate.ChallengeRequired, (await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, w.Record, RequestedAction.Edit)).DenialReasonCode);
        Assert.Equal(RecordChallengeGate.ChallengeRequired, (await w.CheckAsync(w.W.Owner, ResourceKind.FieldItem, item, RequestedAction.Read)).DenialReasonCode);
        Assert.True((await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, w.Record, RequestedAction.Discover)).Allowed); // discover is never gated
        // While challenges exist, an item whose record the identity registry cannot name is never released (fail closed).
        var unregistered = Guid.CreateVersion7();
        w.W.Allow(ResourceTypeNames.FieldItem, unregistered, "read", w.W.Owner);
        Assert.Equal(AuthorityErrorCodes.ResourceNotRegistered, (await w.CheckAsync(w.W.Owner, ResourceKind.FieldItem, unregistered, RequestedAction.Read)).DenialReasonCode);
        // A caller without the permission is denied as before: the challenge is never revealed to it.
        Assert.Equal(AuthorityErrorCodes.Forbidden, (await w.CheckAsync(w.W.Other, ResourceKind.FormRecord, w.Record, RequestedAction.Read)).DenialReasonCode);

        var result = await w.VerifyAsync(w.W.Owner, Secret);
        var issued = w.Clock.GetUtcNow();
        Assert.Equal(issued.AddTicks(-(issued.Ticks % TimeSpan.TicksPerMicrosecond)).AddMinutes(15), result.UnlockExpiresOn); // stored (microsecond) precision
        Assert.Equal(result.UnlockExpiresOn, Assert.Single(w.W.Store.RecordUnlocks).UnlockExpiresOn);
        var unlock = Assert.Single(w.W.Store.RecordUnlocks);
        Assert.Equal((w.W.Owner, w.SessionOf(w.W.Owner).AuthenticatedSessionId, 1L, 7L), (unlock.AuthorityUserId, unlock.AuthenticatedSessionId, unlock.ChallengePolicyVersion, unlock.UnlockAuthorizationRevision));
        Assert.True((await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, w.Record, RequestedAction.Read)).Allowed);
        Assert.True((await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, w.Record, RequestedAction.Edit)).Allowed);
        Assert.True((await w.CheckAsync(w.W.Owner, ResourceKind.FieldItem, item, RequestedAction.Read)).Allowed);
        Assert.Equal(unlock.UnlockExpiresOn, (await w.StateAsync(w.W.Owner)).CallerUnlockExpiresOn);

        // Another session of the same user, or no session at all, holds no unlock.
        var other = w.W.NewSession(w.W.Owner);
        Assert.Equal(RecordChallengeGate.ChallengeRequired, (await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, w.Record, RequestedAction.Read, other)).DenialReasonCode);
        Assert.Equal(RecordChallengeGate.ChallengeRequired, (await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, w.Record, RequestedAction.Read, session: string.Empty)).DenialReasonCode);
    }

    [Fact]
    public async Task RotationDisableRevocationSessionLossRevisionChangeAndExpiryEndTheUnlock()
    {
        using var w = new World();
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        async Task<bool> ReadAsync() => (await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, w.Record, RequestedAction.Read)).Allowed;

        await w.VerifyAsync(w.W.Owner, Secret);
        Assert.True(await ReadAsync());
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Rotate, OtherSecret);
        Assert.False(await ReadAsync());
        Assert.All(w.W.Store.RecordUnlocks, u => Assert.Equal(RecordUnlockRevocationReasons.ChallengeRotated, u.UnlockRevocationReason));

        await w.VerifyAsync(w.W.Owner, OtherSecret);
        Assert.True(await ReadAsync());
        await w.Service.RevokeUnlocksAsync(w.Actor(w.W.Owner), w.Record, new RevokeRecordUnlocksRequest(w.W.Org, HumanCommandMarker), Guid.CreateVersion7(), Ct);
        Assert.False(await ReadAsync());

        await w.VerifyAsync(w.W.Owner, OtherSecret);
        w.W.Store.RecordUnlocks.Single(u => u.UnlockRevokedOn is null).UnlockAuthorizationRevision = 6; // issued before a share/ownership/team change
        Assert.False(await ReadAsync());

        await w.VerifyAsync(w.W.Owner, OtherSecret);
        w.W.Store.RecordUnlocks.Single(u => u.UnlockRevokedOn is null && u.UnlockAuthorizationRevision == 7).UnlockExpiresOn = DateTimeOffset.UtcNow.AddSeconds(-1);
        Assert.False(await ReadAsync());

        await w.VerifyAsync(w.W.Owner, OtherSecret);
        Assert.True(await ReadAsync());
        w.SessionOf(w.W.Owner).SessionRevokedOn = DateTimeOffset.UtcNow; // logout, replacement or membership disabled
        Assert.False(await ReadAsync());

        w.W.Store.Sessions.Remove(w.SessionOf(w.W.Owner));
        w.W.Sessions[w.W.Owner] = Convert.FromBase64String(w.W.NewSession(w.W.Owner));
        await w.VerifyAsync(w.W.Owner, OtherSecret); // C15 outstanding (OD-AI-4): disabling needs the caller's unlock in this session
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Disable, null);
        Assert.True(await ReadAsync()); // no enabled challenge: nothing is gated
    }

    // ---- C15 review B1: a parent's challenge protects its descendants (parent->effective_owner) ----

    [Fact]
    public async Task AChildIsLockedWhileAnyChallengedAncestorIsNotUnlockedAndItsOwnChallengeStillNeedsItsOwnUnlock()
    {
        using var w = new World();
        var child = w.W.AddRecord(w.W.FormB, parent: w.Record);
        var grandchild = w.W.AddRecord(w.W.FormB, parent: child.FormRecordId);
        var childItem = child.Items[0].ItemId;
        w.W.Allow(ResourceTypeNames.FieldItem, childItem, "read", w.W.Owner); // parent_record->effective_owner
        w.W.Allow(ResourceTypeNames.FormRecord, child.FormRecordId, "transfer_ownership", w.W.Owner);
        async Task<string?> DenialAsync(Guid record) => (await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, record, RequestedAction.Read)).DenialReasonCode;

        Assert.Null(await DenialAsync(child.FormRecordId)); // nothing challenged yet
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);

        Assert.Equal(RecordChallengeGate.ChallengeRequired, await DenialAsync(child.FormRecordId));
        Assert.Equal(RecordChallengeGate.ChallengeRequired, await DenialAsync(grandchild.FormRecordId));
        Assert.Equal(RecordChallengeGate.ChallengeRequired, (await w.CheckAsync(w.W.Owner, ResourceKind.FieldItem, childItem, RequestedAction.Read)).DenialReasonCode);
        Assert.True((await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, child.FormRecordId, RequestedAction.Discover)).Allowed); // discover is never gated

        // The ancestor's unlock covers its descendants.
        await w.VerifyAsync(w.W.Owner, Secret);
        Assert.Null(await DenialAsync(child.FormRecordId));
        Assert.Null(await DenialAsync(grandchild.FormRecordId));
        Assert.True((await w.CheckAsync(w.W.Owner, ResourceKind.FieldItem, childItem, RequestedAction.Read)).Allowed);

        // The child's own challenge still needs the child's own unlock (for the child and, below it, the grandchild).
        await w.Service.ConfigureAsync(w.Actor(w.W.Owner), child.FormRecordId, new ConfigureRecordChallengeRequest(w.W.Org, RecordChallengeActions.Enable, OtherSecret, null, null, HumanCommandMarker), "child-key", Guid.CreateVersion7(), Ct);
        Assert.Equal(RecordChallengeGate.ChallengeRequired, await DenialAsync(child.FormRecordId));
        Assert.Equal(RecordChallengeGate.ChallengeRequired, await DenialAsync(grandchild.FormRecordId));
        Assert.Null(await DenialAsync(w.Record));
        await w.Service.VerifyAsync(w.Actor(w.W.Owner), child.FormRecordId, new VerifyRecordChallengeRequest(w.W.Org, OtherSecret), Guid.CreateVersion7(), Ct);
        Assert.Null(await DenialAsync(child.FormRecordId));
        Assert.Null(await DenialAsync(grandchild.FormRecordId));

        // Revoking the parent's unlocks locks the whole subtree again, even though the child is unlocked.
        await w.Service.RevokeUnlocksAsync(w.Actor(w.W.Owner), w.Record, new RevokeRecordUnlocksRequest(w.W.Org, HumanCommandMarker), Guid.CreateVersion7(), Ct);
        Assert.Equal(RecordChallengeGate.ChallengeRequired, await DenialAsync(child.FormRecordId));
        Assert.Equal(RecordChallengeGate.ChallengeRequired, await DenialAsync(grandchild.FormRecordId));

        // A removed parent edge no longer carries the parent's challenge.
        w.W.Store.Edges.Single(e => e.RelationshipName == "parent" && e.ResourceEntityId == child.FormRecordId).RemovedBySecurityCommandId = Guid.CreateVersion7();
        Assert.Null(await DenialAsync(child.FormRecordId));
    }

    // ---- C15 review (ancestor unlock): a record locked by an ancestor is unlocked from the record itself ----

    [Fact]
    public async Task TheOwnerUnlocksAChildFromTheChildWithTheParentsPassphrase()
    {
        using var w = new World();
        var child = w.W.AddRecord(w.W.FormB, parent: w.Record).FormRecordId;
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        var before = await w.StateAsync(w.W.Owner, child);
        Assert.Equal((false, true, (DateTimeOffset?)null), (before.IsChallengeEnabled, before.IsProtectedByAncestor, before.CallerUnlockExpiresOn));
        Assert.False((await w.StateAsync(w.W.Owner)).IsProtectedByAncestor); // the parent's own challenge
        Assert.Equal(RecordChallengeGate.ChallengeRequired, (await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, child, RequestedAction.Read)).DenialReasonCode);

        var result = await w.VerifyAsync(w.W.Owner, Secret, child);

        // The unlock is the parent's (the challenge that locked the child), bound as usual; it opens the child and the parent.
        var unlock = Assert.Single(w.W.Store.RecordUnlocks);
        Assert.Equal((w.Record, w.W.Owner, 1L, result.UnlockExpiresOn), (unlock.FormRecordId, unlock.AuthorityUserId, unlock.ChallengePolicyVersion, unlock.UnlockExpiresOn));
        Assert.True((await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, child, RequestedAction.Read)).Allowed);
        Assert.True((await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, w.Record, RequestedAction.Read)).Allowed);
        Assert.Equal(result.UnlockExpiresOn, (await w.StateAsync(w.W.Owner, child)).CallerUnlockExpiresOn);
        Assert.All(w.W.Store.RecordChallengeAttempts, a => Assert.Equal(w.Record, a.FormRecordId));
    }

    [Fact]
    public async Task TwoChallengedLevelsNeedTwoVerifiesFromTheChildNearestFirst()
    {
        using var w = new World();
        var child = w.W.AddRecord(w.W.FormB, parent: w.Record).FormRecordId;
        w.W.Allow(ResourceTypeNames.FormRecord, child, "transfer_ownership", w.W.Owner);
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        await w.Service.ConfigureAsync(w.Actor(w.W.Owner), child, new ConfigureRecordChallengeRequest(w.W.Org, RecordChallengeActions.Enable, OtherSecret, null, null, HumanCommandMarker), "child-key", Guid.CreateVersion7(), Ct);
        Assert.False((await w.StateAsync(w.W.Owner, child)).IsProtectedByAncestor); // it has its own challenge
        async Task<string?> ChildDenialAsync() => (await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, child, RequestedAction.Read)).DenialReasonCode;

        // The child's own challenge is the nearest: the parent's passphrase does not match it (and counts against the child).
        Assert.Equal(RecordChallengeErrorCodes.Failed, (await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Owner, Secret, child))).ErrorCode);
        Assert.Equal(child, Assert.Single(w.W.Store.RecordChallengeAttempts.Where(a => a.FailedAttemptCount > 0).Select(a => a.FormRecordId).Distinct()));
        await w.VerifyAsync(w.W.Owner, OtherSecret, child);
        Assert.Equal(child, Assert.Single(w.W.Store.RecordUnlocks).FormRecordId);
        Assert.Equal(RecordChallengeGate.ChallengeRequired, await ChildDenialAsync()); // the parent still locks it
        Assert.Null((await w.StateAsync(w.W.Owner, child)).CallerUnlockExpiresOn); // not every level is unlocked

        // Next, from the child, the parent's passphrase.
        await w.VerifyAsync(w.W.Owner, Secret, child);
        Assert.Equal(new[] { child, w.Record }.Order(), w.W.Store.RecordUnlocks.Select(u => u.FormRecordId).Order());
        Assert.Null(await ChildDenialAsync());
        var unlocks = w.W.Store.RecordUnlocks.ToDictionary(u => u.FormRecordId, u => u.UnlockExpiresOn);
        Assert.Equal(new[] { unlocks[child], unlocks[w.Record] }.Min(), (await w.StateAsync(w.W.Owner, child)).CallerUnlockExpiresOn);
    }

    [Fact]
    public async Task AChildOnlyRecipientUnlocksThroughTheChildButTheParentStaysDeniedAndConcealed()
    {
        using var w = new World();
        var child = w.W.AddRecord(w.W.FormB, parent: w.Record).FormRecordId;
        w.W.Allow(ResourceTypeNames.FormRecord, child, "discover", w.W.Reader);
        w.W.Allow(ResourceTypeNames.FormRecord, child, "read", w.W.Reader);
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        Assert.Equal(RecordChallengeGate.ChallengeRequired, (await w.CheckAsync(w.W.Reader, ResourceKind.FormRecord, child, RequestedAction.Read)).DenialReasonCode);
        Assert.True((await w.StateAsync(w.W.Reader, child)).IsProtectedByAncestor);

        // On the parent the recipient has no access at all: the concealment 404, the passphrase never evaluated.
        var calls = w.Hasher.Calls;
        Assert.Equal(AuthorityErrorCodes.NotFound, (await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Reader, Secret))).ErrorCode);
        Assert.Equal(calls, w.Hasher.Calls);

        await w.VerifyAsync(w.W.Reader, Secret, child);

        Assert.True((await w.CheckAsync(w.W.Reader, ResourceKind.FormRecord, child, RequestedAction.Read)).Allowed);
        // The parent's unlock grants nothing on the parent itself: its own permission is still denied, and its state is still concealed.
        Assert.Equal(AuthorityErrorCodes.Forbidden, (await w.CheckAsync(w.W.Reader, ResourceKind.FormRecord, w.Record, RequestedAction.Read)).DenialReasonCode);
        Assert.Equal(AuthorityErrorCodes.NotFound, (await Assert.ThrowsAsync<AuthorityException>(() => w.StateAsync(w.W.Reader))).ErrorCode);
        // ... and nothing for the owner, whose session holds no unlock.
        Assert.Equal(RecordChallengeGate.ChallengeRequired, (await w.CheckAsync(w.W.Owner, ResourceKind.FormRecord, child, RequestedAction.Read)).DenialReasonCode);
    }

    [Fact]
    public async Task AWrongPassphraseOnTheChildCountsAgainstTheAncestorTarget()
    {
        using var w = new World();
        var child = w.W.AddRecord(w.W.FormB, parent: w.Record).FormRecordId;
        w.W.Allow(ResourceTypeNames.FormRecord, child, "discover", w.W.Reader);
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        for (var i = 0; i < RecordChallengeService.UserRecordFailureLimit; i++)
        {
            Assert.Equal(RecordChallengeErrorCodes.Failed, (await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Reader, OtherSecret, child))).ErrorCode);
        }

        Assert.All(w.W.Store.RecordChallengeAttempts, a => Assert.Equal(w.Record, a.FormRecordId));
        Assert.Equal(RecordChallengeService.UserRecordFailureLimit, w.W.Store.RecordChallengeAttempts.Single(a => a.AttemptScopeName == RecordChallengeAttemptScopes.UserRecord).FailedAttemptCount);
        Assert.Equal(RecordChallengeErrorCodes.Locked, (await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Reader, Secret, child))).ErrorCode);
        Assert.NotNull((await w.StateAsync(w.W.Reader, child)).CallerLockedOutUntil);
        Assert.All(w.W.Store.Journal.Where(j => j.JournalEventKind is RecordChallengeJournalKinds.UnlockFailed or RecordChallengeJournalKinds.LockedOut),
            j => Assert.Contains(w.Record.ToString("D"), j.JournalEventBodyJson, StringComparison.Ordinal));
        Assert.Empty(w.W.Store.RecordUnlocks);
    }

    [Fact]
    public async Task VerifyOnARecordWithNothingLockedInItsChainFailsGenericallyWithoutSideEffects()
    {
        using var w = new World();
        var unrelated = w.W.AddRecord(w.W.FormB).FormRecordId; // the organization has challenges, but none in this chain
        var child = w.W.AddRecord(w.W.FormB, parent: w.Record).FormRecordId;
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        await w.VerifyAsync(w.W.Owner, Secret); // the parent is now unlocked for the owner in this session
        var (journal, calls, attempts) = (w.W.Store.Journal.Count, w.Hasher.Calls, w.W.Store.RecordChallengeAttempts.Count);

        Assert.Equal(RecordChallengeErrorCodes.Failed, (await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Owner, Secret, unrelated))).ErrorCode);
        Assert.Equal(RecordChallengeErrorCodes.Failed, (await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Owner, Secret, child))).ErrorCode); // nothing locked, no own challenge

        Assert.Equal((journal, calls, attempts, 1), (w.W.Store.Journal.Count, w.Hasher.Calls, w.W.Store.RecordChallengeAttempts.Count, w.W.Store.RecordUnlocks.Count));
        Assert.False((await w.StateAsync(w.W.Owner, unrelated)).IsProtectedByAncestor);
    }

    [Fact]
    public async Task SearchExcludesTheChildOfAChallengedParentAndTheGateSkipsTheWalkWhenNothingIsChallenged()
    {
        using var w = new World();
        var child = w.W.AddRecord(w.W.FormB, parent: w.Record);
        var unrelated = w.W.AddRecord(w.W.FormB);
        async Task<IReadOnlySet<Guid>> LockedAsync(Domain.Features.Sessions.AuthenticatedSession? session)
        {
            await using var scope = await w.W.Store.BeginScopeAsync(Ct);
            return await RecordChallengeGate.LockedRecordsAsync(scope, w.W.State, w.W.Owner, session, [child.FormRecordId, unrelated.FormRecordId], w.Clock.GetUtcNow(), Ct);
        }

        Assert.Empty(await LockedAsync(w.SessionOf(w.W.Owner)));
        Assert.Equal(0, w.W.Store.RecordChallengeParentEdgeQueries); // fast path: no challenge in the organization, no parent walk

        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        // The indexed search's evaluable scope (and the page re-check) drop exactly the child: no predicate is evaluated on it.
        Assert.Equal(new[] { child.FormRecordId }, await LockedAsync(w.SessionOf(w.W.Owner)));
        Assert.Equal(new[] { child.FormRecordId }, await LockedAsync(null));
        await w.VerifyAsync(w.W.Owner, Secret);
        Assert.Empty(await LockedAsync(w.SessionOf(w.W.Owner)));
        Assert.Equal(new[] { child.FormRecordId }, await LockedAsync(null)); // bulk paths without a session never satisfy it
    }

    [Fact]
    public async Task AChainLongerThanTheWalkBoundIsTreatedAsLocked()
    {
        using var w = new World();
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        var top = w.W.AddRecord(w.W.FormB, withContent: false).FormRecordId; // unchallenged, but the walk never reaches the chain's end
        var current = top;
        for (var i = 0; i <= RecordChallengeGate.MaximumAncestorDepth; i++)
        {
            current = w.W.AddRecord(w.W.FormB, parent: current, withContent: false).FormRecordId;
        }

        await using var scope = await w.W.Store.BeginScopeAsync(Ct);
        Assert.Equal(new[] { current }, await RecordChallengeGate.LockedRecordsAsync(scope, w.W.State, w.W.Owner, w.SessionOf(w.W.Owner), [current], w.Clock.GetUtcNow(), Ct));
    }

    [Fact]
    public async Task AnExportOfChildFormRecordsIsRefusedWhileTheirParentIsChallenged()
    {
        using var w = new World();
        var child = w.W.AddRecord(w.W.FormB, parent: w.Record);
        w.W.AllowExport(w.W.FormB, w.W.Owner);
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        await w.VerifyAsync(w.W.Owner, Secret);

        var refused = await Assert.ThrowsAsync<AuthorityException>(() => w.W.Service.ResolveAsync(ExportWorld.Actor(w.W.Owner), w.W.ListScope("Preview", [child.FormRecordId]), Guid.CreateVersion7(), Ct));

        Assert.Equal((RecordChallengeGate.ChallengeRequired, 403), (refused.ErrorCode, refused.HttpStatusCode));
    }

    // ---- C15 review M2, minor 3, minor 4 ----

    [Fact]
    public async Task RotateAndDisableResetEveryAttemptCounterOfTheRecord()
    {
        using var w = new World();
        w.W.Allow(ResourceTypeNames.FormRecord, w.Record, "discover", w.W.Reader);
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        for (var i = 0; i < 5; i++)
        {
            await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Reader, OtherSecret));
        }

        Assert.Equal(RecordChallengeErrorCodes.Locked, (await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Reader, Secret))).ErrorCode);
        await w.VerifyAsync(w.W.Owner, Secret); // C15 outstanding (OD-AI-4): the owner's own unlock first
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Rotate, OtherSecret);
        Assert.All(w.W.Store.RecordChallengeAttempts, a => Assert.Equal((0, (DateTimeOffset?)null), (a.FailedAttemptCount, a.LockedOutUntil)));
        Assert.NotNull(await w.VerifyAsync(w.W.Reader, OtherSecret)); // the recipient's lockout ended with the rotation

        for (var i = 0; i < 5; i++)
        {
            await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Reader, Secret));
        }

        Assert.Contains(w.W.Store.RecordChallengeAttempts, a => a.LockedOutUntil is not null);
        await w.VerifyAsync(w.W.Owner, OtherSecret);
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Disable, null);
        Assert.All(w.W.Store.RecordChallengeAttempts, a => Assert.Equal((0, (DateTimeOffset?)null), (a.FailedAttemptCount, a.LockedOutUntil)));
    }

    [Fact]
    public async Task UncountedVerifyCallsHaveNoSideEffects()
    {
        using var w = new World();
        var journal = w.W.Store.Journal.Count;

        // No challenge on the record: generic failure, no attempt row, no journal entry.
        Assert.Equal(RecordChallengeErrorCodes.Failed, (await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Owner, Secret))).ErrorCode);
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        journal = w.W.Store.Journal.Count;

        // No live session: the same.
        Assert.Equal(RecordChallengeErrorCodes.Failed, (await Assert.ThrowsAsync<AuthorityException>(() => w.Service.VerifyAsync(ExportWorld.Actor(w.W.Owner), w.Record, new VerifyRecordChallengeRequest(w.W.Org, Secret), Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.Equal(journal, w.W.Store.Journal.Count);
        Assert.Empty(w.W.Store.RecordChallengeAttempts);
    }

    [Fact]
    public async Task VerifyIsRateLimitedPerUserBeforeAnythingIsEvaluated()
    {
        using var w = new World();
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        w.RateLimiter = new Api.Features.RecordChallenges.RecordChallengeVerifyRateLimiter(new RecordChallengeOptions { VerifyRequestsPerMinute = 2 });
        var calls = w.Hasher.Calls;

        await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Owner, OtherSecret));
        Assert.NotNull(await w.VerifyAsync(w.W.Owner, Secret));
        var limited = await Assert.ThrowsAsync<AuthorityException>(() => w.VerifyAsync(w.W.Owner, Secret));

        Assert.Equal((AuthorityErrorCodes.RateLimited, 429, true), (limited.ErrorCode, limited.HttpStatusCode, limited.Retryable));
        Assert.Equal(calls + 2, w.Hasher.Calls);
        Assert.Equal(1, w.W.Store.RecordChallengeAttempts.Single(a => a.AttemptScopeName == RecordChallengeAttemptScopes.Record).FailedAttemptCount);
    }

    [Fact]
    public async Task ArgonEvaluationsAreBoundedProcessWideAndABusyRefusalCostsNoAttempt()
    {
        using var w = new World();
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        using var limiter = new RecordChallengeHashingLimiter(new RecordChallengeOptions { HashingConcurrencyLimit = 1, HashingWaitMilliseconds = 0 });
        var service = new RecordChallengeService(w.W.Store, w.Permissions, w.W.StepUp, w.Hasher, limiter, w.RateLimiter, w.Clock);

        using (await limiter.AcquireAsync(Ct))
        {
            Assert.Equal(0, limiter.AvailableSlots);
            var busy = await Assert.ThrowsAsync<AuthorityException>(() => service.VerifyAsync(w.Actor(w.W.Owner), w.Record, new VerifyRecordChallengeRequest(w.W.Org, Secret), Guid.CreateVersion7(), Ct));
            Assert.Equal((AuthorityErrorCodes.RateLimited, 503, true), (busy.ErrorCode, busy.HttpStatusCode, busy.Retryable));
            var rotate = await Assert.ThrowsAsync<AuthorityException>(() => service.ConfigureAsync(w.Actor(w.W.Owner), w.Record, new ConfigureRecordChallengeRequest(w.W.Org, RecordChallengeActions.Rotate, OtherSecret, null, null, HumanCommandMarker), "busy-key", Guid.CreateVersion7(), Ct));
            Assert.Equal(503, rotate.HttpStatusCode);
        }

        Assert.Empty(w.W.Store.RecordChallengeAttempts);
        Assert.Equal(1, limiter.AvailableSlots);
        Assert.NotNull(await service.VerifyAsync(w.Actor(w.W.Owner), w.Record, new VerifyRecordChallengeRequest(w.W.Org, Secret), Guid.CreateVersion7(), Ct));
        Assert.Equal(1, limiter.AvailableSlots); // released after the evaluation
        Assert.Equal(1L, w.W.Store.RecordChallenges.Single().ChallengePolicyVersion);
    }

    // ---- the gate on the other content paths ----

    [Fact]
    public async Task ProjectionVerificationHistoryAndPrepareRequireTheUnlock()
    {
        var h = await new ContentHistoryTests.Harness().WithRevisionsAsync(1);
        var binding = h.Store.Bindings.Single(b => b.OrganizationId == h.Org && b.AuthorityUserId == h.Owner);
        var digest = RandomNumberGenerator.GetBytes(32);
        var session = new Domain.Features.Sessions.AuthenticatedSession
        {
            AuthenticatedSessionId = Guid.CreateVersion7(), OrganizationId = h.Org, IdentityBindingId = binding.IdentityBindingId, SessionSecretDigest = digest,
            SessionCreatedOn = DateTimeOffset.UtcNow, SessionExpiresOn = DateTimeOffset.UtcNow.AddHours(8), SessionLastSeenOn = DateTimeOffset.UtcNow, SessionIdleTimeoutSeconds = 1800, CreatedByWorkloadName = "test",
        };
        h.Store.Sessions.Add(session);
        h.Store.RecordChallenges.Add(new RecordAccessChallenge
        {
            RecordAccessChallengeId = Guid.CreateVersion7(), OrganizationId = h.Org, FormRecordId = h.Record, ChallengeSecretHash = new byte[32], ChallengeHashSalt = new byte[16],
            ChallengeHashParametersVersion = 1, ChallengePolicyVersion = 1, IsChallengeEnabled = true, UnlockLifetimeMinutes = 15,
        });
        var actor = ContentHistoryTests.Harness.Actor(h.Owner) with { DelegatedSessionDigestBase64 = Convert.ToBase64String(digest) };
        var verify = new VerifyRecordProjectionRequest(h.Org, h.Record, RequestedAction.Read, h.Snapshots[1], null);

        Assert.Equal(RecordChallengeGate.ChallengeRequired, (await Assert.ThrowsAsync<AuthorityException>(() => h.Service.VerifyProjectionAsync(actor, verify, Guid.CreateVersion7(), Ct))).ErrorCode);
        var batch = await h.Service.VerifyProjectionsAsync(actor, new VerifyRecordProjectionsRequest(h.Org, [new BatchVerificationItem(h.Record, h.OperationOf(1), h.Snapshots[1])]), Guid.CreateVersion7(), Ct);
        Assert.Equal(RecordChallengeGate.ChallengeRequired, Assert.Single(batch.Results).FailureReasonCode);
        Assert.Equal(RecordChallengeGate.ChallengeRequired, (await Assert.ThrowsAsync<AuthorityException>(() => h.Service.GetHistoryAsync(actor, h.Org, h.Record, null, null, Guid.CreateVersion7(), Ct))).ErrorCode);
        Assert.Equal(RecordChallengeGate.ChallengeRequired, (await Assert.ThrowsAsync<AuthorityException>(() => h.WriteAsync("an edit without the unlock"))).ErrorCode);

        h.Store.RecordUnlocks.Add(new RecordAccessUnlock
        {
            RecordAccessUnlockId = Guid.CreateVersion7(), OrganizationId = h.Org, FormRecordId = h.Record, AuthorityUserId = h.Owner, AuthenticatedSessionId = session.AuthenticatedSessionId,
            ChallengePolicyVersion = 1, UnlockAuthorizationRevision = h.State.AuthorizationRevision, UnlockIssuedOn = DateTimeOffset.UtcNow, UnlockExpiresOn = DateTimeOffset.UtcNow.AddMinutes(15),
        });
        Assert.True((await h.Service.VerifyProjectionAsync(actor, verify, Guid.CreateVersion7(), Ct)).Verified);
        Assert.NotEmpty((await h.Service.GetHistoryAsync(actor, h.Org, h.Record, null, null, Guid.CreateVersion7(), Ct)).Entries);
        // The unlock is the caller's own: the same user without the session header is still refused.
        Assert.Equal(RecordChallengeGate.ChallengeRequired, (await Assert.ThrowsAsync<AuthorityException>(() => h.Service.VerifyProjectionAsync(ContentHistoryTests.Harness.Actor(h.Owner), verify, Guid.CreateVersion7(), Ct))).ErrorCode);
    }

    [Fact]
    public async Task AnExportNeverIncludesAChallengedRecord()
    {
        using var w = new World();
        w.W.AllowExport(w.W.FormA, w.W.Owner);
        await w.ConfigureAsync(w.W.Owner, RecordChallengeActions.Enable, Secret);
        await w.VerifyAsync(w.W.Owner, Secret); // even an unlocked caller: an export has no unlock session

        var refused = await Assert.ThrowsAsync<AuthorityException>(() => w.W.Service.ResolveAsync(ExportWorld.Actor(w.W.Owner), w.W.ListScope("Preview", [w.Record]), Guid.CreateVersion7(), Ct));

        Assert.Equal((RecordChallengeGate.ChallengeRequired, 403), (refused.ErrorCode, refused.HttpStatusCode));
    }

    // ---- fixtures ----

    private const string HumanCommandMarker = Application.Features.SecurityCommands.HumanCommandStepUpGate.SyntheticStepUpEvidence;

    private static bool Contains(byte[] haystack, byte[] needle) => haystack.Length >= needle.Length && haystack.AsSpan().IndexOf(needle) >= 0;

    private sealed class World : IDisposable
    {
        public World(IChallengeSecretHasher? hasher = null)
        {
            RealHasher = hasher;
            Facts = W.AddRecord(W.FormA);
            Record = Facts.FormRecordId;
            W.Allow(ResourceTypeNames.FormRecord, Record, "transfer_ownership", W.Owner);
        }

        public ExportWorld W { get; } = new();

        public ManualClock Clock { get; } = new(DateTimeOffset.UtcNow);

        public FastHasher Hasher { get; } = new();

        public IChallengeSecretHasher? RealHasher { get; }

        public ExportWorld.RecordFacts Facts { get; }

        public Guid Record { get; }

        public PermissionCheckService Permissions => new(W.Store, W.Verifier);

        public RecordChallengeOptions Options { get; } = new() { VerifyRequestsPerMinute = 120 };

        public RecordChallengeHashingLimiter Hashing => hashing ??= new RecordChallengeHashingLimiter(Options);

        public IRecordChallengeVerifyRateLimiter RateLimiter { get; set; } = new UnlimitedVerifyRate();

        public RecordChallengeService Service => new(W.Store, Permissions, W.StepUp, RealHasher ?? Hasher, Hashing, RateLimiter, Clock);

        private RecordChallengeHashingLimiter? hashing;

        public VerifiedActor Actor(Guid user, string? session = null) => ExportWorld.Actor(user) with { DelegatedSessionDigestBase64 = session ?? W.SessionOf(user) };

        public Domain.Features.Sessions.AuthenticatedSession SessionOf(Guid user) => W.Store.Sessions.Single(s => s.SessionSecretDigest.AsSpan().SequenceEqual(W.Sessions[user]));

        public Task<RecordChallengeState> ConfigureAsync(Guid user, string action, string? secret, long? expected = null, int? lifetime = null, string? key = null, string? stepUp = HumanCommandMarker) =>
            Service.ConfigureAsync(Actor(user), Record, new ConfigureRecordChallengeRequest(W.Org, action, secret, lifetime, expected, stepUp), key ?? "key-" + Guid.CreateVersion7().ToString("N"), Guid.CreateVersion7(), Ct);

        public Task<RecordUnlockResult> VerifyAsync(Guid user, string secret, Guid? record = null) =>
            Service.VerifyAsync(Actor(user), record ?? Record, new VerifyRecordChallengeRequest(W.Org, secret), Guid.CreateVersion7(), Ct);

        public Task<RecordChallengeState> StateAsync(Guid user, Guid? record = null) => Service.GetStateAsync(Actor(user), W.Org, record ?? Record, Guid.CreateVersion7(), Ct);

        public Task<PermissionDecision> CheckAsync(Guid user, ResourceKind kind, Guid id, RequestedAction action, string? session = null) =>
            Permissions.CheckAsync(session == string.Empty ? ExportWorld.Actor(user) : Actor(user, session), new PermissionCheckRequest(W.Org, new ResourceRef(kind, id), action), Guid.CreateVersion7(), Ct);

        public void Dispose()
        {
            hashing?.Dispose();
            W.Dispose();
        }
    }

    private sealed class UnlimitedVerifyRate : IRecordChallengeVerifyRateLimiter
    {
        public bool TryAcquire(Guid organizationId, VerifiedActor actor) => true;
    }

    /// <summary>A fast stand-in for Argon2id (salted HMAC-SHA-256) that counts every evaluation.</summary>
    private sealed class FastHasher : IChallengeSecretHasher
    {
        public int Calls { get; private set; }

        public int CurrentParametersVersion => 1;

        public ChallengeSecretHash Hash(string normalizedSecret)
        {
            Calls++;
            var salt = RandomNumberGenerator.GetBytes(16);
            return new ChallengeSecretHash(HMACSHA256.HashData(salt, Encoding.UTF8.GetBytes(normalizedSecret)), salt, 1);
        }

        public bool Verify(string normalizedSecret, byte[] secretHash, byte[] hashSalt, int parametersVersion)
        {
            Calls++;
            return parametersVersion == 1 && CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(hashSalt, Encoding.UTF8.GetBytes(normalizedSecret)), secretHash);
        }
    }
}
