using System.Text.Json;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.DocumentSecurity;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using Xunit;
using static AuthorizationAuthority.Tests.ContributorWriteFixtures;
using W = AuthorizationAuthority.Tests.DocumentPinWorld;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a replay (§5.8): the journal alone rebuilds every document's protection and every per-user block, whatever the delivery
/// order and with duplicates. Real journals of the service, plus small hand-written fixtures for the ordering and idempotency rules. G14 does
/// not wire this into recovery yet.
/// </summary>
public sealed class DocumentPinReplayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static List<DocumentPinReplayEntry> Entries(W w) =>
        [.. w.Store.Journal.Select(e => new DocumentPinReplayEntry(e.JournalStreamName, e.JournalStreamRevision, e.JournalEventKind, JsonDocument.Parse(e.JournalEventBodyJson).RootElement.GetProperty("body").Clone()))];

    private static Dictionary<Guid, ReplayedDocumentProtection> Expected(W w) => w.Store.DocumentRegistrations
        .Where(r => r.PinProtectionLineageId is not null)
        .ToDictionary(r => r.FileAttachmentId, r => new ReplayedDocumentProtection(r.FileAttachmentId, r.FormRecordId, r.DocumentSecurityLevel, r.PinProtectionStateName, r.PinProtectionLineageId, r.RegistrationRevision,
            r.PinCredentialRevision, r.PinSecretVerifier is null ? null : Convert.ToBase64String(r.PinSecretVerifier), r.PinHashSalt is null ? null : Convert.ToBase64String(r.PinHashSalt), r.PinHashParametersVersion,
            r.PinProtectionKeyVersion, r.PinProtectionKeyVersionReference));

    private static HashSet<(Guid, Guid)> ExpectedBlocks(W w) =>
        [.. w.Store.DocumentPinAttempts.Where(a => a.AttemptScopeName == DocumentPinAttemptScopes.UserDocumentConsecutive && a.UserDocumentBlockedOn is not null).Select(a => (a.AuthorityUserId, a.PinProtectionLineageId))];

    private static void AssertRebuilds(W w, IEnumerable<DocumentPinReplayEntry> entries)
    {
        var state = DocumentPinReplay.Replay(entries);
        var expected = Expected(w);
        Assert.Equal(expected.Keys.Order(), state.Protections.Keys.Order());
        foreach (var (attachment, protection) in expected)
        {
            Assert.Equal(protection, state.Protections[attachment]);
        }

        Assert.True(ExpectedBlocks(w).SetEquals(state.Blocks));
    }

    private static async Task BlockAsync(W w, Guid doc, Guid user)
    {
        for (var round = 0; round < 2; round++)
        {
            for (var i = 0; i < 5; i++)
            {
                await w.RefusedAsync(() => w.VerifyAsync(doc, W.WrongPin, user));
            }

            w.ElapseWindows();
        }
    }

    private static async Task<W> ScenarioAsync()
    {
        var w = await W.CreateAsync();
        var a = await w.AddDocumentAsync(fill: 5);                                   // content: established
        var b = await w.AddDocumentAsync(DocumentSecurityLevels.Secured, fill: 6);
        await w.ProtectAsync(b);                                                      // authorization: ProtectDocument
        await w.ChangePinAsync(a);                                                    // authorization: ChangeDocumentPin
        w.Allow(w.Other);
        await BlockAsync(w, a, w.Other);                                              // audit: DocumentPinUserBlocked
        w.PinMac.Inner.ProvisionKeyVersion(w.Key!.ProviderKeyName);
        w.Key.CurrentSigningKeyVersion = 2;
        await w.VerifyAsync(b);                                                       // audit: DocumentPinVerifierRecomputed
        await w.ReadmitAsync(a, w.Other);                                             // authorization: ReadmitDocumentPinUser
        var (row, signature) = w.H.Accepted.Single(x => x.Row.ItemId == a);
        var restore = await w.RegisterAsync(new RegisterDocumentIntentRequest(w.Org, w.Record, Ids.DocumentField, DocumentIntentKinds.Restore, 1000, "restore-1",
            RestoreSource: new DocumentRestoreSource(a, 1, row.Base64, Convert.ToBase64String(signature)), RestoreIntoNewAttachment: true));
        w.Documents.Add(W.Doc(w, restore.FileAttachmentId, 5));
        await w.WriteAsync();                                                         // content: established (restore copy)
        await w.UnprotectAsync(b);                                                    // authorization: UnprotectDocument
        var third = w.AddUser();
        await BlockAsync(w, restore.FileAttachmentId, third);                         // a block on the shared lineage that stays
        return w;
    }

    [Fact]
    public async Task TheRealJournalRebuildsEveryProtectionAndBlock()
    {
        var w = await ScenarioAsync();
        Assert.Equal(3, Expected(w).Count);
        Assert.Single(ExpectedBlocks(w));
        AssertRebuilds(w, Entries(w));
    }

    [Fact]
    public async Task ReplayIsIndependentOfDeliveryOrderAndDuplicates()
    {
        var w = await ScenarioAsync();
        var entries = Entries(w);
        var random = new Random(20261205);
        for (var trial = 0; trial < 20; trial++)
        {
            var shuffled = entries.Concat(entries.Where(_ => random.Next(3) == 0)).OrderBy(_ => random.Next()).ToList();
            AssertRebuilds(w, shuffled);
        }

        // A prefix replayed twice, then the rest, is the same as one replay.
        var prefix = entries.Take(entries.Count / 2).ToList();
        AssertRebuilds(w, [.. prefix, .. prefix, .. entries]);
    }

    [Fact]
    public async Task APurgeIsReplayedAsTombstonesAndClearsTheLineagesBlocks()
    {
        var w = await W.CreateAsync();
        var doc = await w.AddDocumentAsync();
        w.Allow(w.Other);
        await BlockAsync(w, doc, w.Other);
        Assert.NotEmpty(DocumentPinReplay.Replay(Entries(w)).Blocks);

        await using (var scope = await w.Store.BeginScopeAsync(Ct))
        {
            var state = await scope.LockOrganizationAsync(w.Org, Ct);
            await ContentService.ScrubRecordPinProtectionAsync(scope, state!, w.Record, DateTimeOffset.UtcNow, Guid.CreateVersion7(), TimeProvider.System, Ct);
            await scope.CommitAsync(Ct);
        }

        var replayed = DocumentPinReplay.Replay(Entries(w));
        var protection = replayed.Protections[doc];
        Assert.Equal((DocumentSecurityLevels.Secured, DocumentPinProtectionStates.Removed, 2L, 2L, (string?)null), (protection.DocumentSecurityLevel, protection.PinProtectionStateName, protection.RegistrationRevision, protection.PinCredentialRevision, protection.PinSecretVerifierBase64));
        Assert.Empty(replayed.Blocks);
    }

    // ---- hand-written fixtures ----

    private static readonly Guid Record = Guid.Parse("01938a00-0000-7000-8000-000000000001");
    private static readonly Guid Attachment = Guid.Parse("01938a00-0000-7000-8000-000000000002");
    private static readonly Guid Lineage = Guid.Parse("01938a00-0000-7000-8000-000000000003");
    private static readonly Guid User = Guid.Parse("01938a00-0000-7000-8000-000000000004");

    private static DocumentPinReplayEntry Entry(string stream, long revision, string kind, object body) =>
        new(stream, revision, kind, JsonSerializer.SerializeToElement(body));

    private static object Material(string verifier, int keyVersion = 1) => new
    {
        pin_protection_lineage_id = Lineage, pin_secret_verifier = verifier, pin_hash_salt = "c2FsdA==", pin_hash_parameters_version = 1, pin_protection_key_version = keyVersion,
        pin_protection_key_version_reference = (string?)null,
    };

    private static DocumentPinReplayEntry Established(long authorizationRevision) => Entry("content", 1, "ContentHeadCommitted", new
    {
        form_record_id = Record,
        authorization_revision = authorizationRevision,
        document_security_intents_consumed = new[]
        {
            new { file_attachment_id = Attachment, registration_revision = 1L, document_protection_established = new { pin_material = Material("djE="), pin_credential_revision = 1L, pin_protection_state_name = "Active" } },
        },
    });

    private static DocumentPinReplayEntry Changed(long authorizationRevision, long registrationRevision, string verifier) => Entry("authorization", authorizationRevision, "SecurityCommandCommitted", new
    {
        command_kind = "ChangeDocumentPin",
        committed_authorization_revision = authorizationRevision,
        normalized_payload = new
        {
            form_record_id = Record, file_attachment_id = Attachment, document_security_level = "Protected", pin_protection_state_name = "Active", registration_revision = registrationRevision,
            pin_credential_revision = registrationRevision, pin_protection_lineage_id = Lineage, pin_material = Material(verifier), pin_material_cleared = false,
        },
    });

    private static DocumentPinReplayEntry Recomputed(long credentialRevision, long registrationRevision, string verifier) => Entry("audit", 9, "DocumentPinVerifierRecomputed", new
    {
        file_attachment_id = Attachment, pin_credential_revision = credentialRevision, registration_revision = registrationRevision, pin_material = Material(verifier, 2), authorization_revision = 6L,
    });

    [Fact]
    public void ALaterRevisionWinsWhateverTheDeliveryOrder()
    {
        var entries = new[] { Changed(6, 3, "djM="), Established(4), Changed(5, 2, "djI=") };
        var state = DocumentPinReplay.Replay(entries);
        Assert.Equal(("djM=", 3L), (state.Protections[Attachment].PinSecretVerifierBase64, state.Protections[Attachment].RegistrationRevision));
        Assert.Equal(state.Protections[Attachment], DocumentPinReplay.Replay(entries.Reverse()).Protections[Attachment]);
    }

    [Fact]
    public void ARecomputationAppliesOnlyToTheRevisionsItWasMadeAt()
    {
        var applied = DocumentPinReplay.Replay([Established(4), Changed(5, 2, "djI="), Recomputed(2, 2, "cmVj")]);
        Assert.Equal(("cmVj", 2), (applied.Protections[Attachment].PinSecretVerifierBase64, applied.Protections[Attachment].PinProtectionKeyVersion));

        var stale = DocumentPinReplay.Replay([Established(4), Changed(5, 2, "djI="), Recomputed(1, 1, "b2xk")]);
        Assert.Equal("djI=", stale.Protections[Attachment].PinSecretVerifierBase64);
    }

    [Fact]
    public void BlocksAreLiftedOnlyByReadmissionOfThatUserAndOtherEntriesAreIgnored()
    {
        var block = Entry("audit", 3, "DocumentPinUserBlocked", new { authority_user_id = User, pin_protection_lineage_id = Lineage, authorization_revision = 5L });
        var readmit = Entry("authorization", 6, "SecurityCommandCommitted", new
        {
            command_kind = "ReadmitDocumentPinUser",
            committed_authorization_revision = 6L,
            normalized_payload = new
            {
                form_record_id = Record, file_attachment_id = Attachment, document_security_level = "Protected", pin_protection_state_name = "Active", registration_revision = 3L,
                pin_credential_revision = 2L, pin_protection_lineage_id = Lineage, readmitted_authority_user_id = User,
            },
        });
        var unrelated = Entry("authorization", 7, "SecurityCommandCommitted", new { command_kind = "CreateShare", committed_authorization_revision = 7L, normalized_payload = new { file_attachment_id = Attachment } });

        Assert.Single(DocumentPinReplay.Replay([Established(4), Changed(5, 2, "djI="), block, unrelated]).Blocks);
        Assert.Empty(DocumentPinReplay.Replay([readmit, block, Established(4), Changed(5, 2, "djI="), unrelated, block]).Blocks);
    }
}
