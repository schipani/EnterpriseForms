using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.DocumentSecurity;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Domain.Features.Imports;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.Sessions;
using AuthorizationAuthority.Infrastructure.Faults;
using EnterpriseForms.Integrity.Canonical;
using Xunit;
using static AuthorizationAuthority.Tests.ContributorWriteFixtures;
using H = AuthorizationAuthority.Tests.ContributorWriteProtocolTests.Harness;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-1 with the real <see cref="ContentService"/>, canonical encoding and HMAC provider over the in-memory store: intents
/// (authorization, refused levels, token, binding, creator, size, expiry backstop, restore and import binding), the Commit rules (§11.2
/// rules 1, 2, 3, 6 and the rule 5 hook) including the §11.3 hostile-database rows, the two enforcement phases and the activation's legacy
/// set, the release decision for every purpose and level, and the attachment levels on the verified projection. Existing document
/// behaviour without intents is unchanged (G-P1; the existing ContributorWriteProtocolTests run unchanged).
/// </summary>
public sealed class DocumentSecurityContentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ------------------------------------------------------------------------------------------------------------------------------
    // World
    // ------------------------------------------------------------------------------------------------------------------------------

    /// <summary>A record created in Phase 1 without an intent (its attachment h.Document v1 is unregistered) and a registered File field.</summary>
    private static async Task<H> WorldAsync(PublishedDocumentSecuritySettings? settings = null, bool publish = true)
    {
        var h = await new H().CreatedAsync();
        if (publish)
        {
            Publish(h, 1, settings);
        }

        return h;
    }

    private static void Publish(H h, int number, PublishedDocumentSecuritySettings? settings, string dataType = "File") =>
        h.Store.PublishedVersions.Add(new PublishedFormVersion
        {
            PublishedFormVersionId = Guid.CreateVersion7(),
            OrganizationId = h.Org,
            FormDefinitionId = Ids.Form,
            FormVersionNumber = number,
            LayoutDigest = new byte[32],
            FieldManifestJson = FieldSearchRules.WriteManifest([new PublishedFieldEntry(Ids.DocumentField, dataType, "Confidential", "ApplicationEncrypted", "Documents", DocumentSecurity: settings)]),
            RegisteredOn = DateTimeOffset.UtcNow,
        });

    private static void Pending(H h) => h.Store.Publications.Add(new FormVersionPublication
    {
        FormVersionPublicationId = Guid.CreateVersion7(), OrganizationId = h.Org, FormDefinitionId = Ids.Form, FormVersionNumber = 99, BusinessFormVersionId = Guid.CreateVersion7(),
        LayoutDigest = new byte[32], PublicationStateName = FormVersionPublicationStates.Pending, PreparedOn = DateTimeOffset.UtcNow,
    });

    private static Row Doc(H h, Guid id, byte fill = 9, long size = 1000, int version = 1, string verdict = "Clean", Guid? field = null) =>
        Attachment(h.Org, h.Record, id, "objects/" + id.ToString("N") + "/" + version)
            .With("plaintext_sha256", RowValue.Bytes(Fill(32, fill))).With("plaintext_size_bytes", RowValue.Int64(size))
            .With("version_number", RowValue.Int32(version)).With("scan_verdict", RowValue.Text(verdict)).With("field_definition_id", RowValue.Uuid(field ?? Ids.DocumentField));

    /// <summary>The existing document's next version (as the C10 replacement tests).</summary>
    private static List<Row> Replaced(H h, byte fill = 9, long size = 1000, int version = 2, string verdict = "Clean") =>
        [.. h.Rows().Where(r => r.ItemId != h.Document), Doc(h, h.Document, fill, size, version, verdict)];

    private static string Hex(byte fill) => Convert.ToHexStringLower(Fill(32, fill));

    private static RegisterDocumentIntentRequest NewIntent(H h, long size = 1000, string? level = null, Guid? field = null) =>
        new(h.Org, h.Record, field ?? Ids.DocumentField, DocumentIntentKinds.NewDocument, size, "upload-session-1", level);

    private static RegisterDocumentIntentRequest ReplacementIntent(H h, long size = 1000, string? level = null) =>
        new(h.Org, h.Record, Ids.DocumentField, DocumentIntentKinds.Replacement, size, "upload-session-2", level, ReplacesFileAttachmentId: h.Document);

    private static Task<DocumentAttachmentIntentResult> RegisterAsync(H h, RegisterDocumentIntentRequest request, Guid? user = null) =>
        h.Service.RegisterDocumentIntentAsync(H.Actor(user ?? h.Owner), request, Guid.CreateVersion7(), Ct);

    private static Task<DocumentAttachmentIntentState> BindAsync(H h, DocumentAttachmentIntentResult intent, byte fill = 9, Guid? user = null, string? token = null) =>
        h.Service.BindDocumentIntentContentAsync(H.Actor(user ?? h.Owner), new BindDocumentIntentContentRequest(h.Org, intent.DocumentAttachmentIntentId, token ?? intent.IntentTokenBase64!, Hex(fill)), Guid.CreateVersion7(), Ct);

    private static async Task<DocumentAttachmentIntentResult> BoundNewAsync(H h, byte fill = 9, long size = 1000)
    {
        var intent = await RegisterAsync(h, NewIntent(h, size));
        await BindAsync(h, intent, fill);
        return intent;
    }

    private static DocumentAttachmentIntent Stored(H h, DocumentAttachmentIntentResult intent) => h.Store.DocumentIntents.Single(i => i.DocumentAttachmentIntentId == intent.DocumentAttachmentIntentId);

    private static async Task<string> RefusedAsync(Func<Task> action) => (await Assert.ThrowsAsync<AuthorityException>(action)).ErrorCode;

    private static Task<ContentRevision> WriteAsync(H h, List<Row> rows) => h.WriteAsync(h.Owner, rows, withCurrent: true);

    private static Task<DocumentSecurityEnforcementActivation> ActivateAsync(H h) =>
        new DocumentSecurityEnforcementService(h.Store, TimeProvider.System).ActivateAsync(h.Org, new ActivateDocumentSecurityEnforcementRequest("DS-1 cut-over"), "operator-one", Guid.CreateVersion7(), Ct);

    /// <summary>
    /// Models a leaf accepted without passing the Commit rules (a hostile or defective path) through the harness's direct acceptance, and
    /// completes its content checkpoint body (record, revision, operation and root) so the shared read gate treats the head as delivered:
    /// the release decision then reaches its level check, which is what these tests exercise.
    /// </summary>
    private static async Task SmuggleAsync(H h, List<Row> rows)
    {
        await h.AcceptDirectlyAsync(rows);
        var operation = h.Head.CommittedOperationId!.Value;
        var entry = h.Store.Journal.Last(e => e.JournalStreamName == JournalStreamNames.Content && e.ContentChangeOperationId == operation);
        var envelope = JsonNode.Parse(entry.JournalEventBodyJson)!.AsObject();
        var body = envelope["body"]!.AsObject();
        body["committed_operation_id"] = operation.ToString("D");
        body["manifest_root_hex"] = Convert.ToHexStringLower(h.Head.CommittedManifestRoot);
        entry.JournalEventBodyJson = envelope.ToJsonString();
    }

    /// <summary>A receipt verifier that reports one operation's content checkpoint as not delivered (SEC-P12) and every other entry as delivered.</summary>
    private sealed class UndeliveredReceipts(Guid operation) : IJournalReceiptVerifier
    {
        public Task<JournalReceiptVerdict> VerifyAsync(SecurityJournalEntry entry, CancellationToken cancellationToken) =>
            Task.FromResult(entry.ContentChangeOperationId == operation
                ? new JournalReceiptVerdict(JournalReceiptStatus.NotVerified, JournalReceiptCodes.NotDelivered)
                : new JournalReceiptVerdict(JournalReceiptStatus.Verified, JournalReceiptCodes.Verified));

        public Task<JournalReceiptVerdict> VerifyStreamHeadAsync(SecurityJournalEntry entry, CancellationToken cancellationToken) => VerifyAsync(entry, cancellationToken);
    }

    private static List<SecurityJournalEntry> Audit(H h, string kind) => h.Store.Journal.Where(e => e.JournalStreamName == JournalStreamNames.Audit && e.JournalEventKind == kind).ToList();

    // ------------------------------------------------------------------------------------------------------------------------------
    // Intents
    // ------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ANewDocumentIntentAllocatesAVersion7IdAndReturnsTheTokenOnceKeepingOnlyItsDigest()
    {
        var h = await WorldAsync();
        var intent = await RegisterAsync(h, NewIntent(h));

        Assert.Equal(7, intent.FileAttachmentId.Version);
        Assert.Equal(DocumentSecurityLevels.Secured, intent.IntendedDocumentSecurityLevel);
        Assert.Equal([DocumentSecurityLevels.Secured], intent.EffectiveSettings.EffectivePermittedLevels);
        Assert.False(intent.ContentBound);
        var token = Convert.FromBase64String(intent.IntentTokenBase64!);
        Assert.Equal(32, token.Length);
        var stored = Stored(h, intent);
        Assert.Equal(SHA256.HashData(token), stored.IntentTokenDigest);
        Assert.Equal(DocumentIntentStateNames.Open, stored.IntentStateName);
        Assert.Equal(h.Owner, stored.IntentCreatorUserId);
        Assert.Equal(Ids.Form, stored.FormDefinitionId);
        Assert.Equal(stored.IntentCreatedOn + ContentService.IntentSessionLifetime, stored.IntentExpiresOn);

        // Journalled on the audit stream with the complete body; never the token.
        var journal = Assert.Single(Audit(h, ContentService.IntentRegisteredEvent));
        Assert.DoesNotContain(intent.IntentTokenBase64!, journal.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.Contains(Convert.ToHexStringLower(stored.IntentTokenDigest!), journal.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.Contains(intent.FileAttachmentId.ToString("D"), journal.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.DoesNotContain(intent.IntentTokenBase64!, intent.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnlyTheOwnerRegistersNewDocumentsAndAReplaceShareOnlyReplacements()
    {
        var h = await WorldAsync();
        Assert.Equal(AuthorityErrorCodes.NotFound, await RefusedAsync(() => RegisterAsync(h, NewIntent(h), h.Contributor)));
        Assert.Equal(AuthorityErrorCodes.NotFound, await RefusedAsync(() => RegisterAsync(h, ReplacementIntent(h), h.Contributor)));

        ContributorWriteProtocolTestsAccess.ReplaceShare(h);
        var replacement = await RegisterAsync(h, ReplacementIntent(h), h.Contributor);
        Assert.Equal(h.Document, replacement.FileAttachmentId);
        Assert.Equal(1, replacement.ReplacedAttachmentVersionNumber);
        Assert.Equal(AuthorityErrorCodes.NotFound, await RefusedAsync(() => RegisterAsync(h, NewIntent(h), h.Contributor)));

        // An unknown record, or one of another organization, is the same concealment-safe 404.
        Assert.Equal(AuthorityErrorCodes.NotFound, await RefusedAsync(() => RegisterAsync(h, NewIntent(h) with { FormRecordId = Guid.CreateVersion7() })));
    }

    [Theory]
    [InlineData(DocumentSecurityLevels.Protected, DocumentSecurityErrorCodes.LevelUnavailable)]
    [InlineData(DocumentSecurityLevels.Sealed, DocumentSecurityErrorCodes.LevelUnavailable)]
    [InlineData("Bogus", DocumentSecurityErrorCodes.LevelNotPermitted)]
    public async Task ProtectedAndSealedIntentsAreRefusedInDs1(string level, string expected)
    {
        var h = await WorldAsync();
        Assert.Equal(expected, await RefusedAsync(() => RegisterAsync(h, NewIntent(h, level: level))));
        Assert.Empty(h.Store.DocumentIntents);
    }

    [Fact]
    public async Task AProtectedOnlyFieldAcceptsNoNewDocumentsInDs1()
    {
        var h = await WorldAsync(new PublishedDocumentSecuritySettings([DocumentSecurityLevels.Protected], DocumentSecurityLevels.Protected, DocumentSecurityLevels.Protected));
        Assert.Equal(DocumentSecurityErrorCodes.LevelUnavailable, await RefusedAsync(() => RegisterAsync(h, NewIntent(h))));

        // The existing Secured document is below this field's minimum: its replacement is refused too.
        Assert.Equal(DocumentSecurityErrorCodes.BelowMinimum, await RefusedAsync(() => RegisterAsync(h, ReplacementIntent(h))));
    }

    [Fact]
    public async Task TheGoverningEntryIsTheLatestRegisteredPublicationContainingTheField()
    {
        // No registered publication, a non-File field and a pending publication are refused; the latest registered entry governs.
        var none = await WorldAsync(publish: false);
        Assert.Equal(DocumentSecurityErrorCodes.FieldNotRegistered, await RefusedAsync(() => RegisterAsync(none, NewIntent(none))));

        var text = await WorldAsync(publish: false);
        Publish(text, 1, null, dataType: "String");
        Assert.Equal(DocumentSecurityErrorCodes.FieldNotRegistered, await RefusedAsync(() => RegisterAsync(text, NewIntent(text))));

        var pending = await WorldAsync();
        Pending(pending);
        Assert.Equal(AuthorityErrorCodes.FormPublicationPending, await RefusedAsync(() => RegisterAsync(pending, NewIntent(pending))));

        var latest = await WorldAsync(new PublishedDocumentSecuritySettings([DocumentSecurityLevels.Secured], DocumentSecurityLevels.Secured, DocumentSecurityLevels.Secured));
        Publish(latest, 2, new PublishedDocumentSecuritySettings([DocumentSecurityLevels.Protected], DocumentSecurityLevels.Protected, DocumentSecurityLevels.Protected));
        Assert.Equal(DocumentSecurityErrorCodes.LevelUnavailable, await RefusedAsync(() => RegisterAsync(latest, NewIntent(latest))));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(ContentService.MaximumDeclaredContentSizeBytes + 1)]
    public async Task AnImpossibleDeclaredSizeIsRefused(long size)
    {
        var h = await WorldAsync();
        Assert.Equal(DocumentSecurityErrorCodes.IntentInvalid, await RefusedAsync(() => RegisterAsync(h, NewIntent(h, size))));
    }

    [Fact]
    public async Task BindingNeedsTheTokenOfTheCreatorAndBindsOnce()
    {
        var h = await WorldAsync();
        var intent = await RegisterAsync(h, NewIntent(h));
        var forged = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        Assert.Equal(DocumentSecurityErrorCodes.IntentTokenInvalid, await RefusedAsync(() => BindAsync(h, intent, token: forged)));
        Assert.Equal(DocumentSecurityErrorCodes.IntentTokenInvalid, await RefusedAsync(() => BindAsync(h, intent, token: "not base64!")));
        Assert.Equal(DocumentSecurityErrorCodes.IntentNotFound, await RefusedAsync(() => BindAsync(h, intent, user: h.Contributor)));
        Assert.Null(Stored(h, intent).BoundContentSha256);

        var bound = await BindAsync(h, intent, 9);
        Assert.True(bound.ContentBound);
        Assert.Equal(Fill(32, 9), Stored(h, intent).BoundContentSha256);
        Assert.True((await BindAsync(h, intent, 9)).ContentBound); // idempotent for the same digest
        Assert.Equal(DocumentSecurityErrorCodes.IntentAlreadyBound, await RefusedAsync(() => BindAsync(h, intent, 8)));
        var journal = Assert.Single(Audit(h, ContentService.IntentContentBoundEvent));
        Assert.DoesNotContain(intent.IntentTokenBase64!, journal.JournalEventBodyJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AbandonmentIsTheCreatorsAndTheBackstopClosesOnlyLongExpiredIntents()
    {
        var h = await WorldAsync();
        var mine = await RegisterAsync(h, NewIntent(h));
        Assert.Equal(DocumentSecurityErrorCodes.IntentInvalid, await RefusedAsync(() => h.Service.AbandonDocumentIntentAsync(H.Actor(h.Owner), new AbandonDocumentIntentRequest(h.Org, mine.DocumentAttachmentIntentId, "lower case"), Guid.CreateVersion7(), Ct)));
        Assert.Equal(DocumentSecurityErrorCodes.IntentNotFound, await RefusedAsync(() => h.Service.AbandonDocumentIntentAsync(H.Actor(h.Contributor), new AbandonDocumentIntentRequest(h.Org, mine.DocumentAttachmentIntentId, "CANCELLED"), Guid.CreateVersion7(), Ct)));
        var abandoned = await h.Service.AbandonDocumentIntentAsync(H.Actor(h.Owner), new AbandonDocumentIntentRequest(h.Org, mine.DocumentAttachmentIntentId, "CANCELLED"), Guid.CreateVersion7(), Ct);
        Assert.Equal(DocumentIntentStateNames.Abandoned, abandoned.IntentState);
        Assert.Equal(DocumentIntentStateNames.Abandoned, (await h.Service.AbandonDocumentIntentAsync(H.Actor(h.Owner), new AbandonDocumentIntentRequest(h.Org, mine.DocumentAttachmentIntentId, "CANCELLED"), Guid.CreateVersion7(), Ct)).IntentState);
        Assert.Equal(DocumentSecurityErrorCodes.IntentNotOpen, await RefusedAsync(() => BindAsync(h, mine)));

        // Expired but within the 48-hour grace: Bind is refused, the backstop leaves it; beyond the grace the backstop abandons it.
        var recent = await RegisterAsync(h, NewIntent(h));
        var old = await RegisterAsync(h, NewIntent(h));
        Stored(h, recent).IntentExpiresOn = DateTimeOffset.UtcNow.AddHours(-1);
        Stored(h, old).IntentExpiresOn = DateTimeOffset.UtcNow - ContentService.IntentBackstopGrace - TimeSpan.FromMinutes(1);
        Assert.Equal(DocumentSecurityErrorCodes.IntentNotOpen, await RefusedAsync(() => BindAsync(h, recent)));

        var result = await h.Service.AbandonExpiredDocumentIntentsAsync(100, Guid.CreateVersion7(), Ct);
        Assert.Equal(1, result.AbandonedIntentCount);
        Assert.Equal(DocumentIntentStateNames.Open, Stored(h, recent).IntentStateName);
        Assert.Equal(DocumentIntentStateNames.Abandoned, Stored(h, old).IntentStateName);
        Assert.Equal(ContentService.IntentExpiredReason, Stored(h, old).IntentClosureReasonCode);
        Assert.Equal(2, Audit(h, ContentService.IntentAbandonedEvent).Count);
        Assert.Equal(0, (await h.Service.AbandonExpiredDocumentIntentsAsync(100, Guid.CreateVersion7(), Ct)).AbandonedIntentCount);
    }

    // ------------------------------------------------------------------------------------------------------------------------------
    // Commit rules (§11.2) and hostile rows (§11.3)
    // ------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Phase1WithoutAnIntentIsUnchangedAndCreatesNoRegistration()
    {
        var h = await WorldAsync();
        var added = Guid.CreateVersion7();
        var revision = await WriteAsync(h, [.. h.Rows(), Doc(h, added)]);
        Assert.Equal(2, revision.CommittedContentRevision);
        Assert.Empty(h.Store.DocumentRegistrations);

        // A replacement without an intent is accepted too (Phase 1).
        Assert.Equal(3, (await WriteAsync(h, [.. Replaced(h), Doc(h, added)])).CommittedContentRevision);
        Assert.Empty(h.Store.DocumentRegistrations);
    }

    [Fact]
    public async Task Phase1WithAMatchingIntentRegistersTheDocumentAndJournalsIt()
    {
        var h = await WorldAsync();
        var intent = await BoundNewAsync(h);
        var revision = await WriteAsync(h, [.. h.Rows(), Doc(h, intent.FileAttachmentId)]);

        var registration = Assert.Single(h.Store.DocumentRegistrations);
        Assert.Equal(intent.FileAttachmentId, registration.FileAttachmentId);
        Assert.Equal(DocumentSecurityLevels.Secured, registration.DocumentSecurityLevel);
        Assert.Equal(1, registration.RegistrationRevision);
        Assert.Equal(revision.CommittedContentRevision, registration.RegisteredOnContentRevision);
        var stored = Stored(h, intent);
        Assert.Equal(DocumentIntentStateNames.Consumed, stored.IntentStateName);
        Assert.Equal(registration.RegisteredByContentChangeOperationId, stored.ConsumedByContentChangeOperationId);

        var checkpoint = h.Store.Journal.Last(e => e.JournalStreamName == JournalStreamNames.Content && e.JournalEventKind == "ContentHeadCommitted");
        Assert.Contains("document_security_intents_consumed", checkpoint.JournalEventBodyJson, StringComparison.Ordinal);
        using var body = JsonDocument.Parse(checkpoint.JournalEventBodyJson);
        var entry = Assert.Single(body.RootElement.GetProperty("body").GetProperty("document_security_intents_consumed").EnumerateArray());
        Assert.Equal(intent.DocumentAttachmentIntentId, entry.GetProperty("document_attachment_intent_id").GetGuid());
        Assert.True(entry.GetProperty("registration_created").GetBoolean());
        Assert.Equal(1, entry.GetProperty("registration_revision").GetInt64());

        // The intent is consumed: the same attachment version cannot be committed again through it.
        Assert.DoesNotContain(h.Store.DocumentIntents, i => i.IntentStateName == DocumentIntentStateNames.Open);
    }

    [Fact]
    public async Task AReplacementThroughAnIntentKeepsTheRegisteredLevelAndCreatesNoSecondRegistration()
    {
        var h = await WorldAsync();
        var intent = await RegisterAsync(h, ReplacementIntent(h));
        await BindAsync(h, intent, 4);
        await WriteAsync(h, Replaced(h, fill: 4));
        Assert.Equal(DocumentIntentStateNames.Consumed, Stored(h, intent).IntentStateName);
        Assert.Empty(h.Store.DocumentRegistrations); // a pre-feature document stays unregistered (Secured)

        // A registered document's replacement intent whose level differs from the registration is refused (rule 5 hook).
        var added = await BoundNewAsync(h, 5);
        await WriteAsync(h, [.. Replaced(h, fill: 4), Doc(h, added.FileAttachmentId, 5)]);
        var registration = h.Store.DocumentRegistrations.Single(r => r.FileAttachmentId == added.FileAttachmentId);
        var next = await RegisterAsync(h, new RegisterDocumentIntentRequest(h.Org, h.Record, Ids.DocumentField, DocumentIntentKinds.Replacement, 1000, "s", ReplacesFileAttachmentId: added.FileAttachmentId));
        await BindAsync(h, next, 6);
        registration.DocumentSecurityLevel = DocumentSecurityLevels.Protected; // as if a level change had been accepted
        // BL-DOCSEC-01 DS-2a (Commit rule 5): a document that became Protected after the intent was registered is refused as a PIN change.
        Assert.Equal(DocumentPinErrorCodes.PinChanged,
            await RefusedAsync(() => WriteAsync(h, [.. Replaced(h, fill: 4), Doc(h, added.FileAttachmentId, 6, version: 2)])));
        Assert.Equal(1, registration.RegistrationRevision);
    }

    [Theory]
    [InlineData("digest")]
    [InlineData("size")]
    [InlineData("field")]
    [InlineData("unbound")]
    [InlineData("scan")]
    public async Task AnIntentPresentInPhase1IsFullyEnforced(string tamper)
    {
        var h = await WorldAsync();
        var intent = tamper == "unbound" ? await RegisterAsync(h, NewIntent(h)) : await BoundNewAsync(h);
        var row = tamper switch
        {
            "digest" => Doc(h, intent.FileAttachmentId, fill: 8),
            "size" => Doc(h, intent.FileAttachmentId, size: 999),
            "field" => Doc(h, intent.FileAttachmentId, field: h.OtherField),
            "scan" => Doc(h, intent.FileAttachmentId, verdict: "Infected"),
            _ => Doc(h, intent.FileAttachmentId),
        };
        var expected = tamper switch
        {
            "unbound" => DocumentSecurityErrorCodes.CommitIntentUnbound,
            "scan" => DocumentSecurityErrorCodes.CommitScanVerdict,
            _ => DocumentSecurityErrorCodes.CommitIntentMismatch,
        };
        var before = h.Head.CommittedContentRevision;
        Assert.Equal(expected, await RefusedAsync(() => WriteAsync(h, [.. h.Rows(), row])));
        Assert.Equal(before, h.Head.CommittedContentRevision);
        Assert.Empty(h.Store.DocumentRegistrations);
        Assert.Equal(DocumentIntentStateNames.Open, Stored(h, intent).IntentStateName);
        Assert.Equal(ContentService.DocumentSecurityAbortReason, h.Store.Operations.Last().OperationQuarantineReasonCode);
    }

    [Fact]
    public async Task AnIntentIsBoundToItsCreator()
    {
        // A contributor's replacement intent cannot be consumed by an owner's commit (and vice versa).
        var h = await WorldAsync();
        ContributorWriteProtocolTestsAccess.ReplaceShare(h);
        var intent = await RegisterAsync(h, ReplacementIntent(h), h.Contributor);
        await BindAsync(h, intent, 4, h.Contributor);
        // Finding 5: refused with the specific conflict (another user's upload is in progress), not a generic mismatch.
        Assert.Equal(DocumentSecurityErrorCodes.CommitIntentHeldByAnotherUser, await RefusedAsync(() => WriteAsync(h, Replaced(h, fill: 4))));
        Assert.Equal(DocumentIntentStateNames.Open, Stored(h, intent).IntentStateName);
    }

    [Fact]
    public async Task SwappedIdsOrContentBetweenTwoOpenIntentsAreRefused()
    {
        var h = await WorldAsync();
        var first = await BoundNewAsync(h, 1);
        var second = await BoundNewAsync(h, 2);
        Assert.Equal(DocumentSecurityErrorCodes.CommitIntentMismatch,
            await RefusedAsync(() => WriteAsync(h, [.. h.Rows(), Doc(h, first.FileAttachmentId, 2), Doc(h, second.FileAttachmentId, 1)])));
        Assert.Empty(h.Store.DocumentRegistrations);

        // The same content under the right ids commits both.
        await WriteAsync(h, [.. h.Rows(), Doc(h, first.FileAttachmentId, 1), Doc(h, second.FileAttachmentId, 2)]);
        Assert.Equal(2, h.Store.DocumentRegistrations.Count);
    }

    [Fact]
    public async Task ASwappedVersionPointerIsRefused()
    {
        // A replacement intent for version 1 cannot be consumed by another version (the C10 rule refuses a skipped version first).
        var h = await WorldAsync();
        var intent = await RegisterAsync(h, ReplacementIntent(h));
        await BindAsync(h, intent, 4);
        await Assert.ThrowsAsync<AuthorityException>(() => WriteAsync(h, Replaced(h, fill: 4, version: 3)));
        Assert.Equal(DocumentIntentStateNames.Open, Stored(h, intent).IntentStateName);

        // A new-document intent's id staged as a version 2 of nothing: refused (new attachments start at the intent's shape).
        var fresh = await BoundNewAsync(h, 5);
        Assert.Equal(DocumentSecurityErrorCodes.CommitIntentMismatch, await RefusedAsync(() => WriteAsync(h, [.. h.Rows(), Doc(h, fresh.FileAttachmentId, 5, version: 2)])));
    }

    [Fact]
    public async Task AForgedLevelIsNeverTakenFromTheBusinessAndAnUnavailableIntentLevelIsRefusedAtCommit()
    {
        var h = await WorldAsync();
        var intent = await BoundNewAsync(h);
        Stored(h, intent).IntendedDocumentSecurityLevel = DocumentSecurityLevels.Protected; // the level only the Authority holds
        Assert.Equal(DocumentSecurityErrorCodes.LevelUnavailable, await RefusedAsync(() => WriteAsync(h, [.. h.Rows(), Doc(h, intent.FileAttachmentId)])));
        Assert.Empty(h.Store.DocumentRegistrations);
    }

    [Fact]
    public async Task APublicationPendingBetweenIntentAndCommitRefusesTheCommit()
    {
        var h = await WorldAsync();
        var intent = await BoundNewAsync(h);
        Pending(h);
        Assert.Equal(AuthorityErrorCodes.FormPublicationPending, await RefusedAsync(() => WriteAsync(h, [.. h.Rows(), Doc(h, intent.FileAttachmentId)])));

        // A Phase 1 write without document changes is unaffected by the pending publication (G-P1).
        Assert.Equal(2, (await WriteAsync(h, h.Rows("after"))).CommittedContentRevision);
    }

    [Fact]
    public async Task TheFieldSettingsViewReadsTheRegisteredEntryAndIgnoresAPendingOrTamperedLayout()
    {
        var h = await WorldAsync(new PublishedDocumentSecuritySettings([DocumentSecurityLevels.Secured], DocumentSecurityLevels.Secured, DocumentSecurityLevels.Secured));

        // A pending publication whose manifest claims a looser field (and a tampered layout digest) is not the governing entry.
        h.Store.Publications.Add(new FormVersionPublication
        {
            FormVersionPublicationId = Guid.CreateVersion7(), OrganizationId = h.Org, FormDefinitionId = Ids.Form, FormVersionNumber = 2, BusinessFormVersionId = Guid.CreateVersion7(),
            LayoutDigest = Fill(32, 0xEE), PublicationStateName = FormVersionPublicationStates.Pending, PreparedOn = DateTimeOffset.UtcNow,
            FieldManifestJson = FieldSearchRules.WriteManifest([new PublishedFieldEntry(Ids.DocumentField, "File", "Confidential", "ApplicationEncrypted", "Documents",
                DocumentSecurity: new PublishedDocumentSecuritySettings([DocumentSecurityLevels.Secured, DocumentSecurityLevels.Protected], DocumentSecurityLevels.Secured, DocumentSecurityLevels.Protected))]),
        });

        var view = await h.Service.GetFieldDocumentSecuritySettingsAsync(H.Actor(h.Owner), h.Org, Ids.Form, Ids.DocumentField, Ct);
        Assert.Equal(1, view.GoverningFormVersionNumber);
        Assert.Equal([DocumentSecurityLevels.Secured], view.FieldSettings.PermittedDocumentSecurityLevels);
        Assert.Equal([DocumentSecurityLevels.Secured], view.EffectiveSettings.EffectivePermittedLevels);
        Assert.True(view.PublicationPending);

        // A field that is not a File field of a registered publication is not found.
        Assert.Equal(DocumentSecurityErrorCodes.FieldNotRegistered, await RefusedAsync(() => h.Service.GetFieldDocumentSecuritySettingsAsync(H.Actor(h.Owner), h.Org, Ids.Form, Guid.CreateVersion7(), Ct)));
    }

    // ------------------------------------------------------------------------------------------------------------------------------
    // Phase 2
    // ------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ActivationWritesTheLegacySetOnceAndJournalsIt()
    {
        var h = await WorldAsync();
        var registered = await BoundNewAsync(h, 3);
        await WriteAsync(h, [.. h.Rows(), Doc(h, registered.FileAttachmentId, 3)]);

        var activation = await ActivateAsync(h);
        Assert.False(activation.AlreadyActive);
        Assert.Equal(DocumentSecurityEnforcementPhases.Enforced, activation.EnforcementPhaseName);
        Assert.Equal(1, activation.LegacyAttachmentCount);
        var legacy = Assert.Single(h.Store.DocumentLegacyAttachments);
        Assert.Equal(h.Document, legacy.FileAttachmentId);
        Assert.Equal(h.State.ContentIntegrityRevision, activation.CutOverContentIntegrityRevision);
        Assert.Equal(Convert.ToHexStringLower(DocumentSecurityEnforcementService.LegacySetDigest([(h.Record, h.Document)])), activation.LegacyAttachmentSetDigestHex);
        var journal = Assert.Single(Audit(h, DocumentSecurityEnforcementService.ActivatedEvent));
        Assert.Contains(h.Document.ToString("D"), journal.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.Contains(activation.LegacyAttachmentSetDigestHex, journal.JournalEventBodyJson, StringComparison.Ordinal);

        var again = await ActivateAsync(h);
        Assert.True(again.AlreadyActive);
        Assert.Equal(activation.LegacyAttachmentSetDigestHex, again.LegacyAttachmentSetDigestHex);
        Assert.Equal(activation.CutOverContentIntegrityRevision, again.CutOverContentIntegrityRevision);
        Assert.Single(h.Store.DocumentLegacyAttachments);
        Assert.Single(Audit(h, DocumentSecurityEnforcementService.ActivatedEvent));
    }

    [Fact]
    public async Task Phase2RefusesEveryNewOrChangedAttachmentWithoutAnIntent()
    {
        var h = await WorldAsync();
        await ActivateAsync(h);

        // An unregistered id (no intent names it) and a changed version without an intent (no re-key issuer exists yet).
        Assert.Equal(DocumentSecurityErrorCodes.CommitIntentMissing, await RefusedAsync(() => WriteAsync(h, [.. h.Rows(), Doc(h, Guid.CreateVersion7())])));
        Assert.Equal(DocumentSecurityErrorCodes.CommitIntentMissing, await RefusedAsync(() => WriteAsync(h, Replaced(h))));

        // Writes that carry the documents unchanged still commit; an intent-backed new document commits and is registered.
        Assert.Equal(2, (await WriteAsync(h, h.Rows("after"))).CommittedContentRevision);
        var intent = await BoundNewAsync(h);
        await WriteAsync(h, [.. h.Rows("after"), Doc(h, intent.FileAttachmentId)]);
        Assert.Single(h.Store.DocumentRegistrations);

        // A pending publication refuses every Phase 2 document change.
        var replacement = await RegisterAsync(h, ReplacementIntent(h));
        await BindAsync(h, replacement, 4);
        Pending(h);
        Assert.Equal(AuthorityErrorCodes.FormPublicationPending, await RefusedAsync(() => WriteAsync(h, [.. Replaced(h, fill: 4), Doc(h, intent.FileAttachmentId)])));
    }

    // ------------------------------------------------------------------------------------------------------------------------------
    // Restore and import intents
    // ------------------------------------------------------------------------------------------------------------------------------

    private static DocumentRestoreSource SourceOf(H h)
    {
        var (row, signature) = h.Accepted.Single(a => a.Row.ItemId == h.Document);
        return new DocumentRestoreSource(h.Document, 1, row.Base64, Convert.ToBase64String(signature));
    }

    [Fact]
    public async Task ARestoreIntentVerifiesTheSourceRowAndBindsItsDigest()
    {
        var h = await WorldAsync();
        var source = SourceOf(h);
        var restore = await RegisterAsync(h, new RegisterDocumentIntentRequest(h.Org, h.Record, Ids.DocumentField, DocumentIntentKinds.Restore, 1000, "restore-1", RestoreSource: source, RestoreIntoNewAttachment: true));
        Assert.True(restore.ContentBound);
        Assert.Null(restore.IntentTokenBase64);
        Assert.NotEqual(h.Document, restore.FileAttachmentId);
        Assert.Equal(Fill(32, 9), Stored(h, restore).BoundContentSha256);

        await WriteAsync(h, [.. h.Rows(), Doc(h, restore.FileAttachmentId)]);
        Assert.Equal(restore.FileAttachmentId, Assert.Single(h.Store.DocumentRegistrations).FileAttachmentId);

        // A forged signature, another field, a wrong size and malformed bytes are refused.
        Assert.Equal(DocumentSecurityErrorCodes.RestoreSourceUnverified, await RefusedAsync(() => RegisterAsync(h, new RegisterDocumentIntentRequest(h.Org, h.Record, Ids.DocumentField, DocumentIntentKinds.Restore, 1000, "r",
            RestoreSource: source with { SourceRowSignatureBase64 = Convert.ToBase64String(new byte[32]) }, RestoreIntoNewAttachment: true))));
        Assert.Equal(DocumentSecurityErrorCodes.RestoreSourceUnverified, await RefusedAsync(() => RegisterAsync(h, new RegisterDocumentIntentRequest(h.Org, h.Record, Ids.DocumentField, DocumentIntentKinds.Restore, 999, "r",
            RestoreSource: source, RestoreIntoNewAttachment: true))));
        Assert.Equal(DocumentSecurityErrorCodes.RestoreSourceUnverified, await RefusedAsync(() => RegisterAsync(h, new RegisterDocumentIntentRequest(h.Org, h.Record, Ids.DocumentField, DocumentIntentKinds.Restore, 1000, "r",
            RestoreSource: source with { SourceCanonicalBytesBase64 = Convert.ToBase64String([1, 2, 3]) }, RestoreIntoNewAttachment: true))));
        Assert.Equal(DocumentSecurityErrorCodes.RestoreSourceUnverified, await RefusedAsync(() => RegisterAsync(h, new RegisterDocumentIntentRequest(h.Org, h.Record, Ids.DocumentField, DocumentIntentKinds.Restore, 1000, "r",
            RestoreSource: source with { SourceAttachmentVersionNumber = 2 }, RestoreIntoNewAttachment: true))));
    }

    [Fact]
    public async Task ARestoreAsTheNextVersionOfTheSameDocumentCommits()
    {
        var h = await WorldAsync();
        var source = SourceOf(h);
        await WriteAsync(h, Replaced(h, fill: 4)); // version 2 is current (Phase 1, no intent)
        var restore = await RegisterAsync(h, new RegisterDocumentIntentRequest(h.Org, h.Record, Ids.DocumentField, DocumentIntentKinds.Restore, 1000, "restore-2", RestoreSource: source));
        Assert.Equal(h.Document, restore.FileAttachmentId);
        Assert.Equal(2, restore.ReplacedAttachmentVersionNumber);
        await WriteAsync(h, Replaced(h, fill: 9, version: 3));
        Assert.Equal(DocumentIntentStateNames.Consumed, Stored(h, restore).IntentStateName);
    }

    /// <summary>Removes the C10 WP8 version evidence from every leaf of the document (a head accepted before WP8).</summary>
    private static void StripVersionEvidence(H h)
    {
        foreach (var leaf in h.Store.ManifestLeaves.Where(l => l.ManifestItemId == h.Document))
        {
            leaf.AttachmentVersionNumber = null;
            leaf.AttachmentContentFingerprint = null;
        }
    }

    private static RecordManifestLeaf CurrentLeaf(H h) => h.Store.ManifestLeaves.Single(l => l.ManifestItemId == h.Document && l.RecordManifestCommitId == h.Head.CurrentRecordManifestCommitId);

    /// <summary>The attachment's current accepted row and signature, as the business presents it from its verified snapshot.</summary>
    private static DocumentCurrentAttachmentRow CurrentRow(H h, Guid? attachment = null)
    {
        var (row, signature) = h.Accepted.Single(a => a.Row.ItemId == (attachment ?? h.Document));
        return new DocumentCurrentAttachmentRow(row.Base64, Convert.ToBase64String(signature));
    }

    [Fact]
    public async Task APreC10HeadIsReplacedInPhase1ThroughItsVerifiedCurrentRow()
    {
        // C-253 review 2 B-M1: a head accepted before the C10 version evidence. The presented current row is verified against the accepted
        // leaf (canonical payload digest and row signature) and its version number is bound; without it the version is unknown and refused.
        var h = await WorldAsync();
        StripVersionEvidence(h);
        Assert.Equal(DocumentSecurityErrorCodes.IntentInvalid, await RefusedAsync(() => RegisterAsync(h, ReplacementIntent(h))));

        var intent = await RegisterAsync(h, ReplacementIntent(h) with { CurrentAttachmentRow = CurrentRow(h) });
        Assert.Equal(h.Document, intent.FileAttachmentId);
        Assert.Equal(1, intent.ReplacedAttachmentVersionNumber);
        Assert.Equal(1, Stored(h, intent).ReplacedAttachmentVersionNumber);
        await BindAsync(h, intent, 4);
        await WriteAsync(h, Replaced(h, fill: 4));
        Assert.Equal(DocumentIntentStateNames.Consumed, Stored(h, intent).IntentStateName);
        Assert.Equal(2, h.Head.CommittedContentRevision);
        Assert.Equal(2, CurrentLeaf(h).AttachmentVersionNumber);
    }

    [Fact]
    public async Task APreC10HeadIsRestoredInPlaceInPhase1ThroughItsVerifiedCurrentRow()
    {
        var h = await WorldAsync();
        var source = SourceOf(h);
        await WriteAsync(h, Replaced(h, fill: 4)); // version 2 is current (Phase 1, no intent)
        StripVersionEvidence(h);
        var inPlace = new RegisterDocumentIntentRequest(h.Org, h.Record, Ids.DocumentField, DocumentIntentKinds.Restore, 1000, "restore-pre-c10", RestoreSource: source);
        Assert.Equal(DocumentSecurityErrorCodes.IntentInvalid, await RefusedAsync(() => RegisterAsync(h, inPlace)));

        var restore = await RegisterAsync(h, inPlace with { CurrentAttachmentRow = CurrentRow(h) });
        Assert.Equal(h.Document, restore.FileAttachmentId);
        Assert.Equal(2, restore.ReplacedAttachmentVersionNumber);
        await WriteAsync(h, Replaced(h, fill: 9, version: 3));
        Assert.Equal(DocumentIntentStateNames.Consumed, Stored(h, restore).IntentStateName);

        // A restore into a new attachment carries no current row (its target does not exist yet).
        Assert.Equal(DocumentSecurityErrorCodes.IntentInvalid, await RefusedAsync(() => RegisterAsync(h, inPlace with { RestoreIntoNewAttachment = true, CurrentAttachmentRow = CurrentRow(h) })));
        Assert.Equal(DocumentSecurityErrorCodes.IntentInvalid, await RefusedAsync(() => RegisterAsync(h, NewIntent(h) with { CurrentAttachmentRow = CurrentRow(h) })));
    }

    public static TheoryData<string> Tampering() => ["signature", "other-row", "forged-version", "malformed", "empty"];

    [Theory]
    [MemberData(nameof(Tampering))]
    public async Task ATamperedPresentedCurrentRowIsRefusedAndBindsNothing(string tamper)
    {
        var h = await WorldAsync();
        StripVersionEvidence(h);
        var genuine = CurrentRow(h);
        var presented = tamper switch
        {
            "signature" => genuine with { RowSignatureBase64 = Convert.ToBase64String(new byte[32]) },
            "other-row" => CurrentRow(h, h.Other),
            // The same attachment, re-encoded claiming version 7, with the genuine signature: not the accepted bytes.
            "forged-version" => genuine with { CanonicalBytesBase64 = h.Stage([Doc(h, h.Document, version: 7)], Guid.CreateVersion7()).Single().Base64 },
            "malformed" => genuine with { CanonicalBytesBase64 = Convert.ToBase64String([1, 2, 3]) },
            _ => new DocumentCurrentAttachmentRow(string.Empty, string.Empty),
        };

        Assert.Equal(DocumentSecurityErrorCodes.IntentInvalid, await RefusedAsync(() => RegisterAsync(h, ReplacementIntent(h) with { CurrentAttachmentRow = presented })));
        Assert.Equal(DocumentSecurityErrorCodes.IntentInvalid, await RefusedAsync(() => RegisterAsync(h,
            new RegisterDocumentIntentRequest(h.Org, h.Record, Ids.DocumentField, DocumentIntentKinds.Restore, 1000, "r", RestoreSource: SourceOf(h), CurrentAttachmentRow: presented))));
        Assert.Empty(h.Store.DocumentIntents);
    }

    [Fact]
    public async Task APresentedRowIsVerifiedEvenWhenTheLeafCarriesItsVersion()
    {
        var h = await WorldAsync();
        Assert.Equal(1, (await RegisterAsync(h, ReplacementIntent(h) with { CurrentAttachmentRow = CurrentRow(h) })).ReplacedAttachmentVersionNumber);
        Assert.Equal(DocumentSecurityErrorCodes.IntentInvalid, await RefusedAsync(() => RegisterAsync(h, ReplacementIntent(h) with { CurrentAttachmentRow = CurrentRow(h, h.Other) })));

        // Leaf evidence and the verified row disagree (a defective or tampered leaf): refused, neither is chosen.
        CurrentLeaf(h).AttachmentVersionNumber = 5;
        Assert.Equal(DocumentSecurityErrorCodes.IntentInvalid, await RefusedAsync(() => RegisterAsync(h, ReplacementIntent(h) with { CurrentAttachmentRow = CurrentRow(h) })));
    }

    private static ImportAuthorization Import(H h, Guid requestedBy, long size = 1000, byte fill = 9, bool revoked = false) =>
        Import(h, requestedBy, [new(0, 1, Ids.DocumentField, Hex(fill), size)], revoked);

    private static ImportAuthorization Import(H h, Guid requestedBy, List<ImportDocumentEntry> entries, bool revoked = false)
    {
        var authorization = new ImportAuthorization
        {
            ImportAuthorizationId = Guid.CreateVersion7(), OrganizationId = h.Org, ImportJobId = Guid.CreateVersion7(), RequestedByAuthorityUserId = requestedBy,
            ApprovedItemSetDigest = Fill(32, 0x42), AuthorizationExpiresOn = DateTimeOffset.UtcNow.AddHours(1), AuthorizationRevokedOn = revoked ? DateTimeOffset.UtcNow : null,
        };
        h.Store.ImportAuthorizations.Add(authorization);
        h.Store.ImportItems.Add(new ImportAuthorizationItem
        {
            ImportAuthorizationItemId = Guid.CreateVersion7(), ImportAuthorizationId = authorization.ImportAuthorizationId, OrganizationId = h.Org, DerivedFormRecordId = h.Record, FormDefinitionId = Ids.Form,
            DocumentEntriesJson = JsonSerializer.Serialize(entries, CanonicalJson.Options), DocumentEntryCount = entries.Count,
        });
        return authorization;
    }

    private static RegisterDocumentIntentRequest ImportIntent(H h, ImportAuthorization authorization, string? digest = null, byte fill = 9, long size = 1000, int? ordinal = 0) =>
        new(h.Org, h.Record, Ids.DocumentField, DocumentIntentKinds.Import, size, "import-1",
            ImportBinding: new DocumentImportBinding(authorization.ImportAuthorizationId, digest ?? Hex(0x42), Hex(fill), ordinal));

    [Fact]
    public async Task AnImportIntentIsBoundToALiveImportAndItsVerifiedManifest()
    {
        var h = await WorldAsync();
        var live = Import(h, h.Owner);
        var intent = await RegisterAsync(h, ImportIntent(h, live));
        Assert.True(intent.ContentBound);
        Assert.Null(intent.IntentTokenBase64);
        Assert.Equal(Fill(32, 0x42), Stored(h, intent).ImportManifestDigest);
        await WriteAsync(h, [.. h.Rows(), Doc(h, intent.FileAttachmentId)]);
        Assert.Single(h.Store.DocumentRegistrations);

        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(h, ImportIntent(h, live, digest: Hex(0x43)))));
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(h, ImportIntent(h, live, fill: 8))));
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(h, ImportIntent(h, live, size: 999))));
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(h, ImportIntent(h, Import(h, h.Owner, revoked: true)))));
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(h, ImportIntent(h, Import(h, h.Contributor)))));
    }

    private static RegisterDocumentIntentRequest NextImportIntent(H h, ImportAuthorization authorization, Guid attachment, byte fill, bool withRow = true, int ordinal = 0) =>
        new(h.Org, h.Record, Ids.DocumentField, DocumentIntentKinds.Import, 1000, "import-next", ReplacesFileAttachmentId: attachment,
            ImportBinding: new DocumentImportBinding(authorization.ImportAuthorizationId, Hex(0x42), Hex(fill), ordinal), CurrentAttachmentRow: withRow ? CurrentRow(h, attachment) : null);

    [Fact]
    public async Task ALaterImportedVersionIsBoundToTheAuthoritysImportEvidenceAndAHostileSwapIsRefused()
    {
        // C-253 review 2 B-m5: version 2 of an imported document is an Import intent bound to the previous accepted version (produced by a
        // consumed import intent of the same authorization) and to the approved manifest entry for version 2, never a business-held digest.
        var h = await WorldAsync();
        var authorization = Import(h, h.Owner, [new(0, 1, Ids.DocumentField, Hex(9), 1000), new(0, 2, Ids.DocumentField, Hex(4), 1000)]);
        var first = await RegisterAsync(h, ImportIntent(h, authorization));
        var attachment = first.FileAttachmentId;
        await WriteAsync(h, [.. h.Rows(), Doc(h, attachment)]);

        // The bytes the manifest does not list for version 2 are refused at registration.
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(h, NextImportIntent(h, authorization, attachment, 7))));

        var second = await RegisterAsync(h, NextImportIntent(h, authorization, attachment, 4));
        Assert.Equal((attachment, 1, true, (string?)null), (second.FileAttachmentId, second.ReplacedAttachmentVersionNumber, second.ContentBound, second.IntentTokenBase64));
        Assert.Equal(Fill(32, 4), Stored(h, second).BoundContentSha256);
        Assert.Equal(authorization.ImportAuthorizationId, Stored(h, second).ImportAuthorizationId);

        // A hostile swap of the version-2 bytes (another digest staged under the intent) is refused at Commit; nothing is accepted.
        Assert.Equal(DocumentSecurityErrorCodes.CommitIntentMismatch, await RefusedAsync(() => WriteAsync(h, [.. h.Rows(), Doc(h, attachment, fill: 7, version: 2)])));
        Assert.Equal(2, h.Head.CommittedContentRevision);
        Assert.Equal(DocumentIntentStateNames.Open, Stored(h, second).IntentStateName);

        await WriteAsync(h, [.. h.Rows(), Doc(h, attachment, fill: 4, version: 2)]);
        Assert.Equal(DocumentIntentStateNames.Consumed, Stored(h, second).IntentStateName);
        Assert.Equal(DocumentSecurityLevels.Secured, h.Store.DocumentRegistrations.Single(r => r.FileAttachmentId == attachment).DocumentSecurityLevel);

        // The manifest lists no version 3: the chain ends.
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(h, NextImportIntent(h, authorization, attachment, 4))));
    }

    [Fact]
    public async Task ALaterImportedVersionNeedsAnAuthorityVerifiedChain()
    {
        // C-253 N-1, Phase 1 with no prior intent: h.Document version 1 was committed (by an import before DS-1) without any intent. Its
        // later version is accepted through the Phase 1 fallback, bound to the verified current row and the approved document's next version.
        var h = await WorldAsync();
        var preDs1 = Import(h, h.Owner, [new(0, 1, Ids.DocumentField, Hex(9), 1000), new(0, 2, Ids.DocumentField, Hex(5), 1000)]);
        // The fallback needs the verified current row (it carries version 1's digest) and the document's version 1 must be those bytes.
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(h, NextImportIntent(h, preDs1, h.Document, 5, withRow: false))));
        var otherBytes = Import(h, h.Owner, [new(0, 1, Ids.DocumentField, Hex(8), 1000), new(0, 2, Ids.DocumentField, Hex(5), 1000)]);
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(h, NextImportIntent(h, otherBytes, h.Document, 5))));
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(h, NextImportIntent(h, preDs1, h.Document, 7))));
        Assert.Empty(h.Store.DocumentIntents);

        var fallback = await RegisterAsync(h, NextImportIntent(h, preDs1, h.Document, 5));
        Assert.Equal((h.Document, 1, true), (fallback.FileAttachmentId, fallback.ReplacedAttachmentVersionNumber, fallback.ContentBound));
        Assert.Equal((DocumentIntentKinds.Import, (int?)0, preDs1.ImportAuthorizationId), (Stored(h, fallback).IntentKindName, Stored(h, fallback).ImportAttachmentOrdinal, Stored(h, fallback).ImportAuthorizationId));
        await WriteAsync(h, Replaced(h, fill: 5));
        Assert.Equal(DocumentIntentStateNames.Consumed, Stored(h, fallback).IntentStateName);

        // C-253 N-1, Phase 1 with a prior intent but no matching chain: once any intent names the attachment, the fallback is closed.
        var withIntent = await WorldAsync();
        var abandoned = await RegisterAsync(withIntent, ReplacementIntent(withIntent));
        await withIntent.Service.AbandonDocumentIntentAsync(H.Actor(withIntent.Owner), new AbandonDocumentIntentRequest(withIntent.Org, abandoned.DocumentAttachmentIntentId, "CANCELLED"), Guid.CreateVersion7(), Ct);
        var listed = Import(withIntent, withIntent.Owner, [new(0, 1, Ids.DocumentField, Hex(9), 1000), new(0, 2, Ids.DocumentField, Hex(5), 1000)]);
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(withIntent, NextImportIntent(withIntent, listed, withIntent.Document, 5))));

        // C-253 N-1, Phase 2: there is no grandfathering path (§4.3), even for a legacy attachment without any intent.
        var phase2 = await WorldAsync();
        await ActivateAsync(phase2);
        var phase2Import = Import(phase2, phase2.Owner, [new(0, 1, Ids.DocumentField, Hex(9), 1000), new(0, 2, Ids.DocumentField, Hex(5), 1000)]);
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(phase2, NextImportIntent(phase2, phase2Import, phase2.Document, 5))));
        Assert.Empty(phase2.Store.DocumentIntents);

        // A version produced by one import authorization is not extended by another (even listing the same bytes).
        h = await WorldAsync();
        var producing = Import(h, h.Owner, [new(0, 1, Ids.DocumentField, Hex(9), 1000), new(0, 2, Ids.DocumentField, Hex(4), 1000)]);
        var first = await RegisterAsync(h, ImportIntent(h, producing));
        await WriteAsync(h, [.. h.Rows(), Doc(h, first.FileAttachmentId)]);
        var other = Import(h, h.Owner, [new(0, 1, Ids.DocumentField, Hex(9), 1000), new(0, 2, Ids.DocumentField, Hex(4), 1000)]);
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(h, NextImportIntent(h, other, first.FileAttachmentId, 4))));

        // Version 2 listed for another document (another ordinal whose version 1 has other bytes) does not bind, under either ordinal.
        var crossed = Import(h, h.Owner, [new(0, 1, Ids.DocumentField, Hex(9), 1000), new(1, 1, Ids.DocumentField, Hex(8), 1000), new(1, 2, Ids.DocumentField, Hex(6), 1000)]);
        var crossedFirst = await RegisterAsync(h, ImportIntent(h, crossed) with { UploadSessionReference = "import-crossed" });
        await WriteAsync(h, [.. h.Rows(), Doc(h, first.FileAttachmentId), Doc(h, crossedFirst.FileAttachmentId)]);
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(h, NextImportIntent(h, crossed, crossedFirst.FileAttachmentId, 6))));
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(h, NextImportIntent(h, crossed, crossedFirst.FileAttachmentId, 6, ordinal: 1))));

        // A current row without a replaced attachment is refused (the shape of a first version), and so is an import naming no document.
        Assert.Equal(DocumentSecurityErrorCodes.IntentInvalid, await RefusedAsync(() => RegisterAsync(h, ImportIntent(h, producing) with { CurrentAttachmentRow = CurrentRow(h) })));
        Assert.Equal(DocumentSecurityErrorCodes.IntentInvalid, await RefusedAsync(() => RegisterAsync(h, ImportIntent(h, producing, ordinal: null))));
        Assert.Equal(DocumentSecurityErrorCodes.IntentInvalid, await RefusedAsync(() => RegisterAsync(h, ImportIntent(h, producing, ordinal: -1))));

        // A first imported version must be the manifest's version 1.
        var secondOnly = Import(h, h.Owner, [new(0, 2, Ids.DocumentField, Hex(3), 1000)]);
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(h, ImportIntent(h, secondOnly, fill: 3))));
    }

    [Fact]
    public async Task APhase1FallbackImportVersionIsNeverCommittedAfterActivation()
    {
        // C-253 AI review item 2 (§4.3: Phase 2 has no grandfathering path a hostile database could claim). A later imported version bound
        // through the Phase 1 fallback records that basis; committed in Phase 1 it is accepted.
        var phase1 = await WorldAsync();
        var preDs1 = Import(phase1, phase1.Owner, [new(0, 1, Ids.DocumentField, Hex(9), 1000), new(0, 2, Ids.DocumentField, Hex(5), 1000)]);
        var accepted = await RegisterAsync(phase1, NextImportIntent(phase1, preDs1, phase1.Document, 5));
        Assert.Equal(DocumentImportBindingBasisNames.Phase1Fallback, Stored(phase1, accepted).ImportBindingBasisName);
        var journalled = Assert.Single(Audit(phase1, ContentService.IntentRegisteredEvent), j => j.JournalEventBodyJson.Contains(accepted.DocumentAttachmentIntentId.ToString("D"), StringComparison.Ordinal));
        Assert.Contains("\"import_binding_basis_name\":\"Phase1Fallback\"", journalled.JournalEventBodyJson, StringComparison.Ordinal);
        await WriteAsync(phase1, Replaced(phase1, fill: 5));
        Assert.Equal(DocumentIntentStateNames.Consumed, Stored(phase1, accepted).IntentStateName);

        // Registered through the fallback in Phase 1, then the organization is activated: Commit refuses it and nothing is accepted.
        var h = await WorldAsync();
        var authorization = Import(h, h.Owner, [new(0, 1, Ids.DocumentField, Hex(9), 1000), new(0, 2, Ids.DocumentField, Hex(5), 1000)]);
        var fallback = await RegisterAsync(h, NextImportIntent(h, authorization, h.Document, 5));
        Assert.Equal(DocumentImportBindingBasisNames.Phase1Fallback, Stored(h, fallback).ImportBindingBasisName);
        await ActivateAsync(h);
        var revision = h.Head.CommittedContentRevision;
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => WriteAsync(h, Replaced(h, fill: 5))));
        Assert.Equal(revision, h.Head.CommittedContentRevision);
        Assert.Equal(DocumentIntentStateNames.Open, Stored(h, fallback).IntentStateName);
        // A basis forged to ProducerChain (or erased) does not help: the chain is read again from the Authority's consumed intents.
        Stored(h, fallback).ImportBindingBasisName = DocumentImportBindingBasisNames.ProducerChain;
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => WriteAsync(h, Replaced(h, fill: 5))));
        Stored(h, fallback).ImportBindingBasisName = null;
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => WriteAsync(h, Replaced(h, fill: 5))));
        Assert.Equal(DocumentIntentStateNames.Open, Stored(h, fallback).IntentStateName);

        // A chain-bound later version is accepted after the activation (version 1 produced by this import's consumed intent).
        var chained = await WorldAsync();
        await ActivateAsync(chained);
        var chain = Import(chained, chained.Owner, [new(0, 1, Ids.DocumentField, Hex(9), 1000), new(0, 2, Ids.DocumentField, Hex(4), 1000)]);
        var first = await RegisterAsync(chained, ImportIntent(chained, chain));
        Assert.Null(Stored(chained, first).ImportBindingBasisName);
        await WriteAsync(chained, [.. chained.Rows(), Doc(chained, first.FileAttachmentId)]);
        var next = await RegisterAsync(chained, NextImportIntent(chained, chain, first.FileAttachmentId, 4));
        Assert.Equal(DocumentImportBindingBasisNames.ProducerChain, Stored(chained, next).ImportBindingBasisName);
        await WriteAsync(chained, [.. chained.Rows(), Doc(chained, first.FileAttachmentId, fill: 4, version: 2)]);
        Assert.Equal(DocumentIntentStateNames.Consumed, Stored(chained, next).IntentStateName);
    }

    [Fact]
    public async Task AnImportedAttachmentKeepsItsManifestDocumentAcrossVersions()
    {
        // C-253 N-2, the reviewer's scenario: two documents with the same version 1 bytes X and different version 2 bytes (Y, Z). Each
        // attachment holds its own document, so the attachment of document 0 can never take document 1's version 2.
        var h = await WorldAsync();
        var authorization = Import(h, h.Owner, [new(0, 1, Ids.DocumentField, Hex(9), 1000), new(0, 2, Ids.DocumentField, Hex(4), 1000),
            new(1, 1, Ids.DocumentField, Hex(9), 1000), new(1, 2, Ids.DocumentField, Hex(6), 1000)]);
        var a = await RegisterAsync(h, ImportIntent(h, authorization, ordinal: 0));
        await WriteAsync(h, [.. h.Rows(), Doc(h, a.FileAttachmentId)]);
        Assert.Equal(0, Stored(h, a).ImportAttachmentOrdinal);
        var registered = Assert.Single(Audit(h, ContentService.IntentRegisteredEvent), j => j.JournalEventBodyJson.Contains(a.DocumentAttachmentIntentId.ToString("D"), StringComparison.Ordinal));
        Assert.Contains("\"import_attachment_ordinal\":0", registered.JournalEventBodyJson, StringComparison.Ordinal);

        // Document 0 is held by attachment a: a second first version cannot claim it.
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(h, ImportIntent(h, authorization, ordinal: 0))));
        var b = await RegisterAsync(h, ImportIntent(h, authorization, ordinal: 1));
        await WriteAsync(h, [.. h.Rows(), Doc(h, a.FileAttachmentId), Doc(h, b.FileAttachmentId)]);
        Assert.Equal(1, Stored(h, b).ImportAttachmentOrdinal);

        // Attachment a (document 0) cannot take Z: document 0 lists no Z, and document 1 is not a's document (and is held by b).
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(h, NextImportIntent(h, authorization, a.FileAttachmentId, 6, ordinal: 0))));
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(h, NextImportIntent(h, authorization, a.FileAttachmentId, 6, ordinal: 1))));
        // Nor b take Y.
        Assert.Equal(DocumentSecurityErrorCodes.ImportBindingUnverified, await RefusedAsync(() => RegisterAsync(h, NextImportIntent(h, authorization, b.FileAttachmentId, 4, ordinal: 1))));

        var aNext = await RegisterAsync(h, NextImportIntent(h, authorization, a.FileAttachmentId, 4, ordinal: 0));
        var bNext = await RegisterAsync(h, NextImportIntent(h, authorization, b.FileAttachmentId, 6, ordinal: 1));
        await WriteAsync(h, [.. h.Rows(), Doc(h, a.FileAttachmentId, fill: 4, version: 2), Doc(h, b.FileAttachmentId, fill: 6, version: 2)]);
        Assert.Equal((DocumentIntentStateNames.Consumed, DocumentIntentStateNames.Consumed), (Stored(h, aNext).IntentStateName, Stored(h, bNext).IntentStateName));
        Assert.Equal((0, 1), (Stored(h, aNext).ImportAttachmentOrdinal!.Value, Stored(h, bNext).ImportAttachmentOrdinal!.Value));
    }

    [Fact]
    public async Task CommitRefusesASecondAttachmentForOneImportDocument()
    {
        // C-253 N-2 at Commit: two first-version intents registered for the same document before either commits. Only one attachment may
        // hold it, whether both are committed together or one after the other.
        var h = await WorldAsync();
        var authorization = Import(h, h.Owner, [new(0, 1, Ids.DocumentField, Hex(9), 1000)]);
        var one = await RegisterAsync(h, ImportIntent(h, authorization));
        var two = await RegisterAsync(h, ImportIntent(h, authorization) with { UploadSessionReference = "import-retry" });
        Assert.Equal(DocumentSecurityErrorCodes.CommitIntentMismatch, await RefusedAsync(() => WriteAsync(h, [.. h.Rows(), Doc(h, one.FileAttachmentId), Doc(h, two.FileAttachmentId)])));
        Assert.All(h.Store.DocumentIntents, i => Assert.Equal(DocumentIntentStateNames.Open, i.IntentStateName));

        await WriteAsync(h, [.. h.Rows(), Doc(h, one.FileAttachmentId)]);
        Assert.Equal(DocumentSecurityErrorCodes.CommitIntentMismatch, await RefusedAsync(() => WriteAsync(h, [.. h.Rows(), Doc(h, one.FileAttachmentId), Doc(h, two.FileAttachmentId)])));
        Assert.Equal(DocumentIntentStateNames.Open, Stored(h, two).IntentStateName);

        // An Import intent registered before the ordinal existed (none recorded) is never consumed.
        var legacy = await RegisterAsync(h, ImportIntent(h, Import(h, h.Owner, fill: 3), fill: 3));
        Stored(h, legacy).ImportAttachmentOrdinal = null;
        Assert.Equal(DocumentSecurityErrorCodes.CommitIntentMismatch, await RefusedAsync(() => WriteAsync(h, [.. h.Rows(), Doc(h, one.FileAttachmentId), Doc(h, legacy.FileAttachmentId, fill: 3)])));
    }

    [Fact]
    public async Task ANewAttachmentIsAcceptedThroughAnIntentOnlyAsItsVersion1()
    {
        var h = await WorldAsync();
        var intent = await BoundNewAsync(h, 3);
        Assert.Equal(DocumentSecurityErrorCodes.CommitIntentMismatch, await RefusedAsync(() => WriteAsync(h, [.. h.Rows(), Doc(h, intent.FileAttachmentId, 3, version: 2)])));
        var imported = await RegisterAsync(h, ImportIntent(h, Import(h, h.Owner, fill: 5), fill: 5));
        Assert.Equal(DocumentSecurityErrorCodes.CommitIntentMismatch, await RefusedAsync(() => WriteAsync(h, [.. h.Rows(), Doc(h, imported.FileAttachmentId, 5, version: 2)])));
    }

    // ------------------------------------------------------------------------------------------------------------------------------
    // Release decision and the verified projection
    // ------------------------------------------------------------------------------------------------------------------------------

    private sealed class Releasing
    {
        public Releasing(H h)
        {
            h.State.WithJournalDigest();
            var proxy = DispatchProxy.Create<ISpiceDbProjection, ContentHistoryTests.SpiceDb>();
            Spice = (ContentHistoryTests.SpiceDb)(object)proxy;
            Spice.Markers = org => TestProjection.MarkerFor(h.Store.Organizations.Single(o => o.OrganizationId == org));
            Spice.Allowed.Add(("read", h.Owner.ToString("D")));
            Spice.Allowed.Add(("discover", h.Owner.ToString("D")));
            Service = new ContentService(h.Store, h.Signer, TestProjection.Verifier(h.Store, proxy), new NoOpFaultInjector(), TimeProvider.System, h.Switch);
            this.h = h;
            Sessions[h.Owner] = NewSession(h.Owner);
            Sessions[h.Contributor] = NewSession(h.Contributor);
        }

        private readonly H h;

        public ContentService Service { get; }

        public ContentHistoryTests.SpiceDb Spice { get; }

        /// <summary>Each user's live session (its digest, base64), sent as the trusted workload's delegated session digest.</summary>
        public Dictionary<Guid, string> Sessions { get; } = [];

        public string NewSession(Guid user)
        {
            var digest = RandomNumberGenerator.GetBytes(32);
            var binding = h.Store.Bindings.Single(b => b.OrganizationId == h.Org && b.AuthorityUserId == user);
            h.Store.Sessions.Add(new AuthenticatedSession
            {
                AuthenticatedSessionId = Guid.CreateVersion7(), OrganizationId = h.Org, IdentityBindingId = binding.IdentityBindingId, SessionSecretDigest = digest,
                SessionCreatedOn = DateTimeOffset.UtcNow, SessionExpiresOn = DateTimeOffset.UtcNow.AddHours(8), SessionLastSeenOn = DateTimeOffset.UtcNow,
                SessionIdleTimeoutSeconds = 1800, CreatedByWorkloadName = "test",
            });
            return Convert.ToBase64String(digest);
        }

        public void RevokeSession(Guid user) =>
            h.Store.Sessions.Single(s => s.SessionSecretDigest.SequenceEqual(Convert.FromBase64String(Sessions[user]))).SessionRevokedOn = DateTimeOffset.UtcNow;

        public Task<DocumentContentReleaseDecision> DecideAsync(Guid attachment, string purpose, Guid? user = null, Guid? export = null, string? level = null, long? revision = null, int? version = null,
            bool withSession = true)
        {
            foreach (var entry in h.Store.Journal)
            {
                entry.ArchiveDeliveryState = ArchiveDeliveryStates.Anchored;
            }

            var caller = user ?? h.Owner;
            return Service.AuthorizeDocumentContentReleaseAsync(H.Actor(caller) with { DelegatedSessionDigestBase64 = withSession ? Sessions[caller] : null },
                new AuthorizeDocumentContentReleaseRequest(h.Org, h.Record, attachment, purpose, version, export, level, revision), Guid.CreateVersion7(), Ct);
        }
    }

    private static Guid Export(H h, bool governance = false)
    {
        var authorization = new ExportAuthorization
        {
            ExportAuthorizationId = Guid.CreateVersion7(), OrganizationId = h.Org, ExportJobId = Guid.CreateVersion7(), RequestedByAuthorityUserId = h.Owner,
            DataGovernanceGrantId = governance ? Guid.CreateVersion7() : null,
            ResolvedRecordsJson = JsonSerializer.Serialize(new List<ExportResolvedRecord> { new(h.Record, Ids.Form, Guid.CreateVersion7(), 1, null) }, CanonicalJson.Options),
        };
        h.Store.ExportAuthorizations.Add(authorization);
        return authorization.ExportAuthorizationId;
    }

    private static void Register(H h, string level) => h.Store.DocumentRegistrations.Add(new DocumentSecurityRegistration
    {
        DocumentSecurityRegistrationId = Guid.CreateVersion7(), OrganizationId = h.Org, FormRecordId = h.Record, FileAttachmentId = h.Document, DocumentSecurityLevel = level,
        RegistrationRevision = 1, RegisteredByContentChangeOperationId = Guid.CreateVersion7(), RegisteredOnContentRevision = 1, RegistrationCreatedOn = DateTimeOffset.UtcNow,
    });

    public static TheoryData<string, string?, string?> Levels() => new()
    {
        // purpose, registered level (null = none, pre-cut-over), expected refusal (null = released)
        { DocumentContentReleasePurposes.InteractiveDownload, null, null },
        { DocumentContentReleasePurposes.StreamRecheck, null, null },
        { DocumentContentReleasePurposes.ExportCreation, null, null },
        { DocumentContentReleasePurposes.ExportGeneration, null, null },
        { DocumentContentReleasePurposes.ExportDownload, null, null },
        { DocumentContentReleasePurposes.GovernancePackage, null, null },
        { DocumentContentReleasePurposes.InteractiveDownload, DocumentSecurityLevels.Secured, null },
        { DocumentContentReleasePurposes.StreamRecheck, DocumentSecurityLevels.Secured, null },
        { DocumentContentReleasePurposes.ExportCreation, DocumentSecurityLevels.Secured, null },
        { DocumentContentReleasePurposes.ExportGeneration, DocumentSecurityLevels.Secured, null },
        { DocumentContentReleasePurposes.ExportDownload, DocumentSecurityLevels.Secured, null },
        { DocumentContentReleasePurposes.GovernancePackage, DocumentSecurityLevels.Secured, null },
        { DocumentContentReleasePurposes.InteractiveDownload, DocumentSecurityLevels.Protected, DocumentSecurityErrorCodes.PinRequired },
        { DocumentContentReleasePurposes.StreamRecheck, DocumentSecurityLevels.Protected, DocumentSecurityErrorCodes.PinRequired },
        { DocumentContentReleasePurposes.ExportCreation, DocumentSecurityLevels.Protected, DocumentSecurityErrorCodes.WithheldFromExport },
        { DocumentContentReleasePurposes.ExportGeneration, DocumentSecurityLevels.Protected, DocumentSecurityErrorCodes.WithheldFromExport },
        { DocumentContentReleasePurposes.ExportDownload, DocumentSecurityLevels.Protected, DocumentSecurityErrorCodes.WithheldFromExport },
        { DocumentContentReleasePurposes.GovernancePackage, DocumentSecurityLevels.Protected, DocumentSecurityErrorCodes.WithheldFromExport },
        { DocumentContentReleasePurposes.InteractiveDownload, DocumentSecurityLevels.Sealed, DocumentSecurityErrorCodes.LevelUnavailable },
        { DocumentContentReleasePurposes.StreamRecheck, DocumentSecurityLevels.Sealed, DocumentSecurityErrorCodes.LevelUnavailable },
        { DocumentContentReleasePurposes.ExportCreation, DocumentSecurityLevels.Sealed, DocumentSecurityErrorCodes.LevelUnavailable },
        { DocumentContentReleasePurposes.ExportGeneration, DocumentSecurityLevels.Sealed, DocumentSecurityErrorCodes.LevelUnavailable },
        { DocumentContentReleasePurposes.ExportDownload, DocumentSecurityLevels.Sealed, DocumentSecurityErrorCodes.LevelUnavailable },
        { DocumentContentReleasePurposes.GovernancePackage, DocumentSecurityLevels.Sealed, DocumentSecurityErrorCodes.LevelUnavailable },
    };

    [Theory]
    [MemberData(nameof(Levels))]
    public async Task EveryPurposeAndLevelHasItsDecision(string purpose, string? level, string? refusal)
    {
        var h = await WorldAsync();
        if (level is not null)
        {
            Register(h, level);
        }

        var releasing = new Releasing(h);
        Guid? export = purpose is DocumentContentReleasePurposes.ExportCreation or DocumentContentReleasePurposes.ExportGeneration or DocumentContentReleasePurposes.ExportDownload
            ? Export(h)
            : purpose == DocumentContentReleasePurposes.GovernancePackage ? Export(h, governance: true) : null;
        var recordedLevel = level ?? DocumentSecurityLevels.Secured;
        long recordedRevision = level is null ? 0 : 1;
        var decision = purpose == DocumentContentReleasePurposes.ExportDownload
            ? await releasing.DecideAsync(h.Document, purpose, export: export, level: recordedLevel, revision: recordedRevision)
            : await releasing.DecideAsync(h.Document, purpose, export: export);

        Assert.Equal(refusal is null, decision.Released);
        Assert.Equal(refusal, decision.RefusalReasonCode);
        Assert.Equal(recordedLevel, decision.DocumentSecurityLevel);
        Assert.Equal(recordedRevision, decision.RegistrationRevision);
        Assert.Equal(h.Head.CommittedContentRevision, decision.CommittedContentRevision);
        // C-253 review 2 B-m4: the decision names the record, attachment and accepted version it is about.
        Assert.Equal((h.Record, h.Document, (int?)1), (decision.FormRecordId, decision.FileAttachmentId, decision.AttachmentVersionNumber));
    }

    [Fact]
    public async Task UnauthorizedCallersLearnNothingAndExportPurposesNeedTheirAuthorization()
    {
        var h = await WorldAsync();
        Register(h, DocumentSecurityLevels.Protected);
        var releasing = new Releasing(h);

        // No read, no discover: the same 404 as a missing record; no level is disclosed.
        Assert.Equal(AuthorityErrorCodes.NotFound, await RefusedAsync(() => releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.InteractiveDownload, user: h.Contributor)));
        // Discover alone without a downloadable share binding: 404.
        releasing.Spice.Allowed.Add(("discover", h.Contributor.ToString("D")));
        Assert.Equal(AuthorityErrorCodes.NotFound, await RefusedAsync(() => releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.InteractiveDownload, user: h.Contributor)));
        // An unknown attachment or historic version: 404.
        Assert.Equal(AuthorityErrorCodes.NotFound, await RefusedAsync(() => releasing.DecideAsync(Guid.CreateVersion7(), DocumentContentReleasePurposes.InteractiveDownload)));
        Assert.Equal(AuthorityErrorCodes.NotFound, await RefusedAsync(() => releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.InteractiveDownload, version: 7)));

        // Export purposes: the authorization is required, must be the caller's and unrevoked; a governance package needs a governance one.
        Assert.Equal(AuthorityErrorCodes.InvalidCommand, await RefusedAsync(() => releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.ExportGeneration)));
        Assert.Equal(AuthorityErrorCodes.InvalidCommand, await RefusedAsync(() => releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.ExportDownload, export: Export(h))));
        Assert.Equal(AuthorityErrorCodes.NotFound, await RefusedAsync(() => releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.GovernancePackage, export: Export(h))));
        var revoked = Export(h);
        h.Store.ExportAuthorizations.Single(a => a.ExportAuthorizationId == revoked).AuthorizationRevokedOn = DateTimeOffset.UtcNow;
        Assert.Equal(AuthorityErrorCodes.NotFound, await RefusedAsync(() => releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.ExportGeneration, export: revoked)));
        Assert.Equal(AuthorityErrorCodes.InvalidCommand, await RefusedAsync(() => releasing.DecideAsync(h.Document, "Preview")));
    }

    [Fact]
    public async Task AnExportDownloadWhoseRecordedLevelOrRevisionChangedIsRefused()
    {
        var h = await WorldAsync();
        var releasing = new Releasing(h);
        var export = Export(h);
        var changed = await releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.ExportDownload, export: export, level: DocumentSecurityLevels.Secured, revision: 1);
        Assert.False(changed.Released);
        Assert.Equal(DocumentSecurityErrorCodes.ExportDocumentSecurityChanged, changed.RefusalReasonCode);
        Assert.True((await releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.ExportDownload, export: export, level: DocumentSecurityLevels.Secured, revision: 0)).Released);
    }

    [Fact]
    public async Task AfterTheCutOverALeafWithoutRegistrationIsNotReleasedWhileALegacyAttachmentKeepsSecured()
    {
        var h = await WorldAsync();
        await ActivateAsync(h);
        var smuggled = Guid.CreateVersion7();
        // Models a leaf accepted after the cut-over without passing the Commit rules (a hostile or defective path).
        await SmuggleAsync(h, [.. h.Rows(), Doc(h, smuggled)]);
        var releasing = new Releasing(h);

        var refused = await releasing.DecideAsync(smuggled, DocumentContentReleasePurposes.InteractiveDownload);
        Assert.False(refused.Released);
        Assert.Equal(DocumentSecurityErrorCodes.RegistrationMissing, refused.RefusalReasonCode);
        Assert.Null(refused.DocumentSecurityLevel);
        var evidence = Assert.Single(Audit(h, ContentService.RegistrationMissingEvent));
        Assert.Contains(smuggled.ToString("D"), evidence.JournalEventBodyJson, StringComparison.Ordinal);

        var legacy = await releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.InteractiveDownload);
        Assert.True(legacy.Released);
        Assert.Equal(DocumentSecurityLevels.Secured, legacy.DocumentSecurityLevel);
        Assert.Equal(0, legacy.RegistrationRevision);
    }

    [Fact]
    public async Task TheVerifiedProjectionCarriesLevelsOnlyForAuthorizedAttachments()
    {
        var h = await WorldAsync();
        var intent = await BoundNewAsync(h, 3);
        await WriteAsync(h, [.. h.Rows(), Doc(h, intent.FileAttachmentId, 3)]);
        var releasing = new Releasing(h);
        foreach (var entry in h.Store.Journal)
        {
            entry.ArchiveDeliveryState = ArchiveDeliveryStates.Anchored;
        }

        var observed = h.Accepted.Select(a => new StagedContentItem(a.Row.Kind, a.Row.ItemId, a.Row.Base64, Convert.ToBase64String(a.Signature))).ToList();
        var projection = await releasing.Service.VerifyProjectionAsync(H.Actor(h.Owner), new VerifyRecordProjectionRequest(h.Org, h.Record, RequestedAction.Read, observed), Guid.CreateVersion7(), Ct);
        Assert.True(projection.Verified);
        var levels = projection.AttachmentDocumentSecurityLevels!;
        Assert.Equal(2, levels.Count);
        Assert.Equal(new AttachmentDocumentSecurity(intent.FileAttachmentId, DocumentSecurityLevels.Secured, 1), levels.Single(l => l.FileAttachmentId == intent.FileAttachmentId));
        Assert.Equal(new AttachmentDocumentSecurity(h.Document, DocumentSecurityLevels.Secured, 0), levels.Single(l => l.FileAttachmentId == h.Document));

        // A caller who is not authorized gets the concealment-safe 404 and no levels.
        await Assert.ThrowsAsync<AuthorityException>(() => releasing.Service.VerifyProjectionAsync(H.Actor(h.Contributor), new VerifyRecordProjectionRequest(h.Org, h.Record, RequestedAction.Read, observed), Guid.CreateVersion7(), Ct));
    }

    // ------------------------------------------------------------------------------------------------------------------------------
    // AI-review findings (C-253)
    // ------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A Phase 2 attachment with version evidence and identity whose registration is gone (a hostile delete of the row, or a defective path):
    /// it is neither registered nor legacy.
    /// </summary>
    private static async Task<(Guid Attachment, DocumentRestoreSource Source)> UnregisteredAfterCutOverAsync(H h)
    {
        await ActivateAsync(h);
        var intent = await BoundNewAsync(h, 3);
        await WriteAsync(h, [.. h.Rows(), Doc(h, intent.FileAttachmentId, 3)]);
        h.Store.DocumentRegistrations.RemoveAll(r => r.FileAttachmentId == intent.FileAttachmentId);
        Assert.DoesNotContain(h.Store.DocumentLegacyAttachments, l => l.FileAttachmentId == intent.FileAttachmentId);
        var (row, signature) = h.Accepted.Single(a => a.Row.ItemId == intent.FileAttachmentId);
        return (intent.FileAttachmentId, new DocumentRestoreSource(intent.FileAttachmentId, 1, row.Base64, Convert.ToBase64String(signature)));
    }

    [Fact]
    public async Task InPhase2AnAttachmentWithoutRegistrationIsNeverResolvedAsSecured()
    {
        // Finding 1 (the reviewer's probe): replacement, restore into a new attachment and in-place restore intents, the release decision and
        // an intent-less commit of a new version are all refused; nothing defaults to Secured.
        var h = await WorldAsync();
        var (unregistered, source) = await UnregisteredAfterCutOverAsync(h);
        var intentsBefore = h.Store.DocumentIntents.Count;

        Assert.Equal(DocumentSecurityErrorCodes.RegistrationMissing, await RefusedAsync(() => RegisterAsync(h,
            new RegisterDocumentIntentRequest(h.Org, h.Record, Ids.DocumentField, DocumentIntentKinds.Replacement, 1000, "replace-x", ReplacesFileAttachmentId: unregistered))));
        Assert.Equal(DocumentSecurityErrorCodes.RegistrationMissing, await RefusedAsync(() => RegisterAsync(h,
            new RegisterDocumentIntentRequest(h.Org, h.Record, Ids.DocumentField, DocumentIntentKinds.Restore, 1000, "restore-new", RestoreSource: source, RestoreIntoNewAttachment: true))));
        Assert.Equal(DocumentSecurityErrorCodes.RegistrationMissing, await RefusedAsync(() => RegisterAsync(h,
            new RegisterDocumentIntentRequest(h.Org, h.Record, Ids.DocumentField, DocumentIntentKinds.Restore, 1000, "restore-in-place", RestoreSource: source))));
        Assert.Equal(intentsBefore, h.Store.DocumentIntents.Count);

        var released = await new Releasing(h).DecideAsync(unregistered, DocumentContentReleasePurposes.InteractiveDownload);
        Assert.False(released.Released);
        Assert.Equal(DocumentSecurityErrorCodes.RegistrationMissing, released.RefusalReasonCode);

        var before = h.Head.CommittedContentRevision;
        Assert.Equal(DocumentSecurityErrorCodes.RegistrationMissing,
            await RefusedAsync(() => WriteAsync(h, [.. h.Rows(), Doc(h, unregistered, 4, version: 2)])));
        Assert.Equal(before, h.Head.CommittedContentRevision);

        // The legacy attachment (accepted before the cut-over) still resolves as Secured.
        var legacy = await RegisterAsync(h, ReplacementIntent(h));
        Assert.Equal(DocumentSecurityLevels.Secured, legacy.IntendedDocumentSecurityLevel);
    }

    [Fact]
    public async Task TheLegacySetCoversEveryAcceptedAttachmentIncludingDeletedAndReplacedOnes()
    {
        // Finding 2: built from the attachment leaves of all accepted manifest commits, not only the current heads.
        var h = await WorldAsync();
        var deleted = Guid.CreateVersion7();
        await WriteAsync(h, [.. h.Rows(), Doc(h, deleted, 5)]); // Phase 1, no intent
        await WriteAsync(h, h.Rows());                         // the attachment is deleted in Phase 1
        await WriteAsync(h, Replaced(h, fill: 4));             // h.Document v1 is replaced by v2 in Phase 1
        var registered = await BoundNewAsync(h, 6);
        await WriteAsync(h, [.. Replaced(h, fill: 4), Doc(h, registered.FileAttachmentId, 6)]);

        var activation = await ActivateAsync(h);
        var legacy = h.Store.DocumentLegacyAttachments.Where(l => l.OrganizationId == h.Org).Select(l => l.FileAttachmentId).ToList();
        Assert.Equal(new[] { deleted, h.Document }.Order(), legacy.Order());
        Assert.DoesNotContain(registered.FileAttachmentId, legacy); // a registered attachment is not legacy
        Assert.Equal(2, activation.LegacyAttachmentCount);

        var releasing = new Releasing(h);
        var historicOfDeleted = await releasing.DecideAsync(deleted, DocumentContentReleasePurposes.InteractiveDownload, version: 1);
        Assert.True(historicOfDeleted.Released);
        Assert.Equal(DocumentSecurityLevels.Secured, historicOfDeleted.DocumentSecurityLevel);
        var historicOfReplaced = await releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.InteractiveDownload, version: 1);
        Assert.True(historicOfReplaced.Released);
        Assert.Equal(DocumentSecurityLevels.Secured, historicOfReplaced.DocumentSecurityLevel);

        // An attachment first accepted after the activation without a registration is still refused.
        var smuggled = Guid.CreateVersion7();
        await SmuggleAsync(h, [.. Replaced(h, fill: 4), Doc(h, registered.FileAttachmentId, 6), Doc(h, smuggled)]);
        var refused = await releasing.DecideAsync(smuggled, DocumentContentReleasePurposes.InteractiveDownload);
        Assert.False(refused.Released);
        Assert.Equal(DocumentSecurityErrorCodes.RegistrationMissing, refused.RefusalReasonCode);
    }

    [Fact]
    public async Task TheReleaseDecisionRunsTheSharedRecordGate()
    {
        // Finding 3: the release decision is the verified read's gate (purge, delivered receipt) plus the session and disposal checks.
        var h = await WorldAsync();
        await WriteAsync(h, Replaced(h, fill: 4)); // v2 current, v1 historic
        var releasing = new Releasing(h);
        Assert.True((await releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.InteractiveDownload)).Released);

        // A version disposed by retention: 410, nothing released; the current version is unaffected.
        h.Store.RecordContentDispositions.Add(new AuthorizationAuthority.Domain.Features.Retention.RecordContentDisposition
        {
            RecordContentDispositionId = Guid.CreateVersion7(), OrganizationId = h.Org, FormRecordId = h.Record,
            DispositionKindName = AuthorizationAuthority.Domain.Features.Retention.RecordContentDispositionKinds.AttachmentVersionDisposed,
            DisposedFileAttachmentId = h.Document, DisposedAttachmentVersionNumber = 1, DisposedBeforeContentRevision = h.Head.CommittedContentRevision,
            RetentionPurgeAuthorizationId = Guid.CreateVersion7(), ContentDisposedOn = DateTimeOffset.UtcNow,
        });
        Assert.Equal(DocumentSecurityErrorCodes.VersionDisposed, await RefusedAsync(() => releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.InteractiveDownload, version: 1)));
        Assert.True((await releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.InteractiveDownload)).Released);

        // No session, or a revoked one, for a purpose that acts in the caller's session: refused before anything else.
        Assert.Equal(DocumentSecurityErrorCodes.ReleaseSessionRequired, await RefusedAsync(() => releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.InteractiveDownload, withSession: false)));
        Assert.Equal(DocumentSecurityErrorCodes.ReleaseSessionRequired, await RefusedAsync(() => releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.ExportCreation, export: Export(h), withSession: false)));
        // Export generation runs in a job under its export authorization, without the user's session.
        Assert.True((await releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.ExportGeneration, export: Export(h), withSession: false)).Released);
        releasing.RevokeSession(h.Owner);
        Assert.Equal(DocumentSecurityErrorCodes.ReleaseSessionRequired, await RefusedAsync(() => releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.StreamRecheck)));
        releasing.Sessions[h.Owner] = releasing.NewSession(h.Owner);

        // A head whose content checkpoint has no delivered archive receipt (SEC-P12): nothing is released.
        await WriteAsync(h, Replaced(h, fill: 5, version: 3));
        h.Store.ReceiptVerifier = new UndeliveredReceipts(h.Head.CommittedOperationId!.Value);
        var awaiting = await Assert.ThrowsAsync<AuthorityException>(() => releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.InteractiveDownload));
        Assert.Equal(AuthorityNotReadyReasons.AwaitingArchive, awaiting.NotReadyReason);
        h.Store.ReceiptVerifier = null;
        Assert.True((await releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.InteractiveDownload)).Released);

        // A purged record: 410 as every verified read.
        h.Head.ContentHeadPurgedOn = DateTimeOffset.UtcNow;
        Assert.Equal(RetentionErrorCodes.RecordPurged, await RefusedAsync(() => releasing.DecideAsync(h.Document, DocumentContentReleasePurposes.InteractiveDownload)));
    }

    [Fact]
    public async Task AnotherUsersOpenIntentBlocksAnIntentLessCommitOnlyUntilItsBackstopPassed()
    {
        // Finding 5: Phase 1, the contributor's open replacement intent for the document; the owner's intent-less commit gets the specific conflict.
        var h = await WorldAsync();
        ContributorWriteProtocolTestsAccess.ReplaceShare(h);
        var intent = await RegisterAsync(h, ReplacementIntent(h), h.Contributor);
        var refused = await Assert.ThrowsAsync<AuthorityException>(() => WriteAsync(h, Replaced(h, fill: 4)));
        Assert.Equal(DocumentSecurityErrorCodes.CommitIntentHeldByAnotherUser, refused.ErrorCode);
        Assert.Equal(409, refused.HttpStatusCode);

        // Once the other user's intent is past its expiry and the backstop window, it no longer blocks (Phase 1 allows an intent-less commit).
        Stored(h, intent).IntentExpiresOn = DateTimeOffset.UtcNow - ContentService.IntentBackstopGrace - TimeSpan.FromMinutes(1);
        await WriteAsync(h, Replaced(h, fill: 4));
        Assert.Equal(2, h.Head.CommittedContentRevision);
    }

    [Fact]
    public async Task ActivationIsRefusedWhileACurrentAttachmentHasNoVersionEvidence()
    {
        // Finding 6: a current attachment on a pre-C10 head could not be replaced or restored in place after the cut-over.
        var h = await WorldAsync();
        foreach (var leaf in h.Store.ManifestLeaves.Where(l => l.ManifestItemId == h.Document))
        {
            leaf.AttachmentVersionNumber = null;
            leaf.AttachmentContentFingerprint = null;
        }

        var refused = await Assert.ThrowsAsync<AuthorityException>(() => ActivateAsync(h));
        Assert.Equal(DocumentSecurityErrorCodes.EnforcementNotReady, refused.ErrorCode);
        Assert.Equal(409, refused.HttpStatusCode);
        Assert.StartsWith("1 current attachment(s) on 1 record(s)", refused.Message, StringComparison.Ordinal); // counts only, no ids
        Assert.DoesNotContain(h.Document.ToString("D"), refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(h.Store.DocumentLegacyAttachments);
        Assert.DoesNotContain(h.Store.DocumentSecurityPolicies, p => p.OrganizationId == h.Org && p.EnforcementPhaseName == DocumentSecurityEnforcementPhaseNames.Enforced);

        // A new accepted change of the record records the version evidence; activation then succeeds.
        await WriteAsync(h, [.. h.Rows("after")]);
        var activation = await ActivateAsync(h);
        Assert.Equal(1, activation.LegacyAttachmentCount);
        Assert.Equal(DocumentSecurityLevels.Secured, (await RegisterAsync(h, ReplacementIntent(h))).IntendedDocumentSecurityLevel);
    }

    [Fact]
    public async Task ACommitRefusesTheCreatorsIntentPastItsExpiryAndBackstopWindow()
    {
        // Finding 8: the backstop scheduler may not have run yet; Commit itself refuses an intent past expiry plus the backstop grace.
        var h = await WorldAsync();
        await ActivateAsync(h);
        var intent = await BoundNewAsync(h, 3);
        Stored(h, intent).IntentExpiresOn = DateTimeOffset.UtcNow - ContentService.IntentBackstopGrace - TimeSpan.FromMinutes(1);
        Assert.Equal(DocumentSecurityErrorCodes.IntentNotOpen, await RefusedAsync(() => WriteAsync(h, [.. h.Rows(), Doc(h, intent.FileAttachmentId, 3)])));
        Assert.Empty(h.Store.DocumentRegistrations);

        // Within the window (expired, backstop not yet due) the commit is accepted as before.
        var fresh = await BoundNewAsync(h, 3);
        Stored(h, fresh).IntentExpiresOn = DateTimeOffset.UtcNow - TimeSpan.FromHours(1);
        await WriteAsync(h, [.. h.Rows(), Doc(h, fresh.FileAttachmentId, 3)]);
        Assert.Single(h.Store.DocumentRegistrations);
    }
}

