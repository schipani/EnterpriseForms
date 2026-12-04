using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C15 focused Stage B (CLAUDE.md §4C.5, §4C.6, §4C.9; SEC-03, SEC-16; SIM-31/32) on the real stack: the Authority holds the
/// challenge (Argon2id hash in AuthorityDb), the throttle and every unlock; SpiceDB decides access first; the business API only
/// forwards. Unlocks are bound to the Authority session behind a real BFF cookie session (development login, CSRF on every unsafe
/// method), so these tests use the seeded development organization's personas (<see cref="C15ChallengeWorkspace"/>): the clerk owns
/// the record, <c>reader</c> receives shares, <c>designer</c> has no access, <c>owner</c> (Organization Owner) designs the form. Each
/// test creates its own form and record. Owner and share commands carry the development step-up (G27).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C15RecordChallengeStageBTests(StageBFixture fixture)
{
    [Fact]
    public async Task TheOwnersUnlockOpensTheRecordOnlyInTheSessionThatVerified()
    {
        using var w = await C15ChallengeWorkspace.CreateAsync(fixture, "session");
        await w.AssertReadsAsync(w.RecordOwner, C15ChallengeWorkspace.FamilyNameKey, C15ChallengeWorkspace.GivenNameKey);
        var secret = C15ChallengeWorkspace.Passphrase("session");

        var enabled = await w.EnableAsync(secret);
        Assert.True(enabled.Root.GetProperty("isChallengeEnabled").GetBoolean());
        Assert.Equal("Passphrase", enabled.Root.GetProperty("challengeTypeName").GetString());
        Assert.Equal(1, enabled.Root.GetProperty("challengePolicyVersion").GetInt64());
        Assert.Equal(15, enabled.Root.GetProperty("unlockLifetimeMinutes").GetInt32());
        Assert.True(enabled.Root.GetProperty("canManageChallenge").GetBoolean());

        // The owner is not exempt (§4C.5): locked until the owner unlocks.
        await w.AssertLockedAsync(w.RecordOwner);
        var state = await w.SecurityAsync(w.RecordOwner);
        Assert.True(state.IsSuccess, state.Body);
        Assert.True(state.Root.GetProperty("isChallengeEnabled").GetBoolean());
        Assert.Equal(JsonValueKind.Null, state.Root.GetProperty("callerUnlockExpiresOn").ValueKind);

        var before = DateTimeOffset.UtcNow;
        var unlocked = await w.VerifyAsync(w.RecordOwner, secret);
        Assert.True(unlocked.IsSuccess, unlocked.Body);
        var expiresOn = unlocked.Root.GetProperty("unlockExpiresOn").GetDateTimeOffset();
        Assert.InRange(expiresOn, before.AddMinutes(14), DateTimeOffset.UtcNow.AddMinutes(15).AddSeconds(5)); // the record's 15-minute lifetime
        await w.AssertReadsAsync(w.RecordOwner, C15ChallengeWorkspace.FamilyNameKey, C15ChallengeWorkspace.GivenNameKey);
        Assert.NotEqual(JsonValueKind.Null, (await w.SecurityAsync(w.RecordOwner)).Root.GetProperty("callerUnlockExpiresOn").ValueKind);

        // The same user in another browser session holds no unlock: the unlock is bound to the session that verified.
        var otherSession = await w.SignInAsync("clerk");
        Assert.Equal(w.RecordOwner.UserId, otherSession.UserId);
        await w.AssertLockedAsync(otherSession);
        Assert.Equal(JsonValueKind.Null, (await w.SecurityAsync(otherSession)).Root.GetProperty("callerUnlockExpiresOn").ValueKind);
        await w.AssertReadsAsync(w.RecordOwner, C15ChallengeWorkspace.FamilyNameKey, C15ChallengeWorkspace.GivenNameKey);

        w.AssertSecretsNeverReturned(secret);
    }

    [Fact]
    public async Task TheOwnerUnlocksAChildOfAChallengedParentFromTheChildWithTheParentsPassphrase()
    {
        // C15 review (ancestor unlock): the parent's challenge locks its related child; the child page can unlock it.
        using var w = await C15ChallengeWorkspace.CreateAsync(fixture, "ancestor");
        var child = await w.CreateChildRecordAsync();
        var secret = C15ChallengeWorkspace.Passphrase("ancestor");
        await w.EnableAsync(secret);

        await w.AssertChildLockedAsync(w.RecordOwner, child);
        var state = await w.SecurityAsync(w.RecordOwner, child);
        Assert.True(state.IsSuccess, state.Body);
        Assert.False(state.Root.GetProperty("isChallengeEnabled").GetBoolean()); // the child has no passphrase of its own
        Assert.True(state.Root.GetProperty("isProtectedByAncestor").GetBoolean());
        Assert.Equal(JsonValueKind.Null, state.Root.GetProperty("callerUnlockExpiresOn").ValueKind);

        var unlocked = await w.VerifyAsync(w.RecordOwner, secret, child);
        Assert.True(unlocked.IsSuccess, unlocked.Body);
        await w.AssertChildReadsAsync(w.RecordOwner, child);
        await w.AssertReadsAsync(w.RecordOwner, C15ChallengeWorkspace.FamilyNameKey, C15ChallengeWorkspace.GivenNameKey); // the parent's own unlock
        var after = await w.SecurityAsync(w.RecordOwner, child);
        Assert.Equal(unlocked.Root.GetProperty("unlockExpiresOn").GetDateTimeOffset(), after.Root.GetProperty("callerUnlockExpiresOn").GetDateTimeOffset());

        w.AssertSecretsNeverReturned(secret);
    }

    [Fact]
    public async Task ASharedReaderIsLockedUntilTheCorrectPassphraseAndTheDocumentFollowsTheLock()
    {
        using var w = await C15ChallengeWorkspace.CreateAsync(fixture, "reader");
        var bytes = Encoding.UTF8.GetBytes("C15 synthetic evidence " + Guid.NewGuid().ToString("N"));
        var attachment = await w.UploadAsync("c15-evidence.txt", bytes);
        await w.ShareAsync(w.Reader, "Reader", [C15ChallengeWorkspace.GivenNameKey], attachment);
        await w.AssertReadsAsync(w.Reader, C15ChallengeWorkspace.GivenNameKey);
        Assert.Equal(HttpStatusCode.OK, (await w.DownloadAsync(w.Reader, attachment)).Status);
        var secret = C15ChallengeWorkspace.Passphrase("reader");
        var wrong = C15ChallengeWorkspace.Passphrase("wrong");
        await w.EnableAsync(secret);

        await w.AssertLockedAsync(w.Reader);
        var lockedDownload = await w.DownloadAsync(w.Reader, attachment);
        Assert.Equal((HttpStatusCode.Forbidden, "RECORD_CHALLENGE_REQUIRED"), (lockedDownload.Status, lockedDownload.ErrorCode));
        Assert.False(lockedDownload.Bytes.AsSpan().IndexOf(bytes) >= 0);
        var state = await w.SecurityAsync(w.Reader);
        Assert.True(state.IsSuccess, state.Body);
        Assert.True(state.Root.GetProperty("isChallengeEnabled").GetBoolean());
        Assert.False(state.Root.GetProperty("canManageChallenge").GetBoolean());

        // A wrong passphrase is the generic failure, and still no content.
        var failed = await w.VerifyAsync(w.Reader, wrong);
        Assert.Equal((HttpStatusCode.Forbidden, "RECORD_CHALLENGE_FAILED"), (failed.Status, failed.ErrorCode));
        await w.AssertLockedAsync(w.Reader);

        var unlocked = await w.VerifyAsync(w.Reader, secret);
        Assert.True(unlocked.IsSuccess, unlocked.Body);
        await w.AssertReadsAsync(w.Reader, C15ChallengeWorkspace.GivenNameKey); // the share's scope, nothing more
        var download = await w.DownloadAsync(w.Reader, attachment);
        Assert.Equal(HttpStatusCode.OK, download.Status);
        Assert.Equal(bytes, download.Bytes);

        // The reader's unlock is the reader's: the owner is still locked.
        await w.AssertLockedAsync(w.RecordOwner);
        w.AssertSecretsNeverReturned(secret, wrong);
    }

    [Fact]
    public async Task AUserWithoutAccessGetsTheConcealing404AndThePassphraseIsNeverEvaluated()
    {
        // SIM-31: the caller's own read access is decided first; without it the answer conceals the record and no attempt is counted.
        using var w = await C15ChallengeWorkspace.CreateAsync(fixture, "outsider");
        var secret = C15ChallengeWorkspace.Passphrase("outsider");
        await w.EnableAsync(secret);

        foreach (var stranger in new[] { w.Outsider, w.OrganizationOwner })
        {
            var verify = await w.VerifyAsync(stranger, secret);
            Assert.Equal((HttpStatusCode.NotFound, "RECORD_NOT_FOUND"), (verify.Status, verify.ErrorCode));
            Assert.Equal(HttpStatusCode.NotFound, (await w.SecurityAsync(stranger)).Status);
            var projection = await w.ProjectionAsync(stranger);
            Assert.True(projection.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, projection.Body); // the ordinary denial...
            Assert.NotEqual("RECORD_CHALLENGE_REQUIRED", projection.ErrorCode); // ...never the one that reveals a locked, readable record
            Assert.DoesNotContain(C15ChallengeWorkspace.GivenName, projection.Body, StringComparison.Ordinal);
        }

        Assert.Equal("0", fixture.Stack.AuthorityObserverSql($"SELECT count(*) FROM record_challenge_attempts WHERE form_record_id = '{w.RecordId:D}';").Trim());
        Assert.Equal("0", fixture.Stack.AuthorityObserverSql($"SELECT count(*) FROM record_access_unlocks WHERE form_record_id = '{w.RecordId:D}';").Trim());
        await w.AssertLockedAsync(w.RecordOwner);
        w.AssertSecretsNeverReturned(secret);
    }

    [Fact]
    public async Task FiveWrongPassphrasesLockTheUserOutAndEvenTheCorrectOneIsRefused()
    {
        using var w = await C15ChallengeWorkspace.CreateAsync(fixture, "lockout");
        await w.ShareAsync(w.Reader, "Reader", [C15ChallengeWorkspace.GivenNameKey]);
        var secret = C15ChallengeWorkspace.Passphrase("lockout");
        var wrong = C15ChallengeWorkspace.Passphrase("guess");
        await w.EnableAsync(secret);

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            var failed = await w.VerifyAsync(w.Reader, wrong + attempt.ToString(CultureInfo.InvariantCulture));
            Assert.True(failed.Status == HttpStatusCode.Forbidden && failed.ErrorCode == "RECORD_CHALLENGE_FAILED", $"attempt {attempt}: {failed.Status} {failed.Body}");
        }

        var started = DateTimeOffset.UtcNow;
        var locked = await w.VerifyAsync(w.Reader, secret); // the correct passphrase, during the lockout
        Assert.Equal((HttpStatusCode.TooManyRequests, "RECORD_CHALLENGE_LOCKED"), (locked.Status, locked.ErrorCode));
        Assert.NotNull(locked.RetryAfterSeconds);
        Assert.InRange(locked.RetryAfterSeconds!.Value, 1, 15 * 60);
        Assert.Equal("RECORD_CHALLENGE_LOCKED_UNTIL", locked.Root.GetProperty("reason").GetString());
        var lockedOutUntil = DateTimeOffset.Parse(locked.Root.GetProperty("reason_parameters").GetProperty("lockedOutUntil").GetString()!, CultureInfo.InvariantCulture);
        Assert.InRange(lockedOutUntil, started.AddMinutes(14), started.AddMinutes(15).AddSeconds(30));
        await w.AssertLockedAsync(w.Reader);
        var state = await w.SecurityAsync(w.Reader);
        Assert.True(state.IsSuccess, state.Body);
        Assert.NotEqual(JsonValueKind.Null, state.Root.GetProperty("callerLockedOutUntil").ValueKind);
        Assert.Equal("5", fixture.Stack.AuthorityObserverSql($"SELECT failed_attempt_count FROM record_challenge_attempts WHERE form_record_id = '{w.RecordId:D}' AND attempt_scope_name = 'UserRecord' AND authority_user_id = '{w.Reader.UserId:D}';").Trim());

        // The lockout is the reader's: the owner, below the record-wide limit, still unlocks.
        var owner = await w.VerifyAsync(w.RecordOwner, secret);
        Assert.True(owner.IsSuccess, owner.Body);
        await w.AssertReadsAsync(w.RecordOwner, C15ChallengeWorkspace.FamilyNameKey, C15ChallengeWorkspace.GivenNameKey);
        w.AssertSecretsNeverReturned(secret, wrong);
    }

    [Fact]
    public async Task RotationRevokeUnlocksAndShareRevocationEachEndAnUnlock()
    {
        using var w = await C15ChallengeWorkspace.CreateAsync(fixture, "invalidation");
        var share = await w.ShareAsync(w.Reader, "Reader", [C15ChallengeWorkspace.GivenNameKey]);
        var first = C15ChallengeWorkspace.Passphrase("first");
        var second = C15ChallengeWorkspace.Passphrase("second");
        await w.EnableAsync(first);
        Assert.True((await w.VerifyAsync(w.Reader, first)).IsSuccess);
        await w.AssertReadsAsync(w.Reader, C15ChallengeWorkspace.GivenNameKey);

        // Rotation: a new policy version; every unlock ends; only the new passphrase unlocks. Changing a passphrase requires the owner's own
        // unlock with the current one (C15 outstanding, OD-AI-4, C-241).
        Assert.True((await w.VerifyAsync(w.RecordOwner, first)).IsSuccess);
        var rotated = await w.ConfigureAsync(w.RecordOwner, "Rotate", second, expectedVersion: 1);
        Assert.True(rotated.IsSuccess, rotated.Body);
        Assert.Equal(2, rotated.Root.GetProperty("challengePolicyVersion").GetInt64());
        await w.WaitGateReadyAsync();
        await w.AssertLockedAsync(w.Reader);
        var old = await w.VerifyAsync(w.Reader, first);
        Assert.Equal((HttpStatusCode.Forbidden, "RECORD_CHALLENGE_FAILED"), (old.Status, old.ErrorCode));
        Assert.True((await w.VerifyAsync(w.Reader, second)).IsSuccess);
        await w.AssertReadsAsync(w.Reader, C15ChallengeWorkspace.GivenNameKey);

        // Revoke unlocks: every user's unlock ends at once.
        var revoked = await w.RevokeUnlocksAsync(w.RecordOwner);
        Assert.True(revoked.IsSuccess, revoked.Body);
        await w.WaitGateReadyAsync();
        await w.AssertLockedAsync(w.Reader);
        Assert.True((await w.VerifyAsync(w.Reader, second)).IsSuccess);
        await w.AssertReadsAsync(w.Reader, C15ChallengeWorkspace.GivenNameKey);

        // Revoking the share: the unlock confers nothing; the reader gets the ordinary denial, not the challenge.
        await w.RevokeShareAsync(share);
        var denied = await w.ProjectionAsync(w.Reader);
        Assert.False(denied.IsSuccess, denied.Body);
        Assert.NotEqual("RECORD_CHALLENGE_REQUIRED", denied.ErrorCode);
        Assert.DoesNotContain(C15ChallengeWorkspace.GivenName, denied.Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await w.VerifyAsync(w.Reader, second)).Status);

        // Disabling the challenge (this form has no mandatory minimum) needs the owner's own unlock with the current passphrase (OD-AI-4; the
        // revoke and the share revocation above ended it) and then opens the record to its owner without an unlock.
        Assert.True((await w.VerifyAsync(w.RecordOwner, second)).IsSuccess);
        var disabled = await w.ConfigureAsync(w.RecordOwner, "Disable", null, expectedVersion: 2);
        Assert.True(disabled.IsSuccess, disabled.Body);
        Assert.False(disabled.Root.GetProperty("isChallengeEnabled").GetBoolean());
        await w.WaitGateReadyAsync();
        await w.AssertReadsAsync(w.RecordOwner, C15ChallengeWorkspace.FamilyNameKey, C15ChallengeWorkspace.GivenNameKey);
        w.AssertSecretsNeverReturned(first, second);
    }

    [Fact]
    public async Task OnlyTheOwnerWithStepUpConfiguresTheChallenge()
    {
        using var w = await C15ChallengeWorkspace.CreateAsync(fixture, "manage");
        await w.ShareAsync(w.Reader, "Manager", [C15ChallengeWorkspace.GivenNameKey, C15ChallengeWorkspace.FamilyNameKey]);
        var secret = C15ChallengeWorkspace.Passphrase("manage");

        // A share recipient — even a Manager — discovers the record but may not manage its challenge.
        var byReader = await w.ConfigureAsync(w.Reader, "Enable", secret);
        Assert.Equal(HttpStatusCode.Forbidden, byReader.Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.RevokeUnlocksAsync(w.Reader)).Status);
        Assert.False((await w.SecurityAsync(w.Reader)).Root.GetProperty("canManageChallenge").GetBoolean());

        // Without any access: the concealing 404.
        Assert.Equal(HttpStatusCode.NotFound, (await w.ConfigureAsync(w.Outsider, "Enable", secret)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await w.ConfigureAsync(w.OrganizationOwner, "Enable", secret)).Status);

        // The owner needs step-up.
        var noStepUp = await w.ConfigureAsync(w.RecordOwner, "Enable", secret, stepUp: false);
        Assert.Equal("STEP_UP_REQUIRED", noStepUp.ErrorCode);
        Assert.Equal("STEP_UP_REQUIRED", (await w.RevokeUnlocksAsync(w.RecordOwner, stepUp: false)).ErrorCode);

        // The passphrase rule (12 to 256 characters) is enforced and the refused value is not echoed.
        const string tooShort = "c15 short";
        var invalid = await w.ConfigureAsync(w.RecordOwner, "Enable", tooShort);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "RECORD_CHALLENGE_SECRET_INVALID"), (invalid.Status, invalid.ErrorCode));

        var state = await w.SecurityAsync(w.RecordOwner);
        Assert.True(state.IsSuccess, state.Body);
        Assert.False(state.Root.GetProperty("isChallengeEnabled").GetBoolean()); // nothing above changed the record
        Assert.True(state.Root.GetProperty("canManageChallenge").GetBoolean());
        await w.AssertReadsAsync(w.Reader, C15ChallengeWorkspace.FamilyNameKey, C15ChallengeWorkspace.GivenNameKey);

        await w.EnableAsync(secret);
        await w.AssertLockedAsync(w.Reader);
        w.AssertSecretsNeverReturned(secret, tooShort);
    }

    [Fact]
    public async Task ThePassphraseIsNeverReturnedJournaledAuditedOrStoredInPlaintext()
    {
        using var w = await C15ChallengeWorkspace.CreateAsync(fixture, "secret");
        await w.ShareAsync(w.Reader, "Reader", [C15ChallengeWorkspace.GivenNameKey]);
        var first = C15ChallengeWorkspace.Passphrase("stored");
        var second = C15ChallengeWorkspace.Passphrase("rotated");
        var wrong = C15ChallengeWorkspace.Passphrase("mistyped");
        await w.EnableAsync(first);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.VerifyAsync(w.Reader, wrong)).Status);
        Assert.True((await w.VerifyAsync(w.Reader, first)).IsSuccess);
        Assert.True((await w.VerifyAsync(w.RecordOwner, first)).IsSuccess); // OD-AI-4: rotating needs the owner's own unlock
        Assert.True((await w.ConfigureAsync(w.RecordOwner, "Rotate", second, expectedVersion: 1)).IsSuccess);
        await w.WaitGateReadyAsync();
        Assert.True((await w.VerifyAsync(w.RecordOwner, second)).IsSuccess);
        Assert.True((await w.SecurityAsync(w.RecordOwner)).IsSuccess);
        Assert.True((await w.RecordOwner.GetAsync($"/api/v1/form-records/{w.RecordId:D}/shares/history")).IsSuccess);
        Assert.True((await w.RecordOwner.GetAsync($"/api/v1/form-records/{w.RecordId:D}/activity")).IsSuccess);

        // Responses: no passphrase in any body any session received.
        w.AssertSecretsNeverReturned(first, second, wrong);

        // AuthorityDb: an Argon2id hash and salt of the expected sizes; no plaintext in the challenge row or the journal.
        var row = fixture.Stack.AuthorityObserverSql($"SELECT octet_length(challenge_secret_hash) || '|' || octet_length(challenge_hash_salt) || '|' || challenge_hash_parameters_version || '|' || challenge_policy_version FROM record_access_challenges WHERE form_record_id = '{w.RecordId:D}';").Trim();
        Assert.Equal("32|16|1|2", row);
        foreach (var secret in new[] { first, second, wrong })
        {
            Assert.Equal("0", fixture.Stack.AuthorityObserverSql($"SELECT count(*) FROM record_access_challenges c WHERE c.form_record_id = '{w.RecordId:D}' AND (row_to_json(c)::text LIKE '%{secret}%' OR position(convert_to('{secret}', 'UTF8') in c.challenge_secret_hash) > 0);").Trim());
            Assert.Equal("0", fixture.Stack.AuthorityObserverSql($"SELECT count(*) FROM security_journal_entries WHERE journal_event_body_json LIKE '%{secret}%';").Trim());
            Assert.Equal("0", fixture.Stack.AttackerSql($"SELECT count(*) FROM audit_events a WHERE a.tenant_id = '{w.OrganizationId:D}' AND row_to_json(a)::text LIKE '%{secret}%';").Trim());
        }

        // The journal and the business timeline record the steps (codes and versions only).
        var journal = fixture.Stack.AuthorityObserverSql($"SELECT count(*) FROM security_journal_entries WHERE journal_event_body_json LIKE '%{w.RecordId:D}%' AND journal_event_kind LIKE '%Unlock%';").Trim();
        Assert.True(int.Parse(journal, CultureInfo.InvariantCulture) >= 3, "journal unlock entries: " + journal);
        var actions = fixture.Stack.AttackerSql($"SELECT DISTINCT event_action FROM audit_events WHERE tenant_id = '{w.OrganizationId:D}' AND form_record_id = '{w.RecordId:D}' AND event_action IN ('RECORD_CHALLENGE_ENABLED', 'RECORD_CHALLENGE_ROTATED', 'RECORD_CHALLENGE_DISABLED', 'RECORD_UNLOCKS_REVOKED', 'RECORD_UNLOCK_SUCCEEDED', 'RECORD_UNLOCK_FAILED') ORDER BY 1;")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(["RECORD_CHALLENGE_ENABLED", "RECORD_CHALLENGE_ROTATED", "RECORD_UNLOCK_FAILED", "RECORD_UNLOCK_SUCCEEDED"], actions);
    }
}
