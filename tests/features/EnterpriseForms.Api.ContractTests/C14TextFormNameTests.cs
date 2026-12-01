using System.Reflection;
using System.Text.RegularExpressions;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Ports;
using EnterpriseForms.Application.Features.Notifications;
using EnterpriseForms.Application.Features.Sharing.MyAccess;
using EnterpriseForms.Domain.Features.Notifications;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.FormRecords;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C14 R-BF-3 / R-BF-4 (AC-C14-09, AC-C14-19): designer <c>sourceDigest</c> values never reach a non-designer layout, and form-name
/// translations appear only beside a form name the caller is already shown — never for another form or an unreachable record.
/// </summary>
public sealed partial class C14TextFormNameTests
{
    private static readonly Guid Organization = Guid.CreateVersion7();
    private static readonly Guid Visible = Guid.CreateVersion7();
    private static readonly Guid Hidden = Guid.CreateVersion7();
    private static readonly Guid VisibleRecord = Guid.CreateVersion7();
    private static readonly Guid HiddenRecord = Guid.CreateVersion7();
    private static readonly RequestContext Context = new(Organization, Guid.CreateVersion7(), "https://issuer.invalid", "subject", "Reader", "assertion", Guid.CreateVersion7());
    private static readonly string Digest = new('a', 64);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- R-BF-3: presentation layouts ----

