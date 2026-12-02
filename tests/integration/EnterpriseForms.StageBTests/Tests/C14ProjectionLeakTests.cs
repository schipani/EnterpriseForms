using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;
using static EnterpriseForms.StageBTests.Harness.C14LocalizationHarness;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14 focused Stage B (WP-0 invariant 6, §3.4, §3.5, §4; AC-C14-09) for the three surfaces §17 left without a specific leak test:
/// the <b>search builder</b> (<c>GET /api/v1/form-records/search-capabilities</c>), the <b>comparison page</b>
/// (<c>GET /api/v1/form-definitions/{id}/versions/compare</c>, with the publish impact it shares its data with) and the <b>sharing-scope
/// dialog</b> (the manager's own record projection it builds its field list from, the share list, one share's details and its effective
/// scope). Each form carries designer translations (with a designer <c>sourceDigest</c>) on every field, option and section, so a leak of
/// any hidden item would show as a translation text, a translation language, an id or the digest. A caller sees no translation key, text,
/// language or digest of a field, option or section outside its authority; <c>sourceDigest</c> appears in no response of these surfaces
/// (the comparison is a designer response, and still carries none). Release-testing only (C-131): the orchestrator runs this class.
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14ProjectionLeakTests(StageBFixture fixture)
{
    private static readonly HttpStatusCode[] Denied = [HttpStatusCode.NotFound, HttpStatusCode.Forbidden];

    private static readonly string[] TranslationProperties = ["translations", "titleTranslations", "optionTranslations", "sourceDigest", "sourceLanguage"];

    /// <summary>Asserts a response body carries none of the texts, ids, translation property names or the designer digest.</summary>
    private static void AssertNothingOf(string what, HttpResult response, IEnumerable<string> hiddenTexts, IEnumerable<Guid> hiddenIds, bool allowTranslationProperties = false)
    {
        var strings = response.Body.Length == 0 ? [] : Strings(response.Body);
        foreach (var text in hiddenTexts)
        {
            Assert.False(strings.Contains(text) || response.Body.Contains(text, StringComparison.Ordinal), $"{what}: hidden text '{text}' in {response.Body}");
        }

        foreach (var id in hiddenIds)
        {
            Assert.False(response.Body.Contains(id.ToString("D"), StringComparison.OrdinalIgnoreCase), $"{what}: hidden id {id:D} in {response.Body}");
        }

        Assert.DoesNotContain(DesignerDigest, response.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("sourceDigest", strings);
        if (!allowTranslationProperties)
        {
            foreach (var property in TranslationProperties)
            {
                Assert.False(strings.Contains(property), $"{what}: translation property '{property}' in {response.Body}");
            }
        }

        AssertNoExceptionText(response.Body);
    }

    // ------------------------------------------------------------------ search builder

    private sealed record SearchForm(StageBScenario S, Guid FormId, Guid Reference, Guid Count, Guid Status, Guid Open, Guid Closed, Guid Note);

    // Translations of every element of the search form; only the reference field is ever approved for search.
    private static readonly string[] ReferenceTexts = ["Référence du dossier", "Numéro de référence"];
    private static readonly string[] HiddenSearchTexts = ["Nombre de pièces", "Exhibit count", "Statut du dossier", "Case status", "Ouvert", "Fermé", "Abierto", "Note confidentielle", "Case note", "Recherche", "Principal"];

    private async Task<SearchForm> SearchFormAsync(string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        var current = await fixture.Api.GetAsync("/api/v1/organization/security-policy", s.Token(s.Designer));
        Assert.True(current.IsSuccess, current.Body);
        var policy = await fixture.Api.SendAsync(HttpMethod.Put, "/api/v1/organization/security-policy", s.Token(s.Designer), new
        {
            minimumFieldClassification = "Public", plaintextInternalFieldsPermitted = true, plaintextDowngradePermitted = false, plaintextSearchPermitted = true,
            policyStatementText = "Governance approved searching selected plaintext Public/Internal fields.", expectedPolicyRevision = current.Root.GetProperty("securityPolicyRevision").GetInt64(),
        }, Guid.NewGuid().ToString("N"));
        Assert.True(policy.IsSuccess, policy.Body);

        var formId = await s.CreateFormAsync("C14 search " + s.Name, s.Clerk);
        async Task<JsonElement> FieldAsync(string key, string label, string type, string classification, string protection, object? options = null)
        {
            var added = await fixture.Api.PostAsync($"/api/v1/form-definitions/{formId:D}/fields", s.Token(s.Designer), new { fieldKey = key, fieldDisplayName = label, fieldDescription = string.Empty, fieldDataType = type, options, fieldClassification = classification, fieldProtectionMode = protection });
            Assert.True(added.Status == HttpStatusCode.Created, $"add {key}: " + added.Body);
            return added.Root.Clone();
        }

        var reference = (await FieldAsync("case_reference", "Case reference", "String", "Public", "Standard")).GetProperty("fieldDefinitionId").GetGuid();
        var count = (await FieldAsync("exhibit_count", "Exhibit count", "Integer", "Internal", "Standard")).GetProperty("fieldDefinitionId").GetGuid();
        var status = await FieldAsync("case_status", "Case status", "Option", "Internal", "Standard", new[] { new { optionKey = "open", optionDisplayText = "Open" }, new { optionKey = "closed", optionDisplayText = "Closed" } });
        var statusId = status.GetProperty("fieldDefinitionId").GetGuid();
        var options = status.GetProperty("options").EnumerateArray().ToDictionary(o => o.GetProperty("optionKey").GetString()!, o => o.GetProperty("fieldOptionId").GetGuid());
        var note = (await FieldAsync("case_note", "Case note", "String", "Confidential", "ApplicationEncrypted")).GetProperty("fieldDefinitionId").GetGuid();

        var source = StageBScenario.Layout("Search", StageBScenario.Section("main", "Main",
            StageBScenario.Field(reference, "text", "Case reference", 2),
            StageBScenario.Field(count, "number", "Exhibit count", 2),
            StageBScenario.Field(statusId, "select", "Case status", 2),
            StageBScenario.Field(note, "textarea", "Case note", 4)));
        var h = new C14LocalizationHarness(s);
        await h.SaveAndPublishAsync(formId, V3(source,
            titleTranslations: RootTitles(("fr", "Recherche")),
            sections: new Dictionary<string, JsonObject> { ["main"] = Titles(("fr", "Principal")) },
            elements: new Dictionary<Guid, JsonObject>
            {
                [reference] = new JsonObject { ["fr"] = new JsonObject { ["label"] = Text(ReferenceTexts[0], DesignerDigest), ["helpText"] = Text(ReferenceTexts[1]) } },
                [count] = new JsonObject { ["fr"] = new JsonObject { ["label"] = Text("Nombre de pièces", DesignerDigest) }, ["ar"] = new JsonObject { ["label"] = Text(ArabicTitle) } },
                [statusId] = Labels(("fr", "Statut du dossier"), ("hi", HindiGivenName)),
                [note] = Labels(("fr", "Note confidentielle")),
            },
            optionTranslations: new Dictionary<Guid, JsonObject> { [statusId] = OptionMap((options["open"], "fr", "Ouvert"), (options["open"], "es", "Abierto"), (options["closed"], "fr", "Fermé")) }), "multilingual search form");
        return new SearchForm(s, formId, reference, count, statusId, options["open"], options["closed"], note);
    }

    [Fact]
    public async Task TheSearchBuilderOffersASearcherNoTranslationLabelLanguageOrIdOfAFieldOrOptionItMayNotSearch()
    {
        var w = await SearchFormAsync("c14-leak-search");
        var s = w.S;

        // A security administrator approves the reference field only and grants the clerk search permission on the form.
        var approved = await fixture.Api.PostAsync($"/api/v1/form-definitions/{w.FormId:D}/fields/{w.Reference:D}/search-approval", s.Token(s.Administrator), new { operators = new[] { "equals", "startsWith" }, approvalReference = "C14-LEAK-001", useDevelopmentStepUp = true });
        Assert.True(approved.IsSuccess, approved.Body);
        var granted = await fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{w.FormId:D}/field-searchers", s.Token(s.Administrator), new { grantUserIds = new[] { s.Clerk.AuthorityUserId }, grantTeamIds = Array.Empty<Guid>(), revokeUserIds = Array.Empty<Guid>(), revokeTeamIds = Array.Empty<Guid>() }, Guid.NewGuid().ToString("N"));
        Assert.True(granted.Status == HttpStatusCode.NoContent, granted.Body);

        // The searcher's builder: the reference field with its registered source label, nothing of the other fields, options or sections.
        var clerk = await fixture.Api.GetAsync($"/api/v1/form-records/search-capabilities?formDefinitionId={w.FormId:D}", s.Token(s.Clerk));
        Assert.True(clerk.IsSuccess, clerk.Body);
        var field = Assert.Single(clerk.Root.GetProperty("fields").EnumerateArray());
        Assert.Equal(w.Reference, field.GetProperty("fieldDefinitionId").GetGuid());
        Assert.Equal("Case reference", field.GetProperty("displayLabel").GetString()); // the Authority's registered source label (§1)
        Assert.Empty(clerk.Root.GetProperty("notSearchableFields").EnumerateArray()); // a searcher who is not a designer learns of no other field
        AssertNothingOf("search builder (searcher)", clerk, HiddenSearchTexts.Concat(ReferenceTexts), [w.Count, w.Status, w.Open, w.Closed, w.Note]);

        // A form user without search permission: no field at all, and nothing of any translation.
        var reader = await fixture.Api.GetAsync($"/api/v1/form-records/search-capabilities?formDefinitionId={w.FormId:D}", s.Token(s.Reader));
        if (reader.IsSuccess)
        {
            Assert.Empty(reader.Root.GetProperty("fields").EnumerateArray());
            Assert.Empty(reader.Root.GetProperty("notSearchableFields").EnumerateArray());
        }
        else
        {
            Assert.Contains(reader.Status, Denied.Append(HttpStatusCode.UnprocessableEntity));
        }

        AssertNothingOf("search builder (no permission)", reader, HiddenSearchTexts.Concat(ReferenceTexts), [w.Reference, w.Count, w.Status, w.Open, w.Closed, w.Note]);

        // The designer (search configuration authority) sees the not-searchable fields by their source labels; still no translation or digest.
        var designer = await fixture.Api.GetAsync($"/api/v1/form-records/search-capabilities?formDefinitionId={w.FormId:D}", s.Token(s.Designer));
        Assert.True(designer.IsSuccess, designer.Body);
        AssertNothingOf("search builder (designer)", designer, ["Nombre de pièces", "Statut du dossier", "Ouvert", "Fermé", "Abierto", "Note confidentielle", "Recherche", "Principal", ArabicTitle, HindiGivenName, .. ReferenceTexts], []);
    }

    // ------------------------------------------------------------------ comparison page

    private static readonly string[] AccusedTranslations = ["Accusé", "Identité", "Prénom", "Nom de famille", "Apellido", "Statut du dossier", "Ouvert", "Fermé", "Indirizzi", "Documentos do processo", ArabicGivenName, HindiGivenName];

    private static async Task<(StageBScenario S, C14LocalizationHarness H, Guid V1, Guid V2, Dictionary<string, Guid> Status)> AccusedWorkspaceAsync(StageBFixture fixture, string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C14LocalizationHarness(s);
        var status = await h.OptionIdsAsync(s.AccusedFormId, "case_status");
        var v1 = (await s.GetFormAsync(s.AccusedFormId)).GetProperty("summary").GetProperty("currentFormVersionId").GetGuid();
        var published = await h.SaveAndPublishAsync(s.AccusedFormId, V3(s.AccusedLayout(),
            titleTranslations: RootTitles(("fr", "Accusé")),
            sections: new Dictionary<string, JsonObject> { ["identity"] = Titles(("fr", "Identité")) },
            elements: new Dictionary<Guid, JsonObject>
            {
                [s.AccusedFields["given_name"]] = new JsonObject { ["fr"] = new JsonObject { ["label"] = Text("Prénom", DesignerDigest) }, ["ar"] = new JsonObject { ["label"] = Text(ArabicGivenName) }, ["hi"] = new JsonObject { ["label"] = Text(HindiGivenName) } },
                [s.AccusedFields["family_name"]] = Labels(("fr", "Nom de famille"), ("es", "Apellido")),
                [s.AccusedFields["case_status"]] = Labels(("fr", "Statut du dossier")),
                [s.RelationshipId] = Labels(("it", "Indirizzi")),
                [s.AccusedFields["case_documents"]] = Labels(("pt", "Documentos do processo")),
            },
            optionTranslations: new Dictionary<Guid, JsonObject> { [s.AccusedFields["case_status"]] = OptionMap((status["open"], "fr", "Ouvert"), (status["closed"], "fr", "Fermé")) }), "multilingual");
        return (s, h, v1, published.GetProperty("formVersionId").GetGuid(), status);
    }

    [Fact]
    public async Task TheComparisonPageIsDesignAuthorityOnlyAndCarriesNoSourceDigestEvenForTheDesigner()
    {
        var (s, h, v1, v2, status) = await AccusedWorkspaceAsync(fixture, "c14-leak-compare");
        var record = await s.CreateAccusedAsync(s.Clerk);
        await new C12ExportHarness(s).ShareAsync(record, s.Reader, ["given_name"]);

        // The designer's comparison shows the translation changes by language, never a digest.
        var designer = await h.CompareAsync(s.AccusedFormId, v1.ToString("D"), v2.ToString("D"));
        Assert.True(designer.IsSuccess, designer.Body);
        Assert.Contains("Prénom", Strings(designer.Body));
        Assert.Contains("Ouvert", Strings(designer.Body));
        AssertNothingOf("comparison (designer)", designer, [], [], allowTranslationProperties: true);

        // The record owner (form user without design), a partial share reader and the organization administrator: refused, nothing disclosed.
        foreach (var (who, user) in new[] { ("owner", s.Clerk), ("share reader", s.Reader), ("administrator", s.Administrator) })
        {
            foreach (var (from, to) in new[] { (v1.ToString("D"), v2.ToString("D")), (v2.ToString("D"), "draft") })
            {
                var compared = await h.CompareAsync(s.AccusedFormId, from, to, user);
                Assert.True(Denied.Contains(compared.Status), $"{who} compare {from}->{to}: {(int)compared.Status} {compared.Body}");
                AssertNothingOf($"comparison ({who})", compared, AccusedTranslations, [s.AccusedFields["family_name"], s.AccusedFields["case_status"], status["open"], status["closed"], v1, v2]);
            }

            var impact = await h.ImpactAsync(s.AccusedFormId, await s.CurrentDraftRevisionAsync(s.AccusedFormId), user);
            Assert.True(Denied.Contains(impact.Status), $"{who} publish impact: {(int)impact.Status} {impact.Body}");
            AssertNothingOf($"publish impact ({who})", impact, AccusedTranslations, [s.AccusedFields["family_name"], s.AccusedFields["case_status"], status["open"], status["closed"]]);
        }

        // Every refusal is the same answer as for a form that does not exist (no existence or translation signal).
        var missing = await h.CompareAsync(Guid.CreateVersion7(), v1.ToString("D"), v2.ToString("D"), s.Clerk);
        var hidden = await h.CompareAsync(s.AccusedFormId, v1.ToString("D"), v2.ToString("D"), s.Clerk);
        Assert.Equal((missing.Status, missing.ErrorCode), (hidden.Status, hidden.ErrorCode));
    }

    // ------------------------------------------------------------------ sharing-scope dialog

    [Fact]
    public async Task TheSharingScopeDialogShowsAManagerNoTranslationOfAFieldOptionOrSectionOutsideItsScope()
    {
        var (s, _, _, _, status) = await AccusedWorkspaceAsync(fixture, "c14-leak-sharing");
        var record = await s.CreateAccusedAsync(s.Clerk);
        var exports = new C12ExportHarness(s);
        var manager = await exports.ShareAsync(record, s.Reader, ["given_name"], role: "Manager");
        await exports.ShareAsync(record, s.Administrator, ["family_name", "case_status"]); // another share over fields the manager cannot see
        await s.WaitProjectionAsync(s.Reader, record, TimeSpan.FromSeconds(40));
        var created = await fixture.Api.PostAsync($"/api/v1/form-records/{record:D}/shares", s.Token(s.Reader), new
        {
            useDevelopmentStepUp = true, recipientUserId = s.DesignerOnly.AuthorityUserId, recipientTeamId = (Guid?)null, recipientRole = "Reader", fieldKeys = new[] { "given_name" },
            shareExpiresOn = (DateTimeOffset?)null, parentRecordShareId = manager,
        });
        Assert.True(created.IsSuccess, created.Body); // the manager delegates within its own scope
        await s.WaitGateReadyAsync(TimeSpan.FromSeconds(40));
        var delegated = created.Root.GetProperty("recordShareId").GetGuid();
        var hiddenTexts = AccusedTranslations.Except(["Accusé", "Identité", "Prénom", ArabicGivenName, HindiGivenName]).ToList();
        var hiddenIds = new[] { s.AccusedFields["family_name"], s.AccusedFields["case_status"], status["open"], status["closed"], s.RelationshipId, s.AccusedFields["case_documents"] };

        // The dialog's field list comes from the manager's own projection: only its scope's translations and languages.
        var projection = await s.WaitProjectionAsync(s.Reader, record, TimeSpan.FromSeconds(40));
        var layout = projection.Root.GetProperty("layoutVersion").GetProperty("layoutJson").GetString()!;
        Assert.Contains("Prénom", Strings(layout));
        Assert.True(TranslationLanguages(layout).IsSubsetOf(new HashSet<string>(["fr", "ar", "hi"], StringComparer.Ordinal)), string.Join(",", TranslationLanguages(layout)));
        AssertNothingOf("dialog projection", projection, hiddenTexts, hiddenIds, allowTranslationProperties: true);
        Assert.DoesNotContain("sourceDigest", Strings(layout));

        // The share list, one share's details and its effective scope carry field keys and ids only: no label, translation, language or digest.
        var list = await fixture.Api.GetAsync($"/api/v1/form-records/{record:D}/shares", s.Token(s.Reader));
        Assert.True(list.IsSuccess, list.Body);
        AssertNothingOf("share list", list, AccusedTranslations.Concat(["Given name", "Family name", "Case status"]), [status["open"], status["closed"]]);
        foreach (var share in new[] { delegated, manager })
        {
            var details = await fixture.Api.GetAsync($"/api/v1/form-records/{record:D}/shares/{share:D}", s.Token(s.Reader));
            if (share == delegated)
            {
                Assert.True(details.IsSuccess, details.Body);
            }

            AssertNothingOf("share details", details, AccusedTranslations.Concat(["Given name", "Family name", "Case status"]), hiddenIds);
            var scope = await fixture.Api.GetAsync($"/api/v1/form-records/{record:D}/shares/{share:D}/effective-scope", s.Token(s.Reader));
            if (share == delegated)
            {
                Assert.True(scope.IsSuccess, scope.Body);
            }

            AssertNothingOf("effective scope", scope, AccusedTranslations.Concat(["Given name", "Family name", "Case status"]), hiddenIds);
        }

        // The delegated recipient's own dialog source (a Reader cannot share, but its projection is what any share dialog would offer it).
        var recipient = await s.WaitProjectionAsync(s.DesignerOnly, record, TimeSpan.FromSeconds(40));
        AssertNothingOf("delegated projection", recipient, hiddenTexts, hiddenIds, allowTranslationProperties: true);
        Assert.Contains((await fixture.Api.GetAsync($"/api/v1/form-records/{record:D}/shares", s.Token(s.DesignerOnly))).Status, Denied);
    }
}
