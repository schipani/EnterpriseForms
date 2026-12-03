using System.Net;
using System.Text.Json;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14b focused Stage B (WP-0 §3.6 "Enforcement on every write path", §11 "Every write path"; AC-C14b-06, AC-C14b-08, AC-C14b-18): an
/// organization-disabled choice can be submitted through no path — record creation, related child records, updates, repeating groups,
/// contributor (shared) writes, submission, restore, import dry run and execution (including the interpretation time zone), export time zone,
/// organization settings, designer list binding and publication — while system operations (document upload, archive) copy stored values
/// verbatim without an availability check. A contributor never learns a hidden dependency parent (§3.4, M4). Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14bWritePathTests(StageBFixture fixture)
{
    private static void AssertDisabled(HttpResult result, string? cause = "DISABLED_BY_ORGANIZATION")
    {
        C14bCatalogue.AssertRefused(result, HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED");
        if (cause is not null)
        {
            Assert.Contains(cause, result.Body, StringComparison.Ordinal);
        }
    }

    private static Dictionary<string, string> Accused(string status, string given = "Avery")
    {
        var values = StageBScenario.AccusedValues(given);
        values["case_status"] = status;
        return values;
    }

    private static async Task<HttpResult> PublishRawAsync(C14bCatalogue c, Guid formId)
    {
        var detail = await c.S.GetFormAsync(formId);
        var current = detail.GetProperty("summary").GetProperty("currentVersionNumber").ValueKind == JsonValueKind.Number ? detail.GetProperty("summary").GetProperty("currentVersionNumber").GetInt32() : 0;
        return await c.Fixture.Api.PostAsync($"/api/v1/form-definitions/{formId:D}/publish", c.S.Token(c.S.Designer), new { expectedDraftRevision = await c.S.CurrentDraftRevisionAsync(formId), expectedCurrentVersionNumber = current, changeReason = "C14b publication check" });
    }

    [Fact]
    public async Task CreationRelatedChildrenRepeatingGroupsAndDependentListSelectionsRefuseADisabledChoice()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-write-create", workspace: true);
        var s = c.S;
        var dependent = await c.DependentFormAsync("Dependent", inGroup: true);
        var closed = (await c.OptionIdsAsync(s.AccusedFormId, "case_status"))["closed"];
        var work = (await c.OptionIdsAsync(s.AddressFormId, "address_kind"))["work"];
        var quebec = c.ListItemId(c.GlobalListId("administrative_divisions_ca"), "ca_qc");
        await c.SetPoliciesAsync("FIELD_OPTION", (closed, false), (work, false));
        await c.SetPoliciesAsync("LIST_OPTION", (quebec, false));
        // Record creation with a disabled field option (a forged key from a stale client) is refused; the enabled option is accepted.
        AssertDisabled(await fixture.Api.PostAsync($"/api/v1/form-definitions/{s.AccusedFormId:D}/records", s.Token(s.Clerk), new { values = Accused("closed"), ownerTeamId = (Guid?)null }));
        var accused = await s.CreateAccusedAsync(s.Clerk);

        // A related child record (independent child form) applies the same rule.
        var child = await fixture.Api.PostAsync($"/api/v1/form-records/{accused:D}/related", s.Token(s.Clerk), new { formRelationshipDefinitionId = s.RelationshipId, values = new Dictionary<string, string> { ["street_address"] = "1 Main", ["city_name"] = "Toronto", ["address_kind"] = "work" } });
        AssertDisabled(child);
        Assert.True((await fixture.Api.PostAsync($"/api/v1/form-records/{accused:D}/related", s.Token(s.Clerk), new { formRelationshipDefinitionId = s.RelationshipId, values = new Dictionary<string, string> { ["street_address"] = "1 Main", ["city_name"] = "Toronto", ["address_kind"] = "home" } })).Status == HttpStatusCode.Created);

        // A catalogue-bound dependent selection whose list item the organization disabled is refused at the top level and in a repeating group.
        AssertDisabled(await c.CreateRecordRawAsync(s.Clerk, dependent.FormId, new() { ["case_title"] = "Top", ["country"] = "ca", ["province"] = "ca_qc" }));
        AssertDisabled(await c.CreateRecordRawAsync(s.Clerk, dependent.FormId, new() { ["case_title"] = "Group", ["country"] = "ca" }, C14bCatalogue.Addresses((null, "ca_on"), (null, "ca_qc"))));
        var ok = await c.CreateRecordAsync(s.Clerk, dependent.FormId, new() { ["case_title"] = "Fine", ["country"] = "ca", ["province"] = "ca_on" }, C14bCatalogue.Addresses((null, "ca_bc")));

        // Updates: selecting the disabled value (top level or in a group occurrence) is refused; nothing that was stored changes.
        AssertDisabled(await c.EditAsync(s.Clerk, accused, new() { ["case_status"] = "closed" }));
        var occurrence = (await c.ViewAsync(s.Clerk, ok)).GetProperty("record").GetProperty("groups").EnumerateArray().Single().GetProperty("occurrences").EnumerateArray().Single().GetProperty("formRecordGroupId").GetGuid();
        AssertDisabled(await c.EditAsync(s.Clerk, ok, [], C14bCatalogue.Addresses((occurrence, "ca_qc"))));
        var stored = c.Business($"SELECT count(*) FROM field_option_values v JOIN field_options o ON o.field_option_id = v.field_option_id WHERE v.form_record_id IN (SELECT form_record_id FROM form_records WHERE tenant_id = '{c.Org}') AND o.field_option_id IN ('{closed:D}', '{work:D}');");
        Assert.Equal("0", stored);
        Assert.Equal(0, c.BusinessCount($"SELECT count(*) FROM field_option_values v JOIN field_options o ON o.field_option_id = v.field_option_id WHERE o.option_list_item_id = '{quebec:D}' AND v.form_record_id IN (SELECT form_record_id FROM form_records WHERE tenant_id = '{c.Org}');"));
    }

    [Fact]
    public async Task SubmissionAndRestoreRefuseDisabledValuesWhileDocumentWritesAndArchiveCopyStoredValuesVerbatim()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-write-submit", workspace: true);
        var s = c.S;
        var held = await s.CreateAccusedAsync(s.Clerk, Accused("closed"));
        var archived = await s.CreateAccusedAsync(s.Clerk, Accused("closed", "Bea"));
        var restored = await s.CreateAccusedAsync(s.Clerk, Accused("closed", "Cy"));
        Assert.True((await c.EditAsync(s.Clerk, restored, new() { ["case_status"] = "open" })).IsSuccess);
        var closed = (await c.OptionIdsAsync(s.AccusedFormId, "case_status"))["closed"];
        var heldItem = C14bCatalogue.Values(await c.ViewAsync(s.Clerk, held))["case_status"].GetProperty("fieldValueItemId").GetGuid();
        await c.SetPoliciesAsync("FIELD_OPTION", (closed, false));

        // System operation: a document upload copies the record's values verbatim (no availability check; the held value is unchanged).
        await s.UploadAsync(s.Clerk, held, "c14b-note.txt", "text/plain", StageBScenario.SyntheticBytes(512, 14));
        var afterUpload = C14bCatalogue.Values(await c.ViewAsync(s.Clerk, held));
        Assert.Equal((heldItem, "closed", "DisabledByOrganization"), (afterUpload["case_status"].GetProperty("fieldValueItemId").GetGuid(), afterUpload["case_status"].GetProperty("stringValue").GetString(), C14bCatalogue.Status(afterUpload["case_status"])));

        // System operation: archive is a lifecycle change, not a value edit.
        var archive = await fixture.Api.PostAsync($"/api/v1/form-records/{archived:D}/archive", s.Token(s.Clerk), new { expectedContentRevision = AuthorityOracle.Head(fixture.Stack, archived).ContentRevision, expectedStatus = "Draft", reason = "C14b archive with a held value" });
        Assert.True(archive.IsSuccess, archive.Body);
        Assert.Equal("closed", C14bCatalogue.Values(await c.ViewAsync(s.Clerk, archived))["case_status"].GetProperty("stringValue").GetString());

        // Submission validates the held value inside the effective editable scope.
        var view = await c.ViewAsync(s.Clerk, held);
        var submit = await fixture.Api.PostAsync($"/api/v1/form-records/{held:D}/submit", s.Token(s.Clerk), new { expectedContentRevision = C14bCatalogue.Revision(view), expectedStatus = view.GetProperty("lifecycle").GetProperty("status").GetString(), reason = (string?)null });
        AssertDisabled(submit);

        // Restoring a version that holds the disabled option is a change and is refused; the record keeps its current content.
        var revision = C14bCatalogue.Revision(await c.ViewAsync(s.Clerk, restored));
        var preview = await fixture.Api.GetAsync($"/api/v1/form-records/{restored:D}/versions/1/restore-preview", s.Token(s.Clerk));
        Assert.True(preview.IsSuccess, preview.Body);
        var restore = await fixture.Api.PostAsync($"/api/v1/form-records/{restored:D}/versions/1/restore", s.Token(s.Clerk), new { expectedCurrentContentRevision = revision, sourceOperationId = preview.Root.GetProperty("sourceOperationId").GetGuid(), restoreReason = "C14b restore of a disabled value", acknowledgePlaintext = false });
        // The C6 restore contract wraps the current form's rule refusal (RESTORE_VALIDATION_FAILED) and carries the rule's own reason.
        C14LocalizationHarness.AssertProblem(restore, HttpStatusCode.UnprocessableEntity, "RESTORE_VALIDATION_FAILED", "DISABLED_BY_ORGANIZATION");
        Assert.Contains("ORGANIZATION_OPTION_DISABLED", restore.Body, StringComparison.Ordinal);
        Assert.Equal(revision, C14bCatalogue.Revision(await c.ViewAsync(s.Clerk, restored)));
        Assert.Equal("open", C14bCatalogue.Values(await c.ViewAsync(s.Clerk, restored))["case_status"].GetProperty("stringValue").GetString());
    }

    [Fact]
    public async Task AContributorIsBlockedOnlyInItsOwnEditableScopeAndNeverLearnsAHiddenDependencyParent()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-write-contributor");
        var s = c.S;
        var form = await c.DependentFormAsync("Shared dependent");
        var record = await c.CreateRecordAsync(s.Clerk, form.FormId, new() { ["case_title"] = "Shared", ["country"] = "ca", ["province"] = "ca_on" });
        var countryOptions = await c.OptionIdsAsync(form.FormId, "country");
        try
        {
            await c.SetContributorWritesAsync(true);
            var share = await fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/shares", s.Token(s.Clerk), new { useDevelopmentStepUp = true, recipientUserId = s.Reader.AuthorityUserId, recipientTeamId = (Guid?)null, recipientRole = "Contributor", fieldKeys = new[] { "case_title", "province" } });
            Assert.True(share.IsSuccess, share.Body);
            await s.WaitGateReadyAsync(TimeSpan.FromSeconds(40));

            // The dependent field's parent is outside the contributor's projection: no parent value, no IncompatibleWithParent status (M4).
            var projection = await c.ViewAsync(s.Reader, record);
            var values = C14bCatalogue.Values(projection);
            Assert.False(values.ContainsKey("country"));
            Assert.NotEqual("IncompatibleWithParent", C14bCatalogue.Status(values["province"]));
            Assert.DoesNotContain(form.Country.ToString("D"), projection.GetRawText(), StringComparison.OrdinalIgnoreCase);

            // The eligibility closure keeps the dependent field read-only for this contributor; the refusal names neither the parent field nor its value.
            var edit = await c.EditAsync(s.Reader, record, new() { ["province"] = "ca_bc" });
            Assert.False(edit.IsSuccess, edit.Body);
            Assert.DoesNotContain("country", edit.Body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(form.Country.ToString("D"), edit.Body, StringComparison.OrdinalIgnoreCase);
            Assert.All(countryOptions.Values, id => Assert.DoesNotContain(id.ToString("D"), edit.Body, StringComparison.OrdinalIgnoreCase));
            Assert.Equal("ca_on", C14bCatalogue.Values(await c.ViewAsync(s.Clerk, record))["province"].GetProperty("stringValue").GetString());

            // The organization disables Ontario: the owner's save (province in its editable scope) is blocked; the contributor's save of its own
            // editable field (province outside its editable scope) is not.
            await c.SetPoliciesAsync("LIST_OPTION", (c.ListItemId(c.GlobalListId("administrative_divisions_ca"), "ca_on"), false));
            AssertDisabled(await c.EditAsync(s.Clerk, record, new() { ["case_title"] = "Owner edit" }));
            var contributorSave = await c.EditAsync(s.Reader, record, new() { ["case_title"] = "Contributor edit" });
            Assert.True(contributorSave.IsSuccess, contributorSave.Body);
            Assert.Equal("ca_on", C14bCatalogue.Values(await c.ViewAsync(s.Clerk, record))["province"].GetProperty("stringValue").GetString());
        }
        finally
        {
            await c.SetContributorWritesAsync(null);
        }
    }

    [Fact]
    public async Task ImportDryRunAndExecutionValidateAvailabilityAndTheImportAndExportApisRefuseADisabledTimeZone()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-write-import", workspace: true);
        var s = c.S;
        using var h = new C13ImportHarness(s);
        await h.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        var session = await h.SessionAsync(s.Clerk);
        var closed = (await c.OptionIdsAsync(s.AccusedFormId, "case_status"))["closed"];
        await c.SetPoliciesAsync("FIELD_OPTION", (closed, false));
        await c.SetPoliciesAsync("TIME_ZONE", (c.TimeZoneId("America/Vancouver"), false));

        // Dry run: the disabled option is a row error ORGANIZATION_OPTION_DISABLED; the valid row stays approvable.
        var (job, dryRun) = await h.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.AccusedCsv(("Ada", "Lovelace", "closed"), ("Alan", "Turing", "open")), C13ImportHarness.AccusedCsvMapping());
        Assert.True(dryRun.IsSuccess, dryRun.Body);
        Assert.Equal((1, 1), (dryRun.Root.GetProperty("errorItemCount").GetInt32(), dryRun.Root.GetProperty("validItemCount").GetInt32()));
        Assert.Contains("ORGANIZATION_OPTION_DISABLED", h.BusinessScalar($"SELECT coalesce(string_agg(row_issue_codes_json::text, ' '), '') FROM import_job_rows WHERE import_job_id = '{job:D}' AND row_outcome_code = 'Invalid';"), StringComparison.Ordinal);
        var approved = await h.ApproveAsync(s.Clerk, session, job);
        Assert.True(approved.IsSuccess, approved.Body);
        Assert.Equal("Completed", (await h.RunAsync(s.Clerk, session, job)).Root.GetProperty("importJobState").GetString());
        Assert.Equal(1, h.AccusedRecordCount());
        Assert.Equal(0, c.BusinessCount($"SELECT count(*) FROM field_option_values WHERE field_option_id = '{closed:D}';"));
        // The import execution commit carried the catalogue fence it validated against (import registration fence set includes TIME_ZONE).
        Assert.Contains("TIME_ZONE", c.Authority($"SELECT coalesce(string_agg(catalog_policy_fence_json::text, ' '), '') FROM content_change_operations WHERE organization_id = '{c.Org}';"), StringComparison.Ordinal);

        // m5: the import interpretation time zone must be an enabled zone, refused server-side (not only in the picker).
        var created = await h.CreateAsync(s.Clerk, session, s.AccusedFormId);
        Assert.True(created.IsSuccess, created.Body);
        var second = created.Root.GetProperty("importJobId").GetGuid();
        Assert.True((await h.UploadAsync(s.Clerk, session, second, C13ImportHarness.AccusedCsv(("Grace", "Hopper", "open")))).IsSuccess);
        var mapping = JsonSerializer.SerializeToNode(C13ImportHarness.AccusedCsvMapping())!.AsObject();
        mapping["presets"]!["timeZone"] = "America/Vancouver";
        var mapped = await h.MapAsync(s.Clerk, session, second, mapping);
        AssertDisabled(mapped);
        Assert.Contains("presets.timeZone", mapped.Body, StringComparison.Ordinal);

        // m5: the export API refuses a disabled presentation zone server-side.
        await h.Exports.GrantExporterAsync(s.AccusedFormId, s.Clerk);
        var exportSession = await h.Exports.SessionAsync(s.Clerk);
        var scope = JsonSerializer.SerializeToNode(C12ExportHarness.Scope(s.AccusedFormId))!.AsObject();
        scope["presentationIanaTimeZoneId"] = "America/Vancouver";
        C14bCatalogue.AssertRefused(await h.Exports.SubmitAsync(s.Clerk, exportSession, scope), HttpStatusCode.UnprocessableEntity, "TIME_ZONE_DISABLED_BY_ORGANIZATION");
        scope["presentationIanaTimeZoneId"] = "America/Toronto";
        Assert.True((await h.Exports.SubmitAsync(s.Clerk, exportSession, scope)).IsSuccess);
    }

    [Fact]
    public async Task OrganizationSettingsDesignerListBindingAndPublicationValidateAvailabilityServerSide()
    {
        var c = await C14bCatalogue.NewAsync(fixture, "c14b-write-designer");
        var s = c.S;
        await c.SetPoliciesAsync("TIME_ZONE", (c.TimeZoneId("America/Edmonton"), false));

        // Organization settings: a disabled default and a region that does not contain the country are refused; nothing changes.
        var settingsBefore = (await c.SettingsAsync(s.Clerk)).Body;
        C14bCatalogue.AssertRefused(await c.PutSettingsAsync(s.Designer, zone: "America/Edmonton"), HttpStatusCode.UnprocessableEntity, "ORGANIZATION_DEFAULT_DISABLED");
        C14bCatalogue.AssertRefused(await c.PutSettingsAsync(s.Designer, region: c.RegionId("EUROPE")), HttpStatusCode.UnprocessableEntity, "DEFAULT_REGION_MISMATCH");
        Assert.Equal(settingsBefore, (await c.SettingsAsync(s.Clerk)).Body);
        Assert.True((await c.PutSettingsAsync(s.Designer, zone: "America/Winnipeg", region: c.RegionId("NORTH_AMERICA"))).IsSuccess);

        // Publication: a default option the organization disabled is refused (DEFAULT_OPTION_INACTIVE with its cause).
        var form = await c.OptionFormAsync("Publication", ["case_title"], ["case_status"]);
        var options = await c.OptionIdsAsync(form.FormId, "case_status");
        await c.SetPoliciesAsync("FIELD_OPTION", (options["closed"], false));
        var withDefault = C14LocalizationHarness.V3(StageBScenario.Layout("Publication", StageBScenario.Section("main", "Main",
            StageBScenario.Field(form.Fields["case_title"], "text", "case_title", 2),
            JsonSerializer.Serialize(new { kind = "field", fieldDefinitionId = form.Fields["case_status"], control = "select", label = "case_status", required = false, layout = new { columnSpan = 2, startOnNewRow = false }, validation = new { }, defaultOptionKeys = new[] { "closed" } }))));
        await s.SaveDraftAsync(form.FormId, withDefault);
        var published = await PublishRawAsync(c, form.FormId);
        C14bCatalogue.AssertRefused(published, HttpStatusCode.UnprocessableEntity, "LAYOUT_INVALID");
        Assert.Equal("DEFAULT_OPTION_INACTIVE", published.Root.GetProperty("reason").GetString());
        Assert.Contains("DISABLED_BY_ORGANIZATION", published.Body, StringComparison.Ordinal);

        // Publication: a required dropdown whose every option is unavailable is refused (REQUIRED_WITHOUT_ACTIVE_OPTION).
        await c.SetPoliciesAsync("FIELD_OPTION", (options["open"], false), (options["archived"], false));
        await s.SaveDraftAsync(form.FormId, C14LocalizationHarness.V3(StageBScenario.Layout("Publication", StageBScenario.Section("main", "Main",
            StageBScenario.Field(form.Fields["case_title"], "text", "case_title", 2), StageBScenario.Field(form.Fields["case_status"], "select", "case_status", 2, required: true)))));
        var required = await PublishRawAsync(c, form.FormId);
        C14bCatalogue.AssertRefused(required, HttpStatusCode.UnprocessableEntity, "LAYOUT_INVALID");
        Assert.Equal("REQUIRED_WITHOUT_ACTIVE_OPTION", required.Root.GetProperty("reason").GetString());

        // Designer list binding: a list the organization disabled cannot be newly bound (m11); a bound field is unaffected.
        var countries = c.GlobalListId("countries");
        var bound = await c.AddListFieldAsync(form.FormId, "home_country", countries);
        var lists = await fixture.Api.GetAsync("/api/v1/organization/catalog-lists", s.Token(s.Designer));
        Assert.True(lists.IsSuccess, lists.Body);
        var disable = await fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/organization/list-configurations", s.Token(s.Designer),
            new { optionListId = countries, isListEnabled = false, defaultOptionListItemId = (Guid?)null, reasonText = C14bCatalogue.ReasonText }, Guid.NewGuid().ToString("N"), C14bCatalogue.ETag(lists.Root.GetProperty("policyRevision").GetInt64()));
        Assert.True(disable.IsSuccess, disable.Body);
        C14bCatalogue.AssertRefused(await c.AddListFieldRawAsync(form.FormId, "work_country", countries), HttpStatusCode.UnprocessableEntity, "LIST_DISABLED_BY_ORGANIZATION");
        Assert.Contains(bound.ToString("D"), (await s.GetFormAsync(form.FormId)).GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(19, (await c.OptionIdsAsync(form.FormId, "home_country")).Count);
        Assert.True(c.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{c.Org}' AND event_action = 'ORGANIZATION_LIST_DEFAULT_CHANGED' AND event_outcome = 'Success';") >= 1, "the list configuration change is audited");
    }
}
