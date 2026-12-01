using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.FormRecords.History;
using EnterpriseForms.Application.Features.FormRecords.UpdateFormRecord;
using EnterpriseForms.Domain.Features.Audit;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C14 (design §3.3): record history rows carry a stable <c>changeKind</c> (and <c>restoredFromVersion</c>) beside the English
/// label, so the client renders the action from its catalogs; the existing label and source rules are unchanged.
/// </summary>
public sealed class C14TextRecordHistoryTests
{
    private static readonly Guid Owner = Guid.CreateVersion7();
    private static readonly Dictionary<Guid, string> Names = new() { [Owner] = "Avery Owner" };

    private static ContentHistoryEntry Entry(long revision, string actorKind = "User", Guid? actor = null) =>
        new(revision, Guid.CreateVersion7(), DateTimeOffset.UtcNow, actorKind, actorKind == "User" ? actor ?? Owner : null, actorKind == "ProtectionMigration" ? Guid.CreateVersion7() : null, 4, 1, true, false);

    [Fact]
    public void AuthorityFactsGetTheirChangeKinds()
    {
        var none = new Dictionary<long, (string, Guid?, string)>();
        Assert.Equal(RecordHistoryHandler.ChangeKinds.Created, RecordHistoryHandler.ToItem(Entry(1), Names, none).ChangeKind);
        Assert.Equal(RecordHistoryHandler.ChangeKinds.ProtectionUpdated, RecordHistoryHandler.ToItem(Entry(5, "ProtectionMigration"), Names, none).ChangeKind);
    }

    [Fact]
    public void ActivityLogActionsGetTheirChangeKindsAndARestoreNamesItsSourceVersion()
    {
        var labels = new Dictionary<long, (string, Guid?, string)>
        {
            [2] = (AuditActions.RecordUpdated, Owner, "record content revision committed"),
            [3] = (AuditActions.RecordUpdated, Owner, UpdateFormRecordHandler.SharedEditAuditDescription),
            [4] = (AuditActions.RecordSubmitted, Owner, "status changed"),
            [5] = (AuditActions.RecordReopened, Owner, "status changed"),
            [6] = (AuditActions.RecordArchived, Owner, "status changed"),
            [7] = (AuditActions.RecordUnarchived, Owner, "status changed"),
            [8] = (AuditActions.DocumentReady, Owner, "document ready"),
            [9] = (AuditActions.DocumentRemoved, Owner, "document removed"),
            [10] = (AuditActions.RecordVersionRestored, Owner, "Restored version 3"),
            [11] = (AuditActions.RecordVersionRestored, Owner, "a restore without its source in the metadata"),
            [12] = (AuditActions.RecordUpdated, Guid.CreateVersion7(), "someone else in the local log"),
        };
        var restoredFrom = new Dictionary<long, long> { [10] = 3 };

        string? Kind(long revision) => RecordHistoryHandler.ToItem(Entry(revision), Names, labels, restoredFrom).ChangeKind;
        Assert.Equal(
            ["Edited", "SharedEdited", "Submitted", "Reopened", "Archived", "Unarchived", "DocumentAdded", "DocumentRemoved", "Restored", "Restored"],
            Enumerable.Range(2, 10).Select(r => Kind(r)).ToArray());
        Assert.Null(Kind(12)); // actor mismatch: no action shown, no kind
        Assert.Null(Kind(13)); // nothing logged

        var restored = RecordHistoryHandler.ToItem(Entry(10), Names, labels, restoredFrom);
        Assert.Equal((3L, "Restored version 3", "ActivityLog"), (restored.RestoredFromVersion, restored.ActionLabel, restored.ActionSource));
        Assert.Null(RecordHistoryHandler.ToItem(Entry(11), Names, labels, restoredFrom).RestoredFromVersion);
        Assert.Null(RecordHistoryHandler.ToItem(Entry(10), Names, labels).RestoredFromVersion); // no source map: kind only
        Assert.All(Enumerable.Range(2, 8), r => Assert.Null(RecordHistoryHandler.ToItem(Entry(r), Names, labels, restoredFrom).RestoredFromVersion));
    }

    [Fact]
    public void EveryLocalLabelHasAChangeKind() =>
        Assert.Equal(RecordHistoryHandler.LocalLabels.Keys.Order(StringComparer.Ordinal), RecordHistoryHandler.LocalChangeKinds.Keys.Order(StringComparer.Ordinal));
}
