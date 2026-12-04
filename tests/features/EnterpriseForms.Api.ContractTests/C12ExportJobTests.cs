using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Documents.Documents;
using EnterpriseForms.Application.Features.Exports;
using EnterpriseForms.Application.Features.Exports.Generation;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Exports;
using EnterpriseForms.Domain.Features.Notifications;
using EnterpriseForms.Domain.Features.SecurityOperations;
using EnterpriseForms.Integrity.Exports;
using EnterpriseForms.Integrity.Search;
using Xunit;
using static EnterpriseForms.Api.ContractTests.C12ExportWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C12 WP2/WP3 contract tests (WP-0 §3.5-§3.10, §4; AC-C12-02/03/04/05/06/07/10/11/12/15/16 at the unit level): submission,
/// generation, publication, download and the sweeper against <see cref="C12ExportWorld"/>. Stage B (not run here) covers the real
/// Authority, SpiceDB, PostgreSQL triggers, Azurite and Vault.
/// </summary>
public sealed class C12ExportJobTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    // ---------------------------------------------------------------- submission (§3.5, AC-C12-08, AC-C12-10)

    [Fact]
    public async Task ASubmissionIsIdempotentByKeyAndAReusedKeyWithAnotherBodyIsRefused()
    {
        var world = new C12ExportWorld();
        var first = await world.SubmitAsync();
        var replay = await world.SubmitAsync();

        Assert.Equal(first.ExportJobId, replay.ExportJobId);
        Assert.Single(world.Store.Jobs);
        Assert.Single(world.Authority.Authorizations);
        Assert.Equal(ExportJobStates.Admitted, first.ExportJobState);
        Assert.Equal(2, first.TotalRecordCount);
        var reused = await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.SubmitAsync(As(Owner), world.Request(fields: [TextField]), "export-key-0001", Ct));
        Assert.Equal(("IDEMPOTENCY_KEY_REUSED", 422), (reused.ErrorCode, reused.HttpStatusCode));
        Assert.Single(world.Store.Audit, a => a.EventAction == AuditActions.ExportRequested);
    }

    [Fact]
    public async Task AtMostThreeOpenExportsPerUserAndTheFourthCreatesNoJob()
    {
        var world = new C12ExportWorld();
        for (var i = 0; i < 3; i++)
        {
            await world.SubmitAsync(key: "export-key-000" + i);
        }

        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.SubmitAsync(key: "export-key-0009"));
        Assert.Equal((ExportErrorCodes.LimitReached, 429), (refused.ErrorCode, refused.HttpStatusCode));
        Assert.Equal(3, world.Store.Jobs.Count);
    }

    [Theory]
    [InlineData(AuthorityExportErrorCodes.ScopeNotAvailable)]
    [InlineData(AuthorityExportErrorCodes.PermissionRequired)]
    [InlineData(AuthorityExportErrorCodes.ScopeTooLarge)]
    public async Task AScopeRefusalLeavesNoVisibleJobAndIsAuditedWithTheRequestedIds(string code)
    {
        var world = new C12ExportWorld();
        world.Authority.ResolveRefusal = code;
        var ids = new[] { Guid.CreateVersion7(), Guid.CreateVersion7() };
        var request = new CreateExportRequest(ExportIntents.AuthorizedProjection, ExportFormats.JsonArchive, ExportScopeKinds.RecordList, null, ids, false, false, null, "Etc/UTC", true);
        var error = await Assert.ThrowsAsync<AuthorityClientException>(() => world.Jobs.SubmitAsync(As(Owner), request, "export-key-0001", Ct));
        Assert.Equal(code, error.ErrorCode);

        // No visible job: the list is empty and the id answers the uniform 404; a replay gets the same single answer.
        var job = world.Store.Jobs.Single();
        Assert.Empty((await world.Jobs.ListAsync(As(Owner), null, Ct)).Items);
        Assert.Equal(ExportErrorCodes.NotFound, (await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.GetAsync(As(Owner), job.ExportJobId, Ct))).ErrorCode);
        var replay = await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.SubmitAsync(As(Owner), request, "export-key-0001", Ct));
        Assert.Equal(code, replay.ErrorCode);
        Assert.Equal(1, world.Authority.Calls.Count(c => c == "Resolve:Submit"));

        var refused = Assert.Single(world.Store.Audit, a => a.EventAction == AuditActions.ExportRefused);
        Assert.Equal("Denied", refused.EventOutcome);
        Assert.All(ids, id => Assert.Contains(id.ToString("D"), refused.EventMetadataJson, StringComparison.Ordinal));
        Assert.Contains(code, refused.EventMetadataJson, StringComparison.Ordinal);
    }

    [Theory]
    // Phase C17 (OD-AI-15, PB13-12): the governance intents now exist but are refused without a data-governance grant (403).
    [InlineData(ExportIntents.FullTenantAuthorized, ExportFormats.JsonArchive, AuthorityExportErrorCodes.DataGovernanceGrantRequired, 403)]
    [InlineData(ExportIntents.MigrationPackage, ExportFormats.JsonArchive, AuthorityExportErrorCodes.DataGovernanceGrantRequired, 403)]
    [InlineData(ExportIntents.AuthorizedProjection, "Xml", AuthorityExportErrorCodes.FormatNotAvailable, 422)]
    public async Task UnavailableIntentsAndFormatsAreRefusedBeforeTheAuthority(string intent, string format, string code, int status)
    {
        var world = new C12ExportWorld();
        var request = new CreateExportRequest(intent, format, ExportScopeKinds.Form, Form, null, false, false, null, "Etc/UTC", true);
        var error = await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.SubmitAsync(As(Owner), request, "export-key-0001", Ct));
        Assert.Equal((code, status), (error.ErrorCode, error.HttpStatusCode));
        Assert.Empty(world.Store.Jobs);
        Assert.Empty(world.Authority.Calls);
    }

    [Fact]
    public async Task ACsvExportCannotIncludeDocumentsOrRelatedRecordsAndABearerCallerCannotExport()
    {
        var world = new C12ExportWorld(format: ExportFormats.Csv);
        var csvWithDocuments = new CreateExportRequest(ExportIntents.AuthorizedProjection, ExportFormats.Csv, ExportScopeKinds.Form, Form, null, true, false, null, "Etc/UTC", true);
        Assert.Equal(AuthorityExportErrorCodes.FormatNotAvailable, (await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.SubmitAsync(As(Owner), csvWithDocuments, "export-key-0001", Ct))).ErrorCode);
        var bearer = await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.SubmitAsync(As(Owner, session: null), world.Request(), "export-key-0002", Ct));
        Assert.Equal((ExportErrorCodes.SessionRequired, 401), (bearer.ErrorCode, bearer.HttpStatusCode));
    }

    [Fact]
    public async Task AnotherUsersAnotherOrganizationsAndAnAbsentJobAnswerTheSame404()
    {
        var world = new C12ExportWorld();
        var job = await world.SubmitAsync();
        var answers = new List<(string, int)>();
        foreach (var (context, id) in new[] { (As(Stranger), job.ExportJobId), (As(Owner, organization: OtherOrganization), job.ExportJobId), (As(Owner), Guid.CreateVersion7()) })
        {
            var error = await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.GetAsync(context, id, Ct));
            answers.Add((error.ErrorCode, error.HttpStatusCode));
            var advance = await Assert.ThrowsAsync<BusinessException>(() => world.Generation.AdvanceAsync(context, id, new AdvanceExportRequest(), Ct));
            answers.Add((advance.ErrorCode, advance.HttpStatusCode));
        }

        Assert.All(answers, a => Assert.Equal((ExportErrorCodes.NotFound, 404), a));
    }

    // ---------------------------------------------------------------- generation and publication (§3.5, §3.8; AC-C12-03, AC-C12-16)

    [Fact]
    public async Task AJsonArchiveIsGeneratedPublishedAndDownloadedWithAVerifiableSignatureAndMatchingEntryHashes()
    {
        var world = new C12ExportWorld(records: 3, documents: true);
        var job = await world.SubmitAsync(documents: true);
        var ready = await world.RunToEndAsync(As(Owner), job.ExportJobId);

        Assert.Equal(ExportJobStates.Ready, ready.ExportJobState);
        Assert.NotNull(ready.ManifestSha256);
        Assert.Equal(3, ready.ExportedDocumentCount);
        Assert.True(ready.ExpiresOn <= ready.ReadyOn!.Value.AddHours(24));
        Assert.Single(world.Store.Notifications, n => n.NotificationKindName == NotificationKinds.ExportReady && n.TargetExportJobId == job.ExportJobId && n.TargetFormRecordId == null);
        Assert.Equal(3, world.Store.Audit.Count(a => a.EventAction == AuditActions.ExportRecordIncluded));
        Assert.Single(world.Store.Audit, a => a.EventAction == AuditActions.ExportGenerated);

        // Only ciphertext reaches the export container.
        var notes = Encoding.UTF8.GetBytes(world.Source.NotesText);
        Assert.All(world.Storage.Objects, o => Assert.Equal(-1, o.Value.AsSpan().IndexOf(notes)));

        var zip = await world.DownloadAsync(As(Owner), job.ExportJobId);
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        var names = archive.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("manifest.json", names);
        Assert.Contains("manifest.signature.json", names);
        Assert.DoesNotContain(names, n => n.StartsWith("_index/", StringComparison.Ordinal));
        Assert.All(names, n => Assert.DoesNotContain("..", n, StringComparison.Ordinal));
        Assert.Contains(names, n => n.StartsWith("layouts/", StringComparison.Ordinal));
        Assert.Equal(3, names.Count(n => n.StartsWith("documents/", StringComparison.Ordinal)));
        Assert.All(archive.Entries, e => Assert.Equal(e.Length, e.CompressedLength)); // stored, not compressed

        var manifestBytes = Read(archive, "manifest.json");
        var manifest = ExportManifestJsonV1.Parse(manifestBytes);
        Assert.Equal(ready.ManifestSha256, Convert.ToHexStringLower(SHA256.HashData(manifestBytes)));
        foreach (var entry in manifest.Entries)
        {
            var bytes = Read(archive, entry.EntryName);
            Assert.Equal(entry.Sha256, Convert.ToHexStringLower(SHA256.HashData(bytes)));
            Assert.Equal(entry.ByteLength, bytes.Length);
        }

        Assert.Equal(manifest.Entries.Count + 2, archive.Entries.Count);
        Assert.All(manifest.Records, r => Assert.NotNull(r.MerkleRoot));

        // Offline verification by a recipient (§3.8.1): pinned key, domain, ids, manifest digest, record-set digest.
        var signature = JsonSerializer.Deserialize<ExportManifestSignatureDocument>(Read(archive, "manifest.signature.json"), WebJson)!;
        var statementBytes = Convert.FromBase64String(signature.StatementBase64);
        using var pinned = SearchSealSignatureV1.ImportPinnedPublicKey(world.Authority.Spki);
        Assert.True(SearchSealSignatureV1.Verify(pinned, statementBytes, Convert.FromBase64String(signature.SignatureBase64)));
        var statement = ExportManifestSealV1.Parse(statementBytes);
        Assert.Equal((Organization, job.ExportJobId), (statement.OrganizationId, statement.ExportJobId));
        Assert.Equal(statement.ManifestSha256, ready.ManifestSha256);
        Assert.Equal(statement.RecordSetDigest, ExportManifestSealV1.RecordSetDigest(manifest.Records.Select(r => new ExportRecordLineV1(r.FormRecordId, r.FormDefinitionId, r.CommittedOperationId))));
        Assert.False(signature.StatementCopyIsAuthoritative);

        // Typed, invariant values; date-time and numbers are not strings; the option id travels with its published label.
        var record = JsonDocument.Parse(Read(archive, "records/" + manifest.Records[0].FormRecordId.ToString("D") + ".json")).RootElement;
        var values = record.GetProperty("values").EnumerateArray().ToList();
        Assert.Contains(values, v => v.GetProperty("fieldDataType").GetString() == "Decimal" && v.GetProperty("value").ValueKind == JsonValueKind.Number && v.GetProperty("value").GetRawText() == "-12.50");
        Assert.Contains(values, v => v.GetProperty("fieldOptionId").GetString() == Option.ToString("D") && v.GetProperty("optionLabel").GetString() == "@Open");

        var started = Assert.Single(world.Store.Audit, a => a.EventAction == AuditActions.ExportDownloadStarted);
        Assert.Single(world.Store.Audit, a => a.EventAction == AuditActions.ExportDownloaded);
        Assert.DoesNotContain(world.Store.Audit, a => a.EventMetadataJson.Contains("passwd", StringComparison.Ordinal) || a.EventMetadataJson.Contains("HYPERLINK", StringComparison.Ordinal));
        Assert.Contains(ready.ManifestSha256!, started.EventMetadataJson, StringComparison.Ordinal);
    }

    private static byte[] Read(ZipArchive archive, string name)
    {
        using var stream = archive.GetEntry(name)!.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    [Fact]
    public async Task ADocumentLargerThanAPartSpansSeveralPartsAsChunksAndStillDownloadsIntact()
    {
        var world = new C12ExportWorld(records: 1, documents: true, options: new ExportOptions { PartPlaintextBytes = 1024 });
        var job = await world.SubmitAsync(documents: true);
        var ready = await world.RunToEndAsync(As(Owner), job.ExportJobId);
        Assert.Equal(ExportJobStates.Ready, ready.ExportJobState);
        Assert.True(world.Store.Parts.Count(p => p.PartContentKindName == ExportPartKinds.Entries) >= 3);

        using var archive = new ZipArchive(new MemoryStream(await world.DownloadAsync(As(Owner), job.ExportJobId)), ZipArchiveMode.Read);
        var document = Read(archive, archive.Entries.Single(e => e.FullName.StartsWith("documents/", StringComparison.Ordinal)).FullName);
        Assert.Equal(world.Source.Documents.Values.Single(), document);
    }

    [Fact]
    public async Task TheDocumentFileNameIsSanitizedAndEveryEntryNameIsBuiltFromIds()
    {
        var world = new C12ExportWorld(records: 1, documents: true);
        var job = await world.SubmitAsync(documents: true);
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        using var archive = new ZipArchive(new MemoryStream(await world.DownloadAsync(As(Owner), job.ExportJobId)), ZipArchiveMode.Read);
        var document = archive.Entries.Single(e => e.FullName.StartsWith("documents/", StringComparison.Ordinal)).FullName;
        var segments = document.Split('/');
        Assert.Equal(4, segments.Length);
        Assert.True(Guid.TryParse(segments[1], out _));
        Assert.Equal("1", segments[2]);
        Assert.DoesNotContain(":", segments[3], StringComparison.Ordinal);
        Assert.DoesNotContain("..", segments[3], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACsvExportIsLossyNeutralizesFormulasKeepsNumbersAndNamesTheTimeZone()
    {
        var world = new C12ExportWorld(records: 2, format: ExportFormats.Csv);
        var job = await world.SubmitAsync();
        var ready = await world.RunToEndAsync(As(Owner), job.ExportJobId);
        Assert.True(ready.Lossy);
        var csv = await world.DownloadAsync(As(Owner), job.ExportJobId);
        Assert.Equal([0xEF, 0xBB, 0xBF], csv[..3]);
        var text = Encoding.UTF8.GetString(csv, 3, csv.Length - 3);
        var lines = text.Split("\r\n");
        Assert.Equal(4, lines.Length); // header, two rows, the empty string after the final CRLF
        Assert.Equal(string.Empty, lines[^1]);
        Assert.Contains("\"'=HYPERLINK(\"\"https://attacker.invalid\"\")\"", text, StringComparison.Ordinal); // string cell neutralized, quotes doubled
        Assert.Contains("\"'@Open\"", text, StringComparison.Ordinal); // option label is a string cell
        Assert.Contains("\"-12.50\"", text, StringComparison.Ordinal); // a typed number is never prefixed
        Assert.DoesNotContain("'-12.50", text, StringComparison.Ordinal);
        Assert.All(lines[..^1], l => Assert.StartsWith("\"", l, StringComparison.Ordinal));

        // The statement binds the CSV bytes (contentSha256); the signature document comes from the endpoint.
        var authorization = world.Authority.Downloads.Keys.Single();
        var signature = await world.Downloads.ManifestSignatureAsync(As(Owner), job.ExportJobId, authorization, Ct);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(csv)), signature.Statement.ContentSha256);
    }

    [Fact]
    public async Task AStepFromAnotherSessionIsResumeRequiredAndNeverInvalidatesAndResumeRebinds()
    {
        var world = new C12ExportWorld();
        var job = await world.SubmitAsync();
        var other = As(Owner, SessionB);
        var error = await Assert.ThrowsAsync<AuthorityClientException>(() => world.Generation.AdvanceAsync(other, job.ExportJobId, new AdvanceExportRequest(), Ct));
        Assert.Equal(AuthorityExportErrorCodes.ResumeRequired, error.ErrorCode);
        Assert.Equal(ExportJobStates.Admitted, world.Store.Jobs.Single().ExportJobState);

        var resumed = await world.Generation.AdvanceAsync(other, job.ExportJobId, new AdvanceExportRequest(ResumeInThisSession: true, UseDevelopmentStepUp: true), Ct);
        Assert.NotEqual(ExportJobStates.Invalidated, resumed.ExportJobState);
        Assert.Equal(ExportJobStates.Ready, (await world.RunToEndAsync(other, job.ExportJobId)).ExportJobState);
    }

    [Fact]
    public async Task AConcurrentStepIsRefusedWhileAnotherHoldsTheLease()
    {
        var world = new C12ExportWorld();
        var job = await world.SubmitAsync();
        world.Store.Jobs.Single().JobLeaseOwnerText = "another-step";
        world.Store.Jobs.Single().JobLeaseExpiresOn = world.Clock.GetUtcNow().AddMinutes(1);
        var error = await Assert.ThrowsAsync<BusinessException>(() => world.Generation.AdvanceAsync(As(Owner), job.ExportJobId, new AdvanceExportRequest(), Ct));
        Assert.Equal((ExportErrorCodes.StepInProgress, 409), (error.ErrorCode, error.HttpStatusCode));
        Assert.DoesNotContain("Check:Generation", world.Authority.Calls);

        world.Clock.Advance(TimeSpan.FromMinutes(5)); // an expired lease is taken over
        Assert.Equal(ExportJobStates.Ready, (await world.RunToEndAsync(As(Owner), job.ExportJobId)).ExportJobState);
    }

    [Fact]
    public async Task CancellingDuringAStepRevokesAtOnceAndNothingOfTheStepIsCommittedAndTheSweeperRemovesItsAttempts()
    {
        var world = new C12ExportWorld(records: 2);
        var job = await world.SubmitAsync();
        var cancelled = false;
        world.Source.BeforeRead = _ =>
        {
            if (!cancelled)
            {
                cancelled = true;
                var stored = world.Store.Jobs.Single();
                world.Jobs.CancelAsync(As(Owner), job.ExportJobId, "\"" + stored.ExportJobId.ToString("D") + ":" + stored.JobRevisionNumber.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"", Ct).GetAwaiter().GetResult();
            }
        };

        var error = await Assert.ThrowsAsync<BusinessException>(() => world.Generation.AdvanceAsync(As(Owner), job.ExportJobId, new AdvanceExportRequest(), Ct));
        Assert.Equal(ExportErrorCodes.StepConflict, error.ErrorCode);
        var stored = world.Store.Jobs.Single();
        Assert.Equal(ExportJobStates.Cancelled, stored.ExportJobState);
        Assert.True(world.Authority.Authorizations.Single().Revoked);
        Assert.All(world.Store.Parts, p => Assert.Null(p.PartCommittedOn));
        Assert.Equal(0, stored.ProcessedRecordCount);
        Assert.Single(world.Store.Audit, a => a.EventAction == AuditActions.ExportCancelled);

        var swept = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(world.Store.Parts.Count, swept.PartsPurged);
        Assert.All(world.Store.Parts, p => Assert.Null(p.WrappedDataKeyBytes));
        Assert.Empty(world.Storage.Objects);
    }

    [Fact]
    public async Task ACrashBetweenUploadAndCommitLeavesOnlyUncommittedAttemptsAndTheRetryRegeneratesWithFreshKeys()
    {
        var world = new C12ExportWorld(records: 1);
        var job = await world.SubmitAsync();
        world.Store.FailNextStepCommit = true;
        await Assert.ThrowsAsync<BusinessException>(() => world.Generation.AdvanceAsync(As(Owner), job.ExportJobId, new AdvanceExportRequest(), Ct));
        var crashed = world.Store.Parts.ToList();
        Assert.NotEmpty(crashed);
        Assert.All(crashed, p => Assert.Null(p.PartCommittedOn));
        Assert.Equal(0, world.Store.Jobs.Single().ProcessedRecordCount);
        Assert.Equal(ExportJobStates.Generating, world.Store.Jobs.Single().ExportJobState); // a transient failure, retried by the runner

        Assert.Equal(ExportJobStates.Ready, (await world.RunToEndAsync(As(Owner), job.ExportJobId)).ExportJobState);
        var committed = world.Store.Parts.Where(p => p.PartCommittedOn is not null).ToList();
        foreach (var old in crashed)
        {
            var regenerated = committed.Single(p => p.PartSequenceNumber == old.PartSequenceNumber);
            Assert.NotEqual(old.PartAttemptId, regenerated.PartAttemptId);
            Assert.NotEqual(Convert.ToHexString(old.WrappedDataKeyBytes!), Convert.ToHexString(regenerated.WrappedDataKeyBytes!)); // no key reuse
            Assert.NotEqual(old.CiphertextSha256Hex, regenerated.CiphertextSha256Hex);
        }

        // Within the hour the attempts stay (they may still be uploading); afterwards the row-driven sweep deletes them and erases the keys.
        Assert.Equal(0, (await world.Sweeper.SweepAsync(Ct)).PartsPurged);
        world.Clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(crashed.Count, (await world.Sweeper.SweepAsync(Ct)).PartsPurged);
        Assert.All(world.Store.Parts.Where(p => p.PartCommittedOn is null), p => Assert.Null(p.WrappedDataKeyBytes));
        Assert.All(crashed, p => Assert.DoesNotContain((Application.Features.Documents.Ports.StorageArea.Exports, p.StorageObjectKey), world.Storage.Objects.Keys));
        Assert.Equal(ExportJobStates.Ready, world.Store.Jobs.Single().ExportJobState);
        Assert.NotEmpty(await world.DownloadAsync(As(Owner), job.ExportJobId));
    }

    [Fact]
    public async Task ALostBindResponseIsRetriedWithIdenticalManifestBytesAndOneSignature()
    {
        var world = new C12ExportWorld(records: 1);
        var job = await world.SubmitAsync();
        world.Authority.LoseNextBindResponse = true;
        await Assert.ThrowsAsync<BusinessException>(() => world.RunToEndAsync(As(Owner), job.ExportJobId));
        Assert.Equal(ExportJobStates.Publishing, world.Store.Jobs.Single().ExportJobState);
        Assert.Equal(ExportJobStates.Ready, (await world.RunToEndAsync(As(Owner), job.ExportJobId)).ExportJobState);
        Assert.Equal(2, world.Authority.BoundManifests.Count);
        Assert.Equal(world.Authority.BoundManifests[0], world.Authority.BoundManifests[1]);
        Assert.Single(world.Store.Parts, p => p.PartContentKindName == ExportPartKinds.Manifest && p.PartCommittedOn is not null);
    }

    [Fact]
    public async Task FiveConsecutiveTransientFailuresFailTheJobAndRetryContinuesFromTheLastCommittedPart()
    {
        var world = new C12ExportWorld(records: 1);
        var job = await world.SubmitAsync();
        world.Authority.CheckFailure = _ => new AuthorityClientException("AUTHORITY_UNAVAILABLE", 503, true);
        for (var i = 0; i < 5; i++)
        {
            var error = await Assert.ThrowsAsync<BusinessException>(() => world.Generation.AdvanceAsync(As(Owner), job.ExportJobId, new AdvanceExportRequest(), Ct));
            Assert.Equal(503, error.HttpStatusCode);
        }

        var failed = await world.Jobs.GetAsync(As(Owner), job.ExportJobId, Ct);
        Assert.Equal((ExportJobStates.Failed, true), (failed.ExportJobState, failed.Retryable));
        world.Authority.CheckFailure = null;
        await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.RetryAsync(As(Owner), job.ExportJobId, null, Ct)); // If-Match required
        var retried = await world.Jobs.RetryAsync(As(Owner), job.ExportJobId, "\"" + job.ExportJobId.ToString("D") + ":" + failed.JobRevision.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"", Ct);
        Assert.Equal(ExportJobStates.Generating, retried.ExportJobState);
        Assert.Equal(ExportJobStates.Ready, (await world.RunToEndAsync(As(Owner), job.ExportJobId)).ExportJobState);
    }

    [Fact]
    public async Task AJobThatFailedDuringPublicationIsRetriedIntoPublicationAndCompletes()
    {
        var world = new C12ExportWorld(records: 1);
        var job = await world.SubmitAsync();
        world.Authority.CheckFailure = purpose => purpose == AuthorityExportCheckPurposes.Publication ? new AuthorityClientException(AuthorityExportErrorCodes.SealUnavailable, 503, true) : null;
        for (var i = 0; i < 10 && world.Store.Jobs.Single().ExportJobState != ExportJobStates.Failed; i++)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => world.RunToEndAsync(As(Owner), job.ExportJobId));
        }

        var failed = await world.Jobs.GetAsync(As(Owner), job.ExportJobId, Ct);
        Assert.Equal((ExportJobStates.Failed, AuthorityExportErrorCodes.SealUnavailable, true), (failed.ExportJobState, failed.LastErrorCode, failed.Retryable));
        Assert.Equal(failed.TotalRecordCount, failed.ProcessedRecordCount);
        world.Authority.CheckFailure = null;
        await world.Jobs.RetryAsync(As(Owner), job.ExportJobId, failed.JobRevision.ToString(System.Globalization.CultureInfo.InvariantCulture), Ct);
        Assert.Equal(ExportJobStates.Ready, (await world.RunToEndAsync(As(Owner), job.ExportJobId)).ExportJobState);
    }

    [Fact]
    public async Task AContentChangeBeforePublicationInvalidatesRevokesAndNotifiesWithoutNames()
    {
        var world = new C12ExportWorld(records: 2);
        var job = await world.SubmitAsync();
        // Generate everything, then change one record before the publication re-verification.
        while ((await world.Jobs.GetAsync(As(Owner), job.ExportJobId, Ct)).ExportJobState != ExportJobStates.Publishing)
        {
            await world.Generation.AdvanceAsync(As(Owner), job.ExportJobId, new AdvanceExportRequest(), Ct);
        }

        world.Source.VerifyFailures[world.Source.Records.Keys.First()] = ExportRecordFailures.ContentChanged;
        var error = await Assert.ThrowsAsync<BusinessException>(() => world.Generation.AdvanceAsync(As(Owner), job.ExportJobId, new AdvanceExportRequest(), Ct));
        Assert.Equal((ExportErrorCodes.Invalidated, 409), (error.ErrorCode, error.HttpStatusCode));
        var stored = world.Store.Jobs.Single();
        Assert.Equal((ExportJobStates.Invalidated, ExportInvalidationReasons.ContentChanged), (stored.ExportJobState, stored.InvalidationReasonCode));
        Assert.True(world.Authority.Authorizations.Single().Revoked);
        Assert.DoesNotContain("Bind", world.Authority.Calls); // never published
        var notice = Assert.Single(world.Store.Notifications, n => n.NotificationKindName == NotificationKinds.ExportInvalidated);
        Assert.Equal((job.ExportJobId, (Guid?)null), (notice.TargetExportJobId!.Value, notice.TargetFormRecordId));
        Assert.Single(world.Store.Audit, a => a.EventAction == AuditActions.ExportInvalidated);
    }

    [Fact]
    public async Task AnIntegrityFailureFailsTheJob()
    {
        var world = new C12ExportWorld(records: 1);
        var job = await world.SubmitAsync();
        world.Source.BeforeRead = id => throw new ExportRecordException(ExportRecordFailures.Integrity, "INTEGRITY_VERIFICATION_FAILED", id);
        var error = await Assert.ThrowsAsync<BusinessException>(() => world.Generation.AdvanceAsync(As(Owner), job.ExportJobId, new AdvanceExportRequest(), Ct));
        Assert.Equal(("INTEGRITY_VERIFICATION_FAILED", 423), (error.ErrorCode, error.HttpStatusCode));
        var stored = world.Store.Jobs.Single();
        Assert.Equal((ExportJobStates.Failed, "INTEGRITY_VERIFICATION_FAILED"), (stored.ExportJobState, stored.LastErrorCode));
        Assert.False((await world.Jobs.GetAsync(As(Owner), job.ExportJobId, Ct)).Retryable);
    }

    [Fact]
    public async Task RevocationAtTheAuthorityBeforeProcessingInvalidatesTheJob()
    {
        var world = new C12ExportWorld(records: 1);
        var job = await world.SubmitAsync();
        world.Authority.Authorizations.Single().Revoked = true;
        var error = await Assert.ThrowsAsync<BusinessException>(() => world.Generation.AdvanceAsync(As(Owner), job.ExportJobId, new AdvanceExportRequest(), Ct));
        Assert.Equal(ExportErrorCodes.Invalidated, error.ErrorCode);
        Assert.Equal(ExportJobStates.Invalidated, world.Store.Jobs.Single().ExportJobState);
        Assert.Empty(world.Storage.Objects);
    }

    // ---------------------------------------------------------------- hostile BusinessDb (AC-C12-15)

    [Theory]
    [InlineData("remap-form")]
    [InlineData("delete-record")]
    [InlineData("add-record")]
    [InlineData("remap-operation")]
    public async Task TamperedRecordRowsInvalidateTheJobAndRecordAnIncident(string tamper)
    {
        var world = new C12ExportWorld(records: 2);
        var job = await world.SubmitAsync();
        var rows = world.Store.Records;
        switch (tamper)
        {
            case "remap-form":
                rows[0].FormDefinitionId = Guid.CreateVersion7();
                break;
            case "delete-record":
                rows.RemoveAt(1);
                break;
            case "add-record":
                rows.Add(new ExportJobRecord { ExportJobRecordId = Guid.CreateVersion7(), TenantId = Organization, ExportJobId = job.ExportJobId, FormRecordId = Guid.CreateVersion7(), FormDefinitionId = Form, RecordSequenceNumber = 3, ExportedCommittedOperationId = Guid.CreateVersion7(), ExportedContentRevision = 1 });
                world.Store.Jobs.Single().TotalRecordCount = 3;
                break;
            case "remap-operation":
                rows[1].ExportedCommittedOperationId = Guid.CreateVersion7();
                break;
        }

        var error = await Assert.ThrowsAsync<BusinessException>(() => world.Generation.AdvanceAsync(As(Owner), job.ExportJobId, new AdvanceExportRequest(), Ct));
        Assert.Equal(ExportErrorCodes.Invalidated, error.ErrorCode);
        Assert.Equal((ExportJobStates.Invalidated, ExportInvalidationReasons.RecordSetMismatch), (world.Store.Jobs.Single().ExportJobState, world.Store.Jobs.Single().InvalidationReasonCode));
        Assert.Contains(world.Incidents.Observations, o => o.IncidentTypeName == SecurityIncidentTypes.ConfirmedIntegrityMismatch && o.VerificationErrorCode == "EXPORT_RECORD_SET_MISMATCH");
        Assert.DoesNotContain(world.Storage.Objects.Keys, k => k.Area == Application.Features.Documents.Ports.StorageArea.Exports);
    }

    [Fact]
    public async Task SwappingTheRequesterNeitherShowsTheJobToItsOwnerNorReleasesItToTheOtherUser()
    {
        var world = new C12ExportWorld(records: 1);
        var job = await world.SubmitAsync();
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        world.Store.Jobs.Single().RequestedByUserId = Stranger;

        Assert.Equal(ExportErrorCodes.NotFound, (await Assert.ThrowsAsync<BusinessException>(() => world.Jobs.GetAsync(As(Owner), job.ExportJobId, Ct))).ErrorCode);
        // The other user sees the hint, but the Authority holds the authorization for the real requester: the same 404 everywhere.
        var download = await Assert.ThrowsAsync<BusinessException>(() => world.Downloads.AuthorizeAsync(As(Stranger), job.ExportJobId, new CreateExportDownloadAuthorizationRequest(true), Ct));
        Assert.Equal((ExportErrorCodes.NotFound, 404), (download.ErrorCode, download.HttpStatusCode));
    }

    [Fact]
    public async Task ResettingAnInvalidatedJobToReadyReleasesNothingBecauseTheAuthorityRevokedIt()
    {
        var world = new C12ExportWorld(records: 1);
        var job = await world.SubmitAsync();
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        await world.Jobs.CancelAsync(As(Owner), job.ExportJobId, world.Store.Jobs.Single().JobRevisionNumber.ToString(System.Globalization.CultureInfo.InvariantCulture), Ct);
        var stored = world.Store.Jobs.Single();
        stored.ExportJobState = ExportJobStates.Ready; // a hostile BusinessDb write
        stored.TerminalOn = null;

        var error = await Assert.ThrowsAsync<AuthorityClientException>(() => world.Downloads.AuthorizeAsync(As(Owner), job.ExportJobId, new CreateExportDownloadAuthorizationRequest(true), Ct));
        Assert.Equal(AuthorityExportErrorCodes.AuthorizationRevoked, error.ErrorCode);
    }

    // ---------------------------------------------------------------- download (§3.9; AC-C12-05, AC-C12-06, AC-C12-16)

    [Fact]
    public async Task ADownloadAuthorizationIsSingleUseSessionBoundAndExpires()
    {
        var world = new C12ExportWorld(records: 1);
        var job = await world.SubmitAsync();
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        var authorization = await world.Downloads.AuthorizeAsync(As(Owner), job.ExportJobId, new CreateExportDownloadAuthorizationRequest(true), Ct);
        var first = await world.Downloads.DownloadAsync(As(Owner), job.ExportJobId, authorization.DownloadAuthorizationId, Ct);
        await first.WriteTo(new MemoryStream(), Ct);

        var reused = await Assert.ThrowsAsync<AuthorityClientException>(() => world.Downloads.DownloadAsync(As(Owner), job.ExportJobId, authorization.DownloadAuthorizationId, Ct));
        Assert.Equal(AuthorityExportErrorCodes.DownloadAuthorizationInvalid, reused.ErrorCode);

        var other = await world.Downloads.AuthorizeAsync(As(Owner), job.ExportJobId, new CreateExportDownloadAuthorizationRequest(true), Ct);
        var foreignSession = await Assert.ThrowsAsync<AuthorityClientException>(() => world.Downloads.DownloadAsync(As(Owner, SessionB), job.ExportJobId, other.DownloadAuthorizationId, Ct));
        Assert.Equal(AuthorityExportErrorCodes.DownloadAuthorizationInvalid, foreignSession.ErrorCode);

        var late = await world.Downloads.AuthorizeAsync(As(Owner), job.ExportJobId, new CreateExportDownloadAuthorizationRequest(true), Ct);
        world.Clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(AuthorityExportErrorCodes.DownloadAuthorizationInvalid, (await Assert.ThrowsAsync<AuthorityClientException>(() => world.Downloads.DownloadAsync(As(Owner), job.ExportJobId, late.DownloadAuthorizationId, Ct))).ErrorCode);
        Assert.Contains(world.Store.Audit, a => a.EventAction == AuditActions.ExportDownloadFailed);
        Assert.Equal("STEP_UP_REQUIRED", (await Assert.ThrowsAsync<AuthorityClientException>(() => world.Downloads.AuthorizeAsync(As(Owner), job.ExportJobId, new CreateExportDownloadAuthorizationRequest(false), Ct))).ErrorCode);
    }

    [Fact]
    public async Task AnExpiredJobIsRefusedWith410AndTheSweeperExpiresRevokesAndPurgesWithKeyErasure()
    {
        var world = new C12ExportWorld(records: 1);
        var job = await world.SubmitAsync();
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        world.Clock.Advance(TimeSpan.FromHours(25));
        var refused = await Assert.ThrowsAsync<BusinessException>(() => world.Downloads.AuthorizeAsync(As(Owner), job.ExportJobId, new CreateExportDownloadAuthorizationRequest(true), Ct));
        Assert.Equal((ExportErrorCodes.Expired, 410), (refused.ErrorCode, refused.HttpStatusCode));

        var result = await world.Sweeper.SweepAsync(Ct);
        Assert.Equal(1, result.JobsExpired);
        Assert.Equal(ExportJobStates.Expired, world.Store.Jobs.Single().ExportJobState);
        Assert.True(world.Authority.Authorizations.Single().Revoked);
        Assert.All(world.Store.Parts, p => Assert.Null(p.WrappedDataKeyBytes));
        Assert.All(world.Store.Parts, p => Assert.NotNull(p.PartPurgedOn));
        Assert.Empty(world.Storage.Objects);
        var expired = Assert.Single(world.Store.Audit, a => a.EventAction == AuditActions.ExportExpired);
        Assert.Equal(("Service", (Guid?)null), (expired.ActorType, expired.ActorUserId));
    }

    [Theory]
    [InlineData("flip-ciphertext")]
    [InlineData("truncate-part")]
    [InlineData("swap-parts")]
    [InlineData("substitute-attempt")]
    [InlineData("swap-wrapped-key")]
    public async Task ATamperedArtifactIsRefusedBeforeTheFirstByteInvalidatedAndInvestigated(string tamper)
    {
        var world = new C12ExportWorld(records: 2, documents: true);
        var job = await world.SubmitAsync(documents: true);
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        var parts = world.Store.Parts.Where(p => p.PartCommittedOn is not null).OrderBy(p => p.PartSequenceNumber).ToList();
        var first = parts[0];
        var key = (Application.Features.Documents.Ports.StorageArea.Exports, first.StorageObjectKey);
        switch (tamper)
        {
            case "flip-ciphertext":
                world.Storage.Objects[key][^20] ^= 0x01;
                break;
            case "truncate-part":
                world.Storage.Objects[key] = world.Storage.Objects[key][..^17];
                break;
            case "swap-parts":
                (world.Storage.Objects[key], world.Storage.Objects[(key.Exports, parts[1].StorageObjectKey)]) = (world.Storage.Objects[(key.Exports, parts[1].StorageObjectKey)], world.Storage.Objects[key]);
                break;
            case "substitute-attempt":
                // An attacker re-encrypts different content under a fresh attempt and points the committed row at it.
                await using (var encryptor = await world.Cipher.BeginPartAsync(new ExportPartIdentity(Organization, job.ExportJobId, first.PartSequenceNumber, Guid.CreateVersion7(), false), Ct))
                {
                    await encryptor.Plaintext.WriteAsync(new byte[] { 1, 2, 3 }, Ct);
                    var forged = await encryptor.CompleteAsync(Ct);
                    world.Storage.Objects[key] = forged.Ciphertext;
                    first.WrappedDataKeyBytes = forged.WrappedDataKey;
                    first.CiphertextSha256Hex = forged.CiphertextSha256Hex;
                }

                break;
            case "swap-wrapped-key":
                first.WrappedDataKeyBytes = parts[1].WrappedDataKeyBytes;
                break;
        }

        var sink = new MemoryStream();
        var error = await Assert.ThrowsAsync<BusinessException>(async () =>
        {
            var authorization = await world.Downloads.AuthorizeAsync(As(Owner), job.ExportJobId, new CreateExportDownloadAuthorizationRequest(true), Ct);
            var content = await world.Downloads.DownloadAsync(As(Owner), job.ExportJobId, authorization.DownloadAuthorizationId, Ct);
            await content.WriteTo(sink, Ct);
        });
        Assert.Equal(ExportErrorCodes.Invalidated, error.ErrorCode);
        Assert.Equal(0, sink.Length); // nothing before the first byte
        Assert.Equal((ExportJobStates.Invalidated, ExportInvalidationReasons.ArtifactTampered), (world.Store.Jobs.Single().ExportJobState, world.Store.Jobs.Single().InvalidationReasonCode));
        Assert.Contains(world.Incidents.Observations, o => o.IncidentTypeName == SecurityIncidentTypes.ConfirmedIntegrityMismatch && o.DetectionSourceName == ExportIncidentSources.Download);
        Assert.True(world.Authority.Authorizations.Single().Revoked);
    }

    [Fact]
    public async Task ASignatureOverAnotherJobsStatementIsRefused()
    {
        var world = new C12ExportWorld(records: 1);
        world.Authority.PublishOtherJobStatement = true;
        var job = await world.SubmitAsync();
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        var error = await Assert.ThrowsAsync<BusinessException>(() => world.DownloadAsync(As(Owner), job.ExportJobId));
        Assert.Equal(ExportErrorCodes.Invalidated, error.ErrorCode);
        Assert.Contains(world.Incidents.Observations, o => o.VerificationErrorCode == "EXPORT_STATEMENT_CLAIM_MISMATCH");
    }

    [Fact]
    public async Task AKeyNotTrustedByThisHostIsRefused()
    {
        var world = new C12ExportWorld(records: 1, options: new ExportOptions { TrustedSealKeyFingerprints = [new string('0', 64)] });
        var job = await world.SubmitAsync();
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        await Assert.ThrowsAsync<BusinessException>(() => world.DownloadAsync(As(Owner), job.ExportJobId));
        Assert.Contains(world.Incidents.Observations, o => o.VerificationErrorCode == "EXPORT_KEY_NOT_TRUSTED");
    }

    [Fact]
    public async Task AContentChangeFoundAtDownloadAdmissionInvalidatesTheJobBeforeAnyByte()
    {
        var world = new C12ExportWorld(records: 1);
        var job = await world.SubmitAsync();
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        world.Source.VerifyFailures[world.Source.Records.Keys.Single()] = ExportRecordFailures.AuthorizationChanged;
        var error = await Assert.ThrowsAsync<BusinessException>(() => world.DownloadAsync(As(Owner), job.ExportJobId));
        Assert.Equal(ExportErrorCodes.Invalidated, error.ErrorCode);
        Assert.Equal((ExportJobStates.Invalidated, ExportInvalidationReasons.AuthorizationChanged), (world.Store.Jobs.Single().ExportJobState, world.Store.Jobs.Single().InvalidationReasonCode));
    }

    [Theory]
    [InlineData("scope-expiry")]
    [InlineData("revoked")]
    [InlineData("session")]
    [InlineData("cancelled")]
    public async Task TheStreamIsAbortedAtTheNextRecheck(string change)
    {
        var world = new C12ExportWorld(records: 3, documents: true);
        var job = await world.SubmitAsync(documents: true);
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        var authorization = await world.Downloads.AuthorizeAsync(As(Owner), job.ExportJobId, new CreateExportDownloadAuthorizationRequest(true), Ct);
        if (change == "scope-expiry")
        {
            world.Authority.Authorizations.Single().ScopeExpiresOn = world.Clock.GetUtcNow().AddSeconds(30);
        }

        var content = await world.Downloads.DownloadAsync(As(Owner), job.ExportJobId, authorization.DownloadAuthorizationId, Ct);
        var writes = 0;
        var sink = new CallbackSink(() =>
        {
            if (++writes == 2)
            {
                world.Clock.Advance(TimeSpan.FromSeconds(31)); // past the interval and (for scope-expiry) scopeExpiresOn
                switch (change)
                {
                    case "revoked":
                        world.Authority.Authorizations.Single().Revoked = true;
                        break;
                    case "session":
                        world.InvalidSessions.Add(SessionA);
                        break;
                    case "cancelled":
                        world.Store.Jobs.Single().ExportJobState = ExportJobStates.Cancelled;
                        break;
                }
            }
        });

        await Assert.ThrowsAsync<DocumentStreamInterruptedException>(() => content.WriteTo(sink, Ct));
        Assert.True(sink.Length < content.Length);
        Assert.Contains(world.Store.Audit, a => a.EventAction == AuditActions.ExportDownloadFailed);
        Assert.DoesNotContain(world.Store.Audit, a => a.EventAction == AuditActions.ExportDownloaded);
    }

    [Fact]
    public async Task ANewerAuthorizationRevisionDuringTheStreamTriggersAFullReverification()
    {
        var world = new C12ExportWorld(records: 2, documents: true);
        var job = await world.SubmitAsync(documents: true);
        await world.RunToEndAsync(As(Owner), job.ExportJobId);
        var authorization = await world.Downloads.AuthorizeAsync(As(Owner), job.ExportJobId, new CreateExportDownloadAuthorizationRequest(true), Ct);
        var content = await world.Downloads.DownloadAsync(As(Owner), job.ExportJobId, authorization.DownloadAuthorizationId, Ct);
        var before = world.Source.VerifyCalls;
        var writes = 0;
        var sink = new CallbackSink(() =>
        {
            if (++writes == 2)
            {
                world.Clock.Advance(TimeSpan.FromSeconds(6));
                world.Authority.Revision++;
                world.Source.VerifyFailures[world.Source.Records.Keys.First()] = ExportRecordFailures.AuthorizationChanged;
            }
        });

        await Assert.ThrowsAsync<DocumentStreamInterruptedException>(() => content.WriteTo(sink, Ct));
        Assert.True(world.Source.VerifyCalls > before);
        Assert.Equal(ExportJobStates.Invalidated, world.Store.Jobs.Single().ExportJobState);
    }

    [Fact]
    public async Task TheSigningKeysEndpointReturnsTheAuthorityPinsWithFingerprints()
    {
        var world = new C12ExportWorld();
        var keys = await world.Downloads.ListSealKeysAsync(Ct);
        var key = Assert.Single(keys.Keys);
        Assert.Equal(("ES256", ExportManifestSealV1.Domain), (keys.Algorithm, keys.Domain));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(world.Authority.Spki)), key.Sha256Fingerprint);
    }

    [Fact]
    public async Task ThePreviewReturnsCountsAndClassifiedFieldsAndCreatesNoJob()
    {
        var world = new C12ExportWorld(records: 2);
        var preview = await world.Jobs.PreviewAsync(As(Owner), new ExportScopeRequest(ExportIntents.AuthorizedProjection, ExportFormats.JsonArchive, ExportScopeKinds.Form, Form, null, false, false, null, "Etc/UTC"), Ct);
        Assert.Equal(2, preview.RecordCount);
        Assert.Contains(preview.Fields, f => f.FieldDefinitionId == TextField && f.FieldClassification == "Confidential" && f.FieldLabel == "Notes");
        Assert.True(preview.BoundsHold);
        Assert.Empty(world.Store.Jobs);
        Assert.Equal(["Resolve:Preview"], world.Authority.Calls);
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