    [Fact]
    public void APresentationLayoutCarriesTranslationsButNoSourceDigest()
    {
        var json = C14FormsWorld.DraftLayout(titleTranslations: "{\"fr\":" + C14FormsWorld.Text("Accueil", Digest) + "}", nameTranslations: "{\"fr\":{\"label\":" + C14FormsWorld.Text("Nom complet", Digest) + "}}");
        var layout = FormLayoutCodec.Parse(json);
        Assert.Contains(Digest, FormLayoutCodec.Serialize(layout), StringComparison.Ordinal); // the designer form keeps it
        var presentation = FormLayoutCodec.SerializePresentation(layout);
        Assert.DoesNotContain("sourceDigest", presentation, StringComparison.Ordinal);
        Assert.Contains("Nom complet", presentation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("FormRecords/GetFormRecord/GetFormRecordHandler.cs")]
    [InlineData("FormRecords/History/RecordHistoryHandler.cs")]
    [InlineData("Exports/Generation/ExportGenerationService.cs")]
    public void NonDesignerLayoutOutputsUseThePresentationSerializer(string file)
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "src", "backend", "EnterpriseForms.Application", "Features", file));
        Assert.Contains("FormLayoutCodec.SerializePresentation(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("FormLayoutCodec.Serialize(", source, StringComparison.Ordinal);
    }

    [Fact]
    public void NoFeatureOutsideTheDesignerReturnsAStoredLayoutVerbatim()
    {
        var root = Path.Combine(RepositoryPaths.Root, "src", "backend", "EnterpriseForms.Application", "Features");
        var offenders = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}FormDefinitions{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !p.Contains($"{Path.DirectorySeparatorChar}FormDesigner{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(p => VerbatimLayout().IsMatch(File.ReadAllText(p)))
            .Select(p => Path.GetRelativePath(root, p))
            .ToList();
        Assert.Empty(offenders);
    }

    // ---- R-BF-4: the localization port ----

    [Fact]
    public async Task TranslationsAreLoadedOnlyForTheFormsTheCallerIsShown()
    {
        var store = new World();
        var scope = store.Scope();
        var result = await FormNameLocalization.LoadAsync(scope, Organization, store.Definitions, [Visible], Ct);
        Assert.Equal([Visible], result.Keys);
        Assert.Equal([Visible], store.TranslationQueries.Single()); // the hidden form's translations are never even read
        Assert.Equal(("fr", "Inspection (fr)"), (result[Visible].Translations.Keys.Single(), result[Visible].Translations["fr"].FormDefinitionName));
        Assert.Equal("en", result[Visible].SourceLanguage);

        Assert.Empty(await FormNameLocalization.LoadAsync(scope, Organization, store.Definitions, [], Ct));
        Assert.Single(store.TranslationQueries); // no query for nothing shown
    }

    [Fact]
    public async Task RecordFormNamesAreResolvedOnlyForTheGivenRecords()
    {
        var store = new World();
        var names = await FormNameLocalization.ForRecordsAsync(store.Scope(), Organization, [VisibleRecord, Guid.CreateVersion7()], Ct);
        Assert.Equal("Inspection", names[VisibleRecord]!.Name);
        Assert.Equal("Inspection (fr)", names[VisibleRecord]!.Translations["fr"].FormDefinitionName);
        Assert.Null(names.Values.Last()); // unknown record: no name, no translations
        Assert.DoesNotContain(Hidden, store.TranslationQueries.SelectMany(q => q));
    }

    [Fact]
    public async Task MyAccessCarriesTranslationsOnlyForTheRecordsTheAuthorityLists()
    {
        var store = new World();
        var details = Create<IShareDetailsAuthority>((method, _) => method.Name == nameof(IShareDetailsAuthority.GetMyAccessAsync)
            ? Task.FromResult(new AuthorityMyAccess([new(VisibleRecord, "DirectShare", Guid.CreateVersion7(), null, "Reader", null, false)], false, 7, 7))
            : throw new NotSupportedException(method.Name));
        var response = await new MyAccessHandlers(store.Store(), details).GetMyAccessAsync(Context, Ct);
        var entry = Assert.Single(response.Entries);
        Assert.Equal(("Inspection", "en", "Inspection (fr)"), (entry.FormDefinitionName, entry.FormNameSourceLanguage, entry.FormNameTranslations!["fr"].FormDefinitionName));
        Assert.DoesNotContain(Hidden, store.TranslationQueries.SelectMany(q => q));
        Assert.DoesNotContain(HiddenRecord, store.RecordLookups);
    }

    [Fact]
    public async Task AnUnreachableNotificationTargetHasNoFormNameOrTranslations()
    {
        var store = new World();
        var details = Create<IShareDetailsAuthority>((method, _) => method.Name == nameof(IShareDetailsAuthority.GetMyAccessAsync)
            ? Task.FromResult(new AuthorityMyAccess([new(VisibleRecord, "DirectShare", Guid.CreateVersion7(), null, "Reader", null, false)], false, 7, 7))
            : throw new NotSupportedException(method.Name));
        var page = await new NotificationHandlers(store.Store(), details, TimeProvider.System).ListAsync(Context, null, Ct);
        var reachable = page.Items.Single(n => n.FormRecordId == VisibleRecord);
        Assert.Equal(("Inspection", "Inspection (fr)"), (reachable.FormDefinitionName, reachable.FormNameTranslations!["fr"].FormDefinitionName));
        var collapsed = page.Items.Single(n => !n.TargetAvailable);
        Assert.Equal((null, null, null), (collapsed.FormDefinitionName, collapsed.FormNameSourceLanguage, collapsed.FormNameTranslations));
        Assert.DoesNotContain(HiddenRecord, store.RecordLookups);
        Assert.DoesNotContain(Hidden, store.TranslationQueries.SelectMany(q => q));
    }

    [GeneratedRegex(@"new FormVersionResponse\([^;]*?\bversion\.LayoutJson\b", RegexOptions.Singleline)]
    private static partial Regex VerbatimLayout();

    private static T Create<T>(Func<MethodInfo, object?[], object?> handler)
        where T : class
    {
        var proxy = DispatchProxy.Create<T, C14FormsWorld.Stub<T>>();
        ((C14FormsWorld.Stub<T>)(object)proxy).Handler = handler;
        return proxy;
    }

    /// <summary>Two forms of one organization, each with a French name translation; one record of each, and two notifications.</summary>
    private sealed class World
    {
        public List<FormDefinition> Definitions { get; } =
        [
            new() { FormDefinitionId = Visible, TenantId = Organization, FormDefinitionName = "Inspection", NameSourceLanguageCode = "en" },
            new() { FormDefinitionId = Hidden, TenantId = Organization, FormDefinitionName = "Secret investigation", NameSourceLanguageCode = "en" },
        ];

        public List<List<Guid>> TranslationQueries { get; } = [];

        public List<Guid> RecordLookups { get; } = [];

        private static List<FormDefinitionTranslation> Rows() =>
        [
            new() { FormDefinitionTranslationId = Guid.CreateVersion7(), TenantId = Organization, FormDefinitionId = Visible, LanguageCode = "fr", TranslatedFormDefinitionName = "Inspection (fr)" },
            new() { FormDefinitionTranslationId = Guid.CreateVersion7(), TenantId = Organization, FormDefinitionId = Hidden, LanguageCode = "fr", TranslatedFormDefinitionName = "Enquête secrète" },
        ];

        public IBusinessStore Store() => Create<IBusinessStore>((method, _) => method.Name == nameof(IBusinessStore.BeginScopeAsync) ? Task.FromResult(Scope()) : throw new NotSupportedException(method.Name));

        public IBusinessScope Scope() => Create<IBusinessScope>((method, args) =>
        {
            switch (method.Name)
            {
                case nameof(IBusinessScope.GetFormDefinitionsAsync):
                    return Task.FromResult(Definitions);
                case nameof(IBusinessScope.GetFormDefinitionTranslationsAsync):
                    var ids = ((IReadOnlyCollection<Guid>)args[1]!).ToList();
                    TranslationQueries.Add(ids);
                    return Task.FromResult(Rows().Where(r => ids.Contains(r.FormDefinitionId)).ToList());
                case nameof(IBusinessScope.FindFormRecordAsync):
                    var recordId = (Guid)args[1]!;
                    RecordLookups.Add(recordId);
                    return Task.FromResult<FormRecord?>(recordId == VisibleRecord ? new FormRecord { FormRecordId = recordId, TenantId = Organization, FormDefinitionId = Visible }
                        : recordId == HiddenRecord ? new FormRecord { FormRecordId = recordId, TenantId = Organization, FormDefinitionId = Hidden } : null);
                case nameof(IBusinessScope.FindFormDefinitionAsync):
                    return Task.FromResult(Definitions.FirstOrDefault(d => d.FormDefinitionId == (Guid)args[1]!));
                case nameof(IBusinessScope.GetNotificationsAsync):
                    return Task.FromResult(new List<UserNotification>
                    {
                        new() { UserNotificationId = Guid.CreateVersion7(), TenantId = Organization, RecipientUserId = Context.LocalUserId, NotificationKindName = "ShareGranted", TargetFormRecordId = VisibleRecord, NotificationCreatedOn = DateTimeOffset.UtcNow },
                        new() { UserNotificationId = Guid.CreateVersion7(), TenantId = Organization, RecipientUserId = Context.LocalUserId, NotificationKindName = "ShareGranted", TargetFormRecordId = HiddenRecord, NotificationCreatedOn = DateTimeOffset.UtcNow },
                    });
                case nameof(IAsyncDisposable.DisposeAsync):
                    return ValueTask.CompletedTask;
                default:
                    throw new NotSupportedException(method.Name);
            }
        });
    }
}
