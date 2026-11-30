using System.Diagnostics;
using System.Globalization;
using System.Text;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 focused Stage B (WP-0 §12 C13ImportArchiveAndDocumentTests; §3.8, §3.10; AC-C13-04, -08, -09, -15, -20): signed C12 JsonArchive
/// re-imports on the real stack — ES256 verification against the pinned key (a genuine archive is accepted, a substituted statement or a
/// forged manifest is refused), structure hardening (missing, extra, reordered, renamed, traversal, deflated and nested entries) checked on
/// archives rebuilt with consistent CRCs by <see cref="C13StoredZip"/> (a control rebuild of the unchanged archive must be accepted, so each
/// refusal is for the reason under test), tampered document bytes refused before any row, same-organization only, document versions
/// imported in order through the real scanner (ClamAV) and encryption under <c>document</c> (Azurite shows ciphertext), purpose-separated
/// keys, field limits at the dry run, resume of documents from Authority evidence after a rebind without repeating a version, an expired
/// upload session, chunked transfer of a large document with the API's memory observed, and DOC-MO1 missing staged objects.
/// <para>
/// Not covered here (reasons in C13_STAGE_B_COVERAGE.md): an EICAR document inside a signed archive (the stack can only sign what its own
/// export produced, and the upload path rejects EICAR before any export), repeating groups (the Stage B Accused workspace has none).
/// </para>
/// Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportArchiveAndDocumentTests(StageBFixture fixture)
{
    private static readonly byte[] VersionOne = Encoding.UTF8.GetBytes("%PDF-1.4 version one of the synthetic exhibit " + new string('1', 2000));
    private static readonly byte[] VersionTwo = Encoding.UTF8.GetBytes("%PDF-1.4 version two of the synthetic exhibit, longer " + new string('2', 3000));

    /// <summary>An Accused record with one document in two versions and one Address child, exported and downloaded as a signed JsonArchive.</summary>
    private async Task<(C13ImportHarness H, string Session, Guid Record, Guid Child, byte[] Archive)> ExportedAsync(string name, bool related = true)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C13ImportHarness(s);
        var record = await s.CreateAccusedAsync(s.Clerk);
        var child = await s.CreateAddressAsync(s.Clerk, record, "12 Archive Lane");
        var first = await h.Exports.UploadAsync(record, "statement.pdf", VersionOne, "application/pdf");
        _ = await s.UploadAsync(s.Clerk, record, "statement.pdf", "application/pdf", VersionTwo, replacesFileAttachmentId: first, timeout: TimeSpan.FromMinutes(4));
        await h.Exports.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        await h.Exports.GrantExporterAsync(s.AddressFormId, s.Clerk);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        await h.GrantImporterAsync(s.AddressFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var export = await h.Exports.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId, documents: true, related: related));
        return (h, session, record, child, await h.Exports.DownloadReadyAsync(s.Clerk, session, export));
    }

    private static object ArchiveMapping() => C13ImportHarness.KeyMapping(excludeNotInVersion: true);

    /// <summary>Typed value rows of a record per field (all typed and encrypted value tables): the value-fidelity signature of a round trip.</summary>
    private static string ValueSignature(C13ImportHarness h, Guid record)
    {
        var tables = new[] { "field_string_values", "field_integer_values", "field_decimal_values", "field_date_values", "field_date_time_values", "field_boolean_values", "field_guid_values", "field_option_values", "field_encrypted_values" };
        return h.BusinessScalar("SELECT coalesce(string_agg(t || ':' || field_definition_id || ':' || n, ',' ORDER BY t, field_definition_id), '') FROM (" +
            string.Join(" UNION ALL ", tables.Select(t => $"SELECT '{t}' AS t, field_definition_id::text AS field_definition_id, count(*) AS n FROM {t} WHERE form_record_id = '{record:D}' GROUP BY field_definition_id")) + ") x;");
    }

    private static Guid ImportedRoot(C13ImportHarness h, Guid job) =>
        Guid.Parse(h.BusinessScalar($"SELECT created_form_record_id FROM import_job_rows WHERE import_job_id = '{job:D}' AND parent_item_path IS NULL AND row_outcome_code = 'Committed' LIMIT 1;"));

    [Fact]
    public async Task ASameOrganizationRoundTripImportsValuesTheChildAndEveryDocumentVersionInOrderAsDraftRecords()
    {
        var (h, session, record, child, archive) = await ExportedAsync("c13-archive-round-trip");
        using var _ = h;
        var s = h.Scenario;
        var before = (Accused: h.AccusedRecordCount(), Address: h.BusinessCount($"SELECT count(*) FROM form_records WHERE tenant_id = '{s.OrganizationId:D}' AND form_definition_id = '{s.AddressFormId:D}';"));
        var job = await h.ImportedAsync(s.Clerk, session, s.AccusedFormId, archive, ArchiveMapping());
        Assert.Equal(before.Accused + 1, h.AccusedRecordCount());
        Assert.Equal(before.Address + 1, h.BusinessCount($"SELECT count(*) FROM form_records WHERE tenant_id = '{s.OrganizationId:D}' AND form_definition_id = '{s.AddressFormId:D}';"));
        var imported = ImportedRoot(h, job);
        Assert.NotEqual(record, imported); // new identity, never the archive's id
        Assert.Equal("Draft", h.BusinessScalar($"SELECT record_status FROM form_records WHERE form_record_id = '{imported:D}';"));

        // Values: the same fields carry the same number of typed rows as the exported record; the child the same as the exported child.
        Assert.Equal(ValueSignature(h, record), ValueSignature(h, imported));
        var importedChild = Guid.Parse(h.BusinessScalar($"SELECT child_form_record_id FROM form_record_relationships WHERE parent_form_record_id = '{imported:D}' AND link_removed_on IS NULL;"));
        Assert.Equal(ValueSignature(h, child), ValueSignature(h, importedChild));

        // Documents: both versions in order, the same plaintext bytes, scanned and encrypted under the document purpose, ciphertext at rest.
        // The document pipeline keeps an immutable staged candidate row (version_state Processed) beside each accepted row (Committed) of a
        // version; the accepted versions are the Committed rows (the same shape as an interactive upload).
        Assert.Equal(
            $"1:{StageBScenario.Sha256Hex(VersionOne)},2:{StageBScenario.Sha256Hex(VersionTwo)}",
            h.BusinessScalar($"SELECT string_agg(version_number || ':' || encode(plaintext_sha256, 'hex'), ',' ORDER BY version_number) FROM file_attachment_versions WHERE form_record_id = '{imported:D}' AND version_state = 'Committed';"));
        Assert.Equal(2, h.BusinessCount($"SELECT count(*) FROM file_attachment_versions WHERE form_record_id = '{imported:D}' AND version_state = 'Committed' AND scanner_name IS NOT NULL AND scan_verdict IS NOT NULL;"));
        var probe = new AzuriteProbe(fixture.Stack);
        foreach (var line in h.BusinessScalar($"SELECT string_agg(storage_object_key || '|' || encryption_key_reference, ',') FROM file_attachment_versions WHERE form_record_id = '{imported:D}' AND version_state = 'Committed';").Split(','))
        {
            var (key, reference) = (line.Split('|')[0], line.Split('|')[1]);
            Assert.Contains("document", reference.Split(':'));
            var (status, body) = probe.GetBlob("documents", key);
            Assert.Equal(200, status);
            Assert.True(body.AsSpan().IndexOf("synthetic exhibit"u8) < 0, "document plaintext at rest in " + key);
        }

        // Authority evidence: the record's accepted head holds the current version as its attachment leaf (version 2), exactly as the exported
        // original's head does after its interactive replacement (the replaced version is retained, not a manifest leaf); one commit for the
        // record and one per version.
        var evidence = await h.RawEvidenceAsync(new { organization_id = s.OrganizationId, import_job_id = job, offset = 0, limit = 250 }, s.Clerk);
        var root = evidence.Root.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("form_record_id").GetGuid() == imported);
        string HeadAttachmentVersions(Guid id) => h.Authority($"SELECT coalesce(string_agg(l.attachment_version_number::text, ',' ORDER BY l.attachment_version_number), '') FROM record_content_heads c JOIN record_manifest_leaves l ON l.record_manifest_commit_id = c.current_record_manifest_commit_id WHERE c.form_record_id = '{id:D}' AND l.attachment_version_number IS NOT NULL;");
        Assert.Equal("2", HeadAttachmentVersions(record));
        Assert.Equal(HeadAttachmentVersions(record), HeadAttachmentVersions(imported));
        Assert.Equal([2], root.GetProperty("attachment_versions").EnumerateArray().Select(v => v.GetProperty("attachment_version_number").GetInt32()).ToArray());
        Assert.True(h.AuthorityCount($"SELECT count(*) FROM content_change_operations WHERE form_record_id = '{imported:D}' AND operation_committed_on IS NOT NULL;") >= 3);

        // No file name or value reaches an IMPORT_* audit event; RECORD_CREATED carries the import job id.
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action LIKE 'IMPORT_%' AND (event_metadata_json::text LIKE '%statement.pdf%' OR event_description LIKE '%statement.pdf%' OR event_metadata_json::text LIKE '%Avery%');"));
        Assert.True(h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND event_action = 'RECORD_CREATED' AND event_metadata_json->>'importJobId' = '{job:D}';") >= 2);
        Assert.Equal(0, h.ImportIncidents());
    }

    /// <summary>
    /// §3.1 (JSON archive row): "Partial-projection records are imported with the values they carry and marked <c>PartialSource</c>". A
    /// partial projection is the C12 term for a record the exporter could read only in part (the Authority's <c>VerifyRecordProjection</c>
    /// was not complete: a field-scoped share; C12 WP-0 §3.8.1, <c>ExportRecordEntryV1.Projection</c>), not a field selection by a full
    /// reader. Both are exercised: a full reader's field-selected archive (a Complete projection carrying a subset of values) imports only
    /// the values it carries; a field-scoped share recipient's archive (a Partial projection) does too and every root is reported
    /// <c>PartialSource</c>.
    /// </summary>
    [Fact]
    public async Task APartialProjectionArchiveImportsOnlyTheValuesItCarriesAndIsReportedAsPartialSource()
    {
        var (h, session, record, _, _) = await ExportedAsync("c13-archive-partial", related: false);
        using var _ = h;
        var s = h.Scenario;
        HashSet<Guid> Written(Guid imported) => h.BusinessScalar($"SELECT coalesce(string_agg(DISTINCT field_definition_id::text, ','), '') FROM (SELECT field_definition_id FROM field_string_values WHERE form_record_id = '{imported:D}' UNION ALL SELECT field_definition_id FROM field_encrypted_values WHERE form_record_id = '{imported:D}' UNION ALL SELECT field_definition_id FROM field_date_values WHERE form_record_id = '{imported:D}' UNION ALL SELECT field_definition_id FROM field_option_values WHERE form_record_id = '{imported:D}' UNION ALL SELECT field_definition_id FROM field_boolean_values WHERE form_record_id = '{imported:D}') x;")
            .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToHashSet();
        string Issues(Guid job) => h.BusinessScalar($"SELECT coalesce(string_agg(row_issue_codes_json::text, ' '), '') FROM import_job_rows WHERE import_job_id = '{job:D}';");

        // A full reader's field-selected archive: a Complete projection of two fields. Only the carried values are written.
        var fields = new[] { s.AccusedFields["given_name"], s.AccusedFields["family_name"] };
        var export = await h.Exports.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId, fields: fields));
        var archive = await h.Exports.DownloadReadyAsync(s.Clerk, session, export);
        var selected = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, archive, ArchiveMapping());
        Assert.Contains((await h.RunAsync(s.Clerk, session, selected)).Root.GetProperty("importJobState").GetString(), new[] { "Completed", "PartiallyCompleted" });
        var selectedRoot = ImportedRoot(h, selected);
        Assert.Subset(fields.ToHashSet(), Written(selectedRoot));
        Assert.NotEqual(ValueSignature(h, record), ValueSignature(h, selectedRoot));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM file_attachment_versions WHERE form_record_id = '{selectedRoot:D}';"));

        // A field-scoped share recipient (the two required name fields only) exports a Partial projection and re-imports it (I-11: the export's requester).
        var shared = await s.Fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/shares", s.Token(s.Clerk), new { useDevelopmentStepUp = true, recipientUserId = s.Reader.AuthorityUserId, recipientTeamId = (Guid?)null, recipientRole = "Reader", fieldKeys = new[] { "given_name", "family_name" } });
        Assert.True(shared.IsSuccess, shared.Body);
        await s.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
        await h.GrantFormUserAsync(s.AccusedFormId, s.Reader);
        await h.Exports.GrantExporterAsync(s.AccusedFormId, s.Reader);
        await h.GrantImporterAsync(s.AccusedFormId, s.Reader);
        var readerSession = await h.SessionAsync(s.Reader);
        var partialExport = await h.Exports.ReadyExportAsync(s.Reader, readerSession, C12ExportHarness.Scope(Guid.Empty, records: [record]));
        var partialArchive = await h.Exports.DownloadReadyAsync(s.Reader, readerSession, partialExport);
        var job = await h.ApprovedAsync(s.Reader, readerSession, s.AccusedFormId, partialArchive, ArchiveMapping());
        Assert.Contains("PartialSource", Issues(job), StringComparison.Ordinal);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}' AND parent_item_path IS NULL AND row_issue_codes_json::text NOT LIKE '%PartialSource%';"));
        var ran = await h.RunAsync(s.Reader, readerSession, job);
        Assert.Contains(ran.Root.GetProperty("importJobState").GetString(), new[] { "Completed", "PartiallyCompleted" });
        var imported = ImportedRoot(h, job);

        // Only the shared fields are written; nothing is invented for the fields (or the status) the partial projection did not carry.
        Assert.Equal(fields.ToHashSet(), Written(imported));
        Assert.Equal("Draft", h.BusinessScalar($"SELECT record_status FROM form_records WHERE form_record_id = '{imported:D}';"));
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM file_attachment_versions WHERE form_record_id = '{imported:D}';"));
        Assert.Equal(0, h.ImportIncidents());
    }

    [Fact]
    public async Task AnUnchangedRebuildIsAcceptedAndEveryStructuralOrSignatureTamperIsRefusedBeforeAnyRow()
    {
        var (h, session, _, _, archive) = await ExportedAsync("c13-archive-tamper");
        using var __ = h;
        var s = h.Scenario;
        var otherExport = await h.Exports.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId));
        var otherArchive = await h.Exports.DownloadReadyAsync(s.Clerk, session, otherExport);

        async Task<HttpResult> DryRunAsync(byte[] source)
        {
            var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, source, ArchiveMapping());
            if (dryRun.IsSuccess)
            {
                Assert.True((await h.CancelAsync(s.Clerk, session, job)).IsSuccess); // keep within the open-job limit
            }
            else
            {
                Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}';")); // refused before any row
                if (!C13ImportHarness.TerminalStates.Contains(h.State(job)))
                {
                    Assert.True((await h.CancelAsync(s.Clerk, session, job)).IsSuccess);
                }
            }

            return dryRun;
        }

        // Control: the harness rebuild of the unchanged archive is accepted (so every refusal below is for its own reason).
        var control = await DryRunAsync(C13StoredZip.Read(archive).Write());
        Assert.True(control.IsSuccess, "the unchanged rebuild was refused: " + control.Body);

        var cases = new List<(string Label, byte[] Bytes, string[] Codes)>();
        C13StoredZip Copy() => C13StoredZip.Read(archive);

        var substituted = Copy();
        substituted["manifest.signature.json"].Data = C13StoredZip.Read(otherArchive)["manifest.signature.json"].Data;
        cases.Add(("another export's signed statement", substituted.Write(), ["IMPORT_ARCHIVE_SIGNATURE_INVALID"]));

        var forgedManifest = Copy();
        forgedManifest["manifest.json"].Data = [.. forgedManifest["manifest.json"].Data, (byte)' '];
        cases.Add(("a forged manifest (one byte appended)", forgedManifest.Write(), ["IMPORT_ARCHIVE_SIGNATURE_INVALID"]));

        var badSignature = Copy();
        var signature = Encoding.UTF8.GetString(badSignature["manifest.signature.json"].Data);
        var at = signature.IndexOf("\"signature", StringComparison.Ordinal);
        Assert.True(at >= 0, "the signature document has no signature member");
        var bytes = badSignature["manifest.signature.json"].Data;
        var flip = Array.FindIndex(bytes, signature.IndexOf(':', at) + 3, b => b is >= (byte)'A' and <= (byte)'Y');
        Assert.True(flip >= 0, "no base64 letter to alter in the signature document");
        bytes[flip]++;
        cases.Add(("an altered ES256 signature", badSignature.Write(), ["IMPORT_ARCHIVE_SIGNATURE_INVALID", "IMPORT_ARCHIVE_INVALID"]));

        var missing = Copy();
        missing.Entries.Remove(missing.First("records/"));
        cases.Add(("a missing record entry", missing.Write(), ["IMPORT_ARCHIVE_INVALID"]));

        var extra = Copy();
        extra.Entries.Insert(extra.Entries.Count - 1, extra.First("records/").Copy("records/" + Guid.NewGuid().ToString("D") + ".json"));
        cases.Add(("an extra unlisted entry", extra.Write(), ["IMPORT_ARCHIVE_INVALID"]));

        var duplicate = Copy();
        duplicate.Entries.Insert(1, duplicate.First("records/").Copy(duplicate.First("records/").Name.ToUpperInvariant()));
        cases.Add(("a duplicate name ignoring case", duplicate.Write(), ["IMPORT_ARCHIVE_INVALID"]));

        var reordered = Copy();
        var firstEntry = reordered.Entries[0];
        reordered.Entries.RemoveAt(0);
        reordered.Entries.Insert(reordered.Entries.Count - 1, firstEntry);
        cases.Add(("reordered entries", reordered.Write(), ["IMPORT_ARCHIVE_INVALID", "IMPORT_ARCHIVE_SIGNATURE_INVALID"]));

        foreach (var unsafeName in new[] { "../records/escape.json", "records\\escape.json", "/records/escape.json", "C:/records/escape.json", "records/es\u0001cape.json" })
        {
            var renamed = Copy();
            renamed.First("records/").Name = unsafeName;
            cases.Add(("an unsafe entry name " + unsafeName.Replace("\u0001", "\\u0001", StringComparison.Ordinal), renamed.Write(), ["IMPORT_ARCHIVE_INVALID"]));
        }

        var traversalDocument = Copy();
        var documentName = traversalDocument.First("documents/").Name;
        traversalDocument.First("documents/").Name = documentName.Insert(documentName.LastIndexOf('/') + 1, "../../");
        cases.Add(("a traversal document name", traversalDocument.Write(), ["IMPORT_ARCHIVE_INVALID"]));

        var deflated = Copy();
        deflated.First("records/").Method = 8; // claimed deflate (a bomb vector): only stored entries are accepted
        cases.Add(("a deflated entry", deflated.Write(), ["IMPORT_ARCHIVE_INVALID"]));

        var nested = Copy();
        nested.First("records/").Data = C13StoredZip.OneEntry("inner.json", "{}"u8.ToArray());
        cases.Add(("a nested archive", nested.Write(), ["IMPORT_ARCHIVE_INVALID", "IMPORT_ARCHIVE_SIGNATURE_INVALID", "IMPORT_SOURCE_MALFORMED"]));

        var tamperedDocument = Copy();
        var document = tamperedDocument.First("documents/");
        document.Data = (byte[])document.Data.Clone();
        document.Data[^2] ^= 0x01; // same length, CRC recomputed: only the signed manifest's SHA-256 can catch it
        cases.Add(("tampered document bytes", tamperedDocument.Write(), ["*"])); // any IMPORT_ refusal of the whole source, before any row

        foreach (var (label, source, codes) in cases)
        {
            var refused = await DryRunAsync(source);
            C13ImportHarness.Note($"archive tamper '{label}': {(int)refused.Status} {refused.ErrorCode}");
            Assert.False(refused.IsSuccess, $"'{label}' was accepted");
            Assert.True(codes.Contains(refused.ErrorCode) || (codes.Contains("*") && (refused.ErrorCode ?? string.Empty).StartsWith("IMPORT_", StringComparison.Ordinal)),
                $"'{label}': expected {string.Join("/", codes)}, got {refused.ErrorCode}");
        }

        Assert.Equal(1, h.AccusedRecordCount()); // only the exported original; nothing imported
        Assert.Equal(0, h.AuthorityCount($"SELECT count(*) FROM import_authorizations WHERE organization_id = '{s.OrganizationId:D}';"));
    }

    [Fact]
    public async Task AnotherOrganizationsOrAnotherUsersArchiveIsRefused()
    {
        var (h, session, _, _, archive) = await ExportedAsync("c13-archive-foreign", related: false);
        using var _ = h;
        var s = h.Scenario;
        var other = new StageBScenario(fixture, "c13-archive-foreign-other");
        await other.BootstrapAsync();
        await other.BuildAccusedWorkspaceAsync();
        using var otherHarness = new C13ImportHarness(other);
        await otherHarness.GrantImporterAsync(other.AccusedFormId, other.Clerk);
        var otherSession = await otherHarness.SessionAsync(other.Clerk);
        var (_, dryRun) = await otherHarness.PreparedAsync(other.Clerk, otherSession, other.AccusedFormId, archive, ArchiveMapping());
        Assert.Equal("IMPORT_ARCHIVE_ORGANIZATION_MISMATCH", dryRun.ErrorCode);
        Assert.Equal(0, otherHarness.AccusedRecordCount());

        // Interpretation I-11: in the same organization, only the user who requested the export can import it.
        await h.GrantFormUserAsync(s.AccusedFormId, s.Reader);
        await h.GrantImporterAsync(s.AccusedFormId, s.Reader);
        var readerSession = await h.SessionAsync(s.Reader);
        var (_, laundered) = await h.PreparedAsync(s.Reader, readerSession, s.AccusedFormId, archive, ArchiveMapping());
        Assert.Equal("IMPORT_ARCHIVE_REQUESTER_MISMATCH", laundered.ErrorCode);
        Assert.Equal(1, h.AccusedRecordCount());
    }

    [Fact]
    public async Task StagingIsCiphertextUnderPurposeSeparatedKeysAndMissingStagedObjectsAreIntegrityFailures()
    {
        var (h, session, _, _, _) = await ExportedAsync("c13-archive-ciphertext", related: false);
        using var _ = h;
        var s = h.Scenario;
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("Grace", "Hopper", "open")), C13ImportHarness.AccusedCsvMapping(duplicates: true));
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        var probe = new AzuriteProbe(fixture.Stack);
        var parts = h.Parts(job);
        Assert.Contains(parts, p => p.Kind == "SourcePart");
        Assert.Contains(parts, p => p.Kind == "Report");
        foreach (var (key, reference, _) in parts)
        {
            Assert.StartsWith("imports/", key, StringComparison.Ordinal);
            Assert.Equal("import-staging", reference.Split(':')[2]);
            var (status, body) = probe.GetBlob(C13ImportHarness.StagingContainer, key);
            Assert.Equal(200, status);
            Assert.True(body.AsSpan().IndexOf("Hopper"u8) < 0 && body.AsSpan().IndexOf("given_name"u8) < 0, "plaintext at rest in " + key);
        }

        Assert.Equal("import-staging", h.BusinessScalar($"SELECT job_seed_key_reference FROM import_jobs WHERE import_job_id = '{job:D}';").Split(':')[2]);
        // Owner decision 2026-11-29 item 4: a dry run creates no duplicate-ledger MAC key (version 1 is created at approval; its purpose is
        // asserted in C13ImportDryRunTests), and this job's approval below stops at the missing part before any key is created.
        Assert.Equal(0, h.MacKeyRows());
        var documentReferences = h.BusinessScalar($"SELECT coalesce(string_agg(encryption_key_reference, ','), '') FROM file_attachment_versions WHERE tenant_id = '{s.OrganizationId:D}';").Split(',', StringSplitOptions.RemoveEmptyEntries);
        Assert.NotEmpty(documentReferences);
        Assert.All(documentReferences, r => Assert.DoesNotContain("import-staging", r.Split(':')));

        // DOC-MO1 (§3.8 "Missing staged import parts"): a source part that storage confirms missing quarantines the job with an incident.
        var source = parts.First(p => p.Kind == "SourcePart");
        Assert.Equal(202, probe.DeleteBlob(C13ImportHarness.StagingContainer, source.Key));
        var approval = await h.ApproveAsync(s.Clerk, session, job);
        Assert.Equal(423, (int)approval.Status);
        Assert.Equal("Quarantined", h.State(job));
        Assert.Equal("IMPORT_PART_MISSING", h.LastError(job));
        Assert.True(h.ImportIncidents() >= 1);
        Assert.Equal(0, h.MacKeyRows()); // the approval's re-plan failed before the ledger MACs (and the first key version) were computed
        Assert.Equal(0, h.RowsWithLedgerMac(job));

        // A report whose blob is missing releases nothing (423), never a partial file.
        var report = parts.First(p => p.Kind == "Report");
        Assert.Equal(202, probe.DeleteBlob(C13ImportHarness.StagingContainer, report.Key));
        var (reportStatus, _, _, reportBytes) = await h.ReportAsync(s.Clerk, session, job, "DryRun");
        Assert.Equal(423, reportStatus);
        Assert.DoesNotContain("r1", Encoding.UTF8.GetString(reportBytes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DocumentLimitsOfTheTargetVersionAreRowErrorsAtTheDryRun()
    {
        var (h, session, _, _, archive) = await ExportedAsync("c13-archive-limits", related: false);
        using var _ = h;
        var s = h.Scenario;

        // The target version now accepts documents of at most 1 KiB: the exported versions (2 and 3 KiB) are over the field limit.
        await h.RepublishAccusedAsync("documents of at most 1 KiB", maxFiles: 5, maxFileSizeBytes: 1024);
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, archive, ArchiveMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.Equal(1, dryRun.Root.GetProperty("errorItemCount").GetInt32());
        Assert.Equal(0, dryRun.Root.GetProperty("validItemCount").GetInt32());
        Assert.Contains("FILE_TOO_LARGE", h.BusinessScalar($"SELECT coalesce(string_agg(row_issue_codes_json::text, ' '), '') FROM import_job_rows WHERE import_job_id = '{job:D}';"), StringComparison.Ordinal);
        Assert.Equal("IMPORT_NOTHING_TO_IMPORT", (await h.ApproveAsync(s.Clerk, session, job)).ErrorCode);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM upload_sessions WHERE tenant_id = '{s.OrganizationId:D}' AND form_record_id IN (SELECT created_form_record_id FROM import_job_rows WHERE import_job_id = '{job:D}');"));
    }

    [Fact]
    public async Task DocumentsResumeFromAuthorityEvidenceAfterARebindAndAnExpiredUploadSessionWithoutRepeatingAVersion()
    {
        var (h, session, _, _, archive) = await ExportedAsync("c13-archive-resume", related: false);
        using var _ = h;
        var s = h.Scenario;
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, archive, ArchiveMapping());
        int Versions() => h.BusinessCount($"SELECT count(*) FROM file_attachment_versions v JOIN import_job_rows r ON r.created_form_record_id = v.form_record_id WHERE r.import_job_id = '{job:D}' AND v.version_state = 'Committed';");
        int Sessions() => h.BusinessCount($"SELECT count(*) FROM upload_sessions u JOIN import_job_rows r ON r.created_form_record_id = u.form_record_id WHERE r.import_job_id = '{job:D}';");

        // Stop driving once the first version is committed (the tab closed); sign in again: the job needs a rebind with step-up.
        await h.RunUntilAsync(s.Clerk, session, job, () => Versions() >= 1);
        Assert.Equal(1, Versions());
        var fresh = await h.SessionAsync(s.Clerk);
        Assert.Equal("IMPORT_RESUME_REQUIRED", (await h.AdvanceAsync(s.Clerk, fresh, job)).ErrorCode);
        Assert.True((await h.RebindAsync(s.Clerk, fresh, job)).IsSuccess);

        // The second version's upload session is begun, then the clock moves past its expiry before it is committed (time skew by the DBA).
        var sessionsBefore = Sessions();
        await h.RunUntilAsync(s.Clerk, fresh, job, () => Sessions() > sessionsBefore || Versions() >= 2);
        var expired = h.BusinessScalar($"SELECT coalesce(max(u.upload_session_id::text), '') FROM upload_sessions u JOIN import_job_rows r ON r.created_form_record_id = u.form_record_id WHERE r.import_job_id = '{job:D}' AND u.produced_file_attachment_version_id IS NULL;");
        if (expired.Length > 0)
        {
            h.HostileSql($"UPDATE upload_sessions SET session_expires_on = now() - interval '1 minute' WHERE upload_session_id = '{expired}';", "upload_sessions");
        }

        C13ImportHarness.Note("expired upload session before the second version's commit: " + (expired.Length > 0 ? expired : "(the version committed within one step; nothing to expire)"));
        var ran = await h.RunAsync(s.Clerk, fresh, job);
        Assert.Equal("Completed", ran.Root.GetProperty("importJobState").GetString());
        Assert.Equal(2, ran.Root.GetProperty("committedDocumentVersionCount").GetInt32());

        // Each version exactly once (resume continued at the evidence head + 1); one Authority commit for the record and one per version.
        var imported = ImportedRoot(h, job);
        Assert.Equal("1,2", h.BusinessScalar($"SELECT string_agg(version_number::text, ',' ORDER BY version_number) FROM file_attachment_versions WHERE form_record_id = '{imported:D}' AND version_state = 'Committed';"));
        Assert.Equal(2, h.BusinessCount($"SELECT count(*) FROM upload_sessions WHERE form_record_id = '{imported:D}' AND produced_file_attachment_version_id IS NOT NULL;"));
        Assert.Equal(3, h.AuthorityCount($"SELECT count(*) FROM content_change_operations WHERE form_record_id = '{imported:D}' AND operation_committed_on IS NOT NULL;"));
        C13ImportHarness.Note($"upload sessions for the imported record: {h.BusinessCount($"SELECT count(*) FROM upload_sessions WHERE form_record_id = '{imported:D}';")}");
        Assert.Equal(0, h.ImportIncidents());
    }

    [Fact]
    public async Task ALargeDocumentIsTransferredInBoundedChunksWithTheApiMemoryObserved()
    {
        var s = new StageBScenario(fixture, "c13-archive-large");
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        using var h = new C13ImportHarness(s);
        var record = await s.CreateAccusedAsync(s.Clerk);
        var large = StageBScenario.SyntheticBytes(18 * 1024 * 1024, 13); // within the Accused field's 20 MiB limit; five 4 MiB chunks
        await h.Exports.UploadAsync(record, "large.bin", large);
        await h.Exports.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var export = await h.Exports.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId, documents: true));
        var archive = await h.Exports.DownloadReadyAsync(s.Clerk, session, export);

        var container = fixture.Stack.Compose("ps -q api").Trim();
        double Memory()
        {
            var usage = ComposeStack.Run("docker", $"stats --no-stream --format \"{{{{.MemUsage}}}}\" {container}", 60).Trim().Split('/')[0].Trim();
            var unit = usage.TrimStart("0123456789.".ToCharArray());
            var value = double.Parse(usage[..^unit.Length], CultureInfo.InvariantCulture);
            return unit switch { "GiB" => value * 1024, "MiB" => value, "KiB" => value / 1024, _ => value / (1024 * 1024) };
        }

        var baseline = Memory();
        var peak = baseline;
        using var stop = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                peak = Math.Max(peak, Memory());
                await Task.Delay(1000, CancellationToken.None);
            }
        }, TestContext.Current.CancellationToken);
        var clock = Stopwatch.StartNew();
        var job = await h.ImportedAsync(s.Clerk, session, s.AccusedFormId, archive, ArchiveMapping());
        await stop.CancelAsync();
        await sampler;
        var imported = ImportedRoot(h, job);
        Assert.Equal(StageBScenario.Sha256Hex(large), h.BusinessScalar($"SELECT encode(plaintext_sha256, 'hex') FROM file_attachment_versions WHERE form_record_id = '{imported:D}' AND version_state = 'Committed';"));

        // Chunked behaviour: the held bytes were staged through the pipeline's own 4 MiB chunks (never one whole-document body).
        Assert.Equal($"{4 * 1024 * 1024}|5", h.BusinessScalar($"SELECT chunk_size_bytes || '|' || expected_chunk_count FROM upload_sessions WHERE form_record_id = '{imported:D}' AND produced_file_attachment_version_id IS NOT NULL;"));
        C13ImportHarness.Note($"large document: {large.Length / (1024 * 1024)} MiB imported in {clock.Elapsed.TotalSeconds:F1} s; API memory baseline {baseline:F0} MiB, peak {peak:F0} MiB (+{peak - baseline:F0} MiB)");
    }
}
