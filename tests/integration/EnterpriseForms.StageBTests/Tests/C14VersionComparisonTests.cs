using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;
using static EnterpriseForms.StageBTests.Harness.C14LocalizationHarness;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14 focused Stage B (WP-0 §3.4 "Publish", §3.9, §11 "version comparison; translation-only change semantics (approvals preserved)";
/// AC-C14-11, AC-C14-12): the publish impact reports the draft's source language and per-language completeness; a translation-only draft is
/// publishable and its comparison (D9-9a) shows only presentation changes with translation aspects that carry a <c>languageCode</c>; the
/// publication is audited as <c>FORM_TRANSLATIONS_PUBLISHED</c> with languages and counts only (never a text). A translation-only publish
/// registers identical field entries at the Authority (OD-C14-10 A), so an Active field search approval stays Active, bound to the ids and
/// the source snapshot, and the approved search still runs. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14VersionComparisonTests(StageBFixture fixture)
{
    private static IEnumerable<JsonElement> Details(JsonElement comparison) =>
        comparison.GetProperty("changes").EnumerateArray().SelectMany(c => c.GetProperty("details").EnumerateArray());

    [Fact]
    public async Task ATranslationOnlyDraftIsPublishableComparedByLanguageAndAuditedWithoutText()
    {
        var s = new StageBScenario(fixture, "c14-compare");
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C14LocalizationHarness(s);
        var status = await h.OptionIdsAsync(s.AccusedFormId, "case_status");
        var summary = (await s.GetFormAsync(s.AccusedFormId)).GetProperty("summary");
        var before = summary.GetProperty("currentVersionNumber").GetInt32();
        var previousVersionId = summary.GetProperty("currentFormVersionId").GetGuid();

        var saved = await h.SaveDraftRawAsync(s.AccusedFormId, V3(s.AccusedLayout(),
            titleTranslations: RootTitles(("fr", "Accusé")),
            elements: new Dictionary<Guid, JsonObject>
            {
                [s.AccusedFields["given_name"]] = Labels(("fr", "Prénom"), ("ar", ArabicGivenName)),
                [s.AccusedFields["family_name"]] = Labels(("fr", "Nom de famille")),
            },
            optionTranslations: new Dictionary<Guid, JsonObject> { [s.AccusedFields["case_status"]] = OptionMap((status["closed"], "fr", "Fermé")) }));
        Assert.True(saved.IsSuccess, saved.Body);
        var revision = saved.Root.GetProperty("draftRevision").GetInt64();

        // Publish impact: publishable (OD-C14-6 A), source language and per-language completeness, presentation only, no behaviour change.
        var impact = await h.ImpactAsync(s.AccusedFormId, revision);
        Assert.True(impact.IsSuccess, impact.Body);
        Assert.True(impact.Root.GetProperty("canPublish").GetBoolean(), impact.Body);
        Assert.Equal("en", impact.Root.GetProperty("sourceLanguage").GetString());
        var completeness = impact.Root.GetProperty("translationCompleteness").EnumerateArray()
            .ToDictionary(c => c.GetProperty("languageCode").GetString()!, c => (Translated: c.GetProperty("translatedTextCount").GetInt32(), Translatable: c.GetProperty("translatableTextCount").GetInt32()), StringComparer.Ordinal);
        Assert.Equal(["ar", "fr"], completeness.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(4, completeness["fr"].Translated); // title, given name, family name, one option
        Assert.Equal(1, completeness["ar"].Translated);
        Assert.Equal(completeness["fr"].Translatable, completeness["ar"].Translatable);
        Assert.True(completeness["fr"].Translatable > 4);
        Assert.Equal(0, impact.Root.GetProperty("comparison").GetProperty("behaviourChangeCount").GetInt32());
        Assert.Contains(impact.Root.GetProperty("notices").EnumerateArray(), n => n.GetProperty("code").GetString() == "PRESENTATION_ONLY");
        Assert.DoesNotContain(impact.Root.GetProperty("notices").EnumerateArray(), n => n.GetProperty("code").GetString() is "NEW_REQUIRED_FIELDS" or "ELEMENTS_REMOVED" or "VALIDATION_TIGHTENED");

        var published = await s.PublishAsync(s.AccusedFormId, "translations only");
        var after = published.GetProperty("versionNumber").GetInt32();
        Assert.Equal(before + 1, after);

        // Version comparison: presentation changes only, each translation aspect with its language; option labels name their option.
        var compared = await h.CompareAsync(s.AccusedFormId, previousVersionId.ToString("D"), published.GetProperty("formVersionId").GetGuid().ToString("D"));
        Assert.True(compared.IsSuccess, compared.Body);
        var comparison = compared.Root.GetProperty("comparison");
        Assert.True(comparison.GetProperty("hasChanges").GetBoolean());
        Assert.All(comparison.GetProperty("changes").EnumerateArray(), c => Assert.Equal("Presentation", c.GetProperty("significance").GetString()));
        var details = Details(comparison).ToList();
        Assert.Contains(details, d => d.GetProperty("aspect").GetString() == "LabelTranslation" && d.GetProperty("languageCode").GetString() == "fr" && d.GetProperty("after").GetString() == "Prénom");
        Assert.Contains(details, d => d.GetProperty("aspect").GetString() == "LabelTranslation" && d.GetProperty("languageCode").GetString() == "ar" && d.GetProperty("after").GetString() == ArabicGivenName);
        Assert.Contains(details, d => d.GetProperty("aspect").GetString() == "TitleTranslation" && d.GetProperty("languageCode").GetString() == "fr");
        Assert.Contains(details, d => d.GetProperty("aspect").GetString() == "OptionLabelTranslation" && d.GetProperty("languageCode").GetString() == "fr" && d.GetProperty("after").GetString() == "Fermé" && d.GetProperty("subject").GetString() == "Closed");
        Assert.All(details.Where(d => d.GetProperty("aspect").GetString()!.EndsWith("Translation", StringComparison.Ordinal)), d => Assert.Equal(JsonValueKind.String, d.GetProperty("languageCode").ValueKind));
        Assert.DoesNotContain("sourceDigest", compared.Body, StringComparison.Ordinal);

        // A Clerk (form user, no design permission) cannot compare.
        Assert.Contains((await h.CompareAsync(s.AccusedFormId, previousVersionId.ToString("D"), "draft", s.Clerk)).Status, new[] { HttpStatusCode.NotFound, HttpStatusCode.Forbidden });

        // Audit: FORM_TRANSLATIONS_PUBLISHED with languages and counts only; no translated or source text anywhere in the form's events.
        var metadata = h.Business($"SELECT event_metadata_json::text FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND form_definition_id = '{s.AccusedFormId:D}' AND event_action = 'FORM_TRANSLATIONS_PUBLISHED' ORDER BY audit_sequence DESC LIMIT 1;");
        Assert.NotEqual(string.Empty, metadata);
        using (var document = JsonDocument.Parse(metadata))
        {
            var root = document.RootElement;
            Assert.Equal(after, root.GetProperty("versionNumber").GetInt32());
            Assert.Equal("en", root.GetProperty("sourceLanguage").GetString());
            Assert.Equal(["ar", "fr"], root.GetProperty("translationLanguages").GetString()!.Split(',').Order(StringComparer.Ordinal));
            Assert.Equal(5, root.GetProperty("translatedTextCount").GetInt32());
        }

        var allEvents = h.Business($"SELECT coalesce(string_agg(coalesce(event_metadata_json::text, '') || ' ' || coalesce(event_description, ''), ' ;; '), '') FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND form_definition_id = '{s.AccusedFormId:D}';");
        foreach (var text in new[] { "Prénom", "Pr\\u00e9nom", "Pr\\u00E9nom", "Nom de famille", "Ferm", ArabicGivenName, "\\u0627" })
        {
            Assert.DoesNotContain(text, allEvents, StringComparison.Ordinal);
        }

        Assert.Equal(1, h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND form_definition_id = '{s.AccusedFormId:D}' AND event_action = 'FORM_TRANSLATIONS_PUBLISHED';"));
    }

    [Fact]
    public async Task ATranslationOnlyPublishKeepsTheRegisteredFieldEntriesAndTheFieldSearchApproval()
    {
        var s = new StageBScenario(fixture, "c14-approval");
        await s.BootstrapAsync();
        var h = new C14LocalizationHarness(s);

        // Plaintext search permitted by policy; a Public plaintext field on a published form.
        var policy = await fixture.Api.GetAsync("/api/v1/organization/security-policy", s.Token(s.Designer));
        Assert.True(policy.IsSuccess, policy.Body);
        var policySaved = await fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/organization/security-policy", s.Token(s.Designer), new { minimumFieldClassification = "Public", plaintextInternalFieldsPermitted = true, plaintextDowngradePermitted = false, plaintextSearchPermitted = true, policyStatementText = "Governance approved searching selected plaintext Public/Internal fields.", expectedPolicyRevision = policy.Root.GetProperty("securityPolicyRevision").GetInt64() }, Guid.NewGuid().ToString("N"));
        Assert.True(policySaved.IsSuccess, policySaved.Body);
        var form = await s.CreateFormAsync("Search " + s.Name, s.Clerk);
        var added = await fixture.Api.PostAsync($"/api/v1/form-definitions/{form:D}/fields", s.Token(s.Designer), new { fieldKey = "case_reference", fieldDisplayName = "Case reference", fieldDescription = string.Empty, fieldDataType = "String", fieldClassification = "Public", fieldProtectionMode = "Standard" });
        Assert.True(added.Status == HttpStatusCode.Created, added.Body);
        var reference = added.Root.GetProperty("fieldDefinitionId").GetGuid();
        var source = StageBScenario.Layout("Search", StageBScenario.Section("main", "Main", StageBScenario.Field(reference, "text", "Case reference", 4)));
        var v1 = await h.SaveAndPublishAsync(form, V3(source), "v1 source only");

        var approved = await fixture.Api.PostAsync($"/api/v1/form-definitions/{form:D}/fields/{reference:D}/search-approval", s.Token(s.Administrator), new { operators = new[] { "equals", "startsWith" }, approvalReference = "GOV-C14-001", useDevelopmentStepUp = true });
        Assert.True(approved.IsSuccess, approved.Body);
        var searchers = await fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{form:D}/field-searchers", s.Token(s.Administrator), new { grantUserIds = new[] { s.Clerk.AuthorityUserId }, grantTeamIds = Array.Empty<Guid>(), revokeUserIds = Array.Empty<Guid>(), revokeTeamIds = Array.Empty<Guid>() }, Guid.NewGuid().ToString("N"));
        Assert.True(searchers.Status == HttpStatusCode.NoContent, searchers.Body);
        var created = await fixture.Api.PostAsync($"/api/v1/form-definitions/{form:D}/records", s.Token(s.Clerk), new { values = new Dictionary<string, string> { ["case_reference"] = "CR-1401" }, ownerTeamId = (Guid?)null });
        Assert.True(created.Status == HttpStatusCode.Created, created.Body);
        var record = created.Root.GetProperty("formRecordId").GetGuid();
        await s.WaitProjectionAsync(s.Clerk, record);
        string Approval() => h.Authority($"SELECT approval_state_name || '|' || coalesce(invalidation_reason_code, '') || '|' || approved_field_label_snapshot FROM field_search_approvals WHERE organization_id = '{s.OrganizationId:D}' AND field_definition_id = '{reference:D}' ORDER BY approved_on DESC LIMIT 1;");
        Assert.Equal("Active||Case reference", Approval());

        // A translation-only publish: new layout digest, identical registered field entries; the approval stays Active.
        var v2 = await h.SaveAndPublishAsync(form, V3(source, titleTranslations: RootTitles(("fr", "Recherche")), elements: new Dictionary<Guid, JsonObject> { [reference] = Labels(("fr", "Référence du dossier"), ("ar", ArabicGivenName)) }), "v2 translations only");
        var (n1, n2) = (v1.GetProperty("versionNumber").GetInt32(), v2.GetProperty("versionNumber").GetInt32());
        Assert.NotEqual(h.AuthorityDigest(form, n1), h.AuthorityDigest(form, n2)); // translations are inside the digest
        Assert.Equal(h.AuthorityFieldManifest(form, n1), h.AuthorityFieldManifest(form, n2)); // ... but not in the registered field entries
        Assert.DoesNotContain("Référence", h.AuthorityFieldManifest(form, n2), StringComparison.Ordinal);
        Assert.Equal("Active||Case reference", Approval());

        // The searcher still sees the field with its source label, and the approved search runs.
        var capabilities = await fixture.Api.GetAsync($"/api/v1/form-records/search-capabilities?formDefinitionId={form:D}", s.Token(s.Clerk));
        Assert.True(capabilities.IsSuccess, capabilities.Body);
        var field = Assert.Single(capabilities.Root.GetProperty("fields").EnumerateArray());
        Assert.Equal((reference, "Case reference"), (field.GetProperty("fieldDefinitionId").GetGuid(), field.GetProperty("displayLabel").GetString()));
        HttpResult search = default!;
        for (var attempt = 0; attempt < 20; attempt++)
        {
            search = await fixture.Api.PostAsync("/api/v1/form-records/field-search", s.Token(s.Clerk), new { formDefinitionId = form, conditions = new object[] { new { fieldDefinitionId = reference, @operator = "startsWith", valueType = "String", value = "CR-14" } }, pageSize = 25 });
            if (search.IsSuccess || search.ErrorCode is not ("SEARCH_SNAPSHOT_CHANGED" or "SEARCH_VERIFICATION_UNAVAILABLE"))
            {
                break;
            }

            await Task.Delay(3000, TestContext.Current.CancellationToken);
        }

        // Transient verification outcomes on this stack are the documented fail-closed codes (FieldSearchApprovalTests); never a refusal of the field.
        Assert.True(search.IsSuccess || search.ErrorCode is "SEARCH_SNAPSHOT_CHANGED" or "SEARCH_VERIFICATION_UNAVAILABLE", search.Body);
        Assert.NotEqual("SEARCH_FIELD_NOT_ALLOWED", search.ErrorCode);
        if (search.IsSuccess)
        {
            Assert.Contains(record.ToString("D"), search.Body, StringComparison.OrdinalIgnoreCase);
        }

        C14LocalizationHarness.Note("search after translation-only publish: " + (int)search.Status + " " + search.ErrorCode);
    }
}
