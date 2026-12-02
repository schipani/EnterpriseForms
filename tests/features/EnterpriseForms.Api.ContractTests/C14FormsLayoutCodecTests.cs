using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Domain.Features.FormDefinitions;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C14 (WP-0 §3.4; AC-C14-07, -08, -14): the layout codec — v1/v2 still read (byte vectors in <see cref="C14FormsLegacyLayoutVectorTests"/>),
/// v3 nested translations in all ten languages, the text refusals (bidirectional and other format characters; ZWNJ/ZWJ accepted), NFC
/// (normalized on input, refused in stored v3), deterministic serialization with the pinned encoder and the registered digest fixed by
/// Arabic and Devanagari vectors.
/// </summary>
public sealed class C14FormsLayoutCodecTests
{
    private const string Field = "0199a2b3-c4d5-7e6f-8123-456789abcdef";
    private const string Option = "0199a2b3-c4d5-7e6f-8123-456789abcdf1";

    /// <summary>"الحالة" (Arabic: status).</summary>
    private const string Arabic = "\u0627\u0644\u062D\u0627\u0644\u0629";

    /// <summary>"می‌خواهم" (Arabic script with U+200C ZERO WIDTH NON-JOINER).</summary>
    private const string ArabicZwnj = "\u0645\u06CC\u200C\u062E\u0648\u0627\u0647\u0645";

    /// <summary>"स्थिति" (Hindi: status).</summary>
    private const string Devanagari = "\u0938\u094D\u0925\u093F\u0924\u093F";

    /// <summary>"क्‍ष" with U+200D ZERO WIDTH JOINER and "क्‌ष" with U+200C ZERO WIDTH NON-JOINER.</summary>
    private const string DevanagariZwj = "\u0915\u094D\u200D\u0937 \u0915\u094D\u200C\u0937";

    private static readonly string Digest = new('a', 64);

    private static string T(string text, string? digest = null) => C14FormsWorld.Text(text, digest);

    private static string Layout(string? elementTranslations = null, string? optionTranslations = null, string? snapshotTranslations = null, string sourceLanguage = "en", int version = 3, string? title = null, string? rootTranslations = null, string? sectionTranslations = null)
    {
        static string Extra(string name, string? json) => json is null ? string.Empty : $",\"{name}\":{json}";
        var options = snapshotTranslations is null ? string.Empty : $",\"options\":[{{\"fieldOptionId\":\"{Option}\",\"optionKey\":\"active\",\"label\":\"Active\",\"sortOrder\":1,\"isActive\":true,\"translations\":{snapshotTranslations}}}]";
        return $$"""
            {"layoutSchemaVersion":{{version}},"sourceLanguage":"{{sourceLanguage}}","title":"{{title ?? "Intake"}}"{{Extra("titleTranslations", rootTranslations)}},"sections":[{"sectionKey":"main","title":"Main","description":"About","gridColumns":4{{Extra("translations", sectionTranslations)}},"elements":[
              {"kind":"field","fieldDefinitionId":"{{Field}}","control":"select","label":"Status","helpText":"Help","placeholder":"Pick"{{options}}{{Extra("translations", elementTranslations)}}{{Extra("optionTranslations", optionTranslations)}}}]}]}
            """;
    }

