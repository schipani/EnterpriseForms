using System.Net;
using System.Text.Json;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// OPT-4G1 (C-222) on the real stack: CLAUDE.md §4G historical values and save blocking for options the designer has
/// deactivated. A stored deactivated option outside the effective editable submission scope (a field no longer placed, a
/// read-only field) never blocks an unrelated owner save, submission or restore (4G1-1); inside the scope it still blocks with a
/// structured refusal carrying the field path, the historical option id and the reason (4G1-3); a new selection of a deactivated
/// option is refused everywhere; and the share-editor path applies the same rule to its own editable scope only (4G1-2).
/// The protection-migration counterpart (4G1-4) is in FieldProtectionDowngradeTests and FieldProtectionMigrationTests.
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class OptionAvailabilityCorrectionTests(StageBFixture fixture)
{
    private sealed record OptionForm(StageBScenario Scenario, Guid FormId, Dictionary<string, Guid> FieldIds);

    /// <summary>A form whose dropdowns each have the options open, retired and withdrawn; v1 places every field; behaviour Latest (edits use the current version).</summary>
    private async Task<OptionForm> OptionFormAsync(string name, string[] textKeys, string[] optionKeys)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        var formId = await s.CreateFormAsync("Options " + s.Name, s.Clerk);
        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var key in textKeys)
        {
            ids[key] = await s.AddFieldAsync(formId, key, key, "String");
        }

        foreach (var key in optionKeys)
        {
            ids[key] = await s.AddFieldAsync(formId, key, key, "Option", ("open", "Open"), ("retired", "Retired"), ("withdrawn", "Withdrawn"));
        }

        await s.SaveDraftAsync(formId, StageBScenario.Layout("Options", StageBScenario.Section("main", "Main", ids.Select(p => Element(p.Value, optionKeys.Contains(p.Key) ? "select" : "text", p.Key)).ToArray())));
        await s.PublishAsync(formId, "v1 every field placed");
        var revision = (await s.GetFormAsync(formId)).GetProperty("summary").GetProperty("formDefinitionRevision").GetInt64();
        var behavior = await fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{formId:D}/version-behavior", s.Token(s.Designer), new { versionBehavior = "Latest", expectedFormDefinitionRevision = revision, changeReason = "edit with the current layout" }, null);
        Assert.True(behavior.IsSuccess, behavior.Body);
        return new OptionForm(s, formId, ids);
    }

    private static string Element(Guid fieldId, string control, string label, bool readOnly = false) =>
        JsonSerializer.Serialize(new Dictionary<string, object?> { ["kind"] = "field", ["fieldDefinitionId"] = fieldId, ["control"] = control, ["label"] = label, ["required"] = false, ["readOnly"] = readOnly ? true : null, ["layout"] = new { columnSpan = 2, startOnNewRow = false }, ["validation"] = new { } }
            .Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value));

    /// <summary>Deactivates the named option keys of a dropdown (the designer's option catalog; ids are permanent); returns the key → id map.</summary>
    private async Task<Dictionary<string, Guid>> DeactivateAsync(OptionForm f, string fieldKey, params string[] optionKeys)
    {
        var field = (await f.Scenario.GetFormAsync(f.FormId)).GetProperty("fields").EnumerateArray().Single(x => x.GetProperty("fieldKey").GetString() == fieldKey);
        var options = field.GetProperty("options").EnumerateArray().ToList();
        var changes = options.Where(o => optionKeys.Contains(o.GetProperty("optionKey").GetString())).Select(o => new
        {
            fieldOptionId = o.GetProperty("fieldOptionId").GetGuid(),
            optionKey = o.GetProperty("optionKey").GetString(),
            optionDisplayText = o.GetProperty("optionDisplayText").GetString(),
            optionSortOrder = o.GetProperty("optionSortOrder").GetInt32(),
            isActive = false,
        }).ToArray();
        var result = await fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{f.FormId:D}/fields/{f.FieldIds[fieldKey]:D}/options", f.Scenario.Token(f.Scenario.Designer), new { changes }, null);
        Assert.True(result.IsSuccess, result.Body);
        return options.ToDictionary(o => o.GetProperty("optionKey").GetString()!, o => o.GetProperty("fieldOptionId").GetGuid());
    }

    private async Task<Guid> CreateAsync(OptionForm f, Dictionary<string, string> values)
    {
        var created = await fixture.Api.PostAsync($"/api/v1/form-definitions/{f.FormId:D}/records", f.Scenario.Token(f.Scenario.Clerk), new { values, ownerTeamId = (Guid?)null });
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var record = created.Root.GetProperty("formRecordId").GetGuid();
        await f.Scenario.WaitProjectionAsync(f.Scenario.Clerk, record);
        return record;
    }

    private static async Task<JsonElement> ViewAsync(StageBScenario s, TestUser user, Guid record) => (await s.WaitProjectionAsync(user, record, TimeSpan.FromSeconds(40))).Root.Clone();

    private static long Revision(JsonElement view) => view.GetProperty("record").GetProperty("contentRevision").GetInt64();

    private static Dictionary<string, JsonElement> Values(JsonElement view) =>
        view.GetProperty("record").GetProperty("values").EnumerateArray().ToDictionary(v => v.GetProperty("fieldKey").GetString()!, v => v.Clone());

    private async Task<HttpResult> EditAsync(StageBScenario s, TestUser user, Guid record, Dictionary<string, string> values) =>
        await fixture.Api.PatchAsync($"/api/v1/form-records/{record:D}", s.Token(user), new { expectedContentRevision = Revision(await ViewAsync(s, user, record)), values });

    private static List<JsonElement> UnavailableOptions(HttpResult result) =>
        result.Root.TryGetProperty("unavailable_options", out var list) ? list.EnumerateArray().Select(e => e.Clone()).ToList() : [];

    [Fact]
    public async Task HistoricalOptionsOutsideTheEditableScopeNoLongerBlockOwnerSavesSubmissionOrRestoreButEditableOnesStillDo()
    {
        var f = await OptionFormAsync("opt4g1-owner", ["case_title"], ["case_status", "legacy_status", "locked_status"]);
        var s = f.Scenario;
        // R1 holds the historical option only in fields that leave the editable scope; R2 also in a field that stays editable.
        var r1 = await CreateAsync(f, new() { ["case_title"] = "One", ["case_status"] = "open", ["legacy_status"] = "retired", ["locked_status"] = "retired" });
        var r2 = await CreateAsync(f, new() { ["case_title"] = "Two", ["case_status"] = "retired", ["legacy_status"] = "open", ["locked_status"] = "open" });
        var renamed = await EditAsync(s, s.Clerk, r1, new() { ["case_title"] = "One (v1 edit)" });
        Assert.True(renamed.IsSuccess, renamed.Body);
        var legacyItem = Values(await ViewAsync(s, s.Clerk, r1))["legacy_status"].GetProperty("fieldValueItemId").GetGuid();

        var caseOptions = await DeactivateAsync(f, "case_status", "retired", "withdrawn");
        await DeactivateAsync(f, "legacy_status", "retired", "withdrawn");
        await DeactivateAsync(f, "locked_status", "retired", "withdrawn");
        // v2: legacy_status is no longer placed and locked_status is read-only.
        await s.SaveDraftAsync(f.FormId, StageBScenario.Layout("Options", StageBScenario.Section("main", "Main",
            Element(f.FieldIds["case_title"], "text", "case_title"), Element(f.FieldIds["case_status"], "select", "case_status"), Element(f.FieldIds["locked_status"], "select", "locked_status", readOnly: true))));
        await s.PublishAsync(f.FormId, "v2 legacy removed, locked read-only");

        // 4G1-1: an unrelated owner save of R1 succeeds; the historical values are carried unchanged (same item, same option).
        var saved = await EditAsync(s, s.Clerk, r1, new() { ["case_title"] = "One (v2 edit)" });
        Assert.True(saved.IsSuccess, saved.Body);
        var afterSave = Values(await ViewAsync(s, s.Clerk, r1));
        Assert.Equal("retired", afterSave["legacy_status"].GetProperty("stringValue").GetString());
        Assert.Equal(legacyItem, afterSave["legacy_status"].GetProperty("fieldValueItemId").GetGuid());
        Assert.Equal("retired", afterSave["locked_status"].GetProperty("stringValue").GetString());

        // Changing a field outside the scope to a deactivated option, or selecting one in the scope, is still refused (no option id for a request value).
        var reselect = await EditAsync(s, s.Clerk, r1, new() { ["legacy_status"] = "withdrawn" });
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED"), (reselect.Status, reselect.ErrorCode));
        Assert.Empty(UnavailableOptions(reselect));
        var select = await EditAsync(s, s.Clerk, r1, new() { ["case_status"] = "retired" });
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED"), (select.Status, select.ErrorCode));

        // Restore of version 1 (the title) succeeds; the carried historical values are untouched.
        var preview = await fixture.Api.GetAsync($"/api/v1/form-records/{r1:D}/versions/1/restore-preview", s.Token(s.Clerk));
        Assert.True(preview.IsSuccess, preview.Body);
        var head = Revision(await ViewAsync(s, s.Clerk, r1));
        var restored = await fixture.Api.PostAsync($"/api/v1/form-records/{r1:D}/versions/1/restore", s.Token(s.Clerk), new { expectedCurrentContentRevision = head, sourceOperationId = preview.Root.GetProperty("sourceOperationId").GetGuid(), restoreReason = "OPT-4G1 restore", acknowledgePlaintext = false });
        Assert.True(restored.IsSuccess, restored.Body);
        var afterRestore = Values(await ViewAsync(s, s.Clerk, r1));
        Assert.Equal("One", afterRestore["case_title"].GetProperty("stringValue").GetString());
        Assert.Equal("retired", afterRestore["legacy_status"].GetProperty("stringValue").GetString());

        // Submission validation of R1 succeeds.
        var view = await ViewAsync(s, s.Clerk, r1);
        var submitted = await fixture.Api.PostAsync($"/api/v1/form-records/{r1:D}/submit", s.Token(s.Clerk), new { expectedContentRevision = Revision(view), expectedStatus = view.GetProperty("lifecycle").GetProperty("status").GetString(), reason = (string?)null });
        Assert.True(submitted.IsSuccess, submitted.Body);

        // 4G1-3: R2 still holds the historical option in an editable field: an unrelated save is refused with the field path,
        // the historical option id and the reason, and nothing changes.
        var before = Revision(await ViewAsync(s, s.Clerk, r2));
        var blocked = await EditAsync(s, s.Clerk, r2, new() { ["case_title"] = "Two (v2 edit)" });
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED"), (blocked.Status, blocked.ErrorCode));
        Assert.Equal(["case_status"], blocked.Root.GetProperty("field_keys").EnumerateArray().Select(k => k.GetString()));
        var entry = Assert.Single(UnavailableOptions(blocked));
        Assert.Equal("case_status", entry.GetProperty("field_key").GetString());
        Assert.Equal(caseOptions["retired"], entry.GetProperty("field_option_id").GetGuid());
        Assert.Equal("ORGANIZATION_OPTION_DISABLED", entry.GetProperty("reason").GetString());
        Assert.Equal(before, Revision(await ViewAsync(s, s.Clerk, r2)));
        var r2View = await ViewAsync(s, s.Clerk, r2);
        var refusedSubmit = await fixture.Api.PostAsync($"/api/v1/form-records/{r2:D}/submit", s.Token(s.Clerk), new { expectedContentRevision = Revision(r2View), expectedStatus = r2View.GetProperty("lifecycle").GetProperty("status").GetString(), reason = (string?)null });
        Assert.Equal("ORGANIZATION_OPTION_DISABLED", refusedSubmit.ErrorCode);

        // Replacing it in the same save is accepted.
        var replaced = await EditAsync(s, s.Clerk, r2, new() { ["case_title"] = "Two (v2 edit)", ["case_status"] = "open" });
        Assert.True(replaced.IsSuccess, replaced.Body);
    }

    [Fact]
    public async Task AShareEditorIsBlockedOnlyByHistoricalOptionsInItsOwnEditableScopeAndLearnsNothingAboutOthers()
    {
        var f = await OptionFormAsync("opt4g1-share", ["case_note"], ["shared_status", "private_status"]);
        var s = f.Scenario;
        var record = await CreateAsync(f, new() { ["case_note"] = "before", ["shared_status"] = "retired", ["private_status"] = "retired" });
        var shared = await DeactivateAsync(f, "shared_status", "retired");
        var hidden = await DeactivateAsync(f, "private_status", "retired");
        try
        {
            var toggle = await fixture.Authority.OperatorAsync(HttpMethod.Post, "/internal/v1/operator/testing/contributor-writes", new { enabled = true });
            Assert.True(toggle.IsSuccess, toggle.Body);
            var share = await fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/shares", s.Token(s.Clerk), new { useDevelopmentStepUp = true, recipientUserId = s.Designer.AuthorityUserId, recipientTeamId = (Guid?)null, recipientRole = "Contributor", fieldKeys = new[] { "case_note", "shared_status" } });
            Assert.True(share.IsSuccess, share.Body);
            await s.WaitGateReadyAsync(TimeSpan.FromSeconds(40));

            // 4G1-2: the stored selection in the editor's own editable scope blocks a change of another shared field, as on the owner path.
            var blocked = await EditAsync(s, s.Designer, record, new() { ["case_note"] = "after" });
            Assert.Equal((HttpStatusCode.UnprocessableEntity, "ORGANIZATION_OPTION_DISABLED"), (blocked.Status, blocked.ErrorCode));
            var entry = Assert.Single(UnavailableOptions(blocked));
            Assert.Equal("shared_status", entry.GetProperty("field_key").GetString());
            Assert.Equal(shared["retired"], entry.GetProperty("field_option_id").GetGuid());
            Assert.DoesNotContain("private_status", blocked.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(hidden["retired"].ToString("D"), blocked.Body, StringComparison.OrdinalIgnoreCase);

            // Replacing it succeeds; the unshared field's historical value neither blocks nor changes.
            var replaced = await EditAsync(s, s.Designer, record, new() { ["case_note"] = "after", ["shared_status"] = "open" });
            Assert.True(replaced.IsSuccess, replaced.Body);
            var again = await EditAsync(s, s.Designer, record, new() { ["case_note"] = "after again" });
            Assert.True(again.IsSuccess, again.Body);
            Assert.Equal("retired", Values(await ViewAsync(s, s.Clerk, record))["private_status"].GetProperty("stringValue").GetString());
        }
        finally
        {
            var reset = await fixture.Authority.OperatorAsync(HttpMethod.Post, "/internal/v1/operator/testing/contributor-writes", new { enabled = (bool?)null });
            Assert.True(reset.IsSuccess, reset.Body);
        }
    }
}
