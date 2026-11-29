using System.Security.Cryptography;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Imports;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.Imports;
using Xunit;
using static AuthorizationAuthority.Tests.ContributorWriteFixtures;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C13 WP1 (WP-0 §3.4 "Authority-side enforcement", review 2 m1; AC-C13-14): with the real <see cref="Application.Features.Content.ContentService"/>,
/// content Prepare and Commit of a record registered under an import authorization, before its first content head, need that
/// authorization live and the importer as actor; the first commit records the operation it was committed under. Other records and
/// later revisions are unaffected.
/// </summary>
public sealed class ImportContentGuardTests
{
    private readonly ContentHistoryTests.Harness h = new();

    /// <summary>Registers the harness record under a new import authorization of <paramref name="importer"/>.</summary>
    private (ImportAuthorization Authorization, ImportAuthorizationItem Item) RegisterUnderImport(Guid importer, bool registered = true)
    {
        var binding = h.Store.Bindings.Single(b => b.AuthorityUserId == importer);
        var now = DateTimeOffset.UtcNow;
        var authorization = new ImportAuthorization
        {
            ImportAuthorizationId = Guid.CreateVersion7(), OrganizationId = h.Org, ImportJobId = Guid.CreateVersion7(), RequestedByAuthorityUserId = importer, RequestedByIdentityBindingId = binding.IdentityBindingId,
            BoundAuthenticatedSessionId = Guid.CreateVersion7(), BoundSessionDigest = RandomNumberGenerator.GetBytes(32), SessionBoundOn = now, ApprovalRequestDigest = RandomNumberGenerator.GetBytes(32),
            DryRunDigest = RandomNumberGenerator.GetBytes(32), PartsDigest = RandomNumberGenerator.GetBytes(32), JobSeedDigest = RandomNumberGenerator.GetBytes(32), ApprovedItemSetDigest = RandomNumberGenerator.GetBytes(32),
            ApprovedItemCount = 1, ApprovedOn = now, OriginalExpiresOn = now.AddHours(24), AuthorizationExpiresOn = now.AddHours(24),
        };
        var item = new ImportAuthorizationItem
        {
            ImportAuthorizationItemId = Guid.CreateVersion7(), ImportAuthorizationId = authorization.ImportAuthorizationId, OrganizationId = h.Org, SourceRowNumber = 1, ItemPath = "r/1",
            FormDefinitionId = Ids.Form, FormVersionId = Guid.CreateVersion7(), DerivedFormRecordId = h.Record, ItemCandidateDigest = RandomNumberGenerator.GetBytes(32),
            RegisteredBySecurityCommandId = registered ? Guid.CreateVersion7() : null, RecordRegisteredOn = registered ? now : null,
        };
        h.Store.ImportAuthorizations.Add(authorization);
        h.Store.ImportItems.Add(item);
        return (authorization, item);
    }

    private async Task<(Guid Operation, List<StagedContentItem> Staged)> PrepareAsync(Guid actor)
    {
        var operation = Guid.CreateVersion7();
        var candidate = h.Rows("imported value").Select(r => Encode(r, h.Org, operation, h.Head.CommittedContentRevision + 1)).ToList();
        var request = new PrepareContentChangeRequest(h.Org, h.Record, operation, h.State.AuthorizationRevision, h.Head.CommittedContentRevision, Convert.ToBase64String(h.Head.CommittedManifestRoot),
            candidate.Select(c => new CandidateContentItem(c.Kind, c.ItemId, c.Base64)).ToList());
        var prepared = await h.Service.PrepareAsync(ContentHistoryTests.Harness.Actor(actor), request, "key-" + operation.ToString("N"), Guid.CreateVersion7(), CancellationToken.None);
        var signatures = prepared.SignedItems.ToDictionary(s => (s.ItemKind, s.ItemId), s => s.RowSignatureBase64);
        return (operation, candidate.Select(c => new StagedContentItem(c.Kind, c.ItemId, c.Base64, signatures[(c.Kind, c.ItemId)])).ToList());
    }

    private Task<ContentRevision> CommitAsync(Guid actor, Guid operation, List<StagedContentItem> staged) =>
        h.Service.CommitAsync(ContentHistoryTests.Harness.Actor(actor), operation, new CommitContentChangeRequest(h.Org, h.Record, staged), Guid.CreateVersion7(), CancellationToken.None);