    private static string Sha(string canonical) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));

    private static BusinessException Refused(string json, bool input = true) =>
        Assert.Throws<BusinessException>(() => input ? FormLayoutCodec.ParseInput(json) : FormLayoutCodec.Parse(json));

    [Fact]
    public void V3CarriesTranslationsOfEveryKindInAllTenLanguagesExceptTheSource()
    {
        foreach (var source in FormLanguages.All)
        {
            var others = FormLanguages.All.Where(l => l != source).ToList();
            string Map(Func<string, string> value) => "{" + string.Join(",", others.Select(l => $"\"{l}\":{value(l)}")) + "}";
            var json = Layout(
                elementTranslations: Map(l => $"{{\"label\":{T("L " + l)},\"helpText\":{T("H " + l)},\"placeholder\":{T("P " + l, Digest)}}}"),
                optionTranslations: $"{{\"{Option}\":{Map(l => T("O " + l))}}}",
                sourceLanguage: source,
                rootTranslations: Map(l => T("Title " + l)),
                sectionTranslations: Map(l => $"{{\"title\":{T("S " + l)},\"description\":{T("D " + l)}}}"));
            var layout = FormLayoutCodec.ParseInput(json);
            Assert.Equal(3, layout.LayoutSchemaVersion);
            Assert.Equal(source, layout.EffectiveSourceLanguage);
            Assert.Equal(others, layout.TitleTranslations!.Keys.OrderBy(k => FormLanguages.All.ToList().IndexOf(k)));
            var element = Assert.Single(layout.Elements);
            Assert.Equal(9, element.Translations!.Count);
            Assert.All(others, l => Assert.Equal(("L " + l, "H " + l, "P " + l, Digest), (element.Translations![l].Label!.Text, element.Translations[l].HelpText!.Text, element.Translations[l].Placeholder!.Text, element.Translations[l].Placeholder!.SourceDigest)));
            Assert.Equal(9, element.OptionTranslations![Guid.Parse(Option)].Count);
            Assert.Equal("D " + others[0], layout.Sections[0].Translations![others[0]].Description!.Text);

            // Round trip: the canonical form reads back to itself.
            var canonical = FormLayoutCodec.Serialize(layout);
            Assert.Equal(canonical, FormLayoutCodec.Serialize(FormLayoutCodec.Parse(canonical)));
        }
    }

    [Theory]
    [InlineData("{\"xx\":{\"label\":{\"text\":\"x\"}}}")] // not one of the ten
    [InlineData("{\"FR\":{\"label\":{\"text\":\"x\"}}}")] // codes are case-sensitive
    [InlineData("{\"zh-hans\":{\"label\":{\"text\":\"x\"}}}")]
    [InlineData("{\"en\":{\"label\":{\"text\":\"x\"}}}")] // the source language
    [InlineData("{\"fr\":{\"label\":{\"text\":\"\"}}}")] // empty: omit instead
    [InlineData("{\"fr\":{\"label\":{\"text\":\"   \"}}}")]
    [InlineData("{\"fr\":{}}")] // a language needs at least one text
    [InlineData("{\"fr\":{\"label\":{\"text\":\"a<b\"}}}")]
    [InlineData("{\"fr\":{\"label\":{\"text\":\"x\"},\"title\":{\"text\":\"y\"}}}")] // not a text of a field element
    [InlineData("{\"fr\":{\"label\":{\"text\":\"x\",\"lang\":\"fr\"}}}")] // strict shape
    [InlineData("{\"fr\":{\"label\":\"x\"}}")]
    [InlineData("{\"fr\":{\"label\":{\"text\":\"x\",\"sourceDigest\":\"ABC\"}}}")]
    [InlineData("{\"fr\":{\"label\":{\"text\":\"x\",\"sourceDigest\":\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\"}}}")] // lowercase only
    public void InvalidElementTranslationsAreRefused(string translations) => Assert.Equal("LAYOUT_INVALID", Refused(Layout(elementTranslations: translations)).ErrorCode);

    [Theory]
    [InlineData(0x061C)] // ARABIC LETTER MARK
    [InlineData(0x200E)] // LEFT-TO-RIGHT MARK
    [InlineData(0x200F)] // RIGHT-TO-LEFT MARK
    [InlineData(0x202A)]
    [InlineData(0x202B)]
    [InlineData(0x202C)]
    [InlineData(0x202D)]
    [InlineData(0x202E)] // RIGHT-TO-LEFT OVERRIDE
    [InlineData(0x2066)]
    [InlineData(0x2067)]
    [InlineData(0x2068)]
    [InlineData(0x2069)]
    [InlineData(0x00AD)] // SOFT HYPHEN (another Cf)
    [InlineData(0xFEFF)] // ZERO WIDTH NO-BREAK SPACE (Cf)
    [InlineData(0x200B)] // ZERO WIDTH SPACE is Cf too
    [InlineData(0x0007)] // a control character
    [InlineData(0x000A)] // a line break is a control character in a label
    public void BidirectionalControlsOtherFormatAndControlCharactersAreRefused(int codePoint)
    {
        var text = Arabic + char.ConvertFromUtf32(codePoint) + Arabic;
        Assert.Equal("LAYOUT_INVALID", Refused(Layout(elementTranslations: $"{{\"ar\":{{\"label\":{T(text)}}}}}")).ErrorCode);
        Assert.Equal("LAYOUT_INVALID", Refused(Layout(optionTranslations: $"{{\"{Option}\":{{\"ar\":{T(text)}}}}}")).ErrorCode);
    }

    [Fact]
    public void ZeroWidthJoinerAndNonJoinerAreAcceptedForArabicAndDevanagari()
    {
        var layout = FormLayoutCodec.ParseInput(Layout(elementTranslations: $"{{\"ar\":{{\"label\":{T(ArabicZwnj)}}},\"hi\":{{\"label\":{T(DevanagariZwj)}}}}}"));
        var element = Assert.Single(layout.Elements);
        Assert.Equal(ArabicZwnj, element.Translations!["ar"].Label!.Text);
        Assert.Equal(DevanagariZwj, element.Translations["hi"].Label!.Text);
    }

    [Fact]
    public void AnUnpairedSurrogateIsRefused()
    {
        Assert.Equal("LAYOUT_INVALID", Refused(Layout(elementTranslations: "{\"fr\":{\"label\":{\"text\":\"a\\ud800b\"}}}")).ErrorCode);
        Assert.Equal("LAYOUT_INVALID", Refused(Layout(elementTranslations: "{\"fr\":{\"label\":{\"text\":\"a\\udc00\"}}}"), input: false).ErrorCode);
    }

    [Fact]
    public void TranslationsObeyTheSourceLimits()
    {
        FormLayoutCodec.ParseInput(Layout(elementTranslations: $"{{\"fr\":{{\"label\":{T(new string('a', 200))},\"helpText\":{T(new string('b', 1000))}}}}}"));
        Assert.Equal("LAYOUT_INVALID", Refused(Layout(elementTranslations: $"{{\"fr\":{{\"label\":{T(new string('a', 201))}}}}}")).ErrorCode);
        Assert.Equal("LAYOUT_INVALID", Refused(Layout(elementTranslations: $"{{\"fr\":{{\"helpText\":{T(new string('a', 1001))}}}}}")).ErrorCode);
        Assert.Equal("LAYOUT_INVALID", Refused(Layout(sectionTranslations: $"{{\"fr\":{{\"description\":{T(new string('a', 1001))}}}}}")).ErrorCode);
        Assert.Equal("LAYOUT_INVALID", Refused(Layout(rootTranslations: $"{{\"fr\":{T(new string('a', 201))}}}")).ErrorCode);
        Assert.Equal("LAYOUT_INVALID", Refused(Layout(optionTranslations: $"{{\"{Option}\":{{\"fr\":{T(new string('a', 201))}}}}}")).ErrorCode);
        // The v3 root title gains the 200 limit; v2 keeps reading longer titles.
        Assert.Equal("LAYOUT_INVALID", Refused(Layout(title: new string('t', 201))).ErrorCode);
        Assert.Equal(201, FormLayoutCodec.Parse(Layout(title: new string('t', 201), version: 2).Replace(",\"sourceLanguage\":\"en\"", string.Empty, StringComparison.Ordinal)).Title.Length);
    }

    [Theory]
    [InlineData("{\"not-a-guid\":{\"fr\":{\"text\":\"x\"}}}")]
    [InlineData("{\"00000000-0000-0000-0000-000000000000\":{\"fr\":{\"text\":\"x\"}}}")]
    [InlineData("{\"0199a2b3-c4d5-7e6f-8123-456789abcdf1\":{\"en\":{\"text\":\"x\"}}}")]
    [InlineData("{\"0199a2b3-c4d5-7e6f-8123-456789abcdf1\":{\"fr\":{\"text\":\"x\"}},\"0199A2B3-C4D5-7E6F-8123-456789ABCDF1\":{\"de\":{\"text\":\"y\"}}}")] // one option twice
    [InlineData("[]")]
    public void InvalidOptionTranslationsAreRefused(string map) => Assert.Equal("LAYOUT_INVALID", Refused(Layout(optionTranslations: map)).ErrorCode);

    [Fact]
    public void OptionTranslationsBelongToFieldElementsOnly()
    {
        var json = """{"layoutSchemaVersion":3,"title":"T","sections":[{"sectionKey":"main","title":"M","gridColumns":4,"elements":[{"kind":"relatedFormList","formRelationshipDefinitionId":"@@Field@@","label":"L","optionTranslations":{"@@Option@@":{"fr":{"text":"x"}}}}]}]}""".Replace("@@Field@@", Field, StringComparison.Ordinal).Replace("@@Option@@", Option, StringComparison.Ordinal);
        Assert.Equal("LAYOUT_INVALID", Refused(json).ErrorCode);
        // A related list translates its label only; a document collection its label and help text.
        var related = """{"layoutSchemaVersion":3,"title":"T","sections":[{"sectionKey":"main","title":"M","gridColumns":4,"elements":[{"kind":"relatedFormList","formRelationshipDefinitionId":"@@Field@@","label":"L","translations":{"fr":{"label":{"text":"Adresses"}}}}]}]}""".Replace("@@Field@@", Field, StringComparison.Ordinal);
        Assert.Equal("Adresses", Assert.Single(FormLayoutCodec.ParseInput(related).Elements).Translations!["fr"].Label!.Text);
        Assert.Equal("LAYOUT_INVALID", Refused(related.Replace("\"label\":{\"text\":\"Adresses\"}", "\"helpText\":{\"text\":\"Aide\"}", StringComparison.Ordinal)).ErrorCode);
        var documents = """{"layoutSchemaVersion":3,"title":"T","sections":[{"sectionKey":"main","title":"M","gridColumns":4,"elements":[{"kind":"documentCollection","fieldDefinitionId":"@@Field@@","label":"L","translations":{"fr":{"label":{"text":"Pi\u00E8ces"},"helpText":{"text":"Aide"}}}}]}]}""".Replace("@@Field@@", Field, StringComparison.Ordinal);
        Assert.Equal("Aide", Assert.Single(FormLayoutCodec.ParseInput(documents).Elements).Translations!["fr"].HelpText!.Text);
        Assert.Equal("LAYOUT_INVALID", Refused(documents.Replace("\"helpText\"", "\"placeholder\"", StringComparison.Ordinal)).ErrorCode);
    }

    [Theory]
    [InlineData("\"sourceLanguage\":\"en\"")]
    [InlineData("\"titleTranslations\":{\"fr\":{\"text\":\"x\"}}")]
    public void TranslationPropertiesRequireSchemaVersion3(string property)
    {
        var json = "{\"layoutSchemaVersion\":2," + property + ",\"title\":\"T\",\"sections\":[{\"sectionKey\":\"main\",\"title\":\"M\",\"gridColumns\":4,\"elements\":[]}]}";
        Assert.Equal("LAYOUT_INVALID", Refused(json, input: false).ErrorCode);
        Assert.Equal("LAYOUT_INVALID", Refused(Layout(elementTranslations: "{\"fr\":{\"label\":{\"text\":\"x\"}}}", version: 2)).ErrorCode);
    }

    [Theory]
    [InlineData("\"xx\"")]
    [InlineData("\"EN\"")]
    [InlineData("3")]
    public void AnUnsupportedSourceLanguageIsRefused(string value) =>
        Assert.Equal("LAYOUT_INVALID", Refused(Layout().Replace("\"sourceLanguage\":\"en\"", "\"sourceLanguage\":" + value, StringComparison.Ordinal)).ErrorCode);

    [Fact]
    public void V3TextsAreNormalizedToNfcOnInputAndRefusedWhenStoredDenormalized()
    {
        var decomposed = "Cafe" + char.ConvertFromUtf32(0x0301); // decomposed: e + COMBINING ACUTE ACCENT
        var composed = "Caf" + char.ConvertFromUtf32(0x00E9); // the NFC form
        var json = Layout(title: decomposed, elementTranslations: $"{{\"fr\":{{\"label\":{T("Statut " + decomposed)}}}}}");
        var input = FormLayoutCodec.ParseInput(json);
        Assert.Equal(composed, input.Title);
        Assert.Equal("Statut " + composed, Assert.Single(input.Elements).Translations!["fr"].Label!.Text);
        Assert.Equal("LAYOUT_INVALID", Refused(json, input: false).ErrorCode); // a stored v3 layout with non-NFC text is a rewrite
        Assert.Equal("LAYOUT_INVALID", Refused(Layout(elementTranslations: $"{{\"fr\":{{\"label\":{T("Statut " + decomposed)}}}}}"), input: false).ErrorCode);
        // The canonical (NFC) form is accepted by the strict reader.
        FormLayoutCodec.Parse(FormLayoutCodec.Serialize(input));
        // A v2 layout is never normalized, on input or on read.
        var v2 = Layout(title: decomposed, version: 2).Replace(",\"sourceLanguage\":\"en\"", string.Empty, StringComparison.Ordinal);
        Assert.Equal(decomposed, FormLayoutCodec.ParseInput(v2).Title);
        Assert.Equal(decomposed, FormLayoutCodec.Parse(v2).Title);
    }

    [Fact]
    public void ToCurrentVersionLiftsAV2LayoutToNfcV3WithoutTouchingTheStoredText()
    {
        var v2Json = Layout(title: "Cafe" + char.ConvertFromUtf32(0x0301), version: 2).Replace(",\"sourceLanguage\":\"en\"", string.Empty, StringComparison.Ordinal);
        var lifted = FormLayoutCodec.ToCurrentVersion(FormLayoutCodec.Parse(v2Json), "fr");
        Assert.Equal((3, "fr", "Caf" + char.ConvertFromUtf32(0x00E9)), (lifted.LayoutSchemaVersion, lifted.SourceLanguage, lifted.Title));
        Assert.Contains("\"layoutSchemaVersion\":3,\"sourceLanguage\":\"fr\"", FormLayoutCodec.Serialize(lifted), StringComparison.Ordinal);
        Assert.Throws<BusinessException>(() => FormLayoutCodec.ToCurrentVersion(FormLayoutCodec.Parse(v2Json), "xx"));
    }

    /// <summary>The Arabic and Devanagari vector: exact canonical bytes (every non-ASCII character escaped by the pinned encoder) and digest.</summary>
    private static string VectorLayout(bool reordered)
    {
        var element = reordered
            ? """{"translations":{"hi":{"label":{"text":"@@Devanagari@@"},"helpText":{"text":"@@DevanagariZwj@@"}},"ar":{"helpText":{"sourceDigest":"@@Digest@@","text":"@@ArabicZwnj@@"},"label":{"text":"@@Arabic@@"}}},"optionTranslations":{"@@Option@@":{"hi":{"text":"@@Devanagari@@"},"ar":{"text":"@@Arabic@@"}}},"label":"Status","control":"select","fieldDefinitionId":"@@Field@@","kind":"field","helpText":"Help"}""".Replace("@@Devanagari@@", Devanagari, StringComparison.Ordinal).Replace("@@DevanagariZwj@@", DevanagariZwj, StringComparison.Ordinal).Replace("@@Digest@@", Digest, StringComparison.Ordinal).Replace("@@ArabicZwnj@@", ArabicZwnj, StringComparison.Ordinal).Replace("@@Arabic@@", Arabic, StringComparison.Ordinal).Replace("@@Option@@", Option, StringComparison.Ordinal).Replace("@@Field@@", Field, StringComparison.Ordinal)
            : """{"kind":"field","fieldDefinitionId":"@@Field@@","control":"select","label":"Status","helpText":"Help","translations":{"ar":{"label":{"text":"@@Arabic@@"},"helpText":{"text":"@@ArabicZwnj@@","sourceDigest":"@@Digest@@"}},"hi":{"label":{"text":"@@Devanagari@@"},"helpText":{"text":"@@DevanagariZwj@@"}}},"optionTranslations":{"@@Option@@":{"ar":{"text":"@@Arabic@@"},"hi":{"text":"@@Devanagari@@"}}}}""".Replace("@@Field@@", Field, StringComparison.Ordinal).Replace("@@Arabic@@", Arabic, StringComparison.Ordinal).Replace("@@ArabicZwnj@@", ArabicZwnj, StringComparison.Ordinal).Replace("@@Digest@@", Digest, StringComparison.Ordinal).Replace("@@Devanagari@@", Devanagari, StringComparison.Ordinal).Replace("@@DevanagariZwj@@", DevanagariZwj, StringComparison.Ordinal).Replace("@@Option@@", Option, StringComparison.Ordinal);
        var titles = (reordered ? """{"hi":{"text":"@@Devanagari@@"},"ar":{"text":"@@Arabic@@"}}""" : """{"ar":{"text":"@@Arabic@@"},"hi":{"text":"@@Devanagari@@"}}""").Replace("@@Devanagari@@", Devanagari, StringComparison.Ordinal).Replace("@@Arabic@@", Arabic, StringComparison.Ordinal);
        return $$"""{"sections":[{"elements":[{{element}}],"gridColumns":4,"title":"Main","sectionKey":"main"}],"titleTranslations":{{titles}},"title":"Intake","sourceLanguage":"en","layoutSchemaVersion":3}""";
    }

    public const string VectorCanonical = """{"layoutSchemaVersion":3,"sourceLanguage":"en","title":"Intake","titleTranslations":{"ar":{"text":"\u0627\u0644\u062D\u0627\u0644\u0629"},"hi":{"text":"\u0938\u094D\u0925\u093F\u0924\u093F"}},"sections":[{"sectionKey":"main","title":"Main","gridColumns":4,"elements":[{"kind":"field","fieldDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdef","control":"select","label":"Status","helpText":"Help","layout":{"columnSpan":4,"startOnNewRow":false},"required":false,"validation":{},"translations":{"ar":{"label":{"text":"\u0627\u0644\u062D\u0627\u0644\u0629"},"helpText":{"text":"\u0645\u06CC\u200C\u062E\u0648\u0627\u0647\u0645","sourceDigest":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}},"hi":{"label":{"text":"\u0938\u094D\u0925\u093F\u0924\u093F"},"helpText":{"text":"\u0915\u094D\u200D\u0937 \u0915\u094D\u200C\u0937"}}},"optionTranslations":{"0199a2b3-c4d5-7e6f-8123-456789abcdf1":{"ar":{"text":"\u0627\u0644\u062D\u0627\u0644\u0629"},"hi":{"text":"\u0938\u094D\u0925\u093F\u0924\u093F"}}}}]}]}""";

    public const string VectorDigestHex = "4e977312124dc4ea9d91b306dab02cba1726facffa7e07307229f229ab55291d";

    [Fact]
    public void ArabicAndDevanagariVectorFixesTheCanonicalBytesAndRegisteredDigest()
    {
        var canonical = FormLayoutCodec.Serialize(FormLayoutCodec.ParseInput(VectorLayout(reordered: false)));
        Assert.Equal(VectorCanonical, canonical);
        Assert.Equal(VectorDigestHex, Sha(canonical));
        // Any input key order and a jsonb-style reorder of the stored text yield the same bytes; re-serialization is stable.
        Assert.Equal(canonical, FormLayoutCodec.Serialize(FormLayoutCodec.ParseInput(VectorLayout(reordered: true))));
        Assert.Equal(canonical, FormLayoutCodec.Serialize(FormLayoutCodec.Parse(JsonNode.Parse(canonical)!.ToJsonString())));
        Assert.Equal(canonical, FormLayoutCodec.Serialize(FormLayoutCodec.Parse(canonical)));
        Assert.DoesNotContain(Arabic, canonical, StringComparison.Ordinal); // escaped as \uXXXX by the pinned encoder
        Assert.Contains("\\u200C", canonical, StringComparison.Ordinal);
        Assert.Contains("\\u200D", canonical, StringComparison.Ordinal);
    }

    [Fact]
    public void PresentationSerializationOmitsSourceDigestsOnly()
    {
        var layout = FormLayoutCodec.ParseInput(Layout(
            elementTranslations: $"{{\"fr\":{{\"label\":{T("Statut", Digest)}}}}}",
            snapshotTranslations: $"{{\"fr\":{T("Actif", Digest)}}}",
            rootTranslations: $"{{\"fr\":{T("Accueil", Digest)}}}",
            sectionTranslations: $"{{\"fr\":{{\"title\":{T("Principal", Digest)}}}}}"));
        Assert.Equal(4, CountOccurrences(FormLayoutCodec.Serialize(layout), "sourceDigest"));
        var presentation = FormLayoutCodec.SerializePresentation(layout);
        Assert.DoesNotContain("sourceDigest", presentation, StringComparison.Ordinal);
        var reread = FormLayoutCodec.Parse(presentation);
        Assert.Equal("Statut", Assert.Single(reread.Elements).Translations!["fr"].Label!.Text);
        Assert.Equal("Actif", Assert.Single(reread.Elements).Options![0].Translations!["fr"].Text);
        // A v2 layout is returned unchanged.
        var v2 = FormLayoutCodec.Parse(C14FormsLegacyLayoutVectorTests.V2Stored);
        Assert.Equal(C14FormsLegacyLayoutVectorTests.V2Canonical, FormLayoutCodec.SerializePresentation(v2));
    }

    [Fact]
    public void TheComparisonReportsTranslationChangesWithTheirLanguageAsPresentationChanges()
    {
        var before = FormLayoutCodec.ParseInput(Layout(elementTranslations: $"{{\"fr\":{{\"label\":{T("Statut")}}}}}", snapshotTranslations: $"{{\"fr\":{T("Actif")}}}", rootTranslations: $"{{\"fr\":{T("Accueil")}}}"));
        var after = FormLayoutCodec.ParseInput(Layout(elementTranslations: $"{{\"fr\":{{\"label\":{T("\u00C9tat")}}},\"ar\":{{\"label\":{T(Arabic)}}}}}", snapshotTranslations: $"{{\"de\":{T("Aktiv")}}}", sourceLanguage: "en"));
        var comparison = FormLayoutComparison.Compare(before, after);
        Assert.All(comparison.Changes, c => Assert.Equal(LayoutChangeSignificance.Presentation, c.Significance));
        var details = comparison.Changes.SelectMany(c => c.Details).Select(d => (d.Aspect, d.LanguageCode, d.Before, d.After)).ToList();
        Assert.Contains((LayoutChangeAspects.TitleTranslation, "fr", "Accueil", null), details);
        Assert.Contains((LayoutChangeAspects.LabelTranslation, "ar", null, Arabic), details);
        Assert.Contains((LayoutChangeAspects.LabelTranslation, "fr", "Statut", "\u00C9tat"), details);
        Assert.Contains((LayoutChangeAspects.OptionLabelTranslation, "de", null, "Aktiv"), details);
        Assert.Contains((LayoutChangeAspects.OptionLabelTranslation, "fr", "Actif", null), details);
        Assert.Contains(FormDesignerNotices(comparison), n => n == "PRESENTATION_ONLY");

        // A source-language change is reported, and an identical layout has no changes.
        var spanish = FormLayoutCodec.ParseInput(Layout(sourceLanguage: "es"));
        Assert.Contains(FormLayoutComparison.Compare(FormLayoutCodec.ParseInput(Layout()), spanish).Changes.SelectMany(c => c.Details), d => d.Aspect == LayoutChangeAspects.SourceLanguage && d.Before == "en" && d.After == "es");
        Assert.False(FormLayoutComparison.Compare(after, after).HasChanges);
    }

    [Fact]
    public void CompletenessCountsTranslatedTextsPerLanguage()
    {
        var layout = FormLayoutCodec.ParseInput(Layout(elementTranslations: $"{{\"fr\":{{\"label\":{T("Statut")},\"helpText\":{T("Aide")}}},\"ar\":{{\"label\":{T(Arabic)}}}}}", snapshotTranslations: $"{{\"fr\":{T("Actif")}}}"));
        // title, section title, section description, label, help, placeholder, one option label
        var completeness = LayoutTranslationInventory.Completeness(layout);
        Assert.Equal([("fr", 3, 7), ("ar", 1, 7)], completeness.Select(c => (c.LanguageCode, c.TranslatedTextCount, c.TranslatableTextCount)));
        Assert.Empty(LayoutTranslationInventory.Completeness(FormLayoutCodec.ParseInput(Layout())));
    }

    private static IEnumerable<string> FormDesignerNotices(LayoutComparisonResult comparison) =>
        Application.Features.FormDesigner.FormDesignerHandlers.Notices(comparison).Select(n => n.Code);

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
