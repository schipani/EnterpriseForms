using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;
using EnterpriseForms.Integrity.Canonical;
using Xunit;
using static AuthorizationAuthority.Tests.ContributorWriteFixtures;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C16 nested repeating groups at the Authority: a group entry's signed <c>parent_form_record_group_id</c> (an identity column of
/// <c>form_record_groups</c> v1) is part of its permanent identity anchor, the entries of a candidate must form a tree no deeper than
/// three levels, and nested entries take part in the complete accepted manifest like any other leaf (Merkle v1 unchanged).
/// </summary>
public sealed partial class ContributorWriteProtocolTests
{
    private static readonly Guid OuterGroup = Guid.CreateVersion7();
    private static readonly Guid InnerGroup = Guid.CreateVersion7();
    private static readonly Guid InnermostGroup = Guid.CreateVersion7();

    private static Row Entry(Harness h, Guid entry, Guid groupDefinition, long sortOrder, Guid? parent) =>
        Group(h.Org, h.Record, entry, sortOrder).With("group_definition_id", RowValue.Uuid(groupDefinition)).With("parent_form_record_group_id", parent is null ? null : RowValue.Uuid(parent.Value));

    private sealed record NestedIds(Guid Outer, Guid InnerA, Guid InnerB, Guid Innermost, Guid Field, Guid ValueA, Guid ValueB, Guid ValueC);

    private static NestedIds NewNested() => new(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());

    /// <summary>Outer entry; two inner entries inside it; one innermost entry inside the first inner entry; one value in each nested entry.</summary>
    private static List<Row> NestedRows(Harness h, NestedIds n, string textA = "a") =>
    [
        .. h.Rows(),
        Entry(h, n.Outer, OuterGroup, 0, null),
        Entry(h, n.InnerA, InnerGroup, 0, n.Outer),
        Entry(h, n.InnerB, InnerGroup, 1, n.Outer),
        Entry(h, n.Innermost, InnermostGroup, 0, n.InnerA),
        Text(h.Org, h.Record, n.Field, n.ValueA, textA, n.InnerA),
        Text(h.Org, h.Record, n.Field, n.ValueB, "b", n.InnerB),
        Text(h.Org, h.Record, n.Field, n.ValueC, "c", n.Innermost),
    ];

    [Fact]
    public async Task C16NestedEntriesAreAcceptedAndVerifiedAsPartOfTheCompleteManifest()
    {
        var h = new Harness();
        var n = NewNested();
        Assert.Equal(1, (await h.WriteAsync(h.Owner, NestedRows(h, n), withCurrent: true)).CommittedContentRevision);

        // The current snapshot with its nested entries is verified against the accepted head before the next write is decided.
        Assert.Equal(2, (await h.WriteAsync(h.Owner, NestedRows(h, n, "a edited"), withCurrent: true)).CommittedContentRevision);

        // Each nested entry is bound to its parent entry at commit (the binding's group-occurrence slot).
        Assert.Equal(n.Outer, h.Store.ItemIdentities.Single(i => i.ManifestItemId == n.InnerA).BoundFormRecordGroupId);
        Assert.Equal(n.InnerA, h.Store.ItemIdentities.Single(i => i.ManifestItemId == n.Innermost).BoundFormRecordGroupId);
        Assert.Null(h.Store.ItemIdentities.Single(i => i.ManifestItemId == n.Outer).BoundFormRecordGroupId);
        Assert.Equal(n.InnerB, h.Store.ItemIdentities.Single(i => i.ManifestItemId == n.ValueB).BoundFormRecordGroupId);

        // A directly tampered parent link breaks the signed bytes of that leaf: the observed snapshot no longer verifies.
        var tampered = h.Accepted.Select(a => a.Row.ItemId == n.Innermost
                ? new StagedContentItem(a.Row.Kind, a.Row.ItemId, Encode(Entry(h, n.Innermost, InnermostGroup, 0, n.InnerB), h.Org, h.Head.CommittedOperationId!.Value, h.Head.CommittedContentRevision, storageKey: a.Row.StorageKey).Base64, Convert.ToBase64String(a.Signature))
                : new StagedContentItem(a.Row.Kind, a.Row.ItemId, a.Row.Base64, Convert.ToBase64String(a.Signature)))
            .ToList();
        var refused = await Record.ExceptionAsync(() => h.Service.PrepareAsync(Harness.Actor(h.Owner),
            h.Request(Guid.CreateVersion7(), h.Stage(NestedRows(h, n, "a again"), Guid.CreateVersion7()), withCurrent: false) with { CurrentItems = tampered },
            "key-" + Guid.CreateVersion7().ToString("N"), Guid.CreateVersion7(), CancellationToken.None));
        Assert.IsType<AuthorityException>(refused);
        Assert.Equal(2, h.Head.CommittedContentRevision);
    }