/// <summary>The C10 replace-share fixture of <see cref="ContributorWriteProtocolTests"/>, for the DS-1 tests.</summary>
internal static class ContributorWriteProtocolTestsAccess
{
    public static void ReplaceShare(H h)
    {
        var id = Guid.CreateVersion7();
        h.Store.Resources.Add(new AuthorityResource { AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = h.Org, ResourceTypeName = ResourceTypeNames.RecordShare, ResourceEntityId = id, ParentResourceEntityId = h.Record, ResourceLifecycleState = ResourceLifecycleStates.Active });
        h.Store.ShareMetadata.Add(new AuthorizationAuthority.Domain.Features.Sharing.ShareResourceMetadata { OrganizationId = h.Org, RecordShareId = id, DelegationDepth = 1 });
        h.Edge(ResourceTypeNames.FormRecord, h.Record, "shared_via", ResourceTypeNames.RecordShare, id);
        h.Edge(ResourceTypeNames.RecordShare, id, "contributor", ResourceTypeNames.User, h.Contributor);
        h.Edge(ResourceTypeNames.DocumentItem, h.Document, "shared_via", ResourceTypeNames.RecordShare, id);
        h.Store.DocumentBindings.Add(new AuthorizationAuthority.Domain.Features.Sharing.ShareDocumentBinding
        {
            ShareDocumentBindingId = Guid.CreateVersion7(), OrganizationId = h.Org, RecordShareId = id, FileAttachmentId = h.Document, CanViewDocument = true, CanReplaceDocument = true, SharedThroughVersionNumber = 1,
        });
    }
}
