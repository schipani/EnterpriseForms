using System.Net;
using System.Text.Json.Nodes;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;
using static EnterpriseForms.StageBTests.Harness.C14LocalizationHarness;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14 focused Stage B (WP-0 §3.4 "Serialization and digest", §3.9, §11 "layout integrity (digest registration of a v3 version)";
/// AC-C14-08): a published layout schema version 3 Accused version with Arabic and Devanagari translations (including ZWNJ/ZWJ). The digest the
/// Authority registered (<c>published_form_versions.layout_digest</c>) is the SHA-256 of the server's canonical serialization (the publish
/// response's layout, every non-ASCII character escaped by the pinned encoder); the stored business layout is the same document; and the
/// Authority's own comparison of the business-side digest of the stored layout with its registration — the C13 import approval
/// (<c>ImportRules</c>) — accepts it. A hostile BusinessDb rewrite of a single translation changes that digest, and the Authority refuses
/// the import approval bound to the tampered layout. Translations are inside the registered digest but not verified at record read time until
/// G21 (WP-0 §3.9); that read-time gap is deliberately not asserted here. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14LayoutIntegrityTests(StageBFixture fixture)
{
    [Fact]
    public async Task TheRegisteredDigestOfAV3VersionWithArabicAndDevanagariEqualsTheBusinessDigestAndATamperedTranslationIsRefused()
    {
        var s = new StageBScenario(fixture, "c14-integrity");
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C14LocalizationHarness(s);
        var status = await h.OptionIdsAsync(s.AccusedFormId, "case_status");
        var layout = V3(s.AccusedLayout(),
            titleTranslations: RootTitles(("ar", ArabicTitle), ("hi", HindiWithZwj), ("fr", "Accusé")),
            sections: new Dictionary<string, JsonObject> { ["identity"] = Titles(("ar", ArabicGivenName)) },
            elements: new Dictionary<Guid, JsonObject>
            {
                [s.AccusedFields["given_name"]] = Labels(("ar", ArabicGivenName), ("hi", HindiGivenName), ("zh-Hans", HanGivenName), ("ru", CyrillicGivenName)),
                [s.RelationshipId] = Labels(("ar", ArabicWithZwnj)),
            },
            optionTranslations: new Dictionary<Guid, JsonObject> { [s.AccusedFields["case_status"]] = OptionMap((status["open"], "ar", ArabicOpen), (status["open"], "hi", HindiWithZwj)) });
        var published = await h.SaveAndPublishAsync(s.AccusedFormId, layout, "multilingual v2");
        var canonical = published.GetProperty("layoutJson").GetString()!;
        var number = published.GetProperty("versionNumber").GetInt32();
        var versionId = published.GetProperty("formVersionId").GetGuid();

        // The canonical serialization is pure ASCII (the pinned encoder escapes every non-ASCII character) and still says the same texts.
        Assert.All(canonical, c => Assert.True(c < 0x80, "non-ASCII character in the canonical layout: U+" + ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Contains("\\u0627", canonical, StringComparison.Ordinal);
        Assert.Contains("\\u200D", canonical, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\\u200C", canonical, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ArabicWithZwnj, (string)Element(canonical, s.RelationshipId)["translations"]!["ar"]!["label"]!["text"]!);

        // The Authority registered exactly SHA-256(canonical); the business stored the same document; the registration is complete.
        Assert.Equal(Sha256Hex(canonical), h.AuthorityDigest(s.AccusedFormId, number));
        Assert.Equal("t", h.Business($"SELECT CASE WHEN layout_json = {Dollar(canonical)}::jsonb AND layout_schema_version = 3 THEN 't' ELSE 'f' END FROM form_versions WHERE form_version_id = '{versionId:D}';"));
        var registration = await fixture.Api.GetAsync($"/api/v1/form-definitions/{s.AccusedFormId:D}/authority-registration", s.Token(s.Designer));
        Assert.True(registration.IsSuccess, registration.Body);
        Assert.Equal(("Registered", number), (registration.Root.GetProperty("registrationState").GetString(), registration.Root.GetProperty("registeredVersionNumber").GetInt32()));

        // The Authority compares the business-side digest of the stored layout with its registration when it approves an import: accepted.
        var imports = new C13ImportHarness(s);
        await imports.GrantImporterAsync(s.AccusedFormId, s.Clerk);
        var session = await imports.SessionAsync(s.Clerk);
        var approved = await imports.ApprovedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(1, "Multilingual"), C13ImportHarness.AccusedCsvMapping());
        Assert.NotEqual(string.Empty, imports.AuthorizationId(approved));

        // A hostile administrator rewrites one Arabic translation in the stored version: the digest no longer matches, the approval is refused.
        imports.HostileSql($"UPDATE form_versions SET layout_json = jsonb_set(layout_json, '{{titleTranslations,ar,text}}', to_jsonb({Dollar("مزور")}::text)) WHERE form_version_id = '{versionId:D}';", "form_versions");
        Assert.NotEqual(Sha256Hex(canonical), Sha256Hex(h.StoredLayout(versionId))); // sanity: the stored document changed
        var (job, dryRun) = await imports.PreparedAsync(s.Clerk, session, s.AccusedFormId, C13ImportHarness.Rows(1, "Tampered"), C13ImportHarness.AccusedCsvMapping());
        if (dryRun.IsSuccess)
        {
            var refused = await imports.ApproveAsync(s.Clerk, session, job);
            Assert.False(refused.IsSuccess, "an import bound to a tampered layout was approved: " + refused.Body);
            AssertNoExceptionText(refused.Body);
        }

        Assert.Equal(string.Empty, imports.AuthorizationId(job));
        Assert.Equal(Sha256Hex(canonical), h.AuthorityDigest(s.AccusedFormId, number)); // the Authority's registration is unchanged
        C14LocalizationHarness.Note("tampered import: dry run " + (int)dryRun.Status + " " + dryRun.ErrorCode);
        Assert.NotEqual(HttpStatusCode.InternalServerError, dryRun.Status);
    }
}
