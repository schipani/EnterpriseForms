using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C13 final closure (C-221; WP-0 §18): the Development/Test automated elements of AC-C13-07, -08, -09, -14, -15 and -20 that the
/// focused Stage B of C-220 left unexercised, on the real stack.
/// <list type="bullet">
/// <item>AC-C13-15: an archive signed by a key the deployment does not pin (an unknown key name, or a fresh key under the pinned name) is
/// refused before any row; a control re-signed with the stack's synthetic seal key is accepted (so the forging harness is sound).</item>
/// <item>AC-C13-07: behind a <b>valid</b> signature (the synthetic seal key, as a faulty or compromised signer would produce), a cycle, a
/// double parent and a self-child in the manifest's child links are refused before any row.</item>
/// <item>AC-C13-08/-09: behind a valid signature, an EICAR document version is never visible: the real scanner rejects it in the document
/// pipeline (<c>UploadRejected</c>, <c>IMPORT_DOCUMENT_REJECTED</c>) and its later version is never processed (the chain stops).</item>
/// <item>AC-C13-14: after a revocation of the import permission, the end of the session or the importer's removal from the owning team in
/// the middle of a record's document chain, the later document version is not processed (business and Authority state unchanged).</item>
/// <item>AC-C13-20: no import value or file name reaches the API, Worker or Authority logs.</item>
/// </list>
/// Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C13ImportClosureArchiveTests(StageBFixture fixture)
{
    private static readonly byte[] CleanOne = Encoding.UTF8.GetBytes("c13 closure clean note, version one " + new string('1', 1500));
    private static readonly byte[] CleanTwo = Encoding.UTF8.GetBytes("c13 closure clean note, version two " + new string('2', 2500));

    private static object ArchiveMapping(string owner = "User", Guid? team = null) => C13ImportHarness.KeyMapping(excludeNotInVersion: true, owner: owner, team: team);

    /// <summary>
    /// A workspace with <paramref name="roots"/> Accused records (the first with one Address child when <paramref name="child"/>), the first
    /// holding one text document in two versions, exported by the Clerk as a signed JsonArchive.
    /// </summary>
    private async Task<(C13ImportHarness H, string Session, List<Guid> Roots, Guid? Child, byte[] Archive)> ExportedAsync(string name, int roots = 1, bool child = false,
        string fileName = "note.txt", byte[]? one = null, byte[]? two = null, Dictionary<string, string>? values = null)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C13ImportHarness(s);
        var ids = new List<Guid>();
        for (var i = 0; i < roots; i++)
        {
            ids.Add(await s.CreateAccusedAsync(s.Clerk, i == 0 ? values : null));
        }

        Guid? address = child ? await s.CreateAddressAsync(s.Clerk, ids[0], "7 Closure Road") : null;
        var first = await h.Exports.UploadAsync(ids[0], fileName, one ?? CleanOne, "text/plain");
        _ = await s.UploadAsync(s.Clerk, ids[0], fileName, "text/plain", two ?? CleanTwo, replacesFileAttachmentId: first, timeout: TimeSpan.FromMinutes(4));
        await h.Exports.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        await h.Exports.GrantExporterAsync(s.AddressFormId, s.Clerk);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        await h.GrantImporterAsync(s.AddressFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var export = await h.Exports.ReadyExportAsync(s.Clerk, session, C12ExportHarness.Scope(s.AccusedFormId, documents: true, related: child));
        return (h, session, ids, address, await h.Exports.DownloadReadyAsync(s.Clerk, session, export));
    }

    /// <summary>Dry-runs <paramref name="source"/>; a refused source must have no row; an accepted one is cancelled (open-job limit).</summary>
    private static async Task<HttpResult> DryRunAsync(C13ImportHarness h, string session, byte[] source)
    {
        var s = h.Scenario;
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, source, ArchiveMapping());
        if (!dryRun.IsSuccess)
        {
            Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM import_job_rows WHERE import_job_id = '{job:D}';")); // refused before any row
        }

        if (!C13ImportHarness.TerminalStates.Contains(h.State(job)))
        {
            Assert.True((await h.CancelAsync(s.Clerk, session, job)).IsSuccess);
        }

        return dryRun;
    }

    private static int CommittedVersions(C13ImportHarness h, Guid job) =>
        h.BusinessCount($"SELECT count(*) FROM file_attachment_versions v JOIN import_job_rows r ON r.created_form_record_id = v.form_record_id WHERE r.import_job_id = '{job:D}' AND v.version_state = 'Committed';");

    private static string UploadSessions(C13ImportHarness h, Guid job) =>
        h.BusinessScalar($"SELECT coalesce(string_agg(u.upload_session_id::text || ':' || u.session_state || ':' || u.received_bytes, ',' ORDER BY u.upload_session_id), '') FROM upload_sessions u JOIN import_job_rows r ON r.created_form_record_id = u.form_record_id WHERE r.import_job_id = '{job:D}';");

    private static int AuthorityCommits(C13ImportHarness h, Guid job) =>
        h.AuthorityCount($"SELECT count(*) FROM content_change_operations WHERE form_record_id IN (SELECT i.derived_form_record_id FROM import_authorization_items i JOIN import_authorizations a ON a.import_authorization_id = i.import_authorization_id WHERE a.import_job_id = '{job:D}') AND operation_committed_on IS NOT NULL;");

    // ------------------------------------------------------------------ AC-C13-15: unknown signing key

    [Fact]
    public async Task AnUnknownOrUnpinnedSigningKeyIsRefusedBeforeAnyRowWhileASyntheticKeyControlIsAccepted()
    {
        var (h, session, _, _, archive) = await ExportedAsync("c13-closure-unknown-key");
        using var _ = h;
        var s = h.Scenario;
        using var synthetic = C13ArchiveForge.SyntheticSealKey();
        using var fresh = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        // Control: the unchanged archive signed again with the stack's synthetic key is accepted, so the refusals below are the key's.
        var control = await DryRunAsync(h, session, C13ArchiveForge.Resign(archive, synthetic));
        Assert.True(control.IsSuccess, "the re-signed control was refused: " + control.Body);

        foreach (var (label, source) in new[]
        {
            ("an unknown key name", C13ArchiveForge.Resign(archive, fresh, keyName: "export-manifest-seal-unknown")),
            ("a fresh key under the pinned key name", C13ArchiveForge.Resign(archive, fresh)),
        })
        {
            var refused = await DryRunAsync(h, session, source);
            C13ImportHarness.Note($"unknown key ({label}): {(int)refused.Status} {refused.ErrorCode}");
            Assert.False(refused.IsSuccess, label + " was accepted");
            Assert.Equal("IMPORT_ARCHIVE_SIGNATURE_INVALID", refused.ErrorCode);
        }

        Assert.Equal(1, h.AccusedRecordCount()); // only the exported original
        Assert.Equal(0, h.AuthorityCount($"SELECT count(*) FROM import_authorizations WHERE organization_id = '{s.OrganizationId:D}';"));
        Assert.Equal(0, h.ImportIncidents());
    }

    // ------------------------------------------------------------------ AC-C13-07: cycles and double parents behind a valid signature

    [Fact]
    public async Task ASignedArchiveWithACycleADoubleParentOrASelfChildIsRefusedBeforeAnyRow()
    {
        var (h, session, roots, child, archive) = await ExportedAsync("c13-closure-tree", roots: 2, child: true);
        using var _ = h;
        var s = h.Scenario;
        using var synthetic = C13ArchiveForge.SyntheticSealKey();
        var (a, b, c) = (roots[0], roots[1], child!.Value);

        // Adds a child link both in the manifest's record list and in the record entry (the archive stays internally consistent; only the tree
        // is wrong), then signs it with the trusted synthetic key.
        byte[] Linked(params (Guid Parent, Guid Child)[] links) => C13ArchiveForge.Resign(archive, synthetic, editEntries: (zip, manifest) =>
        {
            foreach (var (parent, linked) in links)
            {
                var record = C13ArchiveForge.Records(manifest).Single(r => r.Id == parent);
                record.Children.Add(JsonValue.Create(linked.ToString("D")));
                C13ArchiveForge.EditRecordEntry(zip, manifest, parent, entry => entry["childFormRecordIds"]!.AsArray().Add(JsonValue.Create(linked.ToString("D"))));
            }
        });

        var control = await DryRunAsync(h, session, C13ArchiveForge.Resign(archive, synthetic));
        Assert.True(control.IsSuccess, "the re-signed control was refused: " + control.Body);
        foreach (var (label, source) in new[]
        {
            ("a cycle (the child lists its parent)", Linked((c, a))),
            ("a double parent (a second root lists the child)", Linked((b, c))),
            ("a self-child", Linked((a, a))),
        })
        {
            var refused = await DryRunAsync(h, session, source);
            C13ImportHarness.Note($"signed tree '{label}': {(int)refused.Status} {refused.ErrorCode}");
            Assert.False(refused.IsSuccess, label + " was accepted");
            Assert.Equal("IMPORT_ARCHIVE_INVALID", refused.ErrorCode);
        }

        Assert.Equal(2, h.AccusedRecordCount());
        Assert.Equal(0, h.AuthorityCount($"SELECT count(*) FROM import_authorizations WHERE organization_id = '{s.OrganizationId:D}';"));
    }

    // ------------------------------------------------------------------ AC-C13-08/-09: an infected version stops its chain

    [Fact]
    public async Task AnInfectedDocumentVersionInASignedArchiveIsRejectedByTheScannerNeverVisibleAndStopsItsChain()
    {
        var (h, session, _, _, archive) = await ExportedAsync("c13-closure-eicar");
        using var _ = h;
        var s = h.Scenario;
        using var synthetic = C13ArchiveForge.SyntheticSealKey();
        var infected = C13ArchiveForge.Resign(archive, synthetic, editEntries: (zip, manifest) => C13ArchiveForge.ReplaceDocumentVersion(zip, manifest, 1, StageBScenario.Eicar()));

        // Documents are scanned by the document pipeline, not at the dry run (§3.3): the archive is valid and the version is approved.
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, infected, ArchiveMapping());
        var ran = await h.RunAsync(s.Clerk, session, job);
        Assert.Equal("PartiallyCompleted", ran.Root.GetProperty("importJobState").GetString());
        var imported = Guid.Parse(h.BusinessScalar($"SELECT created_form_record_id FROM import_job_rows WHERE import_job_id = '{job:D}' AND row_outcome_code = 'Committed';"));
        Assert.Equal("Draft", h.BusinessScalar($"SELECT record_status FROM form_records WHERE form_record_id = '{imported:D}';"));

        // Never visible: no attachment version of the record in any state, no attachment leaf in its accepted head, one upload session (the
        // infected version's, Rejected by the real scanner) and none for the later version: the chain stopped.
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM file_attachment_versions WHERE form_record_id = '{imported:D}';"));
        Assert.Equal(0, h.AuthorityCount($"SELECT count(*) FROM record_content_heads c JOIN record_manifest_leaves l ON l.record_manifest_commit_id = c.current_record_manifest_commit_id WHERE c.form_record_id = '{imported:D}' AND l.attachment_version_number IS NOT NULL;"));
        Assert.Equal("Rejected", h.BusinessScalar($"SELECT string_agg(session_state, ',') FROM upload_sessions WHERE form_record_id = '{imported:D}';"));
        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM user_notifications WHERE tenant_id = '{s.OrganizationId:D}' AND notification_kind_name = 'UploadRejected' AND recipient_user_id = '{s.Clerk.AuthorityUserId:D}';"));
        Assert.True(h.JobAuditEvents(job, "IMPORT_DOCUMENT_REJECTED") >= 1);
        var issues = h.BusinessScalar($"SELECT row_issue_codes_json::text FROM import_job_rows WHERE import_job_id = '{job:D}' AND created_form_record_id = '{imported:D}';");
        Assert.Contains("DocumentRejected", issues, StringComparison.Ordinal);
        Assert.Contains("DocumentChainStopped", issues, StringComparison.Ordinal);
        var projection = await s.WaitProjectionAsync(s.Clerk, imported);
        Assert.Empty(projection.Root.GetProperty("documents").EnumerateArray());
        Assert.Equal(0, h.ImportIncidents()); // a malware verdict is a rejection, not an integrity incident
    }

    // ------------------------------------------------------------------ AC-C13-14: later document versions are not processed

    [Theory]
    [InlineData("revocation")]
    [InlineData("session-end")]
    [InlineData("team-removal")]
    public async Task LaterDocumentVersionsAreNotProcessedAfterAG10EventInTheMiddleOfTheChain(string g10)
    {
        var (h, session, _, _, archive) = await ExportedAsync("c13-closure-chain-" + g10);
        using var _ = h;
        var s = h.Scenario;
        Guid? team = g10 == "team-removal" ? await h.Exports.CreateTeamAsync(s.Clerk) : null;
        var job = await h.ApprovedAsync(s.Clerk, session, s.AccusedFormId, archive, team is null ? ArchiveMapping() : ArchiveMapping("Team", team));

        // The record and its first version are committed; the second version is still to come.
        await h.RunUntilAsync(s.Clerk, session, job, () => CommittedVersions(h, job) >= 1);
        Assert.Equal(1, CommittedVersions(h, job));
        Assert.DoesNotContain(h.State(job), C13ImportHarness.TerminalStates);
        var sessions = UploadSessions(h, job);
        var commits = AuthorityCommits(h, job);

        switch (g10)
        {
            case "revocation":
                await h.RevokeImporterAsync(s.AccusedFormId, s.Clerk);
                break;
            case "session-end":
                await h.Exports.RevokeSessionAsync(s.Clerk, session);
                break;
            default:
                await h.Exports.RemoveTeamMemberAsync(team!.Value, s.Clerk);
                break;
        }

        // Every further step is refused; a step that only the pacing budget held back did nothing.
        HttpResult refused = null!;
        for (var i = 0; i < 20; i++)
        {
            refused = await h.AdvanceAsync(s.Clerk, session, job);
            if (!refused.IsSuccess)
            {
                break;
            }

            Assert.True(C13ImportHarness.RetryAfter(refused) > 0, "a step succeeded after the G10 event: " + refused.Body);
            await Task.Delay(TimeSpan.FromMilliseconds(C13ImportHarness.RetryAfter(refused)), TestContext.Current.CancellationToken);
        }

        Assert.False(refused.IsSuccess);
        C13ImportHarness.Note($"G10 {g10}: {(int)refused.Status} {refused.ErrorCode}; state {h.State(job)}, last error {h.LastError(job)}");
        if (g10 == "session-end")
        {
            // A new sign-in cannot continue without a rebind (step-up), and the ended session stays refused.
            var fresh = await h.SessionAsync(s.Clerk);
            Assert.Equal("IMPORT_RESUME_REQUIRED", (await h.AdvanceAsync(s.Clerk, fresh, job)).ErrorCode);
        }
        else
        {
            Assert.Equal("Failed", h.State(job));
            Assert.Equal(g10 == "revocation" ? "IMPORT_PERMISSION_REQUIRED" : "IMPORT_OWNER_NOT_AVAILABLE", h.LastError(job));
        }

        // The later version was not processed: no further committed version, no new or advanced upload session, no further Authority commit.
        Assert.Equal(1, CommittedVersions(h, job));
        Assert.Equal(sessions, UploadSessions(h, job));
        Assert.Equal(commits, AuthorityCommits(h, job));
        Assert.Equal(0, h.ImportIncidents());
    }

    // ------------------------------------------------------------------ AC-C13-09 (PB13-14): repeating-group entries

    [Fact]
    public async Task RepeatingGroupEntriesAreImportedInOrderWithTheirValuesAsDraftRecords()
    {
        var s = new StageBScenario(fixture, "c13-closure-groups");
        await s.BootstrapAsync();
        var formId = await s.CreateFormAsync("Groups " + s.Name, s.Clerk);
        var group = await fixture.Api.PostAsync($"/api/v1/form-definitions/{formId:D}/groups", s.Token(s.Designer), new { groupKey = "people", groupDisplayName = "People" });
        Assert.True(group.IsSuccess, group.Body);
        var groupId = group.Root.GetProperty("groupDefinitionId").GetGuid();

        async Task<Guid> FieldAsync(string key, string name, string type, string[]? options = null, Guid? inGroup = null)
        {
            var added = await fixture.Api.PostAsync($"/api/v1/form-definitions/{formId:D}/fields", s.Token(s.Designer), new { fieldKey = key, fieldDisplayName = name, fieldDescription = string.Empty, fieldDataType = type, options = options?.Select(o => new { optionKey = o, optionDisplayText = o }).ToArray(), groupDefinitionId = inGroup });
            Assert.True(added.IsSuccess, added.Body);
            return added.Root.GetProperty("fieldDefinitionId").GetGuid();
        }

        var title = await FieldAsync("case_title", "Case title", "String");
        var name = await FieldAsync("person_name", "Name", "String", inGroup: groupId);
        var role = await FieldAsync("person_role", "Role", "Option", ["witness", "suspect"], groupId);
        static string Element(Guid id, string control, string label) => StageBScenario.Field(id, control, label, 2);
        var repeating = $$"""{"sectionKey":"people","title":"People","gridColumns":4,"repeat":{"groupDefinitionId":"{{groupId:D}}","minOccurrences":0,"maxOccurrences":5,"allowAdd":true,"allowRemove":true,"allowReorder":true},"elements":[{{Element(name, "text", "Name")}},{{Element(role, "select", "Role")}}]}""";
        await s.SaveDraftAsync(formId, StageBScenario.Layout("Groups", StageBScenario.Section("main", "Case", Element(title, "text", "Case title")), repeating));
        await s.PublishAsync(formId, "people section");

        using var h = new C13ImportHarness(s);
        await h.GrantImporterAsync(formId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var json = Encoding.UTF8.GetBytes("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"case_title\":\"Imported case\"},\"groups\":{\"people\":["
            + "{\"person_name\":\"Ada Imported\",\"person_role\":\"witness\"},{\"person_name\":\"Bo Imported\",\"person_role\":\"suspect\"},{\"person_name\":\"Cy Imported\",\"person_role\":\"witness\"}]}}]}");
        var job = await h.ImportedAsync(s.Clerk, session, formId, json, C13ImportHarness.KeyMapping());
        var record = Guid.Parse(h.BusinessScalar($"SELECT created_form_record_id FROM import_job_rows WHERE import_job_id = '{job:D}' AND row_outcome_code = 'Committed';"));
        Assert.Equal("Draft", h.BusinessScalar($"SELECT record_status FROM form_records WHERE form_record_id = '{record:D}';"));

        // Three entries, in source order, each with its own values (the verified projection, read like any record).
        var projection = (await s.WaitProjectionAsync(s.Clerk, record)).Root.GetProperty("record");
        var occurrences = projection.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("groupKey").GetString() == "people").GetProperty("occurrences").EnumerateArray()
            .Select(o => o.GetProperty("formRecordGroupId").GetGuid()).ToList();
        Assert.Equal(3, occurrences.Count);
        var names = occurrences.Select(id => projection.GetProperty("values").EnumerateArray()
            .Single(v => v.TryGetProperty("formRecordGroupId", out var g) && g.ValueKind == System.Text.Json.JsonValueKind.String && g.GetGuid() == id && v.GetProperty("fieldKey").GetString() == "person_name")
            .GetProperty("stringValue").GetString()).ToList();
        Assert.Equal(["Ada Imported", "Bo Imported", "Cy Imported"], names);
        Assert.Equal(1, h.AuthorityCommitted(job));
        Assert.Equal(0, h.ImportIncidents());
    }

    // ------------------------------------------------------------------ AC-C13-20: nothing of the import in the service logs

    [Fact]
    public async Task NoImportValueOrFileNameReachesTheServiceLogs()
    {
        var marker = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
        var given = "Qzsentinel" + marker;
        var fileName = "c13-sentinel-" + marker + ".txt";
        var content = Encoding.UTF8.GetBytes("c13 sentinel document body " + marker + " " + new string('s', 1200));
        var (h, session, _, _, archive) = await ExportedAsync("c13-closure-logs", fileName: fileName, one: content, values: StageBScenario.AccusedValues(given, "Sentinel" + marker));
        using var _ = h;
        var s = h.Scenario;
        var job = await h.ImportedAsync(s.Clerk, session, s.AccusedFormId, archive, ArchiveMapping());
        Assert.Equal("Completed", h.State(job));
        var (status, _, _, _) = await h.ReportAsync(s.Clerk, session, job, "Execution");
        Assert.Equal(200, status);

        var logs = fixture.Stack.Compose("logs --no-color api api-secondary worker authority", 180);
        Assert.True(logs.Length > 0, "no service logs were read");
        C13ImportHarness.Note($"service log bytes scanned: {logs.Length}");
        foreach (var sentinel in new[] { given, fileName, marker })
        {
            Assert.DoesNotContain(sentinel, logs, StringComparison.OrdinalIgnoreCase);
        }
    }
}
