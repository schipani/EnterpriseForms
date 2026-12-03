using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Application.Features.FormDesigner;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static EnterpriseForms.Api.ContractTests.C14FormsWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C14 (WP-0 §3.5; AC-C14-19, -22): the form-name translation map — design authority (404 otherwise, nothing read), If-Match with the
/// aggregate token (428 missing, 412 stale or lost race), inserts, updates and soft removal in one audited transaction (language codes
/// only), name source language changes that keep rows, text refusals, and <c>formNameTranslations</c> only on authorized form names.
/// </summary>
public sealed class C14FormsNameTranslationTests
{
    private const string Arabic = "\u0627\u0633\u062A\u0645\u0627\u0631\u0629 \u0627\u0644\u0642\u0628\u0648\u0644";

    private static ReplaceFormNameTranslationsRequest Map(string source, params (string Language, string Name, string? Description)[] entries) =>
        new(source, entries.Select(e => new FormNameTranslationEntryRequest(e.Language, e.Name, e.Description)).ToList());

    private static Task<FormNameTranslationsResponse> PutAsync(C14FormsWorld world, FormDesignerHandlers handlers, ReplaceFormNameTranslationsRequest request, string? ifMatch = "auto") =>
        handlers.ReplaceNameTranslationsAsync(Context, world.Definition.FormDefinitionId, request, ifMatch == "auto" ? FormDesignerHandlers.NameTranslationsETag(world.Definition.NameTranslationsRevision) : ifMatch, CancellationToken.None);

    [Fact]
    public async Task WithoutTheDesignPermissionTheMapIsNotFoundAndNothingIsRead()
    {
        var world = new C14FormsWorld { DesignAllowed = false };
        var handlers = world.Handlers();
        Assert.Equal(404, (await Assert.ThrowsAsync<BusinessException>(() => handlers.GetNameTranslationsAsync(Context, world.Definition.FormDefinitionId, CancellationToken.None))).HttpStatusCode);
        Assert.Equal(404, (await Assert.ThrowsAsync<BusinessException>(() => PutAsync(world, handlers, Map("en", ("fr", "Accueil", null))))).HttpStatusCode);
        Assert.Equal(0, world.ScopesOpened);
        Assert.Empty(world.NameTranslations);
    }

    [Fact]
    public async Task IfMatchIsRequiredAndMustCarryTheCurrentToken()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        var missing = await Assert.ThrowsAsync<BusinessException>(() => PutAsync(world, handlers, Map("en", ("fr", "Accueil", null)), ifMatch: null));
        Assert.Equal((428, "PRECONDITION_REQUIRED"), (missing.HttpStatusCode, missing.ErrorCode));
        Assert.Equal(0, world.ScopesOpened);
        foreach (var stale in new[] { "\"2\"", "2", "W/\"1\"", "\"one\"" })
        {
            var refused = await Assert.ThrowsAsync<BusinessException>(() => PutAsync(world, handlers, Map("en", ("fr", "Accueil", null)), stale));
            Assert.Equal((412, "PRECONDITION_FAILED"), (refused.HttpStatusCode, refused.ErrorCode));
        }

