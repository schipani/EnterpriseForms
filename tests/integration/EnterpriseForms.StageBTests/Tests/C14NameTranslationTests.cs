using System.Globalization;
using System.Net;
using System.Text.Json;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;
using static EnterpriseForms.StageBTests.Harness.C14LocalizationHarness;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14 focused Stage B (WP-0 §3.5, §11; AC-C14-19): the form-name translation map
/// <c>GET/PUT /api/v1/form-definitions/{id}/name-translations</c> on the real stack. Design authority only (404 for a form user, a share
/// recipient and another organization); one aggregate token as ETag (<c>If-Match</c> required: 428 <c>NAME_TRANSLATIONS_ETAG_REQUIRED</c>
/// when missing, 412 <c>NAME_TRANSLATIONS_STALE</c> when stale or weak); validation reasons; removal is soft and a re-added language is a new
/// row; source-changed flags after a rename; a change of the name source language keeps every row; each change audited as
/// <c>FORM_DEFINITION_TRANSLATIONS_UPDATED</c> with language codes only. Read surfaces (catalog, record list, record view, notifications)
/// carry <c>formNameTranslations</c> only beside a form name the caller is shown. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14NameTranslationTests(StageBFixture fixture)
{
    private static readonly HttpStatusCode[] Denied = [HttpStatusCode.NotFound, HttpStatusCode.Forbidden];

    private static List<string> Languages(HttpResult map) => map.Root.GetProperty("translations").EnumerateArray().Select(t => t.GetProperty("languageCode").GetString()!).ToList();

    private static JsonElement Entry(HttpResult map, string language) => map.Root.GetProperty("translations").EnumerateArray().Single(t => t.GetProperty("languageCode").GetString() == language);

    [Fact]
    public async Task TheMapNeedsDesignAuthorityAndTheAggregateTokenRemovesSoftlyAndIsAuditedWithCodesOnly()
    {
        var s = new StageBScenario(fixture, "c14-names");
        await s.BootstrapAsync();
        var h = new C14LocalizationHarness(s);
        var form = await s.CreateFormAsync("Intake " + s.Name, s.Clerk);
        var where = $"form_definition_id = '{form:D}'";
        int Audits() => h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND {where} AND event_action = 'FORM_DEFINITION_TRANSLATIONS_UPDATED';");

        var initial = await h.GetNameTranslationsAsync(form, s.Designer);
        Assert.True(initial.IsSuccess, initial.Body);
        Assert.Equal(("en", 1L), (initial.Root.GetProperty("nameSourceLanguage").GetString(), initial.Root.GetProperty("nameTranslationsRevision").GetInt64()));
        Assert.Empty(Languages(initial));
        Assert.Matches("^[0-9a-f]{64}$", initial.Root.GetProperty("sourceDigest").GetString());

        // Design authority only: a form user, a member without grants and another organization's designer get 404; nothing changes.
        foreach (var user in new[] { s.Clerk, s.Reader })
        {
            Assert.Contains((await h.GetNameTranslationsAsync(form, user)).Status, Denied);
            Assert.Contains((await h.PutNameTranslationsAsync(form, user, "\"1\"", "en", ("fr", "Accueil", null))).Status, Denied);
        }

        var other = new StageBScenario(fixture, "c14-names-other");
        await other.BootstrapAsync();
        Assert.Contains((await fixture.Api.GetAsync($"/api/v1/form-definitions/{form:D}/name-translations", other.Token(other.Designer))).Status, Denied);
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM form_definition_translations WHERE {where};"));

        // The aggregate token: required (428), current (412 when stale or weak).
        var missing = AssertProblem(await h.PutNameTranslationsAsync(form, s.Designer, null, "en", ("fr", "Accueil", null)), (HttpStatusCode)428, "PRECONDITION_REQUIRED", "NAME_TRANSLATIONS_ETAG_REQUIRED");
        Assert.True(missing.TryGetProperty("correlation_id", out _), "no correlation id");
        AssertProblem(await h.PutNameTranslationsAsync(form, s.Designer, "\"7\"", "en", ("fr", "Accueil", null)), HttpStatusCode.PreconditionFailed, "PRECONDITION_FAILED", "NAME_TRANSLATIONS_STALE");
        AssertProblem(await h.PutNameTranslationsAsync(form, s.Designer, "W/\"1\"", "en", ("fr", "Accueil", null)), HttpStatusCode.PreconditionFailed, "PRECONDITION_FAILED", "NAME_TRANSLATIONS_STALE");

        // Validation reasons (nothing stored).
        AssertProblem(await h.PutNameTranslationsAsync(form, s.Designer, "\"1\"", "en", ("xx", "Unknown", null)), HttpStatusCode.UnprocessableEntity, "INVALID_REQUEST", "TRANSLATION_LANGUAGE_UNSUPPORTED");
        var duplicate = AssertProblem(await h.PutNameTranslationsAsync(form, s.Designer, "\"1\"", "en", ("fr", "Accueil", null), ("fr", "Entrée", null)), HttpStatusCode.UnprocessableEntity, "INVALID_REQUEST", "TRANSLATION_LANGUAGE_DUPLICATE");
        Assert.Equal("fr", ReasonParameter(duplicate, "languageCode").GetString());
        var inSource = AssertProblem(await h.PutNameTranslationsAsync(form, s.Designer, "\"1\"", "en", ("en", "Intake twice", null)), HttpStatusCode.UnprocessableEntity, "INVALID_REQUEST", "TRANSLATION_IN_SOURCE_LANGUAGE");
        Assert.Equal("en", ReasonParameter(inSource, "languageCode").GetString());
        AssertProblem(await h.PutNameTranslationsAsync(form, s.Designer, "\"1\"", "en", ("ar", ArabicTitle + "‮", null)), HttpStatusCode.UnprocessableEntity, "INVALID_REQUEST", "TRANSLATED_NAME_INVALID");
        AssertProblem(await h.PutNameTranslationsAsync(form, s.Designer, "\"1\"", "en", ("fr", "Accueil\tbis", null)), HttpStatusCode.UnprocessableEntity, "INVALID_REQUEST", "TRANSLATED_NAME_INVALID"); // R-BF-10: "<" is allowed, as in the source name; a tab is not
        AssertProblem(await h.PutNameTranslationsAsync(form, s.Designer, "\"1\"", "fr-CA"), HttpStatusCode.UnprocessableEntity, "INVALID_REQUEST", "NAME_SOURCE_LANGUAGE_UNSUPPORTED");
        Assert.Equal(0, h.BusinessCount($"SELECT count(*) FROM form_definition_translations WHERE {where};"));
        Assert.Equal(0, Audits());

        // Three languages (Arabic with ZWNJ, Hindi with ZWJ); the token advances; catalog order.
        var three = await h.PutNameTranslationsAsync(form, s.Designer, "\"1\"", "en", ("hi", HindiWithZwj, null), ("fr", "Accueil", "Formulaire d'accueil"), ("ar", ArabicWithZwnj, null));
        Assert.True(three.IsSuccess, three.Body);
        Assert.Equal(2L, three.Root.GetProperty("nameTranslationsRevision").GetInt64());
        Assert.Equal(["fr", "ar", "hi"], Languages(three));
        Assert.Equal(ArabicWithZwnj, Entry(three, "ar").GetProperty("formDefinitionName").GetString());
        Assert.False(Entry(three, "fr").GetProperty("sourceChanged").GetBoolean());
        AssertProblem(await h.PutNameTranslationsAsync(form, s.Designer, "\"1\"", "en", ("fr", "Accueil", null)), HttpStatusCode.PreconditionFailed, "PRECONDITION_FAILED", "NAME_TRANSLATIONS_STALE"); // the old token is stale now

        // Re-sending the same map changes nothing (no revision, no audit).
        var same = await h.PutNameTranslationsAsync(form, s.Designer, NameETag(three), "en", ("fr", "Accueil", "Formulaire d'accueil"), ("ar", ArabicWithZwnj, null), ("hi", HindiWithZwj, null));
        Assert.True(same.IsSuccess, same.Body);
        Assert.Equal(2L, same.Root.GetProperty("nameTranslationsRevision").GetInt64());
        Assert.Equal(1, Audits());

        // Soft removal: ar and hi leave the map but stay as removed rows; a re-added Arabic name is a new row.
        var removed = await h.PutNameTranslationsAsync(form, s.Designer, NameETag(three), "en", ("fr", "Accueil", "Formulaire d'accueil"));
        Assert.True(removed.IsSuccess, removed.Body);
        Assert.Equal(["fr"], Languages(removed));
        Assert.Equal("ar:1:1,fr:1:0,hi:1:1", h.Business($"SELECT string_agg(language_code || ':' || n || ':' || r, ',' ORDER BY language_code) FROM (SELECT language_code, count(*) n, count(translation_removed_on) r FROM form_definition_translations WHERE {where} GROUP BY language_code) x;"));
        var readded = await h.PutNameTranslationsAsync(form, s.Designer, NameETag(removed), "en", ("fr", "Accueil", "Formulaire d'accueil"), ("ar", ArabicTitle, null));
        Assert.True(readded.IsSuccess, readded.Body);
        Assert.Equal(["fr", "ar"], Languages(readded));
        Assert.Equal("ar:2:1,fr:1:0,hi:1:1", h.Business($"SELECT string_agg(language_code || ':' || n || ':' || r, ',' ORDER BY language_code) FROM (SELECT language_code, count(*) n, count(translation_removed_on) r FROM form_definition_translations WHERE {where} GROUP BY language_code) x;"));

        // A rename flags every entry as source-changed (kept, not cleared).
        var detail = await s.GetFormAsync(form);
        var renamed = await fixture.Api.PatchAsync($"/api/v1/form-definitions/{form:D}", s.Token(s.Designer), new { formDefinitionName = "Admissions " + s.Name, expectedFormDefinitionRevision = detail.GetProperty("summary").GetProperty("formDefinitionRevision").GetInt64() });
        Assert.True(renamed.IsSuccess, renamed.Body);
        var afterRename = await h.GetNameTranslationsAsync(form, s.Designer);
        Assert.All(afterRename.Root.GetProperty("translations").EnumerateArray(), t => Assert.True(t.GetProperty("sourceChanged").GetBoolean(), t.GetRawText()));
        Assert.Equal("Accueil", Entry(afterRename, "fr").GetProperty("formDefinitionName").GetString());

        // A change of the name source language keeps every row; an entry in the new source language is reported as such.
        var french = await h.PutNameTranslationsAsync(form, s.Designer, NameETag(afterRename), "fr", ("fr", "Accueil", "Formulaire d'accueil"), ("ar", ArabicTitle, null));
        Assert.True(french.IsSuccess, french.Body);
        Assert.Equal("fr", french.Root.GetProperty("nameSourceLanguage").GetString());
        Assert.True(Entry(french, "fr").GetProperty("sameAsSource").GetBoolean());
        Assert.Equal("fr|5", h.Business($"SELECT name_source_language_code || '|' || name_translations_revision FROM form_definitions WHERE {where};"));
        Assert.Equal(4, h.BusinessCount($"SELECT count(*) FROM form_definition_translations WHERE {where};"));
        var summary = (await fixture.Api.GetAsync("/api/v1/form-definitions", s.Token(s.Clerk))).Root.EnumerateArray().Single(f => f.GetProperty("formDefinitionId").GetGuid() == form);
        Assert.Equal("fr", summary.GetProperty("formNameSourceLanguage").GetString());
        Assert.False(summary.GetProperty("formNameTranslations").TryGetProperty("fr", out _), "a row in the source language is not shown: " + summary.GetRawText());

        // Audit: one event per change, language codes and the token only, never a name.
        Assert.Equal(4, Audits());
        var metadata = h.Business($"SELECT string_agg(event_metadata_json::text || ' ' || coalesce(event_description, ''), ' ;; ' ORDER BY audit_sequence) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND {where} AND event_action = 'FORM_DEFINITION_TRANSLATIONS_UPDATED';");
        foreach (var text in new[] { "Accueil", "Formulaire", ArabicTitle, ArabicWithZwnj, HindiWithZwj, "\\u0627", "\\u0915" })
        {
            Assert.DoesNotContain(text, metadata, StringComparison.Ordinal);
        }

        var last = JsonDocument.Parse(h.Business($"SELECT event_metadata_json::text FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND {where} AND event_action = 'FORM_DEFINITION_TRANSLATIONS_UPDATED' ORDER BY audit_sequence DESC LIMIT 1;")).RootElement;
        Assert.Equal(("en", "fr", 5L), (last.GetProperty("previousNameSourceLanguage").GetString(), last.GetProperty("nameSourceLanguage").GetString(), last.GetProperty("nameTranslationsRevision").GetInt64()));
        var first = JsonDocument.Parse(h.Business($"SELECT event_metadata_json::text FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND {where} AND event_action = 'FORM_DEFINITION_TRANSLATIONS_UPDATED' ORDER BY audit_sequence LIMIT 1;")).RootElement;
        Assert.Equal("fr,ar,hi", first.GetProperty("languagesAdded").GetString());
    }

    [Fact]
    public async Task FormNameTranslationsAppearOnReadSurfacesOnlyBesideAFormNameTheCallerIsShown()
    {
        var s = new StageBScenario(fixture, "c14-name-surfaces");
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C14LocalizationHarness(s);
        await h.SetNameTranslationsAsync(s.AccusedFormId, "en", ("fr", "Accusé (fiche)", "Fiche synthétique"), ("ar", ArabicTitle, null));
        var hidden = await s.CreateFormAsync("Sealed registry " + s.Name); // no form users: only its designer sees it
        await h.SetNameTranslationsAsync(hidden, "en", ("fr", "Registre scellé", null), ("de", "Versiegeltes Register", null));
        string[] hiddenTexts = ["Registre scell", "Versiegeltes Register", "Sealed registry"];
        void NothingHidden(HttpResult result)
        {
            Assert.True(result.IsSuccess, result.Body);
            Assert.DoesNotContain(hidden.ToString("D"), result.Body, StringComparison.OrdinalIgnoreCase);
            Assert.All(hiddenTexts, t => Assert.DoesNotContain(t, result.Body, StringComparison.Ordinal));
        }

        static string FrenchName(JsonElement item) => item.GetProperty("formNameTranslations").GetProperty("fr").GetProperty("formDefinitionName").GetString()!;

        // Catalog: the form user sees the Accused form with its translations; never the hidden form. Its designer sees both.
        var catalog = await fixture.Api.GetAsync("/api/v1/form-definitions", s.Token(s.Clerk));
        NothingHidden(catalog);
        var accused = catalog.Root.EnumerateArray().Single(f => f.GetProperty("formDefinitionId").GetGuid() == s.AccusedFormId);
        Assert.Equal(("en", "Accusé (fiche)", "Fiche synthétique"), (accused.GetProperty("formNameSourceLanguage").GetString(), FrenchName(accused), accused.GetProperty("formNameTranslations").GetProperty("fr").GetProperty("formDefinitionDescription").GetString()));
        Assert.Equal(ArabicTitle, accused.GetProperty("formNameTranslations").GetProperty("ar").GetProperty("formDefinitionName").GetString());
        Assert.DoesNotContain("translationSourceDigest", catalog.Body, StringComparison.Ordinal); // texts only on read surfaces
        var designerCatalog = await fixture.Api.GetAsync("/api/v1/form-definitions", s.Token(s.Designer));
        Assert.Equal("Registre scellé", FrenchName(designerCatalog.Root.EnumerateArray().Single(f => f.GetProperty("formDefinitionId").GetGuid() == hidden)));

        // Record list and record view of the owner.
        var record = await s.CreateAccusedAsync(s.Clerk);
        var list = await fixture.Api.GetAsync($"/api/v1/form-records?formDefinitionId={s.AccusedFormId:D}", s.Token(s.Clerk));
        NothingHidden(list);
        Assert.Equal("Accusé (fiche)", FrenchName(list.Root.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("formRecordId").GetGuid() == record)));

        // A share recipient: notification, record list and record view carry the translations; the catalog (no form permission) does not list the form.
        var exports = new C12ExportHarness(s);
        var share = await exports.ShareAsync(record, s.Reader, ["given_name"]);
        var notices = await fixture.Api.GetAsync("/api/v1/me/notifications", s.Token(s.Reader));
        NothingHidden(notices);
        var notice = notices.Root.GetProperty("items").EnumerateArray().Single(n => n.GetProperty("notificationKindName").GetString() == "ShareGranted");
        Assert.Equal("Accusé (fiche)", FrenchName(notice));
        var readerList = await fixture.Api.GetAsync("/api/v1/form-records", s.Token(s.Reader));
        NothingHidden(readerList);
        Assert.Equal("Accusé (fiche)", FrenchName(readerList.Root.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("formRecordId").GetGuid() == record)));
        NothingHidden(await s.WaitProjectionAsync(s.Reader, record));
        var readerCatalog = await fixture.Api.GetAsync("/api/v1/form-definitions", s.Token(s.Reader));
        NothingHidden(readerCatalog);
        Assert.DoesNotContain(readerCatalog.Root.EnumerateArray(), f => f.GetProperty("formDefinitionId").GetGuid() == s.AccusedFormId);

        // Another organization sees none of these names.
        var other = new StageBScenario(fixture, "c14-name-surfaces-other");
        await other.BootstrapAsync();
        var foreign = await fixture.Api.GetAsync("/api/v1/form-definitions", other.Token(other.Designer));
        NothingHidden(foreign);
        Assert.DoesNotContain("Accusé (fiche)", foreign.Body, StringComparison.Ordinal);
        Assert.Empty((await fixture.Api.GetAsync("/api/v1/form-records", other.Token(other.Designer))).Root.GetProperty("items").EnumerateArray());

        // After revocation the notification names no form (no name, no translation).
        await exports.RevokeShareAsync(record, share);
        var revoked = await fixture.Api.GetAsync("/api/v1/me/notifications", s.Token(s.Reader));
        Assert.True(revoked.IsSuccess, revoked.Body);
        Assert.DoesNotContain("Accusé (fiche)", revoked.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(ArabicTitle, revoked.Body, StringComparison.Ordinal);
    }

    /// <summary>
    /// Review M-1: the map's token is not an EF concurrency token, so a name-translation PUT that commits while a publish, rename or
    /// version-behaviour change of the same form is in flight never refuses that change (no 503 STORE_UNAVAILABLE, no publish left pending
    /// after the Authority staged it). Map PUTs carrying the same token serialize on the definition row: exactly one succeeds, the others are
    /// 412 NAME_TRANSLATIONS_STALE, and the revision advances by one per race.
    /// </summary>
    [Fact]
    public async Task PublishRenameAndVersionBehaviourAreNeverRefusedByAConcurrentNameTranslationWrite()
    {
        var s = new StageBScenario(fixture, "c14-names-race");
        await s.BootstrapAsync();
        var h = new C14LocalizationHarness(s);
        var form = await s.CreateFormAsync("Race " + s.Name, s.Clerk);
        var field = await s.AddFieldAsync(form, "given_name", "Given name", "String");
        string LayoutWith(string label) => StageBScenario.Layout("Race", StageBScenario.Section("main", "Main", StageBScenario.Field(field, "text", label, 4)));
        await h.SaveAndPublishAsync(form, LayoutWith("Given name"), "v1");
        var where = $"form_definition_id = '{form:D}'";
        long Revision() => long.Parse(h.Business($"SELECT name_translations_revision FROM form_definitions WHERE {where};"), CultureInfo.InvariantCulture);

        async Task<HttpResult> RaceAsync(string round, Func<Task<HttpResult>> change)
        {
            var token = NameETag(await h.GetNameTranslationsAsync(form, s.Designer));
            var before = Revision();
            var puts = Enumerable.Range(1, 3).Select(i => h.PutNameTranslationsAsync(form, s.Designer, token, "en", ("fr", $"Course {round} {i}", null))).ToList();
            var changed = change();
            await Task.WhenAll(puts.Cast<Task>().Append(changed));
            var result = await changed;
            Assert.True(result.IsSuccess, $"{round}: {(int)result.Status} {result.Body}");
            var outcomes = puts.Select(p => p.Result).ToList();
            Assert.Single(outcomes, o => o.IsSuccess);
            Assert.All(outcomes.Where(o => !o.IsSuccess), o => AssertProblem(o, HttpStatusCode.PreconditionFailed, "PRECONDITION_FAILED", "NAME_TRANSLATIONS_STALE"));
            Assert.Equal(before + 1, Revision());
            return result;
        }

        for (var round = 1; round <= 2; round++)
        {
            var saved = await h.SaveDraftRawAsync(form, LayoutWith("Given name " + round.ToString(CultureInfo.InvariantCulture)));
            Assert.True(saved.IsSuccess, saved.Body);
            var draftRevision = saved.Root.GetProperty("draftRevision").GetInt64();
            var detail = await s.GetFormAsync(form);
            var current = detail.GetProperty("summary").GetProperty("currentVersionNumber").GetInt32();
            var published = await RaceAsync("publish " + round.ToString(CultureInfo.InvariantCulture), () => fixture.Api.PostAsync($"/api/v1/form-definitions/{form:D}/publish", s.Token(s.Designer), new { expectedDraftRevision = draftRevision, expectedCurrentVersionNumber = current, changeReason = "raced publish " + round.ToString(CultureInfo.InvariantCulture) }));
            Assert.True(published.Root.GetProperty("authorityRegistered").GetBoolean(), "the raced publish must be registered, not left pending: " + published.Body);
            Assert.False(published.Root.GetProperty("authorityRegistrationPending").GetBoolean(), published.Body);
            Assert.Equal(current + 1, published.Root.GetProperty("versionNumber").GetInt32());
        }

        var formRevision = (await s.GetFormAsync(form)).GetProperty("summary").GetProperty("formDefinitionRevision").GetInt64();
        await RaceAsync("rename", () => fixture.Api.PatchAsync($"/api/v1/form-definitions/{form:D}", s.Token(s.Designer), new { formDefinitionName = "Race renamed " + s.Name, expectedFormDefinitionRevision = formRevision }));
        Assert.Equal("Race renamed " + s.Name, h.Business($"SELECT form_definition_name FROM form_definitions WHERE {where};"));

        formRevision = (await s.GetFormAsync(form)).GetProperty("summary").GetProperty("formDefinitionRevision").GetInt64();
        await RaceAsync("version behaviour", () => fixture.Api.SendAsync(HttpMethod.Put, $"/api/v1/form-definitions/{form:D}/version-behavior", s.Token(s.Designer), new { versionBehavior = "Historical", expectedFormDefinitionRevision = formRevision, changeReason = "Records keep the layout they were created with" }, null));
        Assert.Equal("Historical", h.Business($"SELECT version_behavior FROM form_definitions WHERE {where};"));

        // Every winning map write was audited once; the definition row carries the last revision and the third published version.
        Assert.Equal(4, h.BusinessCount($"SELECT count(*) FROM audit_events WHERE tenant_id = '{s.OrganizationId:D}' AND {where} AND event_action = 'FORM_DEFINITION_TRANSLATIONS_UPDATED';"));
        Assert.Equal("5|3", h.Business($"SELECT f.name_translations_revision || '|' || v.version_number FROM form_definitions f JOIN form_versions v ON v.form_version_id = f.current_form_version_id WHERE f.{where};"));
    }
}
