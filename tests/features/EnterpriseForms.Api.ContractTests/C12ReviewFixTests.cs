using System.IO.Compression;
using System.Text;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Exports.ArtifactFormat;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Application.Features.Documents.Documents;
using EnterpriseForms.Application.Features.Exports;
using EnterpriseForms.Application.Features.Exports.Download;
using EnterpriseForms.Application.Features.Exports.Generation;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.Exports;
using EnterpriseForms.Domain.Features.FormRecords;
using EnterpriseForms.Domain.Features.SecurityOperations;
using EnterpriseForms.Integrity.Exports;
using Xunit;
using static EnterpriseForms.Api.ContractTests.C12ExportWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C12 AI implementation review, business findings: the real verified record source with replaced documents, partial-reader downloads and
/// the batch / per-record split (2); a released value without a field definition (3); the open-job lockout (4); concurrent final steps and
/// the lease (6); a shortened scope expiry during the stream (8); the signature document from another session (10); unclassified failures
/// at generation and download and downloadable-only preview counts (13).
/// </summary>
public sealed class C12ReviewFixTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static (C12ExportWorld World, C12VerifiedSourceFixture Fixture) VerifiedWorld(string format = ExportFormats.JsonArchive)
    {
        C12VerifiedSourceFixture? fixture = null;
        var world = new C12ExportWorld(records: 0, format: format, recordSource: w => (fixture = new C12VerifiedSourceFixture(w)).Source(w));
        world.ResolvedRecords = fixture!.Resolved;
        return (world, fixture);
    }

    private static Dictionary<string, byte[]> Unzip(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        return archive.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var stream = e.Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        });
    }

    // ---------------------------------------------------------------- finding 2

    [Fact]
    public async Task AReplacedDocumentPublishesAndDownloadsWithItsRetainedVersionThroughTheVerifiedSource()
    {
        var (world, fixture) = VerifiedWorld();
        var record = fixture.AddRecord(attachment: true, replaced: true);
        var job = await world.SubmitAsync(documents: true);
        var done = await world.RunToEndAsync(As(Owner), job.ExportJobId);
        Assert.Equal(ExportJobStates.Ready, done.ExportJobState);

        var files = Unzip(await world.DownloadAsync(As(Owner), job.ExportJobId));
        var manifest = ExportManifestJsonV1.Parse(files["manifest.json"]);
        var exported = Assert.Single(manifest.Records);
        Assert.Equal(record.FormRecordId, exported.FormRecordId);
        Assert.Equal([1, 2], exported.Documents.Select(d => d.VersionNumber).Order().ToList());
        Assert.Contains(files.Keys, k => k.StartsWith("documents/", StringComparison.Ordinal) && k.Contains("/1/", StringComparison.Ordinal));
        Assert.Contains(files.Keys, k => k.StartsWith("documents/", StringComparison.Ordinal) && k.Contains("/2/", StringComparison.Ordinal));
        Assert.Contains(manifest.Fields, f => f.FieldDefinitionId == FileField && f.FieldClassification == "Confidential"); // finding 7
        Assert.Equal(ExportJobStates.Ready, world.Store.Jobs.Single().ExportJobState);
    }

    [Fact]
    public void PublicationAndDownloadDeriveRetainedVersionsTheSameWay()
    {
        var attachment = Guid.CreateVersion7();
        var index = new ExportIndexRecordV1(Guid.CreateVersion7(), Form, FormVersion, 2, Guid.CreateVersion7(), true, new string('a', 64), 3, [],
            [new ExportManifestDocumentV1(attachment, 1, Guid.Empty, "application/pdf", 1, new string('b', 64)), new ExportManifestDocumentV1(attachment, 2, Guid.Empty, "application/pdf", 1, new string('c', 64))], [FileField], [], [], []);
        var publication = ExportGenerationService.Expectation(index);
        Assert.Equal([(attachment, 1, true), (attachment, 2, false)], publication.Documents.OrderBy(d => d.VersionNumber).ToList());
        var record = new ExportManifestRecordV1(index.FormRecordId, Form, FormVersion, 2, index.CommittedOperationId, index.MerkleRoot, index.LeafCount, [], [new(attachment, 1), new(attachment, 2)], []);
        var manifest = new ExportManifestV1(1, Guid.CreateVersion7(), Organization, ExportIntents.AuthorizedProjection, ExportFormats.JsonArchive, DateTimeOffset.UnixEpoch, Owner, Guid.CreateVersion7(), new string('d', 64), 7,
            new ExportManifestValueConventionsV1("Invariant", "Etc/UTC"), new ExportManifestIdentityMappingV1("OrganizationLocalAuthority", true), [], [record], [], [], false, null);
        Assert.Equal(publication.Documents.OrderBy(d => d.VersionNumber), ExportDownloadHandlers.Expectations(manifest).Single().Documents.OrderBy(d => d.VersionNumber));
    }

    [Fact]
    public async Task APartialReaderExportsAndDownloadsOnlyItsDownloadableDocumentAndThePreviewCountsOnlyThat()
    {
        var (world, fixture) = VerifiedWorld();
        var record = fixture.AddRecord(attachment: true, secondAttachment: true);
        var rows = record.Staged[record.Head.OperationId].Rows;
        var attachments = rows.OfType<FileAttachmentVersion>().ToList();
        record.Complete = false;
        foreach (var row in rows)
        {
            record.Readable.Add(row.ItemId);
        }

        record.Downloadable.Add(attachments[0].FileAttachmentId);

        // Finding 13: the preview counts the downloadable document only (both are readable).
        var preview = await world.Jobs.PreviewAsync(As(Owner), new ExportScopeRequest(ExportIntents.AuthorizedProjection, ExportFormats.JsonArchive, ExportScopeKinds.Form, Form, null, true, false, null, "Etc/UTC"), Ct);
        Assert.Equal((1, attachments[0].PlaintextSizeBytes), (preview.DocumentCount, preview.DocumentTotalBytes));

        var job = await world.SubmitAsync(documents: true);
        Assert.Equal(ExportJobStates.Ready, (await world.RunToEndAsync(As(Owner), job.ExportJobId)).ExportJobState);
        var files = Unzip(await world.DownloadAsync(As(Owner), job.ExportJobId));
        var manifest = ExportManifestJsonV1.Parse(files["manifest.json"]);
        var document = Assert.Single(manifest.Documents);
        Assert.Equal(attachments[0].FileAttachmentId, document.FileAttachmentId);
        Assert.Null(manifest.Records.Single().MerkleRoot);
        Assert.Single(files.Keys, k => k.StartsWith("documents/", StringComparison.Ordinal));
        Assert.DoesNotContain(files.Keys, k => k.Contains(attachments[1].FileAttachmentId.ToString("D"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReverificationUsesTheBatchForRecordsWithoutDocumentsAndPerRecordVerificationOtherwise()
    {
        var (world, fixture) = VerifiedWorld();
        var plain = fixture.AddRecord(attachment: false);
        var withDocument = fixture.AddRecord(attachment: true, replaced: true);
        var expectations = new List<ExportRecordExpectation>
        {
            ExportRecordExpectations.For(plain.FormRecordId, plain.Head.OperationId, true, [], []),
            ExportRecordExpectations.For(withDocument.FormRecordId, withDocument.Head.OperationId, true, [],
                withDocument.Staged.Values.SelectMany(s => s.Rows.OfType<FileAttachmentVersion>()).Select(a => (a.FileAttachmentId, a.VersionNumber))),
        };

        var failures = await world.RecordSource.VerifyAsync(As(Owner), expectations, Ct);
        Assert.Empty(failures);
        Assert.Equal([[plain.FormRecordId]], fixture.BatchCalls);
        Assert.Equal([withDocument.FormRecordId], fixture.SingleCalls);

        // A head that moved since generation is a content change on both paths.
        plain.Operations.Add((Guid.CreateVersion7(), 2));
        plain.Staged[plain.Head.OperationId] = plain.Staged[plain.Operations[0].OperationId];
        Assert.Equal(ExportRecordFailures.ContentChanged, (await world.RecordSource.VerifyAsync(As(Owner), expectations, Ct))[plain.FormRecordId]);
    }

    [Fact]
    public async Task ABatchRecordUnavailableIsAnAuthorizationChangeWithoutAnIncidentAndAwaitingArchiveIsTransient()
    {
        // C-211 focused Stage B (run 20261129-031608-6be68ab9): a share revoked between generation and publication made the batch answer
        // RECORD_UNAVAILABLE, which failed the job as an integrity failure and recorded a false security incident.
        var (world, fixture) = VerifiedWorld();
        var plain = fixture.AddRecord(attachment: false);
        var expectations = new List<ExportRecordExpectation> { ExportRecordExpectations.For(plain.FormRecordId, plain.Head.OperationId, true, [], []) };
        plain.BatchFailure = "RECORD_UNAVAILABLE";
        Assert.Equal(ExportRecordFailures.AuthorizationChanged, (await world.RecordSource.VerifyAsync(As(Owner), expectations, Ct))[plain.FormRecordId]);
        Assert.Empty(world.Incidents.Observations);

        plain.BatchFailure = "AWAITING_ARCHIVE";
        var transient = await Assert.ThrowsAsync<ExportRecordException>(() => world.RecordSource.VerifyAsync(As(Owner), expectations, Ct));
        Assert.Equal(ExportRecordFailures.Transient, transient.Failure);
        Assert.Empty(world.Incidents.Observations);

        // Anything else from the batch is still integrity evidence, with an incident.
        plain.BatchFailure = "MANIFEST_MISMATCH";
        Assert.Equal(ExportRecordFailures.Integrity, (await world.RecordSource.VerifyAsync(As(Owner), expectations, Ct))[plain.FormRecordId]);
        Assert.Contains(world.Incidents.Observations, o => o.VerificationErrorCode == "MANIFEST_MISMATCH");
    }

    // ---------------------------------------------------------------- finding 3 and 13 (generation)

    [Fact]
    public async Task AReleasedValueWhoseFieldDefinitionIsMissingFailsTheJobAsAnIntegrityFailure()
    {
        var (world, fixture) = VerifiedWorld();
        fixture.AddRecord(attachment: false);
        fixture.Fields.RemoveAll(f => f.FieldDefinitionId == TextField);
        var job = await world.SubmitAsync();
        var error = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(As(Owner), job.ExportJobId));
        Assert.Equal(("INTEGRITY_VERIFICATION_FAILED", 423), (error.ErrorCode, error.HttpStatusCode));
        Assert.Equal((ExportJobStates.Failed, "INTEGRITY_VERIFICATION_FAILED"), (world.Store.Jobs.Single().ExportJobState, world.Store.Jobs.Single().LastErrorCode));
        Assert.Contains(world.Incidents.Observations, o => o.VerificationErrorCode == "EXPORT_FIELD_DEFINITION_MISSING");
    }

    [Fact]
    public async Task DocumentCiphertextThatDoesNotAuthenticateFailsTheJobWithAnIncident()
    {
        var (world, fixture) = VerifiedWorld();
        var record = fixture.AddRecord(attachment: true);
        C12VerifiedSourceFixture.TamperedObjects.Add(record.Staged[record.Head.OperationId].Rows.OfType<FileAttachmentVersion>().Single().FileAttachmentId);
        var job = await world.SubmitAsync(documents: true);
        var error = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(As(Owner), job.ExportJobId));
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", error.ErrorCode);
        Assert.Equal(ExportJobStates.Failed, world.Store.Jobs.Single().ExportJobState);
        Assert.Contains(world.Incidents.Observations, o => o.VerificationErrorCode == "EXPORT_DOCUMENT_DECRYPTION_FAILED" && o.IncidentTypeName == SecurityIncidentTypes.ConfirmedIntegrityMismatch);
    }

    [Fact]
    public async Task StagedRowsThatCannotBeEncodedFailTheJobWithAnIncident()
    {
        var (world, fixture) = VerifiedWorld();
        var record = fixture.AddRecord(attachment: true);
        record.Staged[record.Head.OperationId].Rows.OfType<FileAttachmentVersion>().Single().RowSignatureSchemaVersion = 9; // unregistered signed schema
        var job = await world.SubmitAsync(documents: true);
        var error = await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(As(Owner), job.ExportJobId));
        Assert.Equal("INTEGRITY_VERIFICATION_FAILED", error.ErrorCode);
        Assert.Equal(ExportJobStates.Failed, world.Store.Jobs.Single().ExportJobState);
        Assert.Contains(world.Incidents.Observations, o => o.VerificationErrorCode == "EXPORT_STAGED_ROWS_UNREADABLE");
    }

    // ---------------------------------------------------------------- finding 13 (download)

    [Fact]
    public async Task ATransientOutageAfterTheDownloadAuthorizationWasConsumedIsAClassifiedRetryableAnswer()
    {
        var world = new C12ExportWorld(records: 1);
        var job = await world.SubmitAsync();
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        world.Source.VerifyThrows = new ExportRecordException(ExportRecordFailures.Transient, "AUTHORITY_UNAVAILABLE");
        var error = await Assert.ThrowsAsync<BusinessException>(() => world.DownloadAsync(As(Owner), job.ExportJobId));
        Assert.Equal(("AUTHORITY_UNAVAILABLE", 503), (error.ErrorCode, error.HttpStatusCode));
        Assert.Equal(ExportJobStates.Ready, world.Store.Jobs.Single().ExportJobState);

        // A new download authorization then succeeds.
        Assert.NotEmpty(await world.DownloadAsync(As(Owner), job.ExportJobId));
    }

    // ---------------------------------------------------------------- finding 4

    [Fact]
    public async Task RefusedStepUpSubmissionsDoNotLockTheUserOutAndReplayTheSameAnswer()
    {
        var world = new C12ExportWorld(records: 1);
        for (var i = 0; i < 3; i++)
        {
            var refused = await Assert.ThrowsAsync<AuthorityClientException>(() => world.Jobs.SubmitAsync(As(Owner), world.Request(stepUp: false), "no-step-up-" + i, Ct));
            Assert.Equal("STEP_UP_REQUIRED", refused.ErrorCode);
        }

        Assert.All(world.Store.Jobs, j => Assert.Equal((ExportJobStates.Failed, "STEP_UP_REQUIRED"), (j.ExportJobState, j.LastErrorCode)));
        var replay = await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.SubmitAsync(As(Owner), world.Request(stepUp: false), "no-step-up-0", Ct));
        Assert.Equal(("STEP_UP_REQUIRED", 403), (replay.ErrorCode, replay.HttpStatusCode));

        // A fourth submission with step-up is admitted: the refused ones hold no authorization and are terminal.
        var admitted = await world.Jobs.SubmitAsync(As(Owner), world.Request(), "with-step-up", Ct);
        Assert.Equal(ExportJobStates.Admitted, admitted.ExportJobState);
    }

    [Fact]
    public async Task SubmissionsLeftWithoutAnAuthorizationByAnOutageStopCountingAfterTheAdmissionWindow()
    {
        var world = new C12ExportWorld(records: 1);
        world.Authority.ResolveRefusal = "AUTHORITY_UNAVAILABLE";
        for (var i = 0; i < 3; i++)
        {
            await Assert.ThrowsAsync<AuthorityClientException>(() => world.Jobs.SubmitAsync(As(Owner), world.Request(), "outage-" + i, Ct));
        }

        Assert.All(world.Store.Jobs, j => Assert.Equal(ExportJobStates.Admitted, j.ExportJobState));
        world.Authority.ResolveRefusal = null;
        var limited = await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.SubmitAsync(As(Owner), world.Request(), "fourth", Ct));
        Assert.Equal(ExportErrorCodes.LimitReached, limited.ErrorCode);

        world.Clock.Advance(ExportJobHandlers.AdmissionWindow + TimeSpan.FromSeconds(1));
        Assert.Equal(ExportJobStates.Admitted, (await world.Jobs.SubmitAsync(As(Owner), world.Request(), "fourth", Ct)).ExportJobState);
    }

    // ---------------------------------------------------------------- finding 5 (business side)

    [Fact]
    public async Task UnclassifiableFieldsAreLeftOutOfThePickerAndASubmissionSelectingOneIsRefused()
    {
        var world = new C12ExportWorld(records: 1);
        world.Source.Fields.RemoveAll(f => f.FieldDefinitionId == NumberField); // readable, but the Authority holds no classification for it
        var preview = await world.Jobs.PreviewAsync(As(Owner), new ExportScopeRequest(ExportIntents.AuthorizedProjection, ExportFormats.JsonArchive, ExportScopeKinds.Form, Form, null, false, false, null, "Etc/UTC"), Ct);
        Assert.Contains(preview.Fields, f => f.FieldDefinitionId == TextField);
        Assert.DoesNotContain(preview.Fields, f => f.FieldDefinitionId == NumberField);

        world.Authority.ResolveRefusal = AuthorityExportErrorCodes.FieldNotExportable;
        var refused = await Assert.ThrowsAsync<AuthorityClientException>(() => world.Jobs.SubmitAsync(As(Owner), world.Request(fields: [NumberField]), "unclassifiable", Ct));
        Assert.Equal((AuthorityExportErrorCodes.FieldNotExportable, 422), (refused.ErrorCode, refused.HttpStatusCode));
        Assert.Equal((ExportJobStates.Failed, AuthorityExportErrorCodes.FieldNotExportable), (world.Store.Jobs.Single().ExportJobState, world.Store.Jobs.Single().LastErrorCode));
        var replay = await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.SubmitAsync(As(Owner), world.Request(fields: [NumberField]), "unclassifiable", Ct));
        Assert.Equal((AuthorityExportErrorCodes.FieldNotExportable, 422), (replay.ErrorCode, replay.HttpStatusCode));
    }

    // ---------------------------------------------------------------- finding 6

    [Fact]
    public async Task TwoConcurrentFinalStepsPublishExactlyOnceWithoutAPublicationConflict()
    {
        var world = new C12ExportWorld(records: 2, format: ExportFormats.Csv);
        var job = await world.SubmitAsync();
        var response = await world.Jobs.GetAsync(As(Owner), job.ExportJobId, Ct);
        while (!(response.ExportJobState == ExportJobStates.Publishing && response.PublishedRecordCount >= response.TotalRecordCount))
        {
            response = await world.Generation.AdvanceAsync(As(Owner), job.ExportJobId, new AdvanceExportRequest(), Ct);
        }

        // Step A writes the manifest part; while it is uploaded (before A commits it), A stalls past its lease and step B of the same
        // session takes the lease, writes and commits its own manifest and reaches the bind, where it waits.
        var atBind = new SemaphoreSlim(0);
        var release = new SemaphoreSlim(0);
        Task<ExportJobResponse>? stepB = null;
        var armed = 1;
        world.Authority.BeforeBind = async () =>
        {
            if (stepB is not null && !stepB.IsCompleted)
            {
                atBind.Release();
                await release.WaitAsync();
            }
        };
        world.Storage.AfterUpload = async (_, _) =>
        {
            if (Interlocked.Exchange(ref armed, 0) == 1)
            {
                world.Clock.Advance(TimeSpan.FromSeconds(world.Options.LeaseSeconds + 1));
                stepB = Task.Run(() => world.Generation.AdvanceAsync(As(Owner), job.ExportJobId, new AdvanceExportRequest(), Ct));
                await atBind.WaitAsync();
            }
        };

        var stepA = await Assert.ThrowsAsync<BusinessException>(() => world.Generation.AdvanceAsync(As(Owner), job.ExportJobId, new AdvanceExportRequest(), Ct));
        Assert.Equal((ExportErrorCodes.StepConflict, 409), (stepA.ErrorCode, stepA.HttpStatusCode));
        release.Release();
        var published = await stepB!;

        Assert.Equal(ExportJobStates.Ready, published.ExportJobState);
        Assert.Single(world.Authority.Calls, c => c == "Bind");
        Assert.False(world.Authority.Authorizations.Single().Revoked);
        Assert.Single(world.Store.Parts, p => p.PartContentKindName == ExportPartKinds.Manifest && p.PartCommittedOn is not null);
        Assert.Equal(ExportJobStates.Ready, world.Store.Jobs.Single().ExportJobState);
    }

    [Fact]
    public async Task AStepThatLostItsLeaseCommitsNothing()
    {
        var world = new C12ExportWorld(records: 2);
        var job = await world.SubmitAsync();
        world.Storage.AfterUpload = (_, _) =>
        {
            // Another step took the lease meanwhile (expired, then re-acquired by someone else).
            var stored = world.Store.Jobs.Single();
            stored.JobLeaseOwnerText = "another-step";
            stored.JobLeaseExpiresOn = world.Clock.GetUtcNow().AddMinutes(2);
            return Task.CompletedTask;
        };

        var error = await Assert.ThrowsAsync<BusinessException>(() => world.Generation.AdvanceAsync(As(Owner), job.ExportJobId, new AdvanceExportRequest(), Ct));
        Assert.Equal(ExportErrorCodes.StepConflict, error.ErrorCode);
        Assert.Equal(0, world.Store.Jobs.Single().ProcessedRecordCount);
        Assert.DoesNotContain(world.Store.Parts, p => p.PartCommittedOn is not null);
        Assert.Equal("another-step", world.Store.Jobs.Single().JobLeaseOwnerText); // the other step's lease is untouched
    }

    [Fact]
    public async Task ALongStepRenewsItsLeaseWhileItStreams()
    {
        var world = new C12ExportWorld(records: 1, documents: true);
        var job = await world.SubmitAsync(documents: true);
        DateTimeOffset? renewedUntil = null;
        world.Storage.AfterUpload = (_, _) => Task.CompletedTask;
        world.Source.BeforeRead = _ => world.Clock.Advance(TimeSpan.FromSeconds(world.Options.LeaseSeconds / 2 + 1)); // a slow record
        world.Storage.AfterUpload = (_, _) =>
        {
            renewedUntil ??= world.Store.Jobs.Single().JobLeaseExpiresOn;
            return Task.CompletedTask;
        };

        var acquiredAt = world.Clock.GetUtcNow();
        await world.Generation.AdvanceAsync(As(Owner), job.ExportJobId, new AdvanceExportRequest(), Ct);
        Assert.NotNull(renewedUntil);
        Assert.True(renewedUntil > acquiredAt.AddSeconds(world.Options.LeaseSeconds), "the lease was renewed during the step");
    }

    // ---------------------------------------------------------------- finding 8

    [Fact]
    public async Task AScopeExpiryShortenedDuringTheStreamAbortsItAtTheReportedInstant()
    {
        var world = new C12ExportWorld(records: 3, documents: true);
        var job = await world.SubmitAsync(documents: true);
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        world.Authority.EnforceScopeExpiry = false; // the business recheck alone must stop at the reported instant
        var authorization = await world.Downloads.AuthorizeAsync(As(Owner), job.ExportJobId, new CreateExportDownloadAuthorizationRequest(true), Ct);
        var content = await world.Downloads.DownloadAsync(As(Owner), job.ExportJobId, authorization.DownloadAuthorizationId, Ct);
        var writes = 0;
        var sink = new CallbackSink(() =>
        {
            writes++;
            if (writes == 2)
            {
                world.Authority.Authorizations.Single().ScopeExpiresOn = world.Clock.GetUtcNow().AddSeconds(10); // shortened share
                world.Clock.Advance(TimeSpan.FromSeconds(6));
            }
            else if (writes == 4)
            {
                world.Clock.Advance(TimeSpan.FromSeconds(6));
            }
        });

        var interrupted = await Assert.ThrowsAsync<DocumentStreamInterruptedException>(() => content.WriteTo(sink, Ct));
        Assert.Equal("SCOPE_EXPIRED", interrupted.ReasonCode);
        Assert.True(sink.Length < content.Length);
        Assert.Contains(world.Store.Audit, a => a.EventAction == AuditActions.ExportDownloadFailed && a.EventMetadataJson!.Contains("SCOPE_EXPIRED", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- finding 10

    [Fact]
    public async Task TheSignatureDocumentIsReadableFromAnotherSessionWithoutADownloadAuthorization()
    {
        var world = new C12ExportWorld(records: 1);
        var job = await world.SubmitAsync();
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        var document = await world.Downloads.ManifestSignatureAsync(As(Owner, SessionB), job.ExportJobId, null, Ct);
        Assert.Equal("ES256", document.Algorithm);
        Assert.Contains("Check:" + AuthorityExportCheckPurposes.PublishedRead, world.Authority.Calls);
        Assert.Equal(Encoding.UTF8.GetString(Convert.FromBase64String(document.StatementBase64)), Encoding.UTF8.GetString(Convert.FromBase64String(world.Authority.Authorizations.Single().Publication!.StatementBase64)));
    }

    private sealed class CallbackSink(Action onWrite) : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            onWrite();
            return base.WriteAsync(buffer, cancellationToken);
        }
    }
}
