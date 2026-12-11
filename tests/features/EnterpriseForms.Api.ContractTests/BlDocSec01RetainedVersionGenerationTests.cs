using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Exports.Generation;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.Exports;
using EnterpriseForms.Domain.Features.FormRecords;
using EnterpriseForms.Domain.Features.SecurityOperations;
using Xunit;
using static EnterpriseForms.Api.ContractTests.C12ExportWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-D (C-255): governance export generation carries exactly the Authority's retained-version inventory. The real
/// verified source reads each required version from its source operation's verified staged snapshot; a missing staged row is an integrity
/// failure with a security incident, never skipped and never withheld. The generation step asks the Authority for the inventory of every
/// governance record and maps its refusals: missing version evidence fails the export (final, with its own code), a content change
/// invalidates it. Ordinary (C12) exports keep their optional retained versions.
/// </summary>
public sealed class BlDocSec01RetainedVersionGenerationTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static (C12ExportWorld World, C12VerifiedSourceFixture Fixture, VerifiedExportRecordSource Source) VerifiedSource()
    {
        C12VerifiedSourceFixture? fixture = null;
        var world = new C12ExportWorld(records: 0, recordSource: w => (fixture = new C12VerifiedSourceFixture(w)).Source(w));
        return (world, fixture!, fixture!.Source(world));
    }

    private static (Guid Attachment, Guid Operation) FirstVersion(C12VerifiedSourceFixture.Record record)
    {
        var operation = record.Operations[0].OperationId;
        return (record.Staged[operation].Rows.OfType<FileAttachmentVersion>().Single().FileAttachmentId, operation);
    }

    [Fact]
    public async Task ARequiredRetainedVersionIsReadFromItsVerifiedSourceOperation()
    {
        var (_, fixture, source) = VerifiedSource();
        var record = fixture.AddRecord(replaced: true);
        var (attachment, operation) = FirstVersion(record);

        var content = await source.ReadAsync(As(Owner), new ExportRecordRequest(record.FormRecordId, record.Head.OperationId, true, null, [new ExportRequiredRetainedVersion(attachment, 1, operation)]), Ct);

        Assert.Equal([(1, true), (2, false)], content.Documents.Select(d => (d.VersionNumber, d.RetainedVersion)));
    }

    [Fact]
    public async Task AMissingRetainedStagedRowFailsGenerationClosedAndIsNeverSkipped()
    {
        var (world, fixture, source) = VerifiedSource();
        var record = fixture.AddRecord(replaced: true);
        var (attachment, operation) = FirstVersion(record);
        record.Staged[operation].Rows.RemoveAll(r => r is FileAttachmentVersion); // a hostile or damaged BusinessDb lost the version row

        var failure = await Assert.ThrowsAsync<ExportRecordException>(() =>
            source.ReadAsync(As(Owner), new ExportRecordRequest(record.FormRecordId, record.Head.OperationId, true, null, [new ExportRequiredRetainedVersion(attachment, 1, operation)]), Ct));

        Assert.Equal((ExportRecordFailures.Integrity, "RETAINED_VERSION_STAGED_ROW_MISSING"), (failure.Failure, failure.DetailCode));
        Assert.Contains(world.Incidents.Observations, o => o.IncidentTypeName == SecurityIncidentTypes.ConfirmedIntegrityMismatch && o.VerificationErrorCode == "EXPORT_RETAINED_VERSION_STAGED_ROW_MISSING");

        // An ordinary export (no required inventory) keeps today's optional retained versions: the current version alone.
        var ordinary = await source.ReadAsync(As(Owner), new ExportRecordRequest(record.FormRecordId, record.Head.OperationId, true, null), Ct);
        Assert.Equal([2], ordinary.Documents.Select(d => d.VersionNumber));
    }

    [Fact]
    public async Task AnInventoryTheVerifiedRecordContradictsIsAnIntegrityFailure()
    {
        var (_, fixture, source) = VerifiedSource();
        var record = fixture.AddRecord(replaced: true);
        var (attachment, operation) = FirstVersion(record);
        ExportRequiredRetainedVersion[][] contradictions =
        [
            [new(attachment, 2, operation)],                       // the current version is never retained
            [new(attachment, 3, operation)],                       // newer than the head
            [new(Guid.CreateVersion7(), 1, operation)],            // an attachment the verified record does not carry
            [new(attachment, 1, record.Head.OperationId)],         // the head operation never carries a retained version
            [new(attachment, 1, operation), new(attachment, 1, operation)], // listed twice
        ];

        foreach (var required in contradictions)
        {
            var failure = await Assert.ThrowsAsync<ExportRecordException>(() =>
                source.ReadAsync(As(Owner), new ExportRecordRequest(record.FormRecordId, record.Head.OperationId, true, null, required), Ct));
            Assert.Equal(ExportRecordFailures.Integrity, failure.Failure);
        }
    }

    /// <summary>A record whose second attachment is removed from the head in its second operation (still carried by its first).</summary>
    private static (C12VerifiedSourceFixture.Record Record, Guid File, Guid Removed, Guid Operation) RecordWithRemovedAttachment(C12VerifiedSourceFixture fixture)
    {
        var record = fixture.AddRecord(replaced: true, secondAttachment: true);
        var operation = record.Operations[0].OperationId;
        var first = record.Staged[operation].Rows.OfType<FileAttachmentVersion>().ToList();
        var file = first.Single(v => record.Staged[record.Head.OperationId].Rows.OfType<FileAttachmentVersion>().Any(h => h.FileAttachmentId == v.FileAttachmentId && h.VersionNumber == 2)).FileAttachmentId;
        var removed = first.Single(v => v.FileAttachmentId != file).FileAttachmentId;
        record.Staged[record.Head.OperationId].Rows.RemoveAll(r => r is FileAttachmentVersion v && v.FileAttachmentId == removed);
        return (record, file, removed, operation);
    }

    [Fact]
    public async Task AVersionOfAnAttachmentRemovedFromTheHeadIsReadAndClassifiedRemoved()
    {
        var (_, fixture, source) = VerifiedSource();
        var (record, file, removed, operation) = RecordWithRemovedAttachment(fixture);

        var content = await source.ReadAsync(As(Owner), new ExportRecordRequest(record.FormRecordId, record.Head.OperationId, true, null,
            [new ExportRequiredRetainedVersion(file, 1, operation), new ExportRequiredRetainedVersion(removed, 1, operation, RemovedFromHead: true)]), Ct);

        Assert.Equal(3, content.Documents.Count);
        Assert.Equal((1, true, true), content.Documents.Where(d => d.FileAttachmentId == removed).Select(d => (d.VersionNumber, d.RetainedVersion, d.RemovedFromHead)).Single());
        Assert.All(content.Documents.Where(d => d.FileAttachmentId == file), d => Assert.False(d.RemovedFromHead));
    }

    [Fact]
    public async Task ARemovedFromHeadClassificationTheVerifiedHeadContradictsIsAnIntegrityFailure()
    {
        var (world, fixture, source) = VerifiedSource();
        var (record, file, removed, operation) = RecordWithRemovedAttachment(fixture);
        ExportRequiredRetainedVersion[][] contradictions =
        [
            [new(file, 1, operation, RemovedFromHead: true)], // the attachment is still on the head
            [new(removed, 1, operation)],                     // a removed attachment is classified as on the head
        ];

        foreach (var required in contradictions)
        {
            var failure = await Assert.ThrowsAsync<ExportRecordException>(() =>
                source.ReadAsync(As(Owner), new ExportRecordRequest(record.FormRecordId, record.Head.OperationId, true, null, required), Ct));
            Assert.Equal((ExportRecordFailures.Integrity, "RETAINED_VERSION_INVENTORY_INCONSISTENT"), (failure.Failure, failure.DetailCode));
        }

        Assert.Contains(world.Incidents.Observations, o => o.VerificationErrorCode == "EXPORT_RETAINED_VERSION_INVENTORY_INCONSISTENT");
    }

    /// <summary>An ordinary export of one record whose only document is Protected (withheld), through the real verified source.</summary>
    private static (C12ExportWorld World, C12VerifiedSourceFixture.Record Record, FileAttachmentVersion Version) WithheldWorld()
    {
        var (world, record, version, _) = WithheldWorldAndFixture();
        return (world, record, version);
    }

    private static (C12ExportWorld World, C12VerifiedSourceFixture.Record Record, FileAttachmentVersion Version, C12VerifiedSourceFixture Fixture) WithheldWorldAndFixture(string level = DocumentSecurityLevels.Protected)
    {
        C12VerifiedSourceFixture? fixture = null;
        var world = new C12ExportWorld(records: 0, recordSource: w => (fixture = new C12VerifiedSourceFixture(w)).Source(w));
        world.ResolvedRecords = fixture!.Resolved;
        fixture.DocumentSecurity.Level = (level, 2);
        var record = fixture.AddRecord(attachment: true);
        return (world, record, record.Staged[record.Head.OperationId].Rows.OfType<FileAttachmentVersion>().Single(), fixture);
    }

    [Fact]
    public async Task AnIntactWithheldVersionIsListedWithoutDecryption()
    {
        var (world, record, version, fixture) = WithheldWorldAndFixture();
        var job = await world.SubmitAsync(documents: true);

        var ready = await world.RunToEndAsync(As(Owner), job.ExportJobId);

        Assert.Equal((ExportJobStates.Ready, 0, 1), (ready.ExportJobState, ready.ExportedDocumentCount, ready.WithheldDocumentCount));
        // Round-2 minor 7: the withheld version's stored ciphertext was only checked, never decrypted (no decryption occurred at all).
        Assert.DoesNotContain(version.FileAttachmentId, fixture.DecryptedAttachments);
        Assert.Empty(fixture.DecryptedAttachments);
        _ = record;

        // Control: the same document at Secured is exported, and its decryption is observed (the assertion above is not vacuous).
        var (control, _, controlVersion, controlFixture) = WithheldWorldAndFixture(DocumentSecurityLevels.Secured);
        var controlJob = await control.SubmitAsync(documents: true);
        var exported = await control.RunToEndAsync(As(Owner), controlJob.ExportJobId);
        Assert.Equal((ExportJobStates.Ready, 1, 0), (exported.ExportJobState, exported.ExportedDocumentCount, exported.WithheldDocumentCount));
        Assert.Contains(controlVersion.FileAttachmentId, controlFixture.DecryptedAttachments);
        Assert.DoesNotContain(world.Incidents.Observations, o => o.IncidentTypeName == SecurityIncidentTypes.ConfirmedIntegrityMismatch);
    }

    [Theory]
    [InlineData("missing", "EXPORT_WITHHELD_DOCUMENT_CONTENT_MISSING")]
    [InlineData("tampered", "EXPORT_WITHHELD_DOCUMENT_CONTENT_MISMATCH")]
    [InlineData("truncated", "EXPORT_WITHHELD_DOCUMENT_CONTENT_MISMATCH")]
    [InlineData("extended", "EXPORT_WITHHELD_DOCUMENT_CONTENT_MISMATCH")]
    public async Task AWithheldVersionWhoseStoredCiphertextIsMissingOrAlteredIsAnIntegrityFailureNeverAWithholding(string damage, string incident)
    {
        // WP-D review M2: the stored object of a withheld version is checked against its Authority-verified row (size and SHA-256), never
        // decrypted; a missing or altered object fails the job closed with an incident and is never listed as withheld.
        var (world, record, version) = WithheldWorld();
        var key = (StorageArea.Documents, version.StorageObjectKey);
        var stored = world.Storage.Objects[key];
        switch (damage)
        {
            case "missing":
                Assert.True(world.Storage.Objects.Remove(key));
                break;
            case "tampered":
                world.Storage.Objects[key] = stored.Select((b, i) => i == 100 ? (byte)(b ^ 0x01) : b).ToArray();
                break;
            case "truncated":
                world.Storage.Objects[key] = stored[..^1];
                break;
            default:
                world.Storage.Objects[key] = [.. stored, 0x00];
                break;
        }

        var job = await world.SubmitAsync(documents: true);
        var error = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(As(Owner), job.ExportJobId));

        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", error.ErrorCode);
        var failed = world.Store.Jobs.Single();
        Assert.Equal((ExportJobStates.Failed, 0), (failed.ExportJobState, failed.WithheldDocumentCount));
        Assert.Empty(world.Authority.BoundManifests);
        Assert.Contains(world.Incidents.Observations, o => o.IncidentTypeName == SecurityIncidentTypes.ConfirmedIntegrityMismatch && o.VerificationErrorCode == incident && o.FormRecordId == record.FormRecordId);
    }

    /// <summary>A submitted export whose job is made a governance job (the generation path under test; publication is not reached).</summary>
    private static async Task<(C12ExportWorld World, Guid JobId)> GovernanceJobAsync()
    {
        var world = new C12ExportWorld(records: 1, documents: true);
        var job = await world.SubmitAsync(documents: true);
        world.Store.Jobs.Single().DataGovernanceGrantId = Guid.CreateVersion7();
        return (world, job.ExportJobId);
    }

    [Fact]
    public async Task GovernanceGenerationPassesTheAuthorityInventoryToTheSource()
    {
        var (world, jobId) = await GovernanceJobAsync();
        var record = world.Source.Records.Values.Single();
        var attachment = record.Documents.Single().FileAttachmentId;
        var source = Guid.CreateVersion7();
        var removed = Guid.CreateVersion7();
        world.Authority.RetainedInventory = request => new AuthorityExportRetainedVersionInventory(request.FormRecordId, request.CommittedOperationId, record.ContentRevision,
            [new AuthorityExportRetainedDocumentVersion(attachment, 1, source, 1), new AuthorityExportRetainedDocumentVersion(removed, 3, source, 1, RemovedFromHead: true)], [], Guid.CreateVersion7());

        await world.Generation.AdvanceAsync(As(Owner), jobId, new Contracts.Features.AdvanceExportRequest(), Ct);

        Assert.Contains("RetainedInventory", world.Authority.Calls);
        var read = world.Source.Requests.Single();
        Assert.Equal([new ExportRequiredRetainedVersion(attachment, 1, source), new ExportRequiredRetainedVersion(removed, 3, source, RemovedFromHead: true)], read.RequiredRetainedVersions!);
    }

    [Fact]
    public async Task AnOrdinaryExportNeverAsksForTheInventory()
    {
        var world = new C12ExportWorld(records: 1, documents: true);
        var job = await world.SubmitAsync(documents: true);
        await world.RunToEndAsync(As(Owner), job.ExportJobId);

        Assert.DoesNotContain("RetainedInventory", world.Authority.Calls);
        Assert.All(world.Source.Requests, r => Assert.Null(r.RequiredRetainedVersions));
    }

    [Theory]
    [InlineData(AuthorityExportErrorCodes.RetainedVersionEvidenceMissing)]
    [InlineData(AuthorityExportErrorCodes.RetainedVersionInventoryBoundExceeded)]
    [InlineData(AuthorityExportErrorCodes.RetainedVersionInventoryBudgetExceeded)]
    public async Task MissingVersionEvidenceFailsTheGovernanceExportWithItsOwnCode(string code)
    {
        var (world, jobId) = await GovernanceJobAsync();
        world.Authority.RetainedInventory = _ => throw new AuthorityClientException(code, 422, false, "refused");

        var error = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(As(Owner), jobId));

        Assert.Equal((code, 422), (error.ErrorCode, error.HttpStatusCode));
        var stored = world.Store.Jobs.Single();
        Assert.Equal((ExportJobStates.Failed, code), (stored.ExportJobState, stored.LastErrorCode));
        Assert.False((await world.Jobs.GetAsync(As(Owner), jobId, Ct)).Retryable);
        Assert.Empty(world.Source.Requests); // nothing was read, nothing was written as if complete
    }

    [Fact]
    public async Task AContentChangeOrAMismatchedInventoryInvalidatesTheExport()
    {
        foreach (var shape in new[] { "conflict", "other-revision" })
        {
            var (world, jobId) = await GovernanceJobAsync();
            var record = world.Source.Records.Values.Single();
            world.Authority.RetainedInventory = request => shape == "conflict"
                ? throw new AuthorityClientException("CONTENT_REVISION_CONFLICT", 409, false, "changed")
                : new AuthorityExportRetainedVersionInventory(request.FormRecordId, request.CommittedOperationId, record.ContentRevision + 1, [], [], Guid.CreateVersion7());

            await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(As(Owner), jobId));

            Assert.Equal((ExportJobStates.Invalidated, ExportInvalidationReasons.ContentChanged), (world.Store.Jobs.Single().ExportJobState, world.Store.Jobs.Single().InvalidationReasonCode));
        }
    }

    [Theory]
    [InlineData("other-operation")]
    [InlineData("subset")]
    [InlineData("extra")]
    public async Task AHistoryTheSourceReadsThatDiffersFromTheAuthorityInventoryIsAnIntegrityFailure(string shape)
    {
        // Review minor 5: generation writes exactly the Authority's history revisions; a different operation, a subset or an extra revision
        // read from the source is never published (HISTORY_INVENTORY_MISMATCH, incident EXPORT_HISTORY_INVENTORY_MISMATCH).
        var (world, jobId) = await GovernanceJobAsync();
        world.Store.Jobs.Single().RecordHistoryIncluded = true;
        var record = world.Source.Records.Values.Single();
        var authorityOps = new[] { Guid.CreateVersion7(), Guid.CreateVersion7() };
        world.Authority.RetainedInventory = request => new AuthorityExportRetainedVersionInventory(request.FormRecordId, request.CommittedOperationId, record.ContentRevision, [],
            [new AuthorityExportHistoryRevisionReference(record.ContentRevision - 2, authorityOps[0]), new AuthorityExportHistoryRevisionReference(record.ContentRevision - 1, authorityOps[1])], Guid.CreateVersion7());
        ExportHistoricRevision Revision(long revision, Guid operation) => new(revision, operation, DateTimeOffset.UnixEpoch, "User", Owner, FormVersion, "Submitted", null, [], []);
        world.Source.History = (_, exported, _) => shape switch
        {
            "other-operation" => [Revision(exported - 2, authorityOps[0]), Revision(exported - 1, Guid.CreateVersion7())],
            "subset" => [Revision(exported - 1, authorityOps[1])],
            _ => [Revision(exported - 3, Guid.CreateVersion7()), Revision(exported - 2, authorityOps[0]), Revision(exported - 1, authorityOps[1])],
        };

        var error = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(As(Owner), jobId));

        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", error.ErrorCode);
        Assert.Equal(ExportJobStates.Failed, world.Store.Jobs.Single().ExportJobState);
        Assert.Contains(world.Incidents.Observations, o => o.IncidentTypeName == SecurityIncidentTypes.ConfirmedIntegrityMismatch && o.VerificationErrorCode == "EXPORT_HISTORY_INVENTORY_MISMATCH");
    }

    [Fact]
    public async Task AMissingStagedRowOfAProtectedRetainedVersionFailsClosedAndIsNeverWithheld()
    {
        // Review minor 5: a required retained version whose staged row is gone is an integrity failure even when its document is Protected
        // (it would otherwise be withheld): the staged row is checked before any release decision, so nothing is listed as withheld.
        C12VerifiedSourceFixture? fixture = null;
        var world = new C12ExportWorld(records: 0, recordSource: w => (fixture = new C12VerifiedSourceFixture(w)).Source(w));
        world.ResolvedRecords = fixture!.Resolved;
        fixture.DocumentSecurity.Level = (DocumentSecurityLevels.Protected, 2);
        var record = fixture.AddRecord(replaced: true);
        var (attachment, operation) = FirstVersion(record);
        record.Staged[operation].Rows.RemoveAll(r => r is FileAttachmentVersion);
        var job = await world.SubmitAsync(documents: true);
        world.Store.Jobs.Single().DataGovernanceGrantId = Guid.CreateVersion7();
        world.Authority.RetainedInventory = request => new AuthorityExportRetainedVersionInventory(request.FormRecordId, request.CommittedOperationId, record.Head.Revision,
            [new AuthorityExportRetainedDocumentVersion(attachment, 1, operation, 1)], [], Guid.CreateVersion7());

        var error = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(As(Owner), job.ExportJobId));

        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", error.ErrorCode);
        var failed = world.Store.Jobs.Single();
        Assert.Equal((ExportJobStates.Failed, 0), (failed.ExportJobState, failed.WithheldDocumentCount));
        Assert.Empty(fixture.DocumentSecurity.Releases); // no release decision was asked for, so nothing could be withheld
        Assert.Contains(world.Incidents.Observations, o => o.VerificationErrorCode == "EXPORT_RETAINED_VERSION_STAGED_ROW_MISSING");
    }

    [Fact]
    public async Task AnInconsistentAuthorityHistoryIsAnIntegrityFailure()
    {
        var (world, jobId) = await GovernanceJobAsync();
        world.Authority.RetainedInventory = _ => throw new AuthorityClientException("INTEGRITY_VERIFICATION_FAILED", 423, false, "inconsistent");

        var error = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(As(Owner), jobId));

        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", error.ErrorCode);
        Assert.Equal(ExportJobStates.Failed, world.Store.Jobs.Single().ExportJobState);
    }
}