        Assert.Empty(world.NameTranslations);
        Assert.Equal(0, world.Commits);
        // The unquoted and the quoted current token are both accepted.
        await PutAsync(world, handlers, Map("en", ("fr", "Accueil", null)), "1");
        Assert.Equal(2, world.Definition.NameTranslationsRevision);
    }

    [Fact]
    public async Task APutInsertsUpdatesAndSoftRemovesInOneAuditedChangeWithLanguageCodesOnly()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        var first = await PutAsync(world, handlers, Map("en", ("ar", Arabic, null), ("fr", "Accueil", "Accueil d'un dossier")));
        Assert.Equal((2L, 1), (first.NameTranslationsRevision, world.Commits));
        Assert.Equal(["fr", "ar"], first.Translations.Select(t => t.LanguageCode)); // catalog order
        Assert.All(first.Translations, t => Assert.Equal((first.SourceDigest, false, false), (t.TranslationSourceDigest, t.SourceChanged, t.SameAsSource)));
        Assert.Equal(FormLanguages.NameSourceDigestHex("Intake", "Intake of a case"), first.SourceDigest);
        Assert.All(world.NameTranslations, t => Assert.Equal((world.Definition.TenantId, world.Definition.FormDefinitionId), (t.TenantId, t.FormDefinitionId)));

        // Update French, drop Arabic (soft), add German.
        var second = await PutAsync(world, handlers, Map("en", ("fr", "Accueil 2", null), ("de", "Aufnahme", null)));
        Assert.Equal(3, second.NameTranslationsRevision);
        Assert.Equal(["fr", "de"], second.Translations.Select(t => t.LanguageCode));
        var arabic = Assert.Single(world.NameTranslations, t => t.LanguageCode == "ar");
        Assert.NotNull(arabic.TranslationRemovedOn); // kept, removed softly
        Assert.Equal(Me, arabic.TranslationRemovedByUserId);
        Assert.Equal(Arabic, arabic.TranslatedFormDefinitionName);
        Assert.Null(world.NameTranslations.Single(t => t.LanguageCode == "fr").TranslatedFormDefinitionDescription);

        // Re-adding Arabic is a new row beside the removed one.
        await PutAsync(world, handlers, Map("en", ("fr", "Accueil 2", null), ("de", "Aufnahme", null), ("ar", Arabic, null)));
        Assert.Equal(2, world.NameTranslations.Count(t => t.LanguageCode == "ar"));
        Assert.Single(world.NameTranslations, t => t.LanguageCode == "ar" && t.TranslationRemovedOn is null);

        var audits = world.AuditEvents.Where(e => e.EventAction == AuditActions.FormDefinitionTranslationsUpdated).Select(e => JsonDocument.Parse(e.EventMetadataJson).RootElement).ToList();
        Assert.Equal(3, audits.Count);
        Assert.Equal("fr,ar", audits[0].GetProperty("languagesAdded").GetString());
        Assert.Equal(("de", "fr", "ar"), (audits[1].GetProperty("languagesAdded").GetString(), audits[1].GetProperty("languagesChanged").GetString(), audits[1].GetProperty("languagesRemoved").GetString()));
        Assert.All(world.AuditEvents, e => Assert.DoesNotContain("Accueil", e.EventMetadataJson + e.EventDescription, StringComparison.Ordinal));
        Assert.All(world.AuditEvents, e => Assert.DoesNotContain("Aufnahme", e.EventMetadataJson, StringComparison.Ordinal));
        Assert.All(world.AuditEvents, e => Assert.Equal(world.Definition.FormDefinitionId, e.FormDefinitionId));
    }

    [Fact]
    public async Task ResendingTheCurrentMapChangesNothing()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        await PutAsync(world, handlers, Map("en", ("fr", "Accueil", null)));
        var (commits, audits) = (world.Commits, world.AuditEvents.Count);
        var again = await PutAsync(world, handlers, Map("en", ("fr", "Accueil", null)));
        Assert.Equal(2, again.NameTranslationsRevision);
        Assert.Equal((commits, audits), (world.Commits, world.AuditEvents.Count));
    }

    [Fact]
    public async Task ChangingTheNameSourceLanguageKeepsRowsAndMarksTheSameLanguageEntry()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        await PutAsync(world, handlers, Map("en", ("fr", "Accueil", null), ("de", "Aufnahme", null)));
        var switched = await PutAsync(world, handlers, Map("fr", ("fr", "Accueil", null), ("de", "Aufnahme", null)));
        Assert.Equal("fr", world.Definition.NameSourceLanguageCode);
        Assert.Equal([("fr", true), ("de", false)], switched.Translations.Select(t => (t.LanguageCode, t.SameAsSource)));
        Assert.Equal(2, world.NameTranslations.Count(t => t.TranslationRemovedOn is null)); // nothing deleted automatically
        var audit = JsonDocument.Parse(world.AuditEvents.Last().EventMetadataJson).RootElement;
        Assert.Equal(("en", "fr"), (audit.GetProperty("previousNameSourceLanguage").GetString(), audit.GetProperty("nameSourceLanguage").GetString()));

        // Read surfaces never show the same-as-source row.
        var summary = Assert.Single(await handlers.ListAsync(Context, CancellationToken.None), s => s.FormDefinitionId == world.Definition.FormDefinitionId);
        Assert.Equal("fr", summary.FormNameSourceLanguage);
        Assert.Equal(["de"], summary.FormNameTranslations!.Keys);

        // A translation cannot be added or changed in the name source language.
        var changed = await Assert.ThrowsAsync<BusinessException>(() => PutAsync(world, handlers, Map("fr", ("fr", "Autre", null), ("de", "Aufnahme", null))));
        Assert.Equal(422, changed.HttpStatusCode);
        var added = await Assert.ThrowsAsync<BusinessException>(() => PutAsync(world, handlers, Map("de", ("fr", "Accueil", null), ("de", "Neu", null))));
        Assert.Equal(422, added.HttpStatusCode);
    }

    [Theory]
    [InlineData("xx", "Name", null)]
    [InlineData("FR", "Name", null)]
    [InlineData("fr", "", null)]
    [InlineData("fr", "   ", null)]
    [InlineData("fr", "Line\nbreak", null)]
    [InlineData("fr", "Tab\tinside", null)]
    [InlineData("fr", "Bidi\u202Eoverride", null)]
    [InlineData("fr", "Mark\u200Fhere", null)]
    [InlineData("fr", "a<b\u202E", null)]
    [InlineData("fr", "Name", "Desc\u2066isolate")]
    [InlineData("fr", "Name", "Desc <b>\u200E")]
    [InlineData("fr", "Name", "Bell\u0007")]
    public async Task InvalidEntriesAreRefusedBeforeAnythingIsWritten(string language, string name, string? description)
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        var refused = await Assert.ThrowsAsync<BusinessException>(() => PutAsync(world, handlers, Map("en", (language, name, description))));
        Assert.Equal((422, "INVALID_REQUEST"), (refused.HttpStatusCode, refused.ErrorCode));
        Assert.Equal(0, world.ScopesOpened);
        Assert.Empty(world.NameTranslations);
    }

    /// <summary>
    /// R-BF-10 (owner disposition 2026-12-01: preserve and escape): a source form name and description may contain <c>&lt;</c> and
    /// <c>&gt;</c>, so their translations may too. They are stored and returned verbatim (the web renders them as text); every other rule
    /// (length, NFC, control and format characters except ZWNJ/ZWJ) is unchanged.
    /// </summary>
    [Fact]
    public async Task TranslatedNamesAndDescriptionsMayContainAngleBracketsLikeTheirSources()
    {
        const string name = "A<B> & <script>alert(1)</script> \"q\"";
        const string description = "<b>Formulaire</b> & suite\n<i>ligne 2</i>";
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        Assert.NotNull(FormDefinitionNameRules.Normalize(name)); // the source name rule accepts it
        var accepted = await PutAsync(world, handlers, Map("en", ("fr", name, description), ("ar", "استمارة <ب>", null)));
        var french = accepted.Translations.Single(t => t.LanguageCode == "fr");
        Assert.Equal((name, description), (french.FormDefinitionName, french.FormDefinitionDescription));
        Assert.Equal("استمارة <ب>", accepted.Translations.Single(t => t.LanguageCode == "ar").FormDefinitionName);
        Assert.Contains(world.NameTranslations, t => t.LanguageCode == "fr" && t.TranslatedFormDefinitionName == name);
    }

    [Fact]
    public async Task LimitsDuplicatesAndTheSourceLanguageAreChecked()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        Assert.Equal(422, (await Assert.ThrowsAsync<BusinessException>(() => PutAsync(world, handlers, Map("en", ("fr", new string('a', 201), null))))).HttpStatusCode);
        Assert.Equal(422, (await Assert.ThrowsAsync<BusinessException>(() => PutAsync(world, handlers, Map("en", ("fr", "Name", new string('d', 2001)))))).HttpStatusCode);
        Assert.Equal(422, (await Assert.ThrowsAsync<BusinessException>(() => PutAsync(world, handlers, Map("en", ("fr", "A", null), ("fr", "B", null))))).HttpStatusCode);
        Assert.Equal(422, (await Assert.ThrowsAsync<BusinessException>(() => PutAsync(world, handlers, Map("xx", ("fr", "A", null))))).HttpStatusCode);
        Assert.Equal(422, (await Assert.ThrowsAsync<BusinessException>(() => PutAsync(world, handlers, Map("en", ("en", "A", null))))).HttpStatusCode);

        // Accepted: line breaks in a description, ZWNJ/ZWJ, the maximum lengths; texts are trimmed and NFC-normalized.
        var accepted = await PutAsync(world, handlers, Map("en",
            ("fr", "  Caf" + "e" + char.ConvertFromUtf32(0x0301) + "  ", "Ligne 1\nLigne 2"),
            ("hi", "\u0915\u094D\u200D\u0937 \u0915\u094D\u200C\u0937", null),
            ("de", new string('n', 200), new string('d', 2000))));
        Assert.Equal("Caf" + char.ConvertFromUtf32(0x00E9), accepted.Translations.Single(t => t.LanguageCode == "fr").FormDefinitionName);
        Assert.Equal("Ligne 1\nLigne 2", accepted.Translations.Single(t => t.LanguageCode == "fr").FormDefinitionDescription);
    }

    [Fact]
    public async Task ARenamedSourceMarksTranslationsSourceChangedUntilRefreshed()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        await PutAsync(world, handlers, Map("en", ("fr", "Accueil", null)));
        await handlers.RenameAsync(Context, world.Definition.FormDefinitionId, new RenameFormDefinitionRequest("Case intake", world.Definition.FormDefinitionRevision), CancellationToken.None);
        var read = await handlers.GetNameTranslationsAsync(Context, world.Definition.FormDefinitionId, CancellationToken.None);
        Assert.True(Assert.Single(read.Translations).SourceChanged);
        var refreshed = await handlers.ReplaceNameTranslationsAsync(Context, world.Definition.FormDefinitionId, new ReplaceFormNameTranslationsRequest("en", [new FormNameTranslationEntryRequest("fr", "Accueil", null, RefreshSourceDigest: true)]), FormDesignerHandlers.NameTranslationsETag(read.NameTranslationsRevision), CancellationToken.None);
        Assert.False(Assert.Single(refreshed.Translations).SourceChanged);
        Assert.Equal(read.NameTranslationsRevision + 1, refreshed.NameTranslationsRevision);
    }

    [Fact]
    public async Task ALostRaceIsAPreconditionFailureAndOtherStoreFailuresAreNotDisguised()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        world.CommitFailure = new DbUpdateException("concurrent write");
        world.ConcurrentWrite = () => world.Definition.NameTranslationsRevision = 7;
        var lost = await Assert.ThrowsAsync<BusinessException>(() => PutAsync(world, handlers, Map("en", ("fr", "Accueil", null))));
        Assert.Equal((412, "PRECONDITION_FAILED"), (lost.HttpStatusCode, lost.ErrorCode));

        var other = new C14FormsWorld();
        var otherHandlers = other.Handlers();
        other.CommitFailure = new DbUpdateException("check constraint");
        other.ConcurrentWrite = () => other.Definition.NameTranslationsRevision = 1; // the refused transaction rolls back; no other write happened
        await Assert.ThrowsAsync<DbUpdateException>(() => PutAsync(other, otherHandlers, Map("en", ("fr", "Accueil", null))));
    }

    [Fact]
    public async Task TranslatedNamesAppearOnlyWithAnAuthorizedFormName()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        await PutAsync(world, handlers, Map("en", ("fr", "Accueil", "Accueil d'un dossier"), ("ar", Arabic, null)));
        world.NameTranslations.Add(new FormDefinitionTranslation { FormDefinitionTranslationId = Guid.CreateVersion7(), TenantId = Org, FormDefinitionId = world.ChildForm.FormDefinitionId, LanguageCode = "fr", TranslatedFormDefinitionName = "Adresse", TranslationSourceDigest = new string('c', 64) });

        var summary = Assert.Single(await handlers.ListAsync(Context, CancellationToken.None), s => s.FormDefinitionId == world.Definition.FormDefinitionId);
        Assert.Equal("en", summary.FormNameSourceLanguage);
        Assert.Equal(["fr", "ar"], summary.FormNameTranslations!.Keys.OrderBy(k => FormLanguages.All.ToList().IndexOf(k)));
        Assert.Equal(("Accueil", "Accueil d'un dossier"), (summary.FormNameTranslations["fr"].FormDefinitionName, summary.FormNameTranslations["fr"].FormDefinitionDescription));

        var detail = await handlers.GetAsync(Context, world.Definition.FormDefinitionId, CancellationToken.None);
        Assert.Equal("Accueil", detail.Summary.FormNameTranslations!["fr"].FormDefinitionName);
        var relationship = Assert.Single(detail.Relationships);
        Assert.Equal(("en", "Adresse"), (relationship.ChildFormNameSourceLanguage, relationship.ChildFormNameTranslations!["fr"].FormDefinitionName));

        // A caller who may neither design nor use the form sees neither the form nor its translations.
        world.DesignAllowed = false;
        world.CreateAllowed = false;
        Assert.Empty(await handlers.ListAsync(Context, CancellationToken.None));
        Assert.Equal(404, (await Assert.ThrowsAsync<BusinessException>(() => handlers.GetAsync(Context, world.Definition.FormDefinitionId, CancellationToken.None))).HttpStatusCode);
    }

    /// <summary>
    /// Review M-1: the map's aggregate token is not an EF concurrency token, so EF adds no <c>name_translations_revision</c> predicate to
    /// any UPDATE of <c>form_definitions</c> (publish, rename, version behaviour): those updates can no longer fail because a map write
    /// committed in between. The map PUT compares the token under the definition's row lock instead (see the tests below).
    /// </summary>
    [Fact]
    public void TheMapTokenIsNotAnEfConcurrencyTokenOfTheFormDefinition()
    {
        var options = new DbContextOptionsBuilder<BusinessDbContext>()
            .UseNpgsql("Host=model-only.invalid;Database=unused;Username=unused;Password=unused")
            .Options;
        using var context = new BusinessDbContext(options);
        var definition = context.Model.FindEntityType(typeof(FormDefinition))!;
        Assert.False(definition.FindProperty(nameof(FormDefinition.NameTranslationsRevision))!.IsConcurrencyToken);
        Assert.Empty(definition.GetProperties().Where(p => p.IsConcurrencyToken).Select(p => p.Name)); // no predicate other than the key on its UPDATEs
    }

    /// <summary>Review M-1 (a): a map write that commits between another definition update's read and commit does not refuse that update.</summary>
    [Fact]
    public async Task RenameVersionBehaviourAndPublishSucceedWhenAMapWriteCommitsInBetween()
    {
        var world = new C14FormsWorld { OwnerAllowed = true }; // G21-F-01: a version-behaviour change needs the organization owner too
        var handlers = world.Handlers();
        var id = world.Definition.FormDefinitionId;
        void MapWriteCommittedMeanwhile() => world.Definition.NameTranslationsRevision++;

        world.BeforeCommit = MapWriteCommittedMeanwhile;
        await handlers.RenameAsync(Context, id, new RenameFormDefinitionRequest("Intake of cases", world.Definition.FormDefinitionRevision), CancellationToken.None);
        Assert.Equal("Intake of cases", world.Definition.FormDefinitionName);

        world.BeforeCommit = MapWriteCommittedMeanwhile;
        await handlers.ChangeVersionBehaviorAsync(Context, id, new ChangeVersionBehaviorRequest("Historical", world.Definition.FormDefinitionRevision, "Records keep the layout they were created with"), CancellationToken.None);
        Assert.Equal("Historical", world.Definition.VersionBehavior);

        await world.SaveAsync(handlers, DraftLayout());
        world.BeforeCommit = MapWriteCommittedMeanwhile;
        var version = await world.PublishAsync(handlers, "published while the names changed");
        Assert.Equal(version.FormVersionId, world.Definition.CurrentFormVersionId);
        Assert.Equal(4, world.Definition.NameTranslationsRevision); // 1 + the three concurrent map writes; no update touched it

        // The map itself keeps its own token: the next PUT with the current token succeeds and advances it.
        Assert.Equal(5, (await PutAsync(world, handlers, Map("en", ("fr", "Accueil", null)))).NameTranslationsRevision);
    }

    /// <summary>
    /// Review M-1 (b): two map PUTs carrying the same token serialize on the definition's row lock; the later one reads the earlier one's
    /// revision under the lock and is a precondition failure (412, NAME_TRANSLATIONS_STALE) with nothing written or audited.
    /// </summary>
    [Fact]
    public async Task TwoMapWritesWithTheSameTokenSerializeAndTheLaterOneIsAPreconditionFailure()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        var token = FormDesignerHandlers.NameTranslationsETag(world.Definition.NameTranslationsRevision); // both callers read revision 1

        var first = await PutAsync(world, handlers, Map("en", ("fr", "Accueil", null)), token);
        Assert.Equal(2, first.NameTranslationsRevision);
        var (commits, audits, rows) = (world.Commits, world.AuditEvents.Count, world.NameTranslations.Count);

        var second = await Assert.ThrowsAsync<BusinessException>(() => PutAsync(world, handlers, Map("en", ("es", "Admisión", null)), token));
        Assert.Equal((412, "PRECONDITION_FAILED", "NAME_TRANSLATIONS_STALE"), (second.HttpStatusCode, second.ErrorCode, second.Reason?.ReasonCode));

        // The winner commits while the loser waits for the row lock: the loser reads the winner's revision under the lock.
        world.WhileWaitingForLock = () => world.Definition.NameTranslationsRevision++;
        var waited = await Assert.ThrowsAsync<BusinessException>(() => PutAsync(world, handlers, Map("en", ("de", "Aufnahme", null))));
        Assert.Equal((412, "NAME_TRANSLATIONS_STALE"), (waited.HttpStatusCode, waited.Reason?.ReasonCode));

        Assert.Equal((commits, audits, rows), (world.Commits, world.AuditEvents.Count, world.NameTranslations.Count));
        Assert.Equal(3, world.DefinitionLocks); // every PUT compares the token under the lock
    }

    /// <summary>Stands in for EF Core's DbUpdateException (Application recognises store failures by type name).</summary>
    private sealed class DbUpdateException(string message) : Exception(message);
}
