using System.Text.Json;
using EnterpriseForms.Api.Composition;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormDesigner.Catalogues;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Application.Features.Imports.Planning;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Organizations;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C14b: the designer-side business-only checks (M9 translations and source language, m11 list binding, publication defaults and
/// required dropdowns, m10 optionDependency placement, m-2 pending refusal), D9-9b comparison annotations and notices, the import
/// interpretation zone (m5) and the Problem Details shape of the catalogue refusals (m2 <c>cause</c>, retryable 409).
/// </summary>
public sealed class C14bDesignerAndImportAvailabilityTests
{
    private static readonly Guid FormId = Guid.CreateVersion7();

    private static readonly CatalogHeadObservation[] Heads =
    [
        new(CatalogTypeKeys.FieldOption, 1, CatalogHeadVerification.Verified), new(CatalogTypeKeys.ListOption, 1, CatalogHeadVerification.Verified),
        new(CatalogHeadKeys.ListDependency, 1, CatalogHeadVerification.Verified), new(CatalogHeadKeys.OrganizationDefaults, 1, CatalogHeadVerification.Verified),
        new(CatalogTypeKeys.Language, 1, CatalogHeadVerification.Verified), new(CatalogTypeKeys.TimeZone, 1, CatalogHeadVerification.Verified),
    ];

    private static OptionAvailability Org(IEnumerable<Guid>? disabledOptions = null, IEnumerable<Guid>? disabledLists = null, IEnumerable<string>? disabledLanguages = null, IEnumerable<string>? disabledZones = null,
        IEnumerable<(Guid, Guid)>? edges = null, IEnumerable<CatalogHeadObservation>? heads = null) =>
        OptionAvailability.ForOrganization(disabledOptions ?? [], [], edges ?? [], disabledLists ?? [], disabledLanguages ?? [], disabledZones ?? [], heads ?? Heads);

    private static OptionAvailability PendingFor(string headKey) => Org(heads: Heads.Select(h => h.HeadKey == headKey ? h with { Verification = CatalogHeadVerification.Pending } : h));

    private static FieldDefinition Field(string key, string type = "Option", Guid? list = null, Guid? group = null, string mode = "Single") => new()
    {
        FieldDefinitionId = Guid.CreateVersion7(), FormDefinitionId = FormId, FieldKey = key, FieldDisplayName = key, FieldDataType = type, FieldClassification = "Internal", FieldProtectionMode = "Standard", OptionListId = list, GroupDefinitionId = group, OptionSelectionMode = mode,
    };

    private static LayoutElement Element(FieldDefinition field, bool required = false, IReadOnlyList<string>? defaults = null, Guid? dependsOn = null) =>
        new(LayoutElementKinds.Field, field.FieldDefinitionId, null, field.FieldDataType == "Option" ? "select" : "text", field.FieldDisplayName, null, new LayoutPlacement(4, false), new LayoutValidation(required, null, null, null, null, null, null, null), null, null,
            DefaultOptionKeys: defaults, OptionDependency: dependsOn is { } p ? new LayoutOptionDependency(p) : null);

    private static List<FieldOption> Opts(FieldDefinition field, params string[] keys) =>
        keys.Select((k, i) => new FieldOption { FieldOptionId = Guid.CreateVersion7(), FieldDefinitionId = field.FieldDefinitionId, OptionKey = k, OptionDisplayText = k, OptionSortOrder = i, IsActive = true }).ToList();

    private static FormLayout Layout(params LayoutSection[] sections) => new(3, "Form", sections);

    private static LayoutSection Top(params LayoutElement[] elements) => new("main", "Main", 4, elements);

    // ---- Lists (m11) -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ADisabledListCannotBeNewlyBoundAndAPendingDefaultsHeadRefusesRetryably()
    {
        var list = Guid.CreateVersion7();
        FormDesignerCatalogueRules.RequireListBindable(list, Org());
        Assert.Equal("LIST_DISABLED_BY_ORGANIZATION", Assert.Throws<BusinessException>(() => FormDesignerCatalogueRules.RequireListBindable(list, Org(disabledLists: [list]))).ErrorCode);
        Assert.Equal("CATALOG_POLICY_PENDING", Assert.Throws<BusinessException>(() => FormDesignerCatalogueRules.RequireListBindable(list, PendingFor(CatalogHeadKeys.OrganizationDefaults))).ErrorCode);
    }

    // ---- Translations and source language (M9, AC-C14b-17) -----------------------------------------------------------------------

    private static FormLayout Translated(string? source, params (string Language, string Text)[] titles) =>
        new FormLayout(3, "Form", [Top()], source, titles.ToDictionary(t => t.Language, t => new LayoutText(t.Text)));

    private static void Save(FormLayout? before, FormLayout after, OptionAvailability availability) =>
        FormDesignerCatalogueRules.RequireTranslationLanguages(FormDesignerCatalogueRules.TranslationTexts(before), FormDesignerCatalogueRules.TranslationTexts(after), before?.EffectiveSourceLanguage, after.EffectiveSourceLanguage, availability);

    [Fact]
    public void ATranslationInADisabledLanguageCannotBeAddedOrChangedButARetainedOneNeverBlocksASave()
    {
        var noGerman = Org(disabledLanguages: ["de"]);
        var stored = Translated("en", ("de", "Formular"), ("fr", "Formulaire"));

        Save(stored, Translated("en", ("de", "Formular"), ("fr", "Formulaire modifié")), noGerman); // retained German, changed French
        Save(stored, Translated("en", ("fr", "Formulaire")), noGerman); // removing the German translation is allowed
        Assert.Equal("LANGUAGE_DISABLED_BY_ORGANIZATION", Assert.Throws<BusinessException>(() => Save(stored, Translated("en", ("de", "Formular neu"), ("fr", "Formulaire")), noGerman)).ErrorCode);
        Assert.Equal("LANGUAGE_DISABLED_BY_ORGANIZATION", Assert.Throws<BusinessException>(() => Save(Translated("en"), Translated("en", ("de", "Formular")), noGerman)).ErrorCode);
    }

    [Fact]
    public void ASourceLanguageCannotBeSetToADisabledLanguageButAFormThatAlreadyHasOneKeepsIt()
    {
        var noGerman = Org(disabledLanguages: ["de"]);
        Assert.Equal("LANGUAGE_DISABLED_BY_ORGANIZATION", Assert.Throws<BusinessException>(() => Save(Translated("en"), Translated("de"), noGerman)).ErrorCode);
        Save(Translated("de"), Translated("de", ("fr", "Formulaire")), noGerman); // already German: kept, and other translations still editable
        // English is the fallback and always enabled.
        Save(Translated("de"), Translated("en"), Org(disabledLanguages: ["en"]));
        // A translation change while the LANGUAGE head is pending refuses retryably; a save with no translation change is never held up.
        Assert.Equal("CATALOG_POLICY_PENDING", Assert.Throws<BusinessException>(() => Save(Translated("en"), Translated("en", ("fr", "Formulaire")), PendingFor(CatalogTypeKeys.Language))).ErrorCode);
        Save(Translated("en", ("fr", "Formulaire")), Translated("en", ("fr", "Formulaire")), PendingFor(CatalogTypeKeys.Language));
    }

    // ---- Publication (§3.6) ------------------------------------------------------------------------------------------------------

    [Fact]
    public void PublicationRefusesAnOrganizationDisabledDefaultAndARequiredDropdownWithoutAnAvailableOption()
    {
        var status = Field("case_status");
        var options = Opts(status, "open", "closed");
        var fields = new Dictionary<Guid, FieldDefinition> { [status.FieldDefinitionId] = status };
        var byField = new Dictionary<Guid, List<FieldOption>> { [status.FieldDefinitionId] = options };

        var withDefault = Layout(Top(Element(status, defaults: ["closed"])));
        FormDesignerCatalogueRules.ValidateForPublication(withDefault, fields, byField, Org(), (_, _) => true);
        var refused = Assert.Throws<BusinessException>(() => FormDesignerCatalogueRules.ValidateForPublication(withDefault, fields, byField, Org(disabledOptions: [options[1].FieldOptionId]), (_, _) => true));
        Assert.Equal(("LAYOUT_INVALID", "DEFAULT_OPTION_INACTIVE"), (refused.ErrorCode, refused.Reason?.ReasonCode));
        Assert.Contains(refused.Reason!.Parameters, p => p is { Name: "cause", Value: "DISABLED_BY_ORGANIZATION" });

        var required = Layout(Top(Element(status, required: true)));
        var none = Org(disabledOptions: options.Select(o => o.FieldOptionId));
        Assert.Equal("REQUIRED_WITHOUT_ACTIVE_OPTION", Assert.Throws<BusinessException>(() => FormDesignerCatalogueRules.ValidateForPublication(required, fields, byField, none, (_, _) => true)).Reason?.ReasonCode);
        Assert.Equal("CATALOG_POLICY_PENDING", Assert.Throws<BusinessException>(() => FormDesignerCatalogueRules.ValidateForPublication(required, fields, byField, PendingFor(CatalogTypeKeys.FieldOption), (_, _) => true)).ErrorCode);
    }

    [Fact]
    public void OptionDependencyPlacementsOtherThanTheSameOrADescendantEntryAreRefusedAtPublication()
    {
        Guid countries = Guid.CreateVersion7(), provinces = Guid.CreateVersion7(), group = Guid.CreateVersion7(), otherGroup = Guid.CreateVersion7();
        var country = Field("country", list: countries);
        var province = Field("province", list: provinces);
        void Validate(FieldDefinition parent, FieldDefinition child, Func<Guid, Guid, bool>? map = null) =>
            FormDesignerCatalogueRules.ValidateOptionDependencies(Layout(Top(Element(parent), Element(child, dependsOn: parent.FieldDefinitionId))),
                new Dictionary<Guid, FieldDefinition> { [parent.FieldDefinitionId] = parent, [child.FieldDefinitionId] = child }, map ?? ((p, c) => p == countries && c == provinces));

        Validate(country, province); // both top level
        Validate(country, Field("province", list: provinces, group: group)); // child in a repeating entry, parent at the top level
        var groupedCountry = Field("country", list: countries, group: group);
        Validate(groupedCountry, Field("province", list: provinces, group: group)); // same repeating section
        string Reason(Action action) => Assert.Throws<BusinessException>(action).Reason!.ReasonCode;
        Assert.Equal("OPTION_DEPENDENCY_INVALID", Reason(() => Validate(groupedCountry, province))); // parent in an entry, child outside
        Assert.Equal("OPTION_DEPENDENCY_INVALID", Reason(() => Validate(groupedCountry, Field("province", list: provinces, group: otherGroup)))); // sibling section
        Assert.Equal("OPTION_DEPENDENCY_INVALID", Reason(() => Validate(country, province, (_, _) => false))); // no dependency map between the lists
        Assert.Equal("OPTION_DEPENDENCY_INVALID", Reason(() => Validate(Field("country"), province))); // parent not list-bound
        Assert.Equal("OPTION_DEPENDENCY_INVALID", Reason(() => Validate(Field("country", list: countries, mode: "Multiple"), province))); // multi-select parent
        Assert.Equal("OPTION_DEPENDENCY_INVALID", Reason(() => Validate(country, Field("province", list: countries)))); // same list
    }

    // ---- D9-9b (§3.9, AC-C14b-16) -------------------------------------------------------------------------------------------------

    private static FormLayout Published(FieldDefinition field, List<FieldOption> options, bool required = false, IReadOnlyList<string>? defaults = null) =>
        Layout(Top(Element(field, required, defaults) with { Options = options.Select(o => new LayoutOption(o.FieldOptionId, o.OptionKey, o.OptionDisplayText, o.OptionSortOrder, o.IsActive)).ToList() }));

    [Fact]
    public void ComparisonsAnnotateOptionsTheOrganizationDisablesNowWithoutChangingCountsOrSnapshots()
    {
        var status = Field("case_status");
        var options = Opts(status, "open", "closed");
        var version = Published(status, options);
        var comparison = FormDesignerHandlersComparison(version, version);
        var current = options.ToDictionary(o => o.FieldOptionId);

        var annotated = FormDesignerCatalogueRules.Annotate(comparison, [version, version], current, Org(disabledOptions: [options[1].FieldOptionId]));
        var change = Assert.Single(annotated.Changes);
        Assert.Equal((FormDesignerCatalogueRules.AnnotatedChangeType, status.FieldDefinitionId.ToString("D")), (change.ChangeType, change.ElementId));
        var detail = Assert.Single(change.Details);
        Assert.Equal(("OptionDisabledByOrganization", "closed", "AVAILABILITY"), (detail.Aspect, detail.Subject, detail.ValueKind));
        Assert.Equal("DISABLED_BY_ORGANIZATION", detail.AfterValues!["reason"]);
        Assert.Equal((comparison.AddedCount, comparison.RemovedCount, comparison.HasChanges), (annotated.AddedCount, annotated.RemovedCount, annotated.HasChanges));
        Assert.True(version.Elements.Single().Options!.All(o => o.IsActive)); // the snapshot is unchanged

        // Nothing is annotated when the organization disables nothing, or when the option heads cannot be verified.
        Assert.Same(comparison, FormDesignerCatalogueRules.Annotate(comparison, [version], current, Org()));
        Assert.Same(comparison, FormDesignerCatalogueRules.Annotate(comparison, [version], current, Org(disabledOptions: [options[1].FieldOptionId], heads: Heads.Where(h => h.HeadKey != CatalogTypeKeys.FieldOption))));
    }

    [Fact]
    public void PublishImpactNoticesReportDisabledOptionsUnavailableDefaultsAndRequiredDropdownsWithoutAnAvailableOption()
    {
        var status = Field("case_status");
        var options = Opts(status, "open", "closed");
        var current = options.ToDictionary(o => o.FieldOptionId);
        var notices = FormDesignerCatalogueRules.Notices(Published(status, options, required: true, defaults: ["closed"]), current, Org(disabledOptions: options.Select(o => o.FieldOptionId)));
        Assert.Equal(["OPTIONS_DISABLED_BY_ORGANIZATION", "DEFAULT_OPTION_UNAVAILABLE", "REQUIRED_WITHOUT_AVAILABLE_OPTION"], notices.Select(n => n.Code));
        Assert.Empty(FormDesignerCatalogueRules.Notices(Published(status, options, required: true, defaults: ["closed"]), current, Org()));
    }

    private static LayoutComparisonResponse FormDesignerHandlersComparison(FormLayout from, FormLayout to) =>
        EnterpriseForms.Application.Features.FormDesigner.FormDesignerHandlers.ToResponse(FormLayoutComparison.Compare(from, to));

    // ---- Imports: interpretation zone (m5) ----------------------------------------------------------------------------------------

    [Fact]
    public void TheImportInterpretationZoneMustBeEnabledServerSide()
    {
        ImportPlanner.RequireEnabledZone("America/Toronto", Org(disabledZones: ["America/Vancouver"]));
        var refused = Assert.Throws<BusinessException>(() => ImportPlanner.RequireEnabledZone("America/Vancouver", Org(disabledZones: ["America/Vancouver"])));
        Assert.Equal(("ORGANIZATION_OPTION_DISABLED", "DISABLED_BY_ORGANIZATION", "presets.timeZone"), (refused.ErrorCode, refused.Reason?.ReasonCode, Assert.Single(refused.FieldKeys)));
        Assert.Equal("CATALOG_POLICY_PENDING", Assert.Throws<BusinessException>(() => ImportPlanner.RequireEnabledZone("America/Toronto", PendingFor(CatalogTypeKeys.TimeZone))).ErrorCode);
    }

    // ---- Problem Details (m2, OD-C14b-4 A) ----------------------------------------------------------------------------------------

    [Fact]
    public async Task UnavailableOptionsKeepTheirReasonAndGainTheCauseAndCatalogueConflictsAreRetryable()
    {
        var option = Guid.CreateVersion7();
        var (status, body) = await HandleAsync(new OptionUnavailableException([new UnavailableOptionReference("people[1].person_role", option, "informant", "DISABLED_BY_ORGANIZATION")]));
        Assert.Equal(422, status);
        var entry = body.GetProperty("unavailable_options")[0];
        Assert.Equal(("people[1].person_role", option.ToString("D"), "ORGANIZATION_OPTION_DISABLED", "DISABLED_BY_ORGANIZATION"),
            (entry.GetProperty("field_key").GetString(), entry.GetProperty("field_option_id").GetString(), entry.GetProperty("reason").GetString(), entry.GetProperty("cause").GetString()));
        Assert.Equal("DISABLED_BY_ORGANIZATION", body.GetProperty("reason").GetString());

        foreach (var code in new[] { "CATALOG_POLICY_CHANGED", "CATALOG_POLICY_PENDING" })
        {
            var (conflict, conflictBody) = await HandleAsync(new BusinessException(code, 409, "x"));
            Assert.Equal((409, true), (conflict, conflictBody.GetProperty("retryable").GetBoolean()));
        }
    }

    private static async Task<(int Status, JsonElement Body)> HandleAsync(Exception exception)
    {
        var context = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        Assert.True(await new BusinessProblemHandler().TryHandleAsync(context, exception, TestContext.Current.CancellationToken));
        context.Response.Body.Position = 0;
        using var document = await JsonDocument.ParseAsync(context.Response.Body, cancellationToken: TestContext.Current.CancellationToken);
        return (context.Response.StatusCode, document.RootElement.Clone());
    }
}
