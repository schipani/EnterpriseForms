using Azure;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Exports;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Exports.Download;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.Exports;
using EnterpriseForms.Domain.Features.SecurityOperations;
using EnterpriseForms.Infrastructure.Features.Documents;
using Xunit;
using static EnterpriseForms.Api.ContractTests.C12ExportWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// DOC-MO1 (C12 WP-0 §18 R7; G14 CLAUDE.md §4R item 3): a committed object that storage confirms missing is an integrity failure, never a
/// retryable outage. Provider classification, export generation and export download. The document download path and the real-service
/// behaviour (Azurite deletion, incident deduplication) are covered by the focused Stage B class <c>DocMo1MissingObjectStageBTests</c>.
/// </summary>
public sealed class DocMo1MissingObjectTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static (C12ExportWorld World, C12VerifiedSourceFixture Fixture) VerifiedWorld()
    {
        C12VerifiedSourceFixture? fixture = null;
        var world = new C12ExportWorld(records: 0, recordSource: w => (fixture = new C12VerifiedSourceFixture(w)).Source(w));
        world.ResolvedRecords = fixture!.Resolved;
        return (world, fixture);
    }

    [Theory]
    [InlineData(StorageArea.Documents)]
    [InlineData(StorageArea.Exports)]
    public void ABlobNotFoundOnACommittedAreaIsConfirmedMissingAndNotAnIOException(StorageArea area)
    {
        var classified = AzureBlobFileStorageProvider.ClassifyReadFailure(area, "documents/synthetic-object", new RequestFailedException(404, "gone", "BlobNotFound", null));
        var missing = Assert.IsType<StoredObjectMissingException>(classified);
        Assert.Equal(area, missing.Area);
        Assert.False(classified is IOException);
    }

    [Theory]
    [InlineData(StorageArea.Staging, 404, "BlobNotFound")] // pre-commit bytes: existing handling
    [InlineData(StorageArea.Documents, 404, "ContainerNotFound")] // deployment fault, not missing accepted bytes
    [InlineData(StorageArea.Documents, 503, "ServerBusy")]
    [InlineData(StorageArea.Exports, 500, "InternalError")]
    [InlineData(StorageArea.Documents, 403, "AuthorizationFailure")] // storage identity refused: operational, fail closed
    public void EveryOtherStorageFailureStaysAFailClosedIOException(StorageArea area, int status, string code)
    {
        var classified = AzureBlobFileStorageProvider.ClassifyReadFailure(area, "uploads/synthetic-object", new RequestFailedException(status, "failure", code, null));
        Assert.IsType<IOException>(classified);
    }

    [Fact]
    public async Task AnExportedDocumentWhoseCiphertextIsMissingFailsTheJobAsAnIntegrityFailureWithAnIncident()
    {
        var (world, fixture) = VerifiedWorld();
        var record = fixture.AddRecord(attachment: true);
        var version = record.Staged[record.Head.OperationId].Rows.OfType<FileAttachmentVersion>().Single();
        Assert.True(world.Storage.Objects.Remove((StorageArea.Documents, version.StorageObjectKey)));
        var job = await world.SubmitAsync(documents: true);

        var error = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(As(Owner), job.ExportJobId));

        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", error.ErrorCode);
        var stored = world.Store.Jobs.Single();
        Assert.Equal(ExportJobStates.Failed, stored.ExportJobState);
        Assert.False((await world.Jobs.GetAsync(As(Owner), job.ExportJobId, Ct)).Retryable); // not the transient storage pause
        Assert.Contains(world.Incidents.Observations, o => o.IncidentTypeName == SecurityIncidentTypes.ConfirmedIntegrityMismatch && o.VerificationErrorCode == "EXPORT_DOCUMENT_CONTENT_MISSING" && o.FormRecordId == record.FormRecordId);
    }

    [Fact]
    public async Task AnUnavailableDocumentStoreDuringGenerationStaysATransientRetryablePause()
    {
        var (world, fixture) = VerifiedWorld();
        fixture.AddRecord(attachment: true);
        var job = await world.SubmitAsync(documents: true);
        world.Storage.Unavailable = true;

        var error = await Assert.ThrowsAsync<BusinessException>(() => world.Generation.AdvanceAsync(As(Owner), job.ExportJobId, new AdvanceExportRequest(), Ct));

        Assert.Equal(503, error.HttpStatusCode);
        Assert.NotEqual(ExportJobStates.Failed, world.Store.Jobs.Single().ExportJobState);
        Assert.DoesNotContain(world.Incidents.Observations, o => o.IncidentTypeName == SecurityIncidentTypes.ConfirmedIntegrityMismatch);
        world.Storage.Unavailable = false;
        Assert.Equal(ExportJobStates.Ready, (await world.RunToEndAsync(As(Owner), job.ExportJobId)).ExportJobState);
    }

    [Fact]
    public async Task APublishedPartThatIsMissingIsRefusedBeforeTheFirstByteInvalidatedAndInvestigated()
    {
        var world = new C12ExportWorld(records: 2, documents: true);
        var job = await world.SubmitAsync(documents: true);
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        var first = world.Store.Parts.Where(p => p.PartCommittedOn is not null).OrderBy(p => p.PartSequenceNumber).First();
        Assert.True(world.Storage.Objects.Remove((StorageArea.Exports, first.StorageObjectKey)));

        var sink = new MemoryStream();
        var error = await Assert.ThrowsAsync<BusinessException>(async () =>
        {
            var authorization = await world.Downloads.AuthorizeAsync(As(Owner), job.ExportJobId, new CreateExportDownloadAuthorizationRequest(true), Ct);
            var content = await world.Downloads.DownloadAsync(As(Owner), job.ExportJobId, authorization.DownloadAuthorizationId, Ct);
            await content.WriteTo(sink, Ct);
        });

        Assert.Equal(ExportErrorCodes.Invalidated, error.ErrorCode);
        Assert.Equal(0, sink.Length);
        Assert.Equal((ExportJobStates.Invalidated, ExportInvalidationReasons.ArtifactTampered), (world.Store.Jobs.Single().ExportJobState, world.Store.Jobs.Single().InvalidationReasonCode));
        Assert.Contains(world.Incidents.Observations, o => o.IncidentTypeName == SecurityIncidentTypes.ConfirmedIntegrityMismatch && o.VerificationErrorCode == "EXPORT_PART_OBJECT_MISSING");
        Assert.True(world.Authority.Authorizations.Single().Revoked);
    }

    [Fact]
    public async Task AnUnavailableExportStoreAtDownloadStaysARetryable503AndTheJobStaysReady()
    {
        var world = new C12ExportWorld(records: 1);
        var job = await world.SubmitAsync();
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        world.Storage.Unavailable = true;

        var error = await Assert.ThrowsAsync<BusinessException>(() => world.DownloadAsync(As(Owner), job.ExportJobId));

        Assert.Equal(("STORAGE_UNAVAILABLE", 503), (error.ErrorCode, error.HttpStatusCode));
        Assert.Equal(ExportJobStates.Ready, world.Store.Jobs.Single().ExportJobState);
        Assert.DoesNotContain(world.Incidents.Observations, o => o.IncidentTypeName == SecurityIncidentTypes.ConfirmedIntegrityMismatch);
    }
    [Fact]
    public async Task AnExpiryPurgeDuringTheStreamEndsTheDownloadWithoutATamperIncidentOrInvalidation()
    {
        // DOC-MO1 review finding 1: the sweeper commits Expired, revokes and deletes the parts after the download was admitted.
        var world = new C12ExportWorld(records: 2, documents: true);
        var job = await world.SubmitAsync(documents: true);
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        var authorization = await world.Downloads.AuthorizeAsync(As(Owner), job.ExportJobId, new CreateExportDownloadAuthorizationRequest(true), Ct);
        var content = await world.Downloads.DownloadAsync(As(Owner), job.ExportJobId, authorization.DownloadAuthorizationId, Ct);

        world.Clock.Advance(TimeSpan.FromHours(25));
        Assert.Equal(1, (await world.Sweeper.SweepAsync(Ct)).JobsExpired);
        Assert.DoesNotContain(world.Storage.Objects.Keys, k => k.Area == StorageArea.Exports);

        await Assert.ThrowsAnyAsync<Exception>(() => content.WriteTo(new MemoryStream(), Ct));

        Assert.Equal(ExportJobStates.Expired, world.Store.Jobs.Single().ExportJobState);
        Assert.Null(world.Store.Jobs.Single().InvalidationReasonCode);
        Assert.DoesNotContain(world.Incidents.Observations, o => o.IncidentTypeName == SecurityIncidentTypes.ConfirmedIntegrityMismatch);
    }
}
