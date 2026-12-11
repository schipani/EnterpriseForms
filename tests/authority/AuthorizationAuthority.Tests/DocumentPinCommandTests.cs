using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using Xunit;
using static AuthorizationAuthority.Tests.ContributorWriteFixtures;
using W = AuthorizationAuthority.Tests.DocumentPinWorld;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a owner commands (§5.6), Protected intents and Commit rule 5 (§5.2, §11.2), restore carry-over (§10.4) and purge
/// cleanup: owner only, step-up, If-Match, the PIN rules, the journalled payload without the PIN, unlock revocation with reasons, and
/// DOCUMENT_PIN_CHANGED when the credential moved after an upload began.
/// </summary>
public sealed class DocumentPinCommandTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheOwnerProtectsASecuredDocumentAndTheCommandIsJournalledWithoutThePin()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync(DocumentSecurityLevels.Secured);
        var revision = w.H.State.AuthorizationRevision;

        var status = await w.ProtectAsync(doc);

        Assert.Equal(revision + 1, status.AuthorizationRevision);
        var registration = w.Registration(doc);
        Assert.Equal((DocumentSecurityLevels.Protected, DocumentPinProtectionStates.Active, 2L, 1L), (registration.DocumentSecurityLevel, registration.PinProtectionStateName, registration.RegistrationRevision, registration.PinCredentialRevision));
        Assert.NotNull(registration.PinProtectionLineageId);
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(doc)).RefusalReasonCode);
        await w.VerifyAsync(doc);
        Assert.True((await w.ReleaseAsync(doc)).Released);

        var command = w.Store.Commands.Single(c => c.CommandKindName == nameof(SecurityCommandKind.ProtectDocument));
        Assert.DoesNotContain(W.Pin, command.CommandPayloadJson, StringComparison.Ordinal);
        var entry = w.Store.Journal.Single(e => e.JournalStreamName == JournalStreamNames.Authorization && e.SecurityCommandId == command.SecurityCommandId);
        Assert.DoesNotContain(W.Pin, entry.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.DoesNotContain("step_up", entry.JournalEventBodyJson, StringComparison.Ordinal);
        using var body = JsonDocument.Parse(entry.JournalEventBodyJson);
        var payload = body.RootElement.GetProperty("body").GetProperty("normalized_payload");
        Assert.Equal(Convert.ToBase64String(registration.PinSecretVerifier!), payload.GetProperty("pin_material").GetProperty("pin_secret_verifier").GetString());
        Assert.Equal(DocumentUnlockRevocationReasons.ProtectionEstablished, payload.GetProperty("unlock_revocation_reason").GetString());
    }

    [Fact]
    public async Task OnlyTheOwnerWithStepUpAndACurrentRevisionChangesProtectionAndARefusalChangesNothing()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.Allow(w.Other);
        var revision = w.H.State.AuthorizationRevision;
        var verifier = w.Registration(doc).PinSecretVerifier!.ToArray();

        Assert.Equal(AuthorityErrorCodes.Forbidden, await w.RefusedAsync(() => w.ChangePinAsync(doc, user: w.Other)));
        Assert.Equal(AuthorityErrorCodes.Forbidden, await w.RefusedAsync(() => w.UnprotectAsync(doc, user: w.Other)));
        Assert.Equal(DocumentPinErrorCodes.RegistrationRevisionStale, await w.RefusedAsync(() => w.ChangePinAsync(doc, expected: 7)));
        Assert.Equal(AuthorityErrorCodes.StepUpRequired, await w.RefusedAsync(() =>
            w.SubmitAsync(SecurityCommandKind.ChangeDocumentPin, new DocumentPinCommandPayload(doc, W.OtherPin, 1, null))));
        Assert.Equal(DocumentPinRuleCodes.SequentialRun, await w.RefusedAsync(() => w.ChangePinAsync(doc, "123456")));
        Assert.Equal(DocumentPinRuleCodes.DateShaped, await w.RefusedAsync(() => w.ChangePinAsync(doc, "25121999")));
        Assert.Equal(DocumentPinErrorCodes.PinMissing, await w.RefusedAsync(() => w.ChangePinAsync(doc, null)));
        Assert.Equal(DocumentPinRuleCodes.Format, await w.RefusedAsync(() => w.ChangePinAsync(doc, new string('7', 70))));
        Assert.Equal(DocumentPinErrorCodes.AlreadyProtected, await w.RefusedAsync(() => w.ProtectAsync(doc)));
        Assert.Equal(AuthorityErrorCodes.NotFound, await w.RefusedAsync(() => w.ChangePinAsync(Guid.CreateVersion7(), expected: 0)));

        Assert.Equal(revision, w.H.State.AuthorizationRevision);
        Assert.Equal(verifier, w.Registration(doc).PinSecretVerifier);
        Assert.Equal(1, w.Registration(doc).RegistrationRevision);
        Assert.All(w.Store.Commands.Where(c => c.CommandStateName == SecurityCommandStates.Rejected), c => Assert.Equal("{}", c.CommandPayloadJson));
        Assert.All(w.Store.Commands, c => Assert.DoesNotContain(W.OtherPin, c.CommandPayloadJson, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ChangingThePinRevokesUnlocksResetsCountsAndOnlyTheNewPinWorks()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.Allow(w.Other);
        await w.VerifyAsync(doc);
        await w.RefusedAsync(() => w.VerifyAsync(doc, W.WrongPin, w.Other));
        var lineage = w.Registration(doc).PinProtectionLineageId;

        await w.ChangePinAsync(doc);

        var registration = w.Registration(doc);
        Assert.Equal((2L, 2L, lineage), (registration.RegistrationRevision, registration.PinCredentialRevision, registration.PinProtectionLineageId));
        Assert.Equal(DocumentUnlockRevocationReasons.PinChanged, Assert.Single(w.Store.DocumentUnlocks).UnlockRevocationReason);
        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserDocumentWindow, w.Other, lineage));
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(doc)).RefusalReasonCode);
        Assert.Equal(DocumentPinErrorCodes.PinFailed, await w.RefusedAsync(() => w.VerifyAsync(doc, W.Pin)));
        await w.VerifyAsync(doc, W.OtherPin);
        Assert.True((await w.ReleaseAsync(doc)).Released);
    }

    [Fact]
    public async Task UnprotectingRemovesTheMaterialKeepsTheLineageAndIsRefusedWhereTheMinimumIsProtected()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        await w.VerifyAsync(doc);
        var lineage = w.Registration(doc).PinProtectionLineageId;

        await w.UnprotectAsync(doc);

        var registration = w.Registration(doc);
        Assert.Equal((DocumentSecurityLevels.Secured, DocumentPinProtectionStates.Removed, 2L, 2L, lineage), (registration.DocumentSecurityLevel, registration.PinProtectionStateName, registration.RegistrationRevision, registration.PinCredentialRevision, registration.PinProtectionLineageId));
        Assert.Null(registration.PinSecretVerifier);
        Assert.Null(registration.PinHashSalt);
        Assert.Equal(DocumentUnlockRevocationReasons.ProtectionRemoved, Assert.Single(w.Store.DocumentUnlocks).UnlockRevocationReason);
        Assert.True((await w.ReleaseAsync(doc)).Released);
        Assert.Equal(DocumentPinErrorCodes.NotProtected, await w.RefusedAsync(() => w.UnprotectAsync(doc)));
        Assert.Equal(DocumentPinErrorCodes.NotProtected, await w.RefusedAsync(() => w.ChangePinAsync(doc)));
        Assert.Equal(DocumentPinErrorCodes.NotProtected, await w.RefusedAsync(() => w.ReadmitAsync(doc, w.Other)));

        // Protecting again continues the lineage with a new credential revision; the old PIN is gone.
        await w.ProtectAsync(doc, W.OtherPin);
        Assert.Equal((3L, 3L, lineage), (w.Registration(doc).RegistrationRevision, w.Registration(doc).PinCredentialRevision, w.Registration(doc).PinProtectionLineageId));
        Assert.Equal(DocumentPinErrorCodes.PinFailed, await w.RefusedAsync(() => w.VerifyAsync(doc, W.Pin)));

        // A field whose minimum is Protected never lets a document go back to Secured.
        var strict = await W.CreateAsync(settings: new PublishedDocumentSecuritySettings([DocumentSecurityLevels.Secured, DocumentSecurityLevels.Protected], DocumentSecurityLevels.Protected, DocumentSecurityLevels.Protected));
        var kept = await strict.AddDocumentAsync();
        Assert.Equal(DocumentSecurityErrorCodes.BelowMinimum, await strict.RefusedAsync(() => strict.UnprotectAsync(kept)));
        Assert.Equal(DocumentSecurityLevels.Protected, strict.Registration(kept).DocumentSecurityLevel);
    }

    [Fact]
    public async Task ProtectionIsRefusedForSealedFieldsThatDoNotPermitItAndWithoutAKey()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync(DocumentSecurityLevels.Secured);
        w.Registration(doc).DocumentSecurityLevel = DocumentSecurityLevels.Sealed;
        Assert.Equal(DocumentPinErrorCodes.SealedImmutable, await w.RefusedAsync(() => w.ProtectAsync(doc)));
        Assert.Equal(DocumentPinErrorCodes.SealedImmutable, await w.RefusedAsync(() => w.UnprotectAsync(doc)));

        var securedOnly = await W.CreateAsync(settings: new PublishedDocumentSecuritySettings([DocumentSecurityLevels.Secured], DocumentSecurityLevels.Secured, DocumentSecurityLevels.Secured));
        var plain = await securedOnly.AddDocumentAsync(DocumentSecurityLevels.Secured);
        Assert.Equal(DocumentSecurityErrorCodes.LevelNotPermitted, await securedOnly.RefusedAsync(() => securedOnly.ProtectAsync(plain)));

        var keyless = await W.CreateAsync(provisionKey: false);
        var unkeyed = await keyless.AddDocumentAsync(DocumentSecurityLevels.Secured);
        Assert.Equal(DocumentSecurityErrorCodes.LevelUnavailable, await keyless.RefusedAsync(() => keyless.ProtectAsync(unkeyed)));
    }

    [Fact]
    public async Task AnIdempotentRetryOfAPinCommandReturnsTheSameOutcome()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        var first = await w.ChangePinAsync(doc, key: "change-1");
        var replay = await w.ChangePinAsync(doc, expected: 1, key: "change-1");

        Assert.Equal(first.CommandId, replay.CommandId);
        Assert.Equal(2, w.Registration(doc).PinCredentialRevision);
        Assert.Single(w.Store.Commands, c => c.CommandKindName == nameof(SecurityCommandKind.ChangeDocumentPin));
    }

    [Fact]
    public async Task ANewProtectedIntentNeedsAnAcceptablePinAndAPinIsAcceptedNowhereElse()
    {
        var w = await W.CreateAsync();
        Assert.Equal(DocumentPinErrorCodes.PinMissing, await w.RefusedAsync(() => w.RegisterAsync(w.NewIntent(pin: null))));
        Assert.Equal(DocumentPinRuleCodes.AllSameDigits, await w.RefusedAsync(() => w.RegisterAsync(w.NewIntent(pin: "000000"))));
        Assert.Equal(DocumentPinRuleCodes.Common, await w.RefusedAsync(() => w.RegisterAsync(w.NewIntent(pin: "159753"))));
        Assert.Equal(DocumentPinRuleCodes.Format, await w.RefusedAsync(() => w.RegisterAsync(w.NewIntent(pin: "12ab56"))));
        Assert.Equal(DocumentPinErrorCodes.PinMissing, await w.RefusedAsync(() => w.RegisterAsync(w.NewIntent(DocumentSecurityLevels.Secured, W.Pin))));

        var doc = await w.AddDocumentAsync();
        await w.VerifyAsync(doc);
        Assert.Equal(DocumentPinErrorCodes.PinMissing, await w.RefusedAsync(() => w.RegisterAsync(w.ReplacementIntent(doc) with { DocumentPin = W.Pin })));
        await w.RefusedAsync(() => w.RegisterAsync(w.NewIntent() with { IntentKind = DocumentIntentKinds.Import }));
        Assert.DoesNotContain(w.Store.DocumentIntents, i => i.IntentStateName == DocumentIntentStateNames.Open && i.PendingPinSecretVerifier is not null && i.IntentKindName != DocumentIntentKinds.NewDocument);
    }

    [Fact]
    public async Task CommitEstablishesTheProtectionFromThePendingVerifierAndJournalsIt()
    {
        var w = await W.CreateAsync();
        var intent = await w.RegisterAsync(w.NewIntent());
        var stored = w.Store.DocumentIntents.Single(i => i.DocumentAttachmentIntentId == intent.DocumentAttachmentIntentId);
        var pending = stored.PendingPinSecretVerifier!.ToArray();
        await w.BindAsync(intent, 5);
        w.Documents.Add(W.Doc(w, intent.FileAttachmentId, 5));
        await w.WriteAsync();

        Assert.Equal(pending, w.Registration(intent.FileAttachmentId).PinSecretVerifier);
        Assert.Null(stored.PendingPinSecretVerifier);
        Assert.Null(stored.PendingPinHashSalt);
        var checkpoint = w.Store.Journal.Last(e => e.JournalStreamName == JournalStreamNames.Content);
        Assert.Contains("\"document_protection_established\"", checkpoint.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.Contains(Convert.ToBase64String(pending), checkpoint.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.DoesNotContain(W.Pin, checkpoint.JournalEventBodyJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AReplacementNeedsTheCallersUnlockAndCommitRefusesItAfterAPinChange()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, await w.RefusedAsync(() => w.RegisterAsync(w.ReplacementIntent(doc))));

        await w.VerifyAsync(doc);
        var replacement = await w.RegisterAsync(w.ReplacementIntent(doc));
        await w.BindAsync(replacement, 7);
        await w.ChangePinAsync(doc);
        Replace(w, doc, 7, 2);
        var changed = await Assert.ThrowsAsync<AuthorityException>(() => w.WriteAsync());
        Assert.Equal((DocumentPinErrorCodes.PinChanged, 409), (changed.ErrorCode, changed.HttpStatusCode));

        // Unlocked with the new PIN, a new replacement commits.
        Replace(w, doc, 5, 1);
        await w.VerifyAsync(doc, W.OtherPin);
        var again = await w.RegisterAsync(w.ReplacementIntent(doc));
        await w.BindAsync(again, 8);
        Replace(w, doc, 8, 2);
        await w.WriteAsync();
        Assert.Equal(DocumentPinProtectionStates.Active, w.Registration(doc).PinProtectionStateName);
    }

    [Fact]
    public async Task CommitRefusesAReplacementWhoseDocumentWasProtectedOrUnprotectedAfterTheUploadBegan()
    {
        var w = await W.CreateAsync();
        var secured = await w.AddDocumentAsync(DocumentSecurityLevels.Secured, fill: 5);
        var replacement = await w.RegisterAsync(w.ReplacementIntent(secured));
        await w.BindAsync(replacement, 7);
        await w.ProtectAsync(secured);
        Replace(w, secured, 7, 2);
        Assert.Equal(DocumentPinErrorCodes.PinChanged, await w.RefusedAsync(() => w.WriteAsync()));

        var w2 = await W.CreateAsync();
        var protectedDoc = await w2.AddDocumentAsync(fill: 5);
        await w2.VerifyAsync(protectedDoc);
        var second = await w2.RegisterAsync(w2.ReplacementIntent(protectedDoc));
        await w2.BindAsync(second, 7);
        await w2.UnprotectAsync(protectedDoc);
        Replace(w2, protectedDoc, 7, 2);
        Assert.Equal(DocumentPinErrorCodes.PinChanged, await w2.RefusedAsync(() => w2.WriteAsync()));
    }

    private static void Replace(W w, Guid doc, byte fill, int version)
    {
        w.Documents.RemoveAll(r => r.ItemId == doc);
        w.Documents.Add(W.Doc(w, doc, fill, version));
    }

    [Fact]
    public async Task ARestoreIntoANewAttachmentCarriesTheProtectionIntoTheSameLineageWithANewCredentialRevision()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync(fill: 5);
        var source = Source(w, doc);
        var registration = w.Registration(doc);

        var restore = await w.RegisterAsync(new RegisterDocumentIntentRequest(w.Org, w.Record, Ids.DocumentField, DocumentIntentKinds.Restore, 1000, "restore-1", RestoreSource: source, RestoreIntoNewAttachment: true));
        w.Documents.Add(W.Doc(w, restore.FileAttachmentId, 5));
        await w.WriteAsync();

        var copy = w.Registration(restore.FileAttachmentId);
        Assert.Equal((DocumentSecurityLevels.Protected, registration.PinProtectionLineageId, 2L), (copy.DocumentSecurityLevel, copy.PinProtectionLineageId, copy.PinCredentialRevision));
        Assert.Equal(registration.PinHashSalt, copy.PinHashSalt);
        Assert.Equal(registration.PinSecretVerifier, copy.PinSecretVerifier);
        Assert.Equal(1, w.Registration(doc).PinCredentialRevision);

        // The same PIN unlocks the copy; a block on the lineage would cover both (they share counters).
        await w.VerifyAsync(restore.FileAttachmentId);
        Assert.True((await w.ReleaseAsync(restore.FileAttachmentId)).Released);
        Assert.Equal(DocumentSecurityErrorCodes.PinRequired, (await w.ReleaseAsync(doc)).RefusalReasonCode);
    }

    [Fact]
    public async Task ARestoreCopyIsRefusedAtCommitWhenTheSourcePinChangedMeanwhileAndNeedsAnUnlockOrOwnership()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync(fill: 5);
        var restore = await w.RegisterAsync(new RegisterDocumentIntentRequest(w.Org, w.Record, Ids.DocumentField, DocumentIntentKinds.Restore, 1000, "restore-1", RestoreSource: Source(w, doc), RestoreIntoNewAttachment: true));
        await w.ChangePinAsync(doc);
        w.Documents.Add(W.Doc(w, restore.FileAttachmentId, 5));
        Assert.Equal(DocumentPinErrorCodes.PinChanged, await w.RefusedAsync(() => w.WriteAsync()));
    }

    private static DocumentRestoreSource Source(W w, Guid doc)
    {
        var (row, signature) = w.H.Accepted.Single(a => a.Row.ItemId == doc);
        return new DocumentRestoreSource(doc, 1, row.Base64, Convert.ToBase64String(signature));
    }

    [Fact]
    public async Task APurgeTombstonesTheProtectionRevokesUnlocksClearsCountersAndAbandonsIntents()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.Allow(w.Other);
        await w.VerifyAsync(doc);
        await w.RefusedAsync(() => w.VerifyAsync(doc, W.WrongPin, w.Other));
        var open = await w.RegisterAsync(w.NewIntent());
        var lineage = w.Registration(doc).PinProtectionLineageId;

        await using (var scope = await w.Store.BeginScopeAsync(Ct))
        {
            var state = await scope.LockOrganizationAsync(w.Org, Ct);
            await ContentService.ScrubRecordPinProtectionAsync(scope, state!, w.Record, DateTimeOffset.UtcNow, Guid.CreateVersion7(), TimeProvider.System, Ct);
            await scope.CommitAsync(Ct);
        }

        var registration = w.Registration(doc);
        Assert.Equal((DocumentSecurityLevels.Secured, DocumentPinProtectionStates.Removed, 2L, 2L, lineage), (registration.DocumentSecurityLevel, registration.PinProtectionStateName, registration.RegistrationRevision, registration.PinCredentialRevision, registration.PinProtectionLineageId));
        Assert.Null(registration.PinSecretVerifier);
        Assert.Equal(DocumentUnlockRevocationReasons.DocumentPurged, Assert.Single(w.Store.DocumentUnlocks).UnlockRevocationReason);
        Assert.Equal(0, w.Failures(DocumentPinAttemptScopes.UserDocumentWindow, w.Other, lineage));
        var intent = w.Store.DocumentIntents.Single(i => i.DocumentAttachmentIntentId == open.DocumentAttachmentIntentId);
        Assert.Equal((DocumentIntentStateNames.Abandoned, ContentService.RecordPurgedIntentReason), (intent.IntentStateName, intent.IntentClosureReasonCode));
        Assert.Null(intent.PendingPinSecretVerifier);
        Assert.Single(w.Audit(ContentService.DocumentPinProtectionPurgedEvent));
        Assert.Contains(w.Store.DocumentRegistrations, r => r.FileAttachmentId == doc); // never deleted
    }
}
