using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Contracts.Features;
using Xunit;
using static EnterpriseForms.Api.ContractTests.C14FormsWorld;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C14 phase 2 (OD-C14-12 B, design §3.3): FormDefinitions/FormDesigner refusals carry stable reasons with typed safe parameters,
/// and the publish impact and comparison carry codes and structured values beside their deprecated English texts.
/// </summary>
public sealed class C14FormsReasonTests
{
    private static ErrorReason ReasonOf(Action action) => Assert.Throws<BusinessException>(action).Reason ?? throw new Xunit.Sdk.XunitException("no reason");

    [Fact]
    public void LayoutRefusalsCarryTheirReasonAndSafeParameters()
    {
        var bidi = DraftLayout(nameTranslations: $"{{\"ar\":{{\"label\":{Text("a" + char.ConvertFromUtf32(0x202E) + "b")}}}}}");
        var reason = ReasonOf(() => FormLayoutCodec.ParseInput(bidi));
        Assert.Equal("TRANSLATION_FORMAT_CHARACTER", reason.ReasonCode);
        Assert.Equal(0x202E, Convert.ToInt32(reason.ToExtensionValue()["codePoint"], System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal((object)"label", reason.ToExtensionValue()["property"]);

        var sameAsSource = DraftLayout(nameTranslations: $"{{\"en\":{{\"label\":{Text("Name")}}}}}");
        var same = ReasonOf(() => FormLayoutCodec.ParseInput(sameAsSource));
        Assert.Equal("TRANSLATION_SAME_AS_SOURCE", same.ReasonCode);
        Assert.Equal((object)"en", same.ToExtensionValue()["languageCode"]);

        Assert.Equal("LAYOUT_SCHEMA_VERSION_UNSUPPORTED", ReasonOf(() => FormLayoutCodec.Parse("{\"layoutSchemaVersion\":9,\"sections\":[]}")).ReasonCode);
        var rule = DraftLayout().Replace("\"label\":\"Notes\"", "\"label\":\"Notes\",\"visibleWhen\":{\"op\":\"bogus\",\"fieldDefinitionId\":\"" + NameField + "\",\"value\":\"x\"}", StringComparison.Ordinal);
        var unknown = ReasonOf(() => FormLayoutCodec.ParseInput(rule));
        Assert.Equal("RULE_OPERATOR_UNKNOWN", unknown.ReasonCode);
        Assert.Equal((object)"bogus", unknown.ToExtensionValue()["operator"]);
    }

    [Fact]
    public async Task DesignerRefusalsCarryReasonsWithFieldKeys()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        var badDefault = DraftLayout().Replace("\"label\":\"Status\"", "\"label\":\"Status\",\"defaultOptionKeys\":[\"closed\"]", StringComparison.Ordinal);
        var error = await Assert.ThrowsAsync<BusinessException>(() => handlers.SaveDraftAsync(Context, world.Definition.FormDefinitionId, new SaveDraftRequest(0, badDefault), CancellationToken.None));
        Assert.Equal("LAYOUT_INVALID", error.ErrorCode);
        Assert.Equal("DEFAULT_OPTION_INACTIVE", error.Reason!.ReasonCode);
        Assert.Equal((object)"case_status", error.Reason.ToExtensionValue()["fieldKey"]);
        Assert.Equal((object)"closed", error.Reason.ToExtensionValue()["optionKey"]);

        var stale = await Assert.ThrowsAsync<BusinessException>(() => handlers.ReplaceNameTranslationsAsync(Context, world.Definition.FormDefinitionId, new ReplaceFormNameTranslationsRequest("en", []), null, CancellationToken.None));
        Assert.Equal(("PRECONDITION_REQUIRED", "NAME_TRANSLATIONS_ETAG_REQUIRED"), (stale.ErrorCode, stale.Reason!.ReasonCode));
    }

    [Fact]
    public async Task ThePublishImpactCarriesCodesItemsAndStructuredValues()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        await world.SaveAsync(handlers, DraftLayout());
        await world.PublishAsync(handlers, "v1");
        var changed = DraftLayout().Replace("\"label\":\"Notes\"", "\"label\":\"Notes\",\"readOnly\":true,\"layout\":{\"columnSpan\":2,\"startOnNewRow\":true}", StringComparison.Ordinal);
        await world.SaveAsync(handlers, changed);
        world.Options[0].IsActive = false; // the active option is deactivated in the catalog before publishing

        var impact = await handlers.PreviewPublishImpactAsync(Context, world.Definition.FormDefinitionId, world.Draft!.DraftRevision, CancellationToken.None);
        Assert.Equal("PUBLISH_PRESERVES_STORED_VALUES", impact.DataStatementCode);
        Assert.Equal("COUNTS_DISCOVERABLE_RECORDS_APPROXIMATE", impact.Records.ScopeStatementCode);
        var readOnly = Assert.Single(impact.Notices, n => n.Code == "READ_ONLY_OR_HIDDEN");
        Assert.Equal(NotesField.ToString("D"), Assert.Single(readOnly.Items!).ElementId);
        var options = Assert.Single(impact.Notices, n => n.Code == "OPTIONS_NO_LONGER_AVAILABLE");
        Assert.Equal((StatusField.ToString("D"), "Active"), (Assert.Single(options.Items!).ElementId, options.Items![0].OptionLabel));

        var details = impact.Comparison.Changes.Single(c => c.ElementId == NotesField.ToString("D")).Details;
        var flag = details.Single(d => d.Aspect == LayoutChangeAspects.ReadOnly);
        Assert.Equal(LayoutChangeValueKinds.Boolean, flag.ValueKind);
        Assert.Equal((object)false, flag.BeforeValues!["value"]);
        Assert.Equal((object)true, flag.AfterValues!["value"]);
        var placement = details.Single(d => d.Aspect == LayoutChangeAspects.Placement);
        Assert.Equal(LayoutChangeValueKinds.Placement, placement.ValueKind);
        Assert.Equal((object)4, placement.BeforeValues!["columnSpan"]);
        Assert.Equal((object)2, placement.AfterValues!["columnSpan"]);
        Assert.Equal((object)true, placement.AfterValues["startOnNewRow"]);
        var availability = impact.Comparison.Changes.Single(c => c.ElementId == StatusField.ToString("D")).Details.Single(d => d.Aspect == LayoutChangeAspects.OptionDeactivated);
        Assert.Equal(LayoutChangeValueKinds.Availability, availability.ValueKind);
        Assert.Equal((object)true, availability.BeforeValues!["available"]);
        Assert.Equal((object)false, availability.AfterValues!["available"]);
    }

    [Fact]
    public async Task ABlockedPublishImpactCarriesTheRefusalReason()
    {
        var world = new C14FormsWorld();
        var handlers = world.Handlers();
        // A required dropdown, saved while it had an active option; then every option is deactivated in the catalog.
        await world.SaveAsync(handlers, DraftLayout().Replace("\"label\":\"Status\"", "\"label\":\"Status\",\"required\":true", StringComparison.Ordinal));
        world.Options.ForEach(o => o.IsActive = false);
        var impact = await handlers.PreviewPublishImpactAsync(Context, world.Definition.FormDefinitionId, world.Draft!.DraftRevision, CancellationToken.None);
        Assert.False(impact.CanPublish);
        Assert.Equal(("LAYOUT_INVALID", "REQUIRED_WITHOUT_ACTIVE_OPTION"), (impact.BlockedReasonCode, impact.BlockedSubReason!.Reason));
        Assert.Equal((object)"case_status", impact.BlockedSubReason.Parameters["fieldKey"]);
    }
}