    [Fact]
    public async Task C16ARetainedNestedEntryCannotMoveToAnotherParentEntry()
    {
        var h = new Harness();
        var n = NewNested();
        await h.WriteAsync(h.Owner, NestedRows(h, n), withCurrent: true);
        var outer2 = Guid.CreateVersion7();
        var moved = NestedRows(h, n).Select(r => r.ItemId == n.InnerB ? Entry(h, n.InnerB, InnerGroup, 0, outer2) : r).Append(Entry(h, outer2, OuterGroup, 1, null)).ToList();
        Assert.Equal(AuthorityErrorCodes.ItemIdentityChanged, (await RefusedAsync(h, h.Owner, moved)).ErrorCode);

        // A value may not move between sibling nested entries either.
        var valueMoved = NestedRows(h, n).Select(r => r.ItemId == n.ValueB ? Text(h.Org, h.Record, n.Field, n.ValueB, "b", n.InnerA) : r).ToList();
        Assert.Equal(AuthorityErrorCodes.ItemIdentityChanged, (await RefusedAsync(h, h.Owner, valueMoved)).ErrorCode);
        Assert.Equal(1, h.Head.CommittedContentRevision);
    }

    [Fact]
    public async Task C16EntriesMustFormATreeOfAtMostThreeLevels()
    {
        var h = new Harness();
        var n = NewNested();

        // A nested entry whose parent entry is not in the candidate (an orphan, or a parent removed without its children).
        var orphan = NestedRows(h, n).Where(r => r.ItemId != n.InnerA).ToList();
        Assert.Equal(AuthorityErrorCodes.GroupStructureInvalid, (await RefusedAsync(h, h.Owner, orphan)).ErrorCode);

        // A loop between two entries.
        Guid x = Guid.CreateVersion7(), y = Guid.CreateVersion7();
        var loop = h.Rows().Concat([Entry(h, x, OuterGroup, 0, y), Entry(h, y, InnerGroup, 0, x)]).ToList();
        Assert.Equal(AuthorityErrorCodes.GroupStructureInvalid, (await RefusedAsync(h, h.Owner, loop)).ErrorCode);

        // A fourth level.
        var fourth = NestedRows(h, n).Append(Entry(h, Guid.CreateVersion7(), Guid.CreateVersion7(), 0, n.Innermost)).ToList();
        Assert.Equal(AuthorityErrorCodes.GroupStructureInvalid, (await RefusedAsync(h, h.Owner, fourth)).ErrorCode);

        // Removing a parent entry together with everything nested in it is an ordinary accepted change.
        await h.WriteAsync(h.Owner, NestedRows(h, n), withCurrent: true);
        var withoutBranch = NestedRows(h, n).Where(r => r.ItemId != n.InnerA && r.ItemId != n.Innermost && r.ItemId != n.ValueA && r.ItemId != n.ValueC).ToList();
        Assert.Equal(2, (await h.WriteAsync(h.Owner, withoutBranch, withCurrent: true)).CommittedContentRevision);
    }

    [Fact]
    public async Task C16CommitReDerivesTheTreeRuleForAnOperationPreparedWithoutIt()
    {
        // C16 integration: an operation prepared by a build that did not enforce the tree rule (seeded as Prepared directly) is
        // aborted at Commit, so the rule needs no content acceptance rule version bump (as S-9, E3-M2b-2 D-2).
        var h = await new Harness().CreatedAsync();
        var n = NewNested();
        var headBefore = h.Head.CommittedContentRevision;
        var orphan = NestedRows(h, n).Where(r => r.ItemId != n.InnerA).ToList();
        var operation = Guid.CreateVersion7();
        var staged = await SeedPreparedAsync(h, operation, h.Stage(orphan, operation), ContentAcceptanceRules.CurrentVersion);

        Assert.Equal(AuthorityErrorCodes.GroupStructureInvalid, (await Assert.ThrowsAsync<AuthorityException>(() => CommitStagedAsync(h, operation, staged))).ErrorCode);
        Assert.Equal((ContentOperationStates.Aborted, "GROUP_STRUCTURE_INVALID_AT_COMMIT"), (Operation(h, operation).OperationStateName, Operation(h, operation).OperationQuarantineReasonCode));
        Assert.Equal(headBefore, h.Head.CommittedContentRevision);
    }
}
