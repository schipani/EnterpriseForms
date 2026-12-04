using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.SearchAccess;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.Journal;
using AuthorizationAuthority.Domain.Features.Organizations;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C16 AC-3: the operation intent and restore provenance on content Prepare, with the real <see cref="ContentService"/> over the
/// in-memory store (harness of <see cref="ContentHistoryTests"/>). The intent is recorded on the immutable operation, in a version 2
/// <c>ContentHeadCommitted</c> body and in the history; a restore source must be an accepted earlier version of the same record below
/// the head; invalid statements are refused before anything is written; version 1 bodies stay valid for receipts and replay.
/// </summary>
public sealed class ContentOperationIntentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonElement BodyOf(SecurityJournalEntry entry) => JsonDocument.Parse(entry.JournalEventBodyJson).RootElement.GetProperty("body").Clone();

    [Fact]
    public async Task IntentAndValidatedRestoreSourceAreRecordedInTheOperationTheVersion2BodyAndTheHistory()
    {
        var h = new ContentHistoryTests.Harness();
        var first = await h.WriteAsync("first", intent: ContentOperationIntents.Edit);
        await h.WriteAsync("second", intent: ContentOperationIntents.Edit);
        var restore = await h.WriteAsync("first", intent: ContentOperationIntents.Restore, restoredFrom: first);

        var operation = h.Store.Operations.Single(o => o.ContentChangeOperationId == restore);
        Assert.Equal((ContentOperationIntents.Restore, (Guid?)first), (operation.OperationIntentName, operation.RestoredFromOperationId));

        var checkpoint = h.Store.Journal.Single(j => j.JournalEventKind == ContentCheckpointReceipts.CheckpointEventKind && j.ContentChangeOperationId == restore);
        var body = BodyOf(checkpoint);
        Assert.Equal(ContentCheckpointBodies.CurrentVersion, ContentCheckpointBodies.VersionOf(body));
        Assert.Equal(2, body.GetProperty(ContentCheckpointBodies.VersionProperty).GetInt32());
        Assert.Equal(ContentOperationIntents.Restore, body.GetProperty(ContentCheckpointBodies.IntentProperty).GetString());
        Assert.Equal(first, body.GetProperty(ContentCheckpointBodies.RestoredFromProperty).GetGuid());
        Assert.True(ContentCheckpointReceipts.Binds(checkpoint, h.Head)); // the receipt binding accepts the version 2 body of the head

        var history = await h.HistoryAsync(h.Owner);
        Assert.Equal(
            [(1L, (string?)ContentOperationIntents.Edit, (Guid?)null, (long?)null), (2L, ContentOperationIntents.Edit, null, null), (3L, ContentOperationIntents.Restore, first, 1L)],
            history.Entries.Select(e => (e.ContentRevision, e.OperationIntent, e.RestoredFromOperationId, e.RestoredFromContentRevision)));
    }

    [Fact]
    public async Task AnOperationWithoutIntentWritesAVersion2BodyWithNullsAndHasNoIntentInTheHistory()
    {
        var h = await new ContentHistoryTests.Harness().WithRevisionsAsync(2);

        var body = BodyOf(h.Store.Journal.Last(j => j.JournalEventKind == ContentCheckpointReceipts.CheckpointEventKind));
        Assert.Equal(ContentCheckpointBodies.CurrentVersion, ContentCheckpointBodies.VersionOf(body));
        Assert.Equal(JsonValueKind.Null, body.GetProperty(ContentCheckpointBodies.IntentProperty).ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty(ContentCheckpointBodies.RestoredFromProperty).ValueKind);
        Assert.All((await h.HistoryAsync(h.Owner)).Entries, e => Assert.Null(e.OperationIntent));
        Assert.All(h.Store.Operations, o => Assert.Null(o.OperationIntentName));
    }

    public static TheoryData<string, string?, bool> InvalidStatements => new()
    {
        { "unknown intent", "Delete", false },
        { "Restore without a source", ContentOperationIntents.Restore, false },
        { "a source with an Edit intent", ContentOperationIntents.Edit, true },
        { "a source without an intent", null, true },
    };

    [Theory]
    [MemberData(nameof(InvalidStatements))]
    public async Task AnInvalidIntentStatementIsRefusedBeforeAnythingIsWritten(string because, string? intent, bool withSource)
    {
        _ = because;
        var h = await new ContentHistoryTests.Harness().WithRevisionsAsync(2);
        var operations = h.Store.Operations.Count;

        var refused = await Assert.ThrowsAsync<AuthorityException>(() => h.WriteAsync("x", intent: intent, restoredFrom: withSource ? h.OperationOf(1) : null));

        Assert.Equal(422, refused.HttpStatusCode);
        Assert.Equal(operations, h.Store.Operations.Count);
    }

    [Fact]
    public async Task ARestoreSourceMustBeAnAcceptedEarlierVersionOfThisRecordBelowTheHead()
    {
        var h = await new ContentHistoryTests.Harness().WithRevisionsAsync(2);
        var abandoned = await h.WriteAsync("never committed", commit: false);
        var other = await new ContentHistoryTests.Harness().WithRevisionsAsync(2);
        var operations = h.Store.Operations.Count;

        foreach (var source in new[] { h.OperationOf(2) /* the head itself */, abandoned /* not accepted */, other.OperationOf(1) /* another record */, Guid.CreateVersion7() })
        {
            var refused = await Assert.ThrowsAsync<AuthorityException>(() => h.WriteAsync("x", intent: ContentOperationIntents.Restore, restoredFrom: source));
            Assert.Equal(422, refused.HttpStatusCode);
        }

        Assert.Equal(operations, h.Store.Operations.Count);
        await h.WriteAsync("restored", intent: ContentOperationIntents.Restore, restoredFrom: h.OperationOf(1)); // revision 1 is below the head
        Assert.Equal(3, h.Head.CommittedContentRevision);
    }

    [Fact]
    public void BodyVersionsOneAndTwoAreAcceptedAndAnythingElseIsNot()
    {
        static int? Version(string json) => ContentCheckpointBodies.VersionOf(JsonDocument.Parse(json).RootElement);
        var source = Guid.CreateVersion7();

        Assert.Equal(1, Version("""{"form_record_id":"0199a2b3-c4d5-7e6f-8123-456789abcdef","committed_content_revision":3}"""));
        Assert.Equal(2, Version("""{"content_checkpoint_body_version":2,"operation_intent":null,"restored_from_operation_id":null}"""));
        Assert.Equal(2, Version("""{"content_checkpoint_body_version":2,"operation_intent":"Submit","restored_from_operation_id":null}"""));
        Assert.Equal(2, Version($$"""{"content_checkpoint_body_version":2,"operation_intent":"Restore","restored_from_operation_id":"{{source}}"}"""));

        Assert.Null(Version("""{"operation_intent":"Edit"}""")); // version 1 never carries version 2 fields
        Assert.Null(Version("""{"restored_from_operation_id":null}"""));
        Assert.Null(Version("""{"content_checkpoint_body_version":3,"operation_intent":null,"restored_from_operation_id":null}"""));
        Assert.Null(Version("""{"content_checkpoint_body_version":2,"operation_intent":null}"""));
        Assert.Null(Version("""{"content_checkpoint_body_version":2,"operation_intent":"Delete","restored_from_operation_id":null}"""));
        Assert.Null(Version("""{"content_checkpoint_body_version":2,"operation_intent":"Restore","restored_from_operation_id":null}"""));
        Assert.Null(Version($$"""{"content_checkpoint_body_version":2,"operation_intent":"Edit","restored_from_operation_id":"{{source}}"}"""));
        Assert.Null(Version("[]"));
    }

    [Fact]
    public void ReplayAcceptsAVersion1CheckpointBodyAndRefusesAMalformedOne()
    {
        var record = Guid.CreateVersion7();
        var legacy = new OrganizationAuthorizationState { OrganizationId = Guid.CreateVersion7() }.WithJournalDigest();
        var previous = legacy.LatestContentJournalDigest;
        var v1 = JournalChain.Append(legacy, JournalStreamNames.Content, 1, ContentCheckpointReceipts.CheckpointEventKind, new { form_record_id = record, committed_content_revision = 1L }, null, Guid.CreateVersion7(), TimeProvider.System);
        Assert.Equal(record, SearchAccessJournalVerifier.VerifyContent(v1, legacy.OrganizationId, 1, previous).FormRecordId);

        var malformed = new OrganizationAuthorizationState { OrganizationId = Guid.CreateVersion7() }.WithJournalDigest();
        var malformedPrevious = malformed.LatestContentJournalDigest;
        var unknown = JournalChain.Append(malformed, JournalStreamNames.Content, 1, ContentCheckpointReceipts.CheckpointEventKind,
            new { form_record_id = record, content_checkpoint_body_version = 3, operation_intent = (string?)null, restored_from_operation_id = (Guid?)null }, null, Guid.CreateVersion7(), TimeProvider.System);
        Assert.Throws<SearchAccessIntegrityException>(() => SearchAccessJournalVerifier.VerifyContent(unknown, malformed.OrganizationId, 1, malformedPrevious));
    }
}
