using System.Security.Cryptography;
using System.Text;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C14 (orchestrator routing R-G21-1): stored v1 and v2 layouts re-serialize byte for byte as before C14, and their registered
/// layout digest (SHA-256 of <see cref="FormLayoutCodec.Serialize"/>) is unchanged — no NFC or other normalization is applied when an
/// existing v1/v2 layout is read and re-serialized (C-188 recovery and C13 import approval compare these digests). The expected bytes
/// and digests were produced by the pre-C14 codec on <c>main</c> <c>d67626f0</c>.
/// </summary>
public sealed class C14FormsLegacyLayoutVectorTests
{
    /// <summary>A Stage A style v1 layout (text fields only, no optional properties).</summary>
    public const string V1Stored = """{"layoutSchemaVersion":1,"title":"Accused","sections":[{"sectionKey":"main","title":"Main","gridColumns":4,"elements":[{"kind":"field","fieldDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdef","control":"text","label":"First name","required":true,"layout":{"columnSpan":2,"startOnNewRow":false}}]}]}""";

    /// <summary>
    /// A v2 layout exercising every optional property, escaped characters (apostrophe, ampersand, plus) and non-ASCII text, including a
    /// decomposed (non-NFC) "é" that must survive untouched.
    /// </summary>
    public const string V2Stored = """
        {"layoutSchemaVersion":2,"title":"Intake d'\u00E9t\u00E9 & co + caf\u0065\u0301","sections":[
          {"sectionKey":"main","title":"Donn\u00E9es","description":"R\u00E9sum\u00E9","gridColumns":4,"layout":{"columnGap":"medium"},"elements":[
            {"kind":"field","fieldDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf0","control":"select","label":"Statut","helpText":"Aide","placeholder":"Choisir","required":true,
             "layout":{"columnSpan":2,"startOnNewRow":true,"columnStart":3},
             "protection":{"classification":"Internal","protectionMode":"Standard"},
             "options":[{"fieldOptionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf1","optionKey":"active","label":"Actif","sortOrder":1,"isActive":true},
                        {"fieldOptionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf2","optionKey":"inactive","label":"Inactif","sortOrder":2,"isActive":false}],
             "defaultOptionKeys":["active"],"showInForm":false,"readOnly":true,"clearWhenHidden":true,
             "visibleWhen":{"op":"equals","fieldDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf3","value":"yes"},
             "optionFilter":{"parentFieldDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf4","parentOptionKeysByOption":{"inactive":["b","a"]}}},
            {"kind":"field","fieldDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf3","control":"text","label":"Nom","validation":{"maxLength":100,"pattern":"^[a-z]+$"}},
            {"kind":"documentCollection","fieldDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf5","label":"Pi\u00E8ces","upload":{"allowMultiple":true,"maxFiles":5,"maxFileSizeBytes":1048576,"allowedContentTypes":["application/pdf"]}},
            {"kind":"relatedFormList","formRelationshipDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf6","label":"Adresses","summaryFieldKeys":["street"]}]},
          {"sectionKey":"people","title":"T\u00E9moins","gridColumns":4,"repeat":{"groupDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf7","minOccurrences":0,"maxOccurrences":5,"allowAdd":true,"allowRemove":true,"allowReorder":false},"elements":[
            {"kind":"field","fieldDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf8","control":"number","label":"\u00C2ge","validation":{"minimum":0,"maximum":120}}]}]}
        """;

    public const string V1Canonical = """{"layoutSchemaVersion":1,"title":"Accused","sections":[{"sectionKey":"main","title":"Main","gridColumns":4,"elements":[{"kind":"field","fieldDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdef","control":"text","label":"First name","layout":{"columnSpan":2,"startOnNewRow":false},"required":true,"validation":{}}]}]}""";

    public const string V1DigestHex = "946c2a8fa32006bd9fa0ef5a9a5c2c0a7f1b45b1cbaf1fc8212519ae1e1e1e18";

    public const string V2Canonical = """{"layoutSchemaVersion":2,"title":"Intake d\u0027\u00E9t\u00E9 \u0026 co \u002B cafe\u0301","sections":[{"sectionKey":"main","title":"Donn\u00E9es","description":"R\u00E9sum\u00E9","gridColumns":4,"elements":[{"kind":"field","fieldDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf0","control":"select","label":"Statut","helpText":"Aide","placeholder":"Choisir","layout":{"columnSpan":2,"startOnNewRow":true,"columnStart":3},"required":true,"validation":{},"protection":{"classification":"Internal","protectionMode":"Standard"},"options":[{"fieldOptionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf1","optionKey":"active","label":"Actif","sortOrder":1,"isActive":true},{"fieldOptionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf2","optionKey":"inactive","label":"Inactif","sortOrder":2,"isActive":false}],"defaultOptionKeys":["active"],"showInForm":false,"readOnly":true,"clearWhenHidden":true,"visibleWhen":{"op":"equals","fieldDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf3","value":"yes"},"optionFilter":{"parentFieldDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf4","parentOptionKeysByOption":{"inactive":["a","b"]}}},{"kind":"field","fieldDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf3","control":"text","label":"Nom","layout":{"columnSpan":4,"startOnNewRow":false},"required":false,"validation":{"maxLength":100,"pattern":"^[a-z]\u002B$"}},{"kind":"documentCollection","fieldDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf5","control":"fileUpload","label":"Pi\u00E8ces","layout":{"columnSpan":4,"startOnNewRow":false},"required":false,"validation":{},"upload":{"allowMultiple":true,"maxFiles":5,"maxFileSizeBytes":1048576,"allowedContentTypes":["application/pdf"]}},{"kind":"relatedFormList","formRelationshipDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf6","label":"Adresses","layout":{"columnSpan":4,"startOnNewRow":false},"required":false,"validation":{},"summaryFieldKeys":["street"]}]},{"sectionKey":"people","title":"T\u00E9moins","repeat":{"groupDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf7","minOccurrences":0,"maxOccurrences":5,"allowAdd":true,"allowRemove":true,"allowReorder":false},"gridColumns":4,"elements":[{"kind":"field","fieldDefinitionId":"0199a2b3-c4d5-7e6f-8123-456789abcdf8","control":"number","label":"\u00C2ge","layout":{"columnSpan":4,"startOnNewRow":false},"required":false,"validation":{"minimum":0,"maximum":120}}]}]}""";

    public const string V2DigestHex = "6d0dcf3ec69d202a6d276c736794db79e879f46dfa85f57f4719fd93247d0808";

    private static string Digest(string canonical) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));

    [Fact]
    public void AStoredV1LayoutReserializesByteForByteWithItsPreC14Digest()
    {
        var canonical = FormLayoutCodec.Serialize(FormLayoutCodec.Parse(V1Stored));
        Assert.Equal(V1Canonical, canonical);
        Assert.Equal(V1DigestHex, Digest(canonical));
        Assert.Equal(canonical, FormLayoutCodec.Serialize(FormLayoutCodec.Parse(canonical))); // stable on re-read
    }

    [Fact]
    public void AStoredV2LayoutReserializesByteForByteWithItsPreC14Digest()
    {
        var canonical = FormLayoutCodec.Serialize(FormLayoutCodec.Parse(V2Stored));
        Assert.Equal(V2Canonical, canonical);
        Assert.Equal(V2DigestHex, Digest(canonical));
        Assert.Equal(canonical, FormLayoutCodec.Serialize(FormLayoutCodec.Parse(canonical)));
        Assert.Contains("e\\u0301", canonical, StringComparison.Ordinal); // the decomposed é is not normalized on read
    }
}
