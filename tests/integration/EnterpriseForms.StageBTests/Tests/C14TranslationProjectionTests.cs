using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;
using static EnterpriseForms.StageBTests.Harness.C14LocalizationHarness;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14 focused Stage B (WP-0 invariant 6, §3.4, §4, §11 "authorization-filtered translation projections; hidden-field metadata
/// protection"; AC-C14-09): translations travel on the element they translate, so the authorized projections that remove an element remove
/// its translations, option translations and languages with it. A share recipient with a partial field scope receives, in the record view
/// and the share editor's edit layout, no label, translation text, option translation or language of a hidden field, option or section, and
/// no designer <c>sourceDigest</c>; record history and the restore preview stay closed to a partial reader. The owner (a form user without
/// design permission) receives the translations without <c>sourceDigest</c>; only design authority sees it. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14TranslationProjectionTests(StageBFixture fixture)
{
    private static readonly HttpStatusCode[] Denied = [HttpStatusCode.NotFound, HttpStatusCode.Forbidden];

    // Hidden texts: family name (in six languages), case status and its options, the related section and its two elements.
    private static readonly string[] FamilyTexts = ["Nom de famille", "Apellido", "Cognome", "Sobrenome", "Familienname", "Фамилия", "姓氏"];
    private static readonly string[] StatusTexts = ["Statut du dossier", "Ouvert", "Fermé", "Liés", "Indirizzi", "Documentos do processo"];
    private static readonly string[] GivenTexts = ["Prénom", ArabicGivenName, HindiGivenName];

    private static async Task<(StageBScenario S, C14LocalizationHarness H, Guid Record, JsonElement Published)> WorkspaceAsync(StageBFixture fixture, string name)
    {
        var s = new StageBScenario(fixture, name);
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C14LocalizationHarness(s);
        var status = await h.OptionIdsAsync(s.AccusedFormId, "case_status");
        var layout = V3(s.AccusedLayout(),
            titleTranslations: RootTitles(("fr", "Accusé"), ("ar", ArabicTitle), ("hi", HindiWithZwj)),
            sections: new Dictionary<string, JsonObject> { ["identity"] = Titles(("fr", "Identité")), ["related"] = Titles(("fr", "Liés")) },
            elements: new Dictionary<Guid, JsonObject>
            {
                [s.AccusedFields["given_name"]] = new JsonObject
                {
                    ["fr"] = new JsonObject { ["label"] = Text("Prénom", DesignerDigest) },
                    ["ar"] = new JsonObject { ["label"] = Text(ArabicGivenName) },
                    ["hi"] = new JsonObject { ["label"] = Text(HindiGivenName) },
                },
                [s.AccusedFields["family_name"]] = Labels(("fr", FamilyTexts[0]), ("es", FamilyTexts[1]), ("it", FamilyTexts[2]), ("pt", FamilyTexts[3]), ("de", FamilyTexts[4]), ("ru", FamilyTexts[5]), ("zh-Hans", FamilyTexts[6])),
                [s.AccusedFields["case_status"]] = Labels(("fr", StatusTexts[0])),
                [s.RelationshipId] = Labels(("it", StatusTexts[4])),
                [s.AccusedFields["case_documents"]] = Labels(("pt", StatusTexts[5])),
            },
            optionTranslations: new Dictionary<Guid, JsonObject> { [s.AccusedFields["case_status"]] = OptionMap((status["open"], "fr", StatusTexts[1]), (status["closed"], "fr", StatusTexts[2])) });
        var published = await h.SaveAndPublishAsync(s.AccusedFormId, layout, "multilingual");
        await h.SetNameTranslationsAsync(s.AccusedFormId, "en", ("fr", "Accusé (fiche)", null));
        return (s, h, await s.CreateAccusedAsync(s.Clerk), published);
    }

    private static void AssertNothingOf(string what, string responseBody, string layoutJson, IEnumerable<string> hiddenTexts, IEnumerable<Guid> hiddenIds, ISet<string> allowedLanguages)
    {
        var strings = Strings(layoutJson);
        foreach (var text in hiddenTexts)
        {
            Assert.False(strings.Contains(text), $"{what}: hidden text '{text}' in the layout");
            Assert.DoesNotContain(text, responseBody, StringComparison.Ordinal);
        }

        foreach (var id in hiddenIds)
        {
            Assert.DoesNotContain(id.ToString("D"), responseBody, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain("sourceDigest", strings);
        Assert.DoesNotContain("optionTranslations", strings);
        Assert.DoesNotContain(DesignerDigest, responseBody, StringComparison.Ordinal);
        var languages = TranslationLanguages(layoutJson);
        Assert.True(languages.IsSubsetOf(allowedLanguages), $"{what}: languages {string.Join(",", languages)} exceed the projection's {string.Join(",", allowedLanguages)}");
    }

    [Fact]
    public async Task APartialShareRecipientGetsNoTranslationLabelLanguageOrDigestOfHiddenFieldsOptionsOrSections()
    {
        var (s, h, record, _) = await WorkspaceAsync(fixture, "c14-projection");
        var exports = new C12ExportHarness(s);
        var status = await h.OptionIdsAsync(s.AccusedFormId, "case_status");
        await exports.ShareAsync(record, s.Reader, ["given_name"]);

        // Record view of a partial reader: the given name's translations, the title and its section; nothing of anything else.
        var view = await s.WaitProjectionAsync(s.Reader, record);
        var layout = view.Root.GetProperty("layoutVersion").GetProperty("layoutJson").GetString()!;
        Assert.False(view.Root.GetProperty("permissions").GetProperty("isCompleteProjection").GetBoolean());
        var strings = Strings(layout);
        Assert.All(GivenTexts, t => Assert.Contains(t, strings));
        Assert.Contains("Identité", strings);
        Assert.Contains("Accusé", strings);
        var hiddenIds = new[] { s.AccusedFields["family_name"], s.AccusedFields["case_status"], status["open"], status["closed"] };
        Assert.DoesNotContain(s.RelationshipId.ToString("D"), strings);
        Assert.DoesNotContain(s.AccusedFields["case_documents"].ToString("D"), strings);
        AssertNothingOf("view", view.Body, layout, FamilyTexts.Concat(StatusTexts), hiddenIds, new HashSet<string>(["fr", "ar", "hi"], StringComparer.Ordinal));

        // The form name is shown, so its translation is too.
        Assert.Equal("Accusé (fiche)", view.Root.GetProperty("formNameTranslations").GetProperty("fr").GetProperty("formDefinitionName").GetString());

        // History and restore preview are closed to a partial reader (no layout, label or translation of any version reaches it).
        Assert.Contains((await fixture.Api.GetAsync($"/api/v1/form-records/{record:D}/versions", s.Token(s.Reader))).Status, Denied);
        Assert.Contains((await fixture.Api.GetAsync($"/api/v1/form-records/{record:D}/versions/1", s.Token(s.Reader))).Status, Denied);
        Assert.Contains((await fixture.Api.GetAsync($"/api/v1/form-records/{record:D}/versions/1/restore-preview", s.Token(s.Reader))).Status, Denied);

        // The form definition itself is not readable by the share recipient (no form permission): no draft, no version layout.
        var definition = await fixture.Api.GetAsync($"/api/v1/form-definitions/{s.AccusedFormId:D}", s.Token(s.Reader));
        Assert.Contains(definition.Status, Denied);
        Assert.Contains((await h.GetNameTranslationsAsync(s.AccusedFormId, s.Reader)).Status, Denied);
    }

    [Fact]
    public async Task AShareEditorsEditLayoutCarriesOnlyItsFieldsTranslations()
    {
        var (s, h, record, _) = await WorkspaceAsync(fixture, "c14-projection-edit");
        var exports = new C12ExportHarness(s);
        var status = await h.OptionIdsAsync(s.AccusedFormId, "case_status");
        await exports.ShareAsync(record, s.Administrator, ["family_name"], role: "Contributor");
        var switched = await fixture.Authority.OperatorAsync(HttpMethod.Post, "/internal/v1/operator/testing/contributor-writes", new { enabled = true });
        Assert.True(switched.IsSuccess, switched.Body);
        try
        {
            HttpResult edit = default!;
            for (var attempt = 0; attempt < 120; attempt++)
            {
                edit = await fixture.Api.GetAsync($"/api/v1/form-records/{record:D}/projection?purpose=edit", s.Token(s.Administrator));
                if (edit.Status != HttpStatusCode.ServiceUnavailable)
                {
                    break;
                }

                await Task.Delay(250, TestContext.Current.CancellationToken);
            }

            Assert.True(edit.IsSuccess, edit.Body);
            Assert.Equal("Edit", edit.Root.GetProperty("layoutPurpose").GetString());
            var layout = edit.Root.GetProperty("layoutVersion").GetProperty("layoutJson").GetString()!;
            var strings = Strings(layout);
            Assert.All(FamilyTexts, t => Assert.Contains(t, strings));
            var hiddenIds = new[] { s.AccusedFields["given_name"], s.AccusedFields["case_status"], status["open"], status["closed"] };
            Assert.DoesNotContain(s.RelationshipId.ToString("D"), strings);
            Assert.DoesNotContain(s.AccusedFields["case_documents"].ToString("D"), strings);
            AssertNothingOf("edit", edit.Body, layout, GivenTexts.Concat(StatusTexts), hiddenIds, new HashSet<string>(["fr", "ar", "hi", "es", "it", "pt", "de", "ru", "zh-Hans"], StringComparer.Ordinal));
            Assert.DoesNotContain("Avery", edit.Body, StringComparison.Ordinal); // the hidden given name's value is not there either
        }
        finally
        {
            Assert.True((await fixture.Authority.OperatorAsync(HttpMethod.Post, "/internal/v1/operator/testing/contributor-writes", new { enabled = (bool?)null })).IsSuccess);
        }
    }

    [Fact]
    public async Task TheOwnerGetsEveryTranslationWithoutDigestsAndOnlyDesignAuthoritySeesSourceDigests()
    {
        var (s, h, record, published) = await WorkspaceAsync(fixture, "c14-projection-owner");
        Assert.Contains(DesignerDigest, published.GetProperty("layoutJson").GetString()!, StringComparison.Ordinal); // the designer's publish response

        // The owner (form user, no design permission): full projection, every language, no digest.
        var view = await s.WaitProjectionAsync(s.Clerk, record);
        var layout = view.Root.GetProperty("layoutVersion").GetProperty("layoutJson").GetString()!;
        Assert.True(view.Root.GetProperty("permissions").GetProperty("isCompleteProjection").GetBoolean());
        var strings = Strings(layout);
        Assert.All(GivenTexts.Concat(FamilyTexts).Concat(StatusTexts), t => Assert.Contains(t, strings));
        Assert.DoesNotContain("sourceDigest", strings);
        Assert.DoesNotContain(DesignerDigest, view.Body, StringComparison.Ordinal);

        // The owner's view of an accepted version (history) carries the translations, never the digest.
        var versions = await fixture.Api.GetAsync($"/api/v1/form-records/{record:D}/versions", s.Token(s.Clerk));
        Assert.True(versions.IsSuccess, versions.Body);
        var revision = versions.Root.GetProperty("versions").EnumerateArray().First().GetProperty("contentRevision").GetInt64();
        var historic = await fixture.Api.GetAsync($"/api/v1/form-records/{record:D}/versions/{revision}", s.Token(s.Clerk));
        Assert.True(historic.IsSuccess, historic.Body);
        var historicLayout = historic.Root.GetProperty("projection").GetProperty("layoutVersion").GetProperty("layoutJson").GetString()!;
        Assert.Contains("Prénom", Strings(historicLayout));
        Assert.DoesNotContain("sourceDigest", Strings(historicLayout));
        Assert.DoesNotContain(DesignerDigest, historic.Body, StringComparison.Ordinal);

        // The form definition: the owner (no design) gets the current version without digests and no draft; the designer gets digests.
        var asUser = await fixture.Api.GetAsync($"/api/v1/form-definitions/{s.AccusedFormId:D}", s.Token(s.Clerk));
        Assert.True(asUser.IsSuccess, asUser.Body);
        Assert.Equal(JsonValueKind.Null, asUser.Root.GetProperty("draft").ValueKind);
        var userLayout = asUser.Root.GetProperty("currentVersion").GetProperty("layoutJson").GetString()!;
        Assert.Contains("Prénom", Strings(userLayout));
        Assert.DoesNotContain("sourceDigest", Strings(userLayout));
        Assert.DoesNotContain(DesignerDigest, asUser.Body, StringComparison.Ordinal);
        var asDesigner = await s.GetFormAsync(s.AccusedFormId);
        Assert.Contains(DesignerDigest, asDesigner.GetProperty("currentVersion").GetProperty("layoutJson").GetString()!, StringComparison.Ordinal);
        Assert.Contains((await h.GetNameTranslationsAsync(s.AccusedFormId, s.Clerk)).Status, Denied); // the name map is design authority only
    }
}
