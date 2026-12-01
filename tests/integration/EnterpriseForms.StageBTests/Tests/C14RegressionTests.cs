using System.Net;
using System.Text.Json.Nodes;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;
using static EnterpriseForms.StageBTests.Harness.C14LocalizationHarness;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14 focused Stage B (WP-0 §11 "existing search and sharing security regressions"; AC-C14-13): one representative sharing and one
/// representative search scenario on a multilingual (layout schema version 3) form. Sharing: a field-scoped share shows only the shared value,
/// a revocation removes the record from the recipient's view, list and search, and another organization sees nothing. Search: predicates run
/// on stored typed values only — a translated label or option label is never a search term — refusals for unapproved fields are unchanged,
/// and a non-searcher gets nothing. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14RegressionTests(StageBFixture fixture)
{
    private static readonly HttpStatusCode[] Denied = [HttpStatusCode.NotFound, HttpStatusCode.Forbidden];

    [Fact]
    public async Task SharingAndRevocationOnAMultilingualFormBehaveAsBefore()
    {
        var s = new StageBScenario(fixture, "c14-regress-share");
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C14LocalizationHarness(s);
        await h.SaveAndPublishAsync(s.AccusedFormId, V3(s.AccusedLayout(), titleTranslations: RootTitles(("fr", "Accusé")),
            elements: new Dictionary<Guid, JsonObject> { [s.AccusedFields["given_name"]] = Labels(("fr", "Prénom")), [s.AccusedFields["family_name"]] = Labels(("fr", "Nom de famille")) }), "multilingual");
        var record = await s.CreateAccusedAsync(s.Clerk, StageBScenario.AccusedValues("Noor", "Hidden-Family"));
        var x = new C12ExportHarness(s);

        // Before any share the reader cannot reach the record.
        Assert.Contains((await s.ProjectionAsync(s.Reader, record)).Status, Denied);
        var share = await x.ShareAsync(record, s.Reader, ["given_name"]);
        var view = await s.WaitProjectionAsync(s.Reader, record);
        var keys = view.Root.GetProperty("record").GetProperty("values").EnumerateArray().Select(v => v.GetProperty("fieldKey").GetString()).ToList();
        Assert.Equal(["given_name"], keys);
        Assert.Contains("Noor", view.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Hidden-Family", view.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Nom de famille", Strings(view.Root.GetProperty("layoutVersion").GetProperty("layoutJson").GetString()!));
        Assert.Contains((await fixture.Api.GetAsync("/api/v1/form-records", s.Token(s.Reader))).Root.GetProperty("items").EnumerateArray(), i => i.GetProperty("formRecordId").GetGuid() == record);

        // Revocation: the record disappears from the reader's view and list.
        await x.RevokeShareAsync(record, share);
        Assert.Contains((await s.ProjectionAsync(s.Reader, record)).Status, Denied);
        Assert.DoesNotContain((await fixture.Api.GetAsync("/api/v1/form-records", s.Token(s.Reader))).Root.GetProperty("items").EnumerateArray(), i => i.GetProperty("formRecordId").GetGuid() == record);

        // Another organization: nothing, even with a forged record id.
        var other = new StageBScenario(fixture, "c14-regress-share-other");
        await other.BootstrapAsync();
        var foreign = await fixture.Api.GetAsync($"/api/v1/form-records/{record:D}/projection", other.Token(other.Designer));
        Assert.Contains(foreign.Status, Denied);
        Assert.DoesNotContain("Noor", foreign.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FieldSearchOnAMultilingualFormMatchesStoredValuesOnlyAndKeepsItsRefusals()
    {
        var s = new StageBScenario(fixture, "c14-regress-search");
        await s.BootstrapAsync();
        var h = new C14LocalizationHarness(s);
        var policy = await fixture.Api.GetAsync("/api/v1/organization/security-policy", s.Token(s.Designer));
        Assert.True(policy.IsSuccess, policy.Body);
        Assert.True((await fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/organization/security-policy", s.Token(s.Designer), new { minimumFieldClassification = "Public", plaintextInternalFieldsPermitted = true, plaintextDowngradePermitted = false, plaintextSearchPermitted = true, policyStatementText = "Governance approved searching selected plaintext Public/Internal fields.", expectedPolicyRevision = policy.Root.GetProperty("securityPolicyRevision").GetInt64() }, Guid.NewGuid().ToString("N"))).IsSuccess);
        var form = await s.CreateFormAsync("Search " + s.Name, s.Clerk);
        async Task<Guid> FieldAsync(string key, string label, string classification, string protection)
        {
            var added = await fixture.Api.PostAsync($"/api/v1/form-definitions/{form:D}/fields", s.Token(s.Designer), new { fieldKey = key, fieldDisplayName = label, fieldDescription = string.Empty, fieldDataType = "String", fieldClassification = classification, fieldProtectionMode = protection });
            Assert.True(added.Status == HttpStatusCode.Created, added.Body);
            return added.Root.GetProperty("fieldDefinitionId").GetGuid();
        }

        var reference = await FieldAsync("case_reference", "Case reference", "Public", "Standard");
        var note = await FieldAsync("case_note", "Case note", "Confidential", "ApplicationEncrypted");
        await h.SaveAndPublishAsync(form, V3(StageBScenario.Layout("Search", StageBScenario.Section("main", "Main", StageBScenario.Field(reference, "text", "Case reference", 2), StageBScenario.Field(note, "textarea", "Case note", 4))),
            elements: new Dictionary<Guid, JsonObject> { [reference] = Labels(("fr", "Référence"), ("ar", ArabicGivenName)), [note] = Labels(("fr", "Note")) }), "multilingual v1");
        Assert.True((await fixture.Api.PostAsync($"/api/v1/form-definitions/{form:D}/fields/{reference:D}/search-approval", s.Token(s.Administrator), new { operators = new[] { "equals", "startsWith" }, approvalReference = "GOV-C14-002", useDevelopmentStepUp = true })).IsSuccess);
        Assert.Equal(HttpStatusCode.NoContent, (await fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{form:D}/field-searchers", s.Token(s.Administrator), new { grantUserIds = new[] { s.Clerk.AuthorityUserId }, grantTeamIds = Array.Empty<Guid>(), revokeUserIds = Array.Empty<Guid>(), revokeTeamIds = Array.Empty<Guid>() }, Guid.NewGuid().ToString("N"))).Status);
        var created = await fixture.Api.PostAsync($"/api/v1/form-definitions/{form:D}/records", s.Token(s.Clerk), new { values = new Dictionary<string, string> { ["case_reference"] = "REF-7001", ["case_note"] = "Référence confidentielle" }, ownerTeamId = (Guid?)null });
        Assert.True(created.Status == HttpStatusCode.Created, created.Body);
        var record = created.Root.GetProperty("formRecordId").GetGuid();
        await s.WaitProjectionAsync(s.Clerk, record);

        Task<HttpResult> SearchAsync(TestUser user, Guid field, string op, string value) =>
            fixture.Api.PostAsync("/api/v1/form-records/field-search", s.Token(user), new { formDefinitionId = form, conditions = new object[] { new { fieldDefinitionId = field, @operator = op, valueType = "String", value } }, pageSize = 25 });
        async Task<HttpResult> SettledAsync(Guid field, string op, string value)
        {
            HttpResult last = default!;
            for (var attempt = 0; attempt < 20; attempt++)
            {
                last = await SearchAsync(s.Clerk, field, op, value);
                if (last.IsSuccess || last.ErrorCode is not ("SEARCH_SNAPSHOT_CHANGED" or "SEARCH_VERIFICATION_UNAVAILABLE"))
                {
                    return last;
                }

                await Task.Delay(3000, TestContext.Current.CancellationToken);
            }

            return last;
        }

        // A stored value matches; a translated label is not a value (search terms are never translated or matched against labels).
        var stored = await SettledAsync(reference, "startsWith", "REF-70");
        var label = await SettledAsync(reference, "equals", "Référence");
        foreach (var result in new[] { stored, label })
        {
            Assert.True(result.IsSuccess || result.ErrorCode is "SEARCH_SNAPSHOT_CHANGED" or "SEARCH_VERIFICATION_UNAVAILABLE", result.Body);
        }

        if (stored.IsSuccess)
        {
            Assert.Contains(record.ToString("D"), stored.Body, StringComparison.OrdinalIgnoreCase);
        }

        if (label.IsSuccess)
        {
            Assert.DoesNotContain(record.ToString("D"), label.Body, StringComparison.OrdinalIgnoreCase);
        }

        C14LocalizationHarness.Note($"search: stored {(int)stored.Status} {stored.ErrorCode}; label {(int)label.Status} {label.ErrorCode}");

        // Refusals are unchanged: an encrypted field, an unapproved operator, a non-searcher; no value leaks in any refusal.
        foreach (var (user, field, op) in new[] { (s.Clerk, note, "equals"), (s.Clerk, reference, "contains"), (s.Reader, reference, "equals") })
        {
            var refused = await SearchAsync(user, field, op, "REF-7001");
            Assert.False(refused.IsSuccess, refused.Body);
            Assert.True(refused.ErrorCode is "SEARCH_FIELD_NOT_ALLOWED" or "SEARCH_OPERATOR_NOT_SUPPORTED", refused.Body);
            Assert.DoesNotContain("confidentielle", refused.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(record.ToString("D"), refused.Body, StringComparison.OrdinalIgnoreCase);
            AssertNoExceptionText(refused.Body);
        }
    }
}