    private static async Task RefusedAsync(Func<Task> action)
    {
        var ex = await Assert.ThrowsAsync<AuthorityException>(action);
        Assert.Equal(ImportErrorCodes.ContentNotAuthorized, ex.ErrorCode);
    }

    [Fact]
    public async Task ALiveAuthorizationLetsTheImporterCommitTheFirstHeadAndRecordsIt()
    {
        var (authorization, item) = RegisterUnderImport(h.Owner);
        var (operation, staged) = await PrepareAsync(h.Owner);
        var revision = await CommitAsync(h.Owner, operation, staged);
        Assert.Equal(1, revision.CommittedContentRevision);
        h.Snapshots[1] = staged;
        Assert.Equal(operation, item.FirstContentOperationId);
        Assert.NotNull(item.FirstContentCommittedOn);

        // Later revisions are ordinary content writes: the guard no longer applies, even after the authorization ends.
        authorization.AuthorizationRevokedOn = DateTimeOffset.UtcNow;
        authorization.AuthorizationRevocationReasonCode = "COMPLETED";
        authorization.AuthorizationRevokedByName = ImportRevokers.Requester;
        await h.WriteAsync("an ordinary edit");
        Assert.Equal(2, h.Head.CommittedContentRevision);
        Assert.Equal(operation, item.FirstContentOperationId); // write-once
    }

    [Fact]
    public async Task ARevokedOrExpiredAuthorizationRefusesTheFirstPrepare()
    {
        var (authorization, item) = RegisterUnderImport(h.Owner);
        authorization.AuthorizationRevokedOn = DateTimeOffset.UtcNow;
        authorization.AuthorizationRevocationReasonCode = "CANCELLED";
        authorization.AuthorizationRevokedByName = ImportRevokers.Requester;
        await RefusedAsync(() => PrepareAsync(h.Owner));

        (authorization.AuthorizationRevokedOn, authorization.AuthorizationRevocationReasonCode, authorization.AuthorizationRevokedByName) = (null, null, null);
        authorization.AuthorizationExpiresOn = DateTimeOffset.UtcNow.AddMinutes(-1);
        await RefusedAsync(() => PrepareAsync(h.Owner));
        Assert.Equal(0, h.Head.CommittedContentRevision);
        Assert.Null(item.FirstContentOperationId);
        Assert.Empty(h.Store.Operations);
    }

    [Fact]
    public async Task OnlyTheImporterMayWriteTheFirstHead()
    {
        // The record's owner is not the importer (the authorization was approved by another user): refused although the owner may edit.
        RegisterUnderImport(h.Reader);
        await RefusedAsync(() => PrepareAsync(h.Owner));
        Assert.Equal(0, h.Head.CommittedContentRevision);
    }

    [Fact]
    public async Task ARevocationBetweenPrepareAndCommitAbortsTheFirstCommit()
    {
        var (authorization, item) = RegisterUnderImport(h.Owner);
        var (operation, staged) = await PrepareAsync(h.Owner);
        authorization.AuthorizationRevokedOn = DateTimeOffset.UtcNow;
        authorization.AuthorizationRevocationReasonCode = "CANCELLED";
        authorization.AuthorizationRevokedByName = ImportRevokers.BusinessWorkload;
        await RefusedAsync(() => CommitAsync(h.Owner, operation, staged));
        var aborted = h.Store.Operations.Single(o => o.ContentChangeOperationId == operation);
        Assert.Equal(ContentOperationStates.Aborted, aborted.OperationStateName);
        Assert.Equal(ImportContentGuard.AbortReason, aborted.OperationQuarantineReasonCode);
        Assert.Equal(0, h.Head.CommittedContentRevision);
        Assert.Null(item.FirstContentOperationId);
    }

    [Fact]
    public async Task RecordsNotRegisteredByAnImportAreUnaffected()
    {
        // An approved item whose id was never registered by the import (registered by other means) is not guarded.
        var (authorization, _) = RegisterUnderImport(h.Reader, registered: false);
        authorization.AuthorizationRevokedOn = DateTimeOffset.UtcNow;
        authorization.AuthorizationRevocationReasonCode = "CANCELLED";
        authorization.AuthorizationRevokedByName = ImportRevokers.Requester;
        await h.WriteAsync("ordinary first write");
        Assert.Equal(1, h.Head.CommittedContentRevision);
    }

    [Fact]
    public async Task ARecordWithoutAnyImportAuthorizationIsUnaffected()
    {
        await h.WriteAsync("ordinary first write");
        Assert.Equal(1, h.Head.CommittedContentRevision);
    }
}
