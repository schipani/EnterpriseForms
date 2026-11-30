using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Imports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C13 WP1 (OD-C13-4 B; WP-0 §3.4, §3.6; AC-C13-06/12/14/16/23): <c>RegisterImportedRecords</c> through the real
/// <see cref="SecurityCommandService"/>. A batch registers only approved items, each at most once, with the unchanged RegisterRecord
/// rules, in one command and one authorization revision; an item already registered under the same authorization is idempotent success.
/// </summary>
public sealed class RegisterImportedRecordsTests
{
    private readonly ImportWorld world = new();

    private static CancellationToken Ct => ImportWorld.Ct;

    private async Task<(ImportAuthorizationResult Approved, Dictionary<string, ImportAuthorizedItem> Items)> ApproveAsync(int roots = 3, string owner = ImportOwnerSubjectKinds.User, Guid? team = null)
    {
        var items = Enumerable.Range(1, roots).Select(i => world.Root(i, "r/" + i)).ToList();
        items.Add(world.Child(1, "r/1/c/0", "r/1"));
        items.Add(world.Child(1, "r/1/c/1", "r/1"));
        items.Add(world.Child(1, "r/1/c/0/g/0", "r/1/c/0"));
        var approved = await world.ApproveAsync(world.Approval(items, owner: owner, team: team));
        var authorized = await world.ItemsAsync(approved.ImportAuthorizationId, items.Select(i => i.ItemPath).ToArray());
        return (approved, authorized.ToDictionary(i => i.ItemPath, StringComparer.Ordinal));
    }

    private async Task<AuthorityException> RefusedAsync(Guid authorization, IReadOnlyList<ImportedRecordRegistration> items, string code, int attempt = 1, Guid? user = null, string? session = null)
    {
        var before = world.State.AuthorizationRevision;
        var ex = await Assert.ThrowsAsync<AuthorityException>(() => world.RegisterAsync(authorization, items, attempt, user, session));
        Assert.Equal(code, ex.ErrorCode);
        Assert.Equal(before, world.State.AuthorizationRevision);
        return ex;
    }

    private int RegisteredRecords => world.Store.Resources.Count(r => r.ResourceTypeName == ResourceTypeNames.FormRecord);

