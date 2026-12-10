using System.Security.Cryptography;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using Xunit;
using W = AuthorizationAuthority.Tests.DocumentPinWorld;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a re-review N1 (owner-authorized 2026-12-09): no PIN oracle outside the attempt accounting. Before the fix the key check
/// (AI review m-3) ran only after a mismatch, so whenever it failed while the stored verifier still verified (the check's key version refused by
/// the provider while the document's version was not, or a corrupted catalogue check) a wrong PIN was answered 503 and released (uncounted)
/// while the correct PIN unlocked: unlimited free guessing for an ordinary authorized user. Now the check runs for every evaluation, before the
/// outcome is used, and its failure answers every PIN identically. Synthetic data only.
/// </summary>
public sealed class DocumentPinOracleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The caller-visible answer of a refused verification (everything a client can compare).</summary>
    private static async Task<(string Code, int Status, bool Retryable, int? RetryAfter, string Message)> AnswerAsync(Func<Task> action)
    {
        var refusal = await Assert.ThrowsAsync<AuthorityException>(action);
        return (refusal.ErrorCode, refusal.HttpStatusCode, refusal.Retryable, refusal.RetryAfterSeconds, refusal.Detail ?? refusal.Message);
    }

    /// <summary>The verifier of <paramref name="doc"/> moves to key version 2 (rotation and a lazy re-computation); the key check stays at version 1.</summary>
    private static async Task RotateAndRecomputeAsync(W w, Guid doc)
    {
        w.PinMac.Inner.ProvisionKeyVersion(w.Key!.ProviderKeyName);
        w.Key.CurrentSigningKeyVersion = 2;
        await w.VerifyAsync(doc);
        Assert.Equal(2, w.Registration(doc).PinProtectionKeyVersion);
        Assert.Equal(1, w.Key.KeyCheckKeyVersion);
    }

    private static void AssertNothingCounted(W w)
    {
        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserDocumentWindow, w.Owner));
        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserDocumentConsecutive, w.Owner));
        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserOrganizationWindow, w.Owner));
        Assert.Empty(w.Audit(ContentService.DocumentPinVerificationFailedEvent));
    }

    [Theory]
    [InlineData(true)]  // Vault Transit: a version below min_decryption_version is an error response
    [InlineData(false)] // a provider that rejects the version reference (CryptographicException)
    public async Task ARefusedKeyCheckVersionAnswersACorrectAndAWrongPinIdentically(bool refuseAsUnavailable)
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        await RotateAndRecomputeAsync(w, doc);
        var unlocks = w.Store.DocumentUnlocks.Count;

        // The provider no longer accepts version 1 (the key check's version); the document's verifier is at version 2 and still verifies.
        w.PinMac.RefuseAsUnavailable = refuseAsUnavailable;
        w.PinMac.RefusedVersions.Add(1);

        var correct = await AnswerAsync(() => w.VerifyAsync(doc));
        var wrong = await AnswerAsync(() => w.VerifyAsync(doc, W.WrongPin));
        Assert.Equal((DocumentPinErrorCodes.PinServiceUnavailable, 503), (correct.Code, correct.Status));
        Assert.Equal(correct, wrong);

        // Far beyond the consecutive limit: every wrong PIN gets the same answer as the correct one, nothing is counted, nothing unlocks.
        for (var i = 0; i < 15; i++)
        {
            Assert.Equal(correct, await AnswerAsync(() => w.VerifyAsync(doc, i % 2 == 0 ? W.WrongPin : W.OtherPin)));
        }

        Assert.Equal(correct, await AnswerAsync(() => w.VerifyAsync(doc)));
        AssertNothingCounted(w);
        Assert.Equal(unlocks, w.Store.DocumentUnlocks.Count);
        // A provider error on the check is an outage (nothing journalled); a refused reference means the key is not the proven one (journalled).
        Assert.Equal(refuseAsUnavailable ? 0 : 18, w.Audit(ContentService.DocumentPinKeyCheckFailedEvent).Count);

        // With the provider accepting the check's version again, a wrong PIN is an ordinary counted failure and the correct PIN unlocks.
        w.PinMac.RefusedVersions.Clear();
        Assert.Equal(DocumentPinErrorCodes.PinFailed, await w.RefusedAsync(() => w.VerifyAsync(doc, W.WrongPin)));
        Assert.Equal(1, w.Failures(DocumentPinAttemptScopes.UserDocumentConsecutive, w.Owner));
        await w.VerifyAsync(doc);
    }

    [Fact]
    public async Task ACorruptedKeyCheckAnswersACorrectAndAWrongPinIdentically()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.Key!.KeyCheckMac = RandomNumberGenerator.GetBytes(32);

        var correct = await AnswerAsync(() => w.VerifyAsync(doc));
        Assert.Equal((DocumentPinErrorCodes.PinServiceUnavailable, 503), (correct.Code, correct.Status));
        for (var i = 0; i < 12; i++)
        {
            Assert.Equal(correct, await AnswerAsync(() => w.VerifyAsync(doc, W.WrongPin)));
        }

        AssertNothingCounted(w);
        Assert.Empty(w.Store.DocumentUnlocks);
    }

    [Theory]
    [InlineData(false)] // a healthy key
    [InlineData(true)]  // the key check failing
    public async Task ACorrectAndAWrongPinMakeTheSameProviderCalls(bool keyCheckFails)
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        if (keyCheckFails)
        {
            w.Key!.KeyCheckMac = RandomNumberGenerator.GetBytes(32);
        }

        async Task<(int Verifies, int Signs, int Derivations)> CallsAsync(string pin)
        {
            var (verifies, signs, derivations) = (w.PinMac.Verifies, w.PinMac.Signs, w.Derivation.Calls);
            try
            {
                await w.VerifyAsync(doc, pin);
            }
            catch (AuthorityException)
            {
                // compared below
            }

            return (w.PinMac.Verifies - verifies, w.PinMac.Signs - signs, w.Derivation.Calls - derivations);
        }

        var wrong = await CallsAsync(W.WrongPin);
        var correct = await CallsAsync(W.Pin);
        Assert.Equal((2, 0, 1), wrong); // the stored verifier and the key check, for every PIN
        Assert.Equal(wrong, correct);
    }

    [Fact]
    public async Task UnavailableAndResetRequiredAnswersNeverDependOnThePin()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();

        // The provider is down: the same 503 for every PIN, the reserved attempt released.
        w.PinMac.Down = true;
        var down = await AnswerAsync(() => w.VerifyAsync(doc));
        Assert.Equal((DocumentPinErrorCodes.PinServiceUnavailable, 503), (down.Code, down.Status));
        Assert.Equal(down, await AnswerAsync(() => w.VerifyAsync(doc, W.WrongPin)));
        w.PinMac.Down = false;
        AssertNothingCounted(w);

        // The verifier is below the key's minimum: the same 409 for every PIN, refused before any attempt or evaluation.
        w.PinMac.Inner.ProvisionKeyVersion(w.Key!.ProviderKeyName);
        w.Key.CurrentSigningKeyVersion = 2;
        w.Key.MinimumVerificationKeyVersion = 2;
        var derivations = w.Derivation.Calls;
        var reset = await AnswerAsync(() => w.VerifyAsync(doc));
        Assert.Equal((DocumentPinErrorCodes.PinResetRequired, 409, false), (reset.Code, reset.Status, reset.Retryable));
        Assert.Equal(reset, await AnswerAsync(() => w.VerifyAsync(doc, W.WrongPin)));
        Assert.Equal(derivations, w.Derivation.Calls);
        AssertNothingCounted(w);
    }

    [Fact]
    public async Task AnotherUserCannotUseAnOwnersPinCommandReplayAsAnOracle()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        await w.ChangePinAsync(doc, W.OtherPin, key: "owner-change-key");
        var derivations = w.Derivation.Calls;

        // The idempotency identity is bound to the actor: another user's replay is a conflict before any PIN is evaluated, for every PIN.
        var right = await AnswerAsync(() => w.ChangePinAsync(doc, W.OtherPin, expected: 1, user: w.Other, key: "owner-change-key"));
        var wrong = await AnswerAsync(() => w.ChangePinAsync(doc, W.WrongPin, expected: 1, user: w.Other, key: "owner-change-key"));
        Assert.Equal((AuthorityErrorCodes.IdempotencyConflict, 409), (right.Code, right.Status));
        Assert.Equal(right, wrong);
        Assert.Equal(derivations, w.Derivation.Calls);
        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserPinCreationWindow, w.Other));
    }

    [Fact]
    public async Task TheAttemptIsReservedBeforeThePinIsEvaluated()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        using var hold = new SemaphoreSlim(0);
        w.Derivation.Hold = hold;
        var calls = w.Derivation.Calls;
        var verify = Task.Run(() => w.VerifyAsync(doc, W.WrongPin));
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (w.Derivation.Calls == calls)
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting for the evaluation");
            await Task.Delay(10, Ct);
        }

        // While the PIN is being evaluated, its failure is already counted in every verification scope.
        Assert.Equal(1, w.Failures(DocumentPinAttemptScopes.UserDocumentWindow, w.Owner));
        Assert.Equal(1, w.Failures(DocumentPinAttemptScopes.UserDocumentConsecutive, w.Owner));
        Assert.Equal(1, w.Failures(DocumentPinAttemptScopes.UserOrganizationWindow, w.Owner));
        hold.Release();
        Assert.Equal(DocumentPinErrorCodes.PinFailed, await w.RefusedAsync(() => verify));
        w.Derivation.Hold = null;
    }
}