    [Fact]
    public async Task ABatchRegistersApprovedRootsInOneCommandAndOneRevision()
    {
        var (approved, items) = await ApproveAsync();
        var before = world.State.AuthorizationRevision;
        var status = await world.RegisterAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(items["r/1"]), ImportWorld.Registration(items["r/2"]), ImportWorld.Registration(items["r/3"])]);

        Assert.Equal(CommandStatus.CommittedAwaitingProjection, status.CommandStatus);
        Assert.Equal(before + 1, world.State.AuthorizationRevision); // one revision for three records
        var command = world.Store.Commands.Single(c => c.CommandKindName == nameof(SecurityCommandKind.RegisterImportedRecords));
        foreach (var path in new[] { "r/1", "r/2", "r/3" })
        {
            var record = items[path].FormRecordId;
            Assert.Contains(world.Store.Resources, r => r.ResourceEntityId == record && r.ParentResourceEntityId == world.FormA && r.RegisteredBySecurityCommandId == command.SecurityCommandId);
            Assert.Contains(world.Store.Edges, e => e.ResourceEntityId == record && e.RelationshipName == "owner" && e.SubjectEntityId == world.Importer && e.SubjectTypeName == ResourceTypeNames.User);
            Assert.Equal(0, world.Head(record).CommittedContentRevision);
            Assert.Equal(command.SecurityCommandId, world.Store.ImportItems.Single(i => i.DerivedFormRecordId == record).RegisteredBySecurityCommandId);
        }

        // The journalled payload names identifiers only: no session digest, item path or candidate digest.
        Assert.DoesNotContain(world.Sessions[world.Importer], command.CommandPayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain("r/1", command.CommandPayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain(items["r/1"].ItemCandidateDigestHex, command.CommandPayloadJson, StringComparison.Ordinal);
        Assert.Contains(approved.ImportAuthorizationId.ToString("D"), command.CommandPayloadJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChildrenFollowTheirRegisteredParentOneLevelPerBatchAndInheritOwnership()
    {
        var (approved, items) = await ApproveAsync();
        // A child before its parent, and a child in the same batch as its parent, are refused.
        await RefusedAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(items["r/1/c/0"])], ImportErrorCodes.ParentNotRegistered);
        await RefusedAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(items["r/1"]), ImportWorld.Registration(items["r/1/c/0"])], ImportErrorCodes.ParentNotRegistered);

        await world.RegisterAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(items["r/1"])]);
        await world.RegisterAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(items["r/1/c/0"]), ImportWorld.Registration(items["r/1/c/1"])], 2);
        await world.RegisterAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(items["r/1/c/0/g/0"])], 3);

        foreach (var (child, parent) in new[] { ("r/1/c/0", "r/1"), ("r/1/c/1", "r/1"), ("r/1/c/0/g/0", "r/1/c/0") })
        {
            var record = items[child].FormRecordId;
            Assert.Contains(world.Store.Edges, e => e.ResourceEntityId == record && e.RelationshipName == "parent" && e.SubjectEntityId == items[parent].FormRecordId);
            Assert.DoesNotContain(world.Store.Edges, e => e.ResourceEntityId == record && e.RelationshipName == "owner");
            Assert.Contains(world.Store.Resources, r => r.ResourceEntityId == record && r.ParentResourceEntityId == world.FormB);
        }
    }

    [Fact]
    public async Task ATeamOwnedImportOwnsRootsThroughTheBoundTeamOnly()
    {
        var (approved, items) = await ApproveAsync(owner: ImportOwnerSubjectKinds.Team, team: world.Team);
        await RefusedAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(items["r/1"])], ImportErrorCodes.ItemNotApproved); // no owner team named
        var otherTeam = Guid.CreateVersion7();
        world.AddResource(ResourceTypeNames.Team, otherTeam, null);
        world.AddEdge(ResourceTypeNames.Team, otherTeam, "member", world.Importer);
        await RefusedAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(items["r/1"], otherTeam)], ImportErrorCodes.ItemNotApproved);

        await world.RegisterAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(items["r/1"], world.Team)]);
        Assert.Contains(world.Store.Edges, e => e.ResourceEntityId == items["r/1"].FormRecordId && e.RelationshipName == "owner" && e.SubjectEntityId == world.Team && e.SubjectRelationName == "participant");
        await RefusedAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(items["r/1/c/0"], world.Team)], ImportErrorCodes.ItemNotApproved, 2); // a child names no team

        // Losing the team membership stops the next batch.
        world.RemoveEdge(ResourceTypeNames.Team, world.Team, "member", world.Importer);
        await RefusedAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(items["r/2"], world.Team)], ImportErrorCodes.OwnerNotAvailable, 3);
    }

    [Fact]
    public async Task OnlyApprovedItemsExactlyAsApprovedAreRegistered()
    {
        var (approved, items) = await ApproveAsync();
        var root = items["r/1"];
        var other = await world.ApproveAsync(world.Approval([world.Root(1, "r/1"), world.Root(2, "x/2")]));
        var otherItems = (await world.ItemsAsync(other.ImportAuthorizationId, "r/1", "x/2")).ToDictionary(i => i.ItemPath);

        var refused = new List<ImportedRecordRegistration>
        {
            ImportWorld.Registration(root) with { ItemPath = "r/9" },                                       // not in the approved set
            ImportWorld.Registration(root) with { ItemCandidateDigestHex = ImportWorld.RandomHex() },      // rewritten mapping (candidate digest)
            ImportWorld.Registration(root) with { FormRecordId = Guid.CreateVersion7() },                  // another record id
            ImportWorld.Registration(root) with { FormDefinitionId = world.FormB },                        // another form
            ImportWorld.Registration(root) with { FormVersionId = Guid.CreateVersion7() },                 // another form version
            ImportWorld.Registration(root) with { ParentFormRecordId = items["r/2"].FormRecordId, FormRelationshipDefinitionId = world.Relationship }, // re-parented
            ImportWorld.Registration(otherItems["x/2"]),                                                   // another authorization's item
            ImportWorld.Registration(otherItems["r/1"]),                                                   // same path, another authorization's record
        };
        foreach (var item in refused)
        {
            await RefusedAsync(approved.ImportAuthorizationId, [item], ImportErrorCodes.ItemNotApproved);
        }

        // A valid item cannot carry an invalid one: the batch is atomic.
        await RefusedAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(items["r/2"]), refused[1]], ImportErrorCodes.ItemNotApproved);
        Assert.Equal(0, RegisteredRecords);
        Assert.All(world.Store.ImportItems, i => Assert.Null(i.RegisteredBySecurityCommandId));
        Assert.All(world.Store.Commands, c => Assert.Equal("{}", c.CommandPayloadJson)); // refused rows keep no session digest
    }

    [Fact]
    public async Task BatchBoundsAreEnforced()
    {
        var approved = await world.ApproveAsync(world.Approval(Enumerable.Range(1, 26).Select(i => world.Root(i, "r/" + i)).ToList()));
        var items = await world.ItemsAsync(approved.ImportAuthorizationId, Enumerable.Range(1, 26).Select(i => "r/" + i).ToArray());
        var all = items.Select(i => ImportWorld.Registration(i)).ToList();
        await RefusedAsync(approved.ImportAuthorizationId, [], ImportErrorCodes.BatchInvalid);
        await RefusedAsync(approved.ImportAuthorizationId, all, ImportErrorCodes.BatchInvalid); // 26 > 25
        await RefusedAsync(approved.ImportAuthorizationId, [all[0], all[0]], ImportErrorCodes.BatchInvalid);
        await RefusedAsync(approved.ImportAuthorizationId, [all[0]], ImportErrorCodes.BatchInvalid, attempt: 0);
        await world.RegisterAsync(approved.ImportAuthorizationId, all.Take(25).ToList());
        Assert.Equal(25, RegisteredRecords);
    }

    [Fact]
    public async Task ReplaysAndNewAttemptsAreIdempotentAndNeverRegisterTwice()
    {
        var (approved, items) = await ApproveAsync();
        var key = "import-batch-fixed-key";
        var first = await world.RegisterAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(items["r/1"])], key: key);
        var revision = world.State.AuthorizationRevision;

        // A lost response replayed with the same key returns the same command (the key binds the request without its revision).
        var replay = await world.Commands.SubmitAsync(ImportWorld.Actor(world.Importer), world.Batch(approved.ImportAuthorizationId, [ImportWorld.Registration(items["r/1"])]), key, Guid.CreateVersion7(), Ct);
        Assert.Equal(first.CommandId, replay.CommandId);
        Assert.Equal(revision, world.State.AuthorizationRevision);

        // A batch with a different composition under a new attempt: the registered item succeeds again, the new one is registered once.
        await world.RegisterAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(items["r/1"]), ImportWorld.Registration(items["r/2"])], 2);
        Assert.Equal(2, RegisteredRecords);
        Assert.Equal(first.CommandId, world.Store.ImportItems.Single(i => i.ItemPath == "r/1").RegisteredBySecurityCommandId);
        Assert.Single(world.Store.Edges, e => e.ResourceEntityId == items["r/1"].FormRecordId && e.RelationshipName == "owner");

        // Only registered items: a successful command that registers nothing new.
        var empty = await world.RegisterAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(items["r/1"]), ImportWorld.Registration(items["r/2"])], 3);
        Assert.NotEqual(CommandStatus.Rejected, empty.CommandStatus);
        Assert.Equal(2, RegisteredRecords);

        // A refused attempt is replayed as refused under its key; the next attempt number is a new request.
        world.RemoveEdge(ResourceTypeNames.FormDefinition, world.FormA, "form_user", world.Importer);
        await RefusedAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(items["r/3"])], ImportErrorCodes.PermissionRequired, 4);
        world.AddEdge(ResourceTypeNames.FormDefinition, world.FormA, "form_user", world.Importer);
        await world.RegisterAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(items["r/3"])], 5);
        Assert.Equal(3, RegisteredRecords);
    }

    [Fact]
    public async Task ARevokedExpiredForeignOrRebasedAuthorizationRegistersNothing()
    {
        var (approved, items) = await ApproveAsync();
        var r1 = ImportWorld.Registration(items["r/1"]);
        await RefusedAsync(approved.ImportAuthorizationId, [r1], ImportErrorCodes.AuthorizationNotAvailable, user: world.Other, session: world.Sessions[world.Other]);
        await RefusedAsync(approved.ImportAuthorizationId, [r1], ImportErrorCodes.ResumeRequired, session: world.NewSession(world.Importer));
        await RefusedAsync(Guid.CreateVersion7(), [r1], ImportErrorCodes.AuthorizationNotAvailable);

        // Permission loss, republication.
        world.RemoveEdge(ResourceTypeNames.FormDefinition, world.FormA, CommandPlanner.RecordImporterRelation, world.Importer);
        await RefusedAsync(approved.ImportAuthorizationId, [r1], ImportErrorCodes.PermissionRequired, 2);
        world.AddEdge(ResourceTypeNames.FormDefinition, world.FormA, CommandPlanner.RecordImporterRelation, world.Importer);
        world.Publish(world.FormA, 2, Guid.CreateVersion7(), world.LayoutA);
        await RefusedAsync(approved.ImportAuthorizationId, [r1], ImportErrorCodes.FormVersionChanged, 3);
        world.Store.Publications.RemoveAll(p => p.FormVersionNumber == 2);
        world.Store.PublishedVersions.RemoveAll(p => p.FormVersionNumber == 2);

        await world.Service.RevokeAsync(ImportWorld.Actor(world.Importer), new RevokeImportRequest(world.Org, approved.ImportAuthorizationId, null, "CANCELLED"), Guid.CreateVersion7(), Ct);
        await RefusedAsync(approved.ImportAuthorizationId, [r1], ImportErrorCodes.AuthorizationRevoked, 4);

        var (fresh, freshItems) = await ApproveAsync();
        world.Clock.Advance(TimeSpan.FromHours(24));
        await RefusedAsync(fresh.ImportAuthorizationId, [ImportWorld.Registration(freshItems["r/1"])], ImportErrorCodes.Expired);
        Assert.Equal(0, RegisteredRecords);
    }

    [Fact]
    public async Task TheBatchIsExcludedFromTheTimelineAndImportersAreShown()
    {
        Assert.Contains(nameof(SecurityCommandKind.RegisterImportedRecords), Application.Features.Audit.SecurityCommandTimelineCatalog.ExcludedCommandKinds);
        Assert.True(Application.Features.Audit.SecurityCommandTimelineCatalog.CommandKinds.ContainsKey(nameof(SecurityCommandKind.UpdateRecordImporters)));
        foreach (var kind in new[] { ImportJournalKinds.Authorized, ImportJournalKinds.Rebound, ImportJournalKinds.Revoked, ImportJournalKinds.Refused })
        {
            Assert.True(Application.Features.Audit.SecurityCommandTimelineCatalog.AuditKinds.ContainsKey(kind), kind);
        }

        await Task.CompletedTask;
    }
}
