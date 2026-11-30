using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Features.Exports.ArtifactFormat;
using EnterpriseForms.Application.Features.Exports.Download;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Application.Features.Imports.Sources;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Integrity.Exports;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C13 WP2 (WP-0 §3.1, §3.10, §3.11): the import source readers. Content sniffing; the strict RFC 4180 CSV reader; the closed
/// <c>enterpriseforms.import.records.v1</c> JSON reader; the hardened reader of a same-organization C12 <c>JsonArchive</c> (built here with the
/// real <see cref="StoredZipWriter"/>, manifest contract and an ES256 statement signed with a pinned test key); the TR39 identifier guard.
/// </summary>
public sealed class C13ImportSourceReaderTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly ImportSourceLimits Limits = new();

    // ---------------------------------------------------------------- sniffing

    [Fact]
    public void SnifferIdentifiesTheFormatFromContent()
    {
        Assert.Equal(ImportSourceFormats.JsonArchive, ImportSourceSniffer.Detect([0x50, 0x4B, 0x03, 0x04, 0x14, 0x00]));
        Assert.Equal(ImportSourceFormats.Json, ImportSourceSniffer.Detect("{\"format\":1}"u8));
        Assert.Equal(ImportSourceFormats.Json, ImportSourceSniffer.Detect([0xEF, 0xBB, 0xBF, (byte)' ', (byte)'\r', (byte)'\n', (byte)'\t', (byte)'{']));
        Assert.Equal(ImportSourceFormats.Csv, ImportSourceSniffer.Detect("a,b\r\n1,2"u8));
        Assert.Equal(ImportSourceFormats.Csv, ImportSourceSniffer.Detect([0xEF, 0xBB, 0xBF, (byte)'a']));
        Assert.Equal(ImportSourceFormats.Csv, ImportSourceSniffer.Detect([(byte)'a', 0xC3])); // a head cut inside a multi-byte sequence
        Assert.Equal(ImportSourceErrorCodes.FormatUnsupported, Assert.Throws<ImportSourceException>(() => ImportSourceSniffer.Detect([0x25, 0x50, 0x44, 0x46, 0xFF, 0xFE, 0x00])).Code);
        Assert.Equal(ImportSourceErrorCodes.FormatUnsupported, Assert.Throws<ImportSourceException>(() => ImportSourceSniffer.Detect([(byte)'a', 0xC3, 0x28])).Code);
        Assert.Equal(ImportSourceErrorCodes.FormatUnsupported, Assert.Throws<ImportSourceException>(() => ImportSourceSniffer.Detect("a,b\0"u8)).Code);
    }

    // ---------------------------------------------------------------- CSV

    private static ImportParsedSource Csv(byte[] bytes, ImportSourceLimits? limits = null) => CsvImportReader.Read(new MemoryStream(bytes), limits ?? Limits);

    private static ImportParsedSource Csv(string text, ImportSourceLimits? limits = null) => Csv(Encoding.UTF8.GetBytes(text), limits);

    private static ImportSourceException CsvRefusal(string text, ImportSourceLimits? limits = null) => Assert.Throws<ImportSourceException>(() => Csv(text, limits));

    private static ImportSourceException CsvRefusal(byte[] bytes) => Assert.Throws<ImportSourceException>(() => Csv(bytes));

    private static string?[] Cells(ImportSourceRecord record) => record.Values.Select(v => v.Text).ToArray();

    [Fact]
    public void CsvQuotingEscapesAndEmbeddedLineBreaks()
    {
        var source = Csv("h1,h2\r\n\"a,b\",\"say \"\"hi\"\"\"\r\n\"line1\nline2\r\nline3\",x\r\n\"\",=1+1\r\n");
        Assert.Equal(ImportSourceFormats.Csv, source.Format);
        Assert.Equal(2, source.ColumnCount);
        Assert.Equal(["h1", "h2"], source.Headers);
        Assert.Null(source.Archive);
        Assert.Equal(3, source.Records.Count);
        Assert.Equal(["a,b", "say \"hi\""], Cells(source.Records[0]));
        Assert.Equal(["line1\nline2\r\nline3", "x"], Cells(source.Records[1]));
        Assert.Equal(["", "=1+1"], Cells(source.Records[2])); // formulas are opaque text
        var first = source.Records[0];
        Assert.Equal(1, first.RowNumber);
        Assert.Null(first.SourceRecordKey);
        Assert.Null(first.ParentRowNumber);
        Assert.Empty(first.GroupEntries);
        Assert.Empty(first.Documents);
        Assert.Empty(first.OwnershipClaims);
        Assert.False(first.PartialSource);
        Assert.Equal(["0", "1"], first.Values.Select(v => v.SourceKey));
        Assert.All(source.Records.SelectMany(r => r.Values), v => Assert.Equal(ImportSourceValueKind.Text, v.Kind));
    }

    [Theory]
    [InlineData("\r\n", true, true)]
    [InlineData("\n", false, true)]
    [InlineData("\r", true, false)]
    [InlineData("\n", true, false)]
    public void CsvAcceptsABomAndEveryLineBreakWithAnOptionalFinalBreak(string lineBreak, bool byteOrderMark, bool finalBreak)
    {
        var text = "a,b" + lineBreak + "1,2" + lineBreak + "3,4" + (finalBreak ? lineBreak : string.Empty);
        var bytes = Encoding.UTF8.GetBytes(text);
        var source = Csv(byteOrderMark ? [0xEF, 0xBB, 0xBF, .. bytes] : bytes);
        Assert.Equal(["a", "b"], source.Headers);
        Assert.Equal(2, source.Records.Count);
        Assert.Equal(["1", "2"], Cells(source.Records[0]));
        Assert.Equal(["3", "4"], Cells(source.Records[1]));
        Assert.Equal([1, 2], source.Records.Select(r => r.RowNumber));
    }

    [Fact]
    public void CsvIgnoresOnlyACompletelyBlankLastLineAndKeepsEmptyCells()
    {
        Assert.Single(Csv("a,b\n1,2\n\n").Records);
        Assert.Equal(["1", ""], Cells(Csv("a,b\n1,\n").Records.Single()));
        var single = Csv("a\n\nx\n\n");
        Assert.Equal(2, single.Records.Count);
        Assert.Equal([""], Cells(single.Records[0]));
        Assert.Equal(["x"], Cells(single.Records[1]));
        Assert.Equal([""], Cells(Csv("a\n\"\"\n").Records.Single())); // a quoted empty cell is a value, not a blank line
        Assert.Equal(ImportSourceErrorCodes.Malformed, CsvRefusal("a,b\n\n1,2\n").Code); // a blank line that is not the last one is a short row
    }

    [Fact]
    public void CsvNormalizesHeadersAndCellsToNfcAndAllowsOneEmptyHeader()
    {
        var source = Csv("e\u0301,\na\u030A,2\n");
        Assert.Equal(["\u00E9", ""], source.Headers);
        Assert.Equal(["\u00E5", "2"], Cells(source.Records.Single()));
    }

    [Theory]
    [InlineData("a,b\n1,x\"y\n", 1, 1)] // bare quote in an unquoted field
    [InlineData("a\n\"x\"y\n", 1, 0)] // text after a closing quote
    [InlineData("a\n\"x\n", 1, 0)] // unterminated quote
    [InlineData("a,b,a\n", 0, 2)] // duplicate header
    [InlineData("e\u0301,\u00E9\n", 0, 1)] // NFC-equal duplicate header
    [InlineData(",\n", 0, 1)] // a second empty header
    [InlineData("a\nx\0y\n", 1, 0)] // NUL
    public void CsvRefusesSyntaxErrorsByLocation(string text, int row, int column)
    {
        var refusal = CsvRefusal(text);
        Assert.Equal(ImportSourceErrorCodes.Malformed, refusal.Code);
        Assert.Equal(row, refusal.RowNumber);
        Assert.Equal(column, refusal.ColumnIndex);
    }

    [Theory]
    [InlineData("a,b\n1,2,3\n")]
    [InlineData("a,b\n1\n")]
    [InlineData("")]
    public void CsvRefusesRaggedRowsAndAMissingHeader(string text) => Assert.Equal(ImportSourceErrorCodes.Malformed, CsvRefusal(text).Code);

    [Fact]
    public void CsvRefusesInvalidUtf8WithoutEchoingIt()
    {
        var refusal = CsvRefusal([(byte)'a', (byte)'\n', (byte)'o', (byte)'k', (byte)'\n', 0xC3, 0x28, (byte)'\n']);
        Assert.Equal(ImportSourceErrorCodes.Malformed, refusal.Code);
        Assert.Equal(2, refusal.RowNumber);
        Assert.Equal(ImportSourceErrorCodes.Malformed, CsvRefusal([(byte)'a', (byte)'\n', 0xED, 0xA0, 0x80, (byte)'\n']).Code); // an encoded surrogate
    }

    [Fact]
    public void CsvLimitsColumnsLineLengthRowsAndSize()
    {
        Assert.Equal(3, Csv("a,b,c\n1,2,3\n", Limits with { MaximumCsvColumns = 3 }).ColumnCount);
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, CsvRefusal("a,b,c,d\n", Limits with { MaximumCsvColumns = 3 }).Code);
        var line = CsvRefusal("a\n" + new string('x', 11) + "\n", Limits with { MaximumCsvLineBytes = 10 });
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, line.Code);
        Assert.Equal(1, line.RowNumber);
        Assert.Single(Csv("a\n" + new string('x', 10) + "\n", Limits with { MaximumCsvLineBytes = 10 }).Records);
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, CsvRefusal("a\n\"12345\n67890\"\n", Limits with { MaximumCsvLineBytes = 10 }).Code); // quoted newlines count
        var rows = CsvRefusal("a\n1\n2\n3\n", Limits with { MaximumItems = 2 });
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, rows.Code);
        Assert.Equal(3, rows.RowNumber);
        Assert.Equal(2, Csv("a\n1\n2\n", Limits with { MaximumItems = 2 }).Records.Count);
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, CsvRefusal("a,b\n1,2\n", Limits with { MaximumTextSourceBytes = 5 }).Code);
    }

    // ---------------------------------------------------------------- JSON

    private static ImportParsedSource Json(string text, ImportSourceLimits? limits = null) => JsonImportReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(text)), limits ?? Limits);

    private static ImportSourceException JsonRefusal(string text, ImportSourceLimits? limits = null) => Assert.Throws<ImportSourceException>(() => Json(text, limits));

    private static string Doc(string records) => "{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[" + records + "]}";

    [Fact]
    public void JsonReadsNestedRecordsInPreorderWithTypedValuesGroupsAndClaims()
    {
        var source = Json("""
            {
              "records": [
                {
                  "children": {
                    "kids": [
                      { "recordKey": "c1", "children": { "sub": [ { "recordKey": "g1" } ] }, "values": { "name": "child" } },
                      { "recordKey": "c2" }
                    ]
                  },
                  "recordKey": "r1",
                  "values": { "text": "Hello", "amount": 12.50, "big": 1e3, "flag": true, "off": false, "nothing": null, "pick": ["x", "y"] },
                  "groups": { "aliases": [ { "alias": "A" }, { "alias": "B", "n": 2 } ] },
                  "shares": [ { "user": "someone" } ],
                  "owner": "attacker@example.invalid"
                },
                { "recordKey": "e\u0301" }
              ],
              "format": "enterpriseforms.import.records.v1"
            }
            """);
        Assert.Equal(ImportSourceFormats.Json, source.Format);
        Assert.Equal(0, source.ColumnCount);
        Assert.Empty(source.Headers);
        Assert.Equal(["r1", "c1", "g1", "c2", "\u00E9"], source.Records.Select(r => r.SourceRecordKey));
        Assert.Equal([1, 2, 3, 4, 5], source.Records.Select(r => r.RowNumber));
        Assert.Equal([null, 1, 2, 1, null], source.Records.Select(r => r.ParentRowNumber));
        Assert.Equal([null, "kids", "sub", "kids", null], source.Records.Select(r => r.ParentRelationshipKey));
        var root = source.Records[0];
        Assert.Equal(["owner", "shares"], root.OwnershipClaims);
        Assert.Empty(source.Records[1].OwnershipClaims);
        var values = root.Values.ToDictionary(v => v.SourceKey);
        Assert.Equal((ImportSourceValueKind.Text, "Hello"), (values["text"].Kind, values["text"].Text));
        Assert.Equal((ImportSourceValueKind.Number, "12.50"), (values["amount"].Kind, values["amount"].Text));
        Assert.Equal("1e3", values["big"].Text);
        Assert.Equal((ImportSourceValueKind.Boolean, "true"), (values["flag"].Kind, values["flag"].Text));
        Assert.Equal("false", values["off"].Text);
        Assert.Equal((ImportSourceValueKind.Null, null), (values["nothing"].Kind, values["nothing"].Text));
        Assert.Equal(ImportSourceValueKind.List, values["pick"].Kind);
        Assert.Equal(["x", "y"], values["pick"].Items!);
        Assert.Equal(2, root.GroupEntries.Count);
        Assert.All(root.GroupEntries, g => Assert.Equal("aliases", g.GroupKey));
        Assert.Equal(["1", "2"], root.GroupEntries.Select(g => g.OccurrenceKey));
        Assert.Equal(["alias", "n"], root.GroupEntries[1].Values.Select(v => v.SourceKey));
        Assert.All(source.Records, r => Assert.False(r.PartialSource));
        Assert.All(source.Records, r => Assert.Null(r.SourceFormDefinitionId));
    }

    [Fact]
    public void JsonAcceptsABomAnEmptyRecordListAndAValidSurrogatePair()
    {
        var bytes = Encoding.UTF8.GetBytes(Doc("""{ "values": { "smile": "\uD83D\uDE00" } }"""));
        var source = JsonImportReader.Read(new MemoryStream([0xEF, 0xBB, 0xBF, .. bytes]), Limits);
        Assert.Equal("\U0001F600", source.Records.Single().Values.Single().Text);
        Assert.Empty(Json(Doc(string.Empty)).Records);
    }

    [Theory]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"format\":\"enterpriseforms.import.records.v1\",\"records\":[]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{},\"values\":{}}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"a\":1,\"a\":2}}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"a\":1,\"\\u0061\":2}}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"\u00E9\":1,\"e\u0301\":2}}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"owner\":{\"x\":1,\"x\":2}}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"groups\":{\"g\":[{\"a\":1,\"a\":1}]}}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"children\":{\"r\":[],\"r\":[]}}]}")]
    public void JsonRefusesDuplicatePropertyNamesAnywhere(string text) => Assert.Equal(ImportSourceErrorCodes.Malformed, JsonRefusal(text).Code);

    [Theory]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[],\"extra\":1}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"fieldDefinitionId\":\"x\"}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"documents\":[]}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v2\",\"records\":[]}")]
    [InlineData("{\"records\":[]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\"}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":{}}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[1]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"a\":{}}}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"a\":[\"x\",1]}}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":[]}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"recordKey\":7}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"recordKey\":\"\"}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"recordKey\":null}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"groups\":{\"g\":{}}}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"children\":{\"r\":[1]}}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[]} {}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[]} x")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[] /* c */}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[],}")]
    [InlineData("[]")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"a\":\"\\uD800\"}}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"\\uDC00\":\"x\"}}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"owner\":\"\\uD800x\"}]}")]
    [InlineData("{\"format\":\"enterpriseforms.import.records.v1\",\"records\":[{\"values\":{\"a\":[\"\\uDBFF\"]}}]}")]
    public void JsonRefusesUnknownPropertiesWrongTypesLoneSurrogatesAndTrailingContent(string text) => Assert.Equal(ImportSourceErrorCodes.Malformed, JsonRefusal(text).Code);

    [Fact]
    public void JsonRefusesARecordKeyLongerThan256CharactersAndInvalidUtf8()
    {
        Assert.Single(Json(Doc("{\"recordKey\":\"" + new string('k', 256) + "\"}")).Records);
        Assert.Equal(ImportSourceErrorCodes.Malformed, JsonRefusal(Doc("{\"recordKey\":\"" + new string('k', 257) + "\"}")).Code);
        var prefix = Encoding.UTF8.GetBytes(Doc("{\"values\":{\"a\":\"").TrimEnd(']', '}'));
        byte[] Raw(params byte[] middle) => [.. prefix, .. middle, .. "\"}}]}"u8];
        Assert.Equal(ImportSourceErrorCodes.Malformed, Assert.Throws<ImportSourceException>(() => JsonImportReader.Read(new MemoryStream(Raw(0xED, 0xA0, 0x80)), Limits)).Code); // raw lone surrogate
        Assert.Equal(ImportSourceErrorCodes.Malformed, Assert.Throws<ImportSourceException>(() => JsonImportReader.Read(new MemoryStream(Raw(0xC3, 0x28)), Limits)).Code);
        Assert.Single(JsonImportReader.Read(new MemoryStream(Raw(0xC3, 0xA9)), Limits).Records);
    }

    [Fact]
    public void JsonLimitsDepthTokensRecordsTreeDepthValuesAndSize()
    {
        var deepClaim = Doc("{\"owner\":" + new string('[', 40) + new string(']', 40) + "}");
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, JsonRefusal(deepClaim).Code);
        Assert.Single(Json(Doc("{\"owner\":[[]]}"), Limits with { MaximumJsonDepth = 5 }).Records); // depth 5: root, records, record, owner, inner
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, JsonRefusal(Doc("{\"owner\":[[[]]]}"), Limits with { MaximumJsonDepth = 5 }).Code);
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, JsonRefusal(Doc("{},{},{},{}"), Limits with { MaximumJsonTokens = 10 }).Code);
        var tree = Doc("{\"children\":{\"r\":[{\"children\":{\"r\":[{}]}}]}}");
        Assert.Equal(3, Json(tree).Records.Count);
        var items = JsonRefusal(tree, Limits with { MaximumItems = 2 });
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, items.Code);
        Assert.Equal(3, items.RowNumber);
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, JsonRefusal(tree, Limits with { MaximumTreeDepth = 2 }).Code);
        var fields = Doc("{\"values\":{\"a\":1,\"b\":2},\"groups\":{\"g\":[{\"c\":3}]}}");
        Assert.Single(Json(fields, Limits with { MaximumFieldsPerRow = 3 }).Records);
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, JsonRefusal(fields, Limits with { MaximumFieldsPerRow = 2 }).Code);
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, JsonRefusal(Doc("{}"), Limits with { MaximumTextSourceBytes = 20 }).Code);
    }

    // ---------------------------------------------------------------- archive world

    private const string KeyName = "export-manifest-seal-v1";

    private sealed class MemorySource(byte[] bytes) : IImportSourceBytes
    {
        public List<(long Offset, long Length)> Reads { get; } = [];

        public long Length => bytes.Length;

        public Task<Stream> OpenAsync(long offset, long length, CancellationToken cancellationToken)
        {
            Reads.Add((offset, length));
            var start = (int)Math.Min(offset, bytes.Length);
            var count = (int)Math.Min(length, bytes.Length - start);
            return Task.FromResult<Stream>(new MemoryStream(bytes, start, count, writable: false));
        }
    }

    /// <summary>A same-organization C12 archive: Root1 (values, options, a group, two versions of one document, Child1), Root2 (partial).</summary>
    private sealed class ArchiveWorld : IDisposable
    {
        public ECDsa Key { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public Guid Organization { get; } = Guid.CreateVersion7();

        public Guid Requester { get; } = Guid.CreateVersion7();

        public Guid Job { get; } = Guid.CreateVersion7();

        public Guid Authorization { get; } = Guid.CreateVersion7();

        public Guid FormA { get; } = Guid.CreateVersion7();

        public Guid FormB { get; } = Guid.CreateVersion7();

        public Guid VersionA { get; } = Guid.CreateVersion7();

        public Guid VersionB { get; } = Guid.CreateVersion7();

        public Guid Root1 { get; } = Guid.CreateVersion7();

        public Guid Child1 { get; } = Guid.CreateVersion7();

        public Guid Root2 { get; } = Guid.CreateVersion7();

        public Guid FieldText { get; } = Guid.CreateVersion7();

        public Guid FieldNumber { get; } = Guid.CreateVersion7();

        public Guid FieldBoolean { get; } = Guid.CreateVersion7();

        public Guid FieldNull { get; } = Guid.CreateVersion7();

        public Guid FieldOption { get; } = Guid.CreateVersion7();

        public Guid FieldGroupText { get; } = Guid.CreateVersion7();

        public Guid FieldFile { get; } = Guid.CreateVersion7();

        public Guid FieldChild { get; } = Guid.CreateVersion7();

        public Guid Group1 { get; } = Guid.CreateVersion7();

        public Guid OptionX { get; } = Guid.CreateVersion7();

        public Guid OptionY { get; } = Guid.CreateVersion7();

        public Guid Attachment { get; } = Guid.CreateVersion7();

        public byte[] DocumentV1 { get; } = RandomNumberGenerator.GetBytes(100);

        public byte[] DocumentV2 { get; } = RandomNumberGenerator.GetBytes(200);

        public DateTimeOffset PublishedOn { get; } = new(2026, 11, 29, 10, 30, 0, 123, TimeSpan.Zero);

        public AuthorityExportSigningKeys Keys(ECDsa? key = null)
        {
            var spki = (key ?? Key).ExportSubjectPublicKeyInfo();
            return new AuthorityExportSigningKeys("ES256", ExportManifestSealV1.Domain, true,
                [new AuthorityExportSigningKey(KeyName, 1, Convert.ToBase64String(spki), Convert.ToHexStringLower(SHA256.HashData(spki)), null, null, true)]);
        }

        public ImportArchiveExpectations Expect(Guid? organization = null, Guid? importer = null, bool requireBinding = true, ECDsa? key = null, IReadOnlyCollection<string>? fingerprints = null) =>
            new(organization ?? Organization, importer ?? Requester, requireBinding, Keys(key), fingerprints ?? []);

        public static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

        public static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement.Clone();

        public string DocumentName(int version) => ExportEntryNames.Document(Attachment, version, version == 1 ? "report.pdf" : "report-v2.pdf");

        public List<ExportRecordEntryV1> Records() =>
        [
            new(1, Root1, FormA, VersionA, 3, Guid.CreateVersion7(), "Complete", "Draft", null, "America/Toronto",
            [
                new(FieldText, null, "FieldValue", Guid.CreateVersion7(), "String", Element("\"hello\""), null, null),
                new(FieldNumber, null, "FieldValue", Guid.CreateVersion7(), "Decimal", Element("12.50"), null, null),
                new(FieldBoolean, null, "FieldValue", Guid.CreateVersion7(), "Boolean", Element("true"), null, null),
                new(FieldNull, null, "FieldValue", Guid.CreateVersion7(), "String", Element("null"), null, null),
                new(FieldOption, null, "FieldSelection", Guid.CreateVersion7(), "Option", Element("\"" + OptionX.ToString("D") + "\""), OptionX, "X"),
                new(FieldOption, null, "FieldSelection", Guid.CreateVersion7(), "Option", Element("\"" + OptionY.ToString("D") + "\""), OptionY, "Y"),
                new(FieldGroupText, Group1, "FieldValue", Guid.CreateVersion7(), "String", Element("\"in group\""), null, null),
            ],
            [Child1],
            [
                new(Attachment, 1, FieldFile, DocumentName(1), "application/pdf", DocumentV1.Length, Sha(DocumentV1), true),
                new(Attachment, 2, FieldFile, DocumentName(2), "application/pdf", DocumentV2.Length, Sha(DocumentV2), false),
            ]),
            new(1, Child1, FormB, VersionB, 1, Guid.CreateVersion7(), "Complete", "Draft", null, "America/Toronto",
                [new(FieldChild, null, "FieldValue", Guid.CreateVersion7(), "String", Element("\"child value\""), null, null)], [], []),
            new(1, Root2, FormA, VersionA, 1, Guid.CreateVersion7(), "Partial", null, null, "America/Toronto",
                [new(FieldText, null, "FieldValue", Guid.CreateVersion7(), "String", Element("\"partial\""), null, null)], [], []),
        ];

        public void Dispose() => Key.Dispose();
    }

    private sealed class ArchiveSpec
    {
        public Func<List<ExportRecordEntryV1>, List<ExportRecordEntryV1>>? RecordEdit { get; init; }

        public Func<string, byte[], byte[]>? ContentEdit { get; init; }

        public Func<ExportManifestV1, ExportManifestV1>? ManifestEdit { get; init; }

        public Func<ExportManifestStatementV1, ExportManifestStatementV1>? StatementEdit { get; init; }

        /// <summary>Replaces the signed statement bytes after signing (the signature stays the original one).</summary>
        public Func<ExportManifestStatementV1, ExportManifestStatementV1>? StatementTamper { get; init; }

        public Func<List<(string Name, byte[] Data)>, List<(string Name, byte[] Data)>>? EntriesEdit { get; init; }
    }

    /// <summary>Entries of the delivered archive in C12 order: records and their documents, layouts, the manifest, the signature.</summary>
    private static List<(string Name, byte[] Data)> Entries(ArchiveWorld w, ArchiveSpec? spec = null)
    {
        spec ??= new ArchiveSpec();
        var records = w.Records();
        records = spec.RecordEdit?.Invoke(records) ?? records;
        var entries = new List<(string Name, byte[] Data)>();
        var manifestEntries = new List<ExportManifestEntryV1>();
        void Add(string name, byte[] data)
        {
            data = spec.ContentEdit?.Invoke(name, data) ?? data;
            entries.Add((name, data));
            manifestEntries.Add(new ExportManifestEntryV1(name, ArchiveWorld.Sha(data), data.Length));
        }

        foreach (var record in records)
        {
            Add(ExportEntryNames.Record(record.FormRecordId), ExportJson.Serialize(record));
            foreach (var document in record.Documents)
            {
                Add(document.EntryName, document.VersionNumber == 1 ? w.DocumentV1 : w.DocumentV2);
            }
        }

        Add(ExportEntryNames.Layout(w.VersionA), "{\"layoutSchemaVersion\":2,\"sections\":[]}"u8.ToArray());
        var byId = records.ToDictionary(r => r.FormRecordId);
        var manifestOrder = new[] { w.Child1, w.Root1, w.Root2 }.Where(byId.ContainsKey).Concat(records.Select(r => r.FormRecordId).Where(id => id != w.Child1 && id != w.Root1 && id != w.Root2));
        var manifestRecords = manifestOrder.Select(id => byId[id]).Select(r => new ExportManifestRecordV1(r.FormRecordId, r.FormDefinitionId, r.FormVersionId, r.ContentRevision, r.CommittedOperationId,
            r.Projection == "Complete" ? new string('a', 64) : null, r.Projection == "Complete" ? 9 : null,
            r.Values.Select(v => new ExportManifestItemV1(v.ItemKind, v.ItemId, v.FieldDefinitionId, v.FormRecordGroupId)).ToList(),
            r.Documents.Select(d => new ExportManifestDocumentReferenceV1(d.FileAttachmentId, d.VersionNumber)).ToList(), r.ChildFormRecordIds)).ToList();
        var recordSetDigest = ExportManifestSealV1.RecordSetDigest(manifestRecords.Select(r => new ExportRecordLineV1(r.FormRecordId, r.FormDefinitionId, r.CommittedOperationId)));
        var manifest = new ExportManifestV1(ExportManifestJsonV1.SchemaVersion, w.Job, w.Organization, "AuthorizedProjection", "JsonArchive", w.PublishedOn.AddMinutes(-1), w.Requester, w.Authorization,
            recordSetDigest, 7, new ExportManifestValueConventionsV1(ExportManifestJsonV1.InvariantValueFormat, "America/Toronto"),
            new ExportManifestIdentityMappingV1(ExportManifestJsonV1.OrganizationLocalIdentifiers, true),
            [new ExportManifestFieldV1(w.FieldText, w.FormA, "Text", "String", "Internal")],
            manifestRecords,
            records.SelectMany(r => r.Documents.Select(d => new ExportManifestDocumentV1(d.FileAttachmentId, d.VersionNumber, r.FormRecordId, d.ContentType, d.ByteLength, d.Sha256))).ToList(),
            manifestEntries, false, null);
        manifest = spec.ManifestEdit?.Invoke(manifest) ?? manifest;
        var manifestBytes = ExportManifestJsonV1.Serialize(manifest);
        var statement = new ExportManifestStatementV1(w.Organization, w.Job, w.Authorization, w.Requester, manifest.RecordSetDigest, ArchiveWorld.Sha(manifestBytes), null,
            new string('b', 64), "AuthorizedProjection", "JsonArchive", w.PublishedOn, KeyName, 1);
        statement = spec.StatementEdit?.Invoke(statement) ?? statement;
        var statementBytes = ExportManifestSealV1.Serialize(statement);
        var signature = w.Key.SignData(statementBytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        if (spec.StatementTamper is { } tamper)
        {
            statementBytes = ExportManifestSealV1.Serialize(tamper(statement));
        }

        var publication = new AuthorityExportPublication(statement.ManifestSha256, statement.RecordSetDigest, statement.ArtifactPartsDigest, null, [],
            Convert.ToBase64String(statementBytes), Convert.ToBase64String(signature), "ES256", KeyName, 1, w.PublishedOn, w.PublishedOn.AddDays(1));
        entries.Add((ExportEntryNames.Manifest, manifestBytes));
        entries.Add((ExportEntryNames.ManifestSignature, ExportJson.Serialize(ExportSignatureDocuments.Build(publication))));
        return spec.EntriesEdit?.Invoke(entries) ?? entries;
    }

    private static async Task<byte[]> ZipAsync(IEnumerable<(string Name, byte[] Data)> entries)
    {
        using var output = new MemoryStream();
        var zip = new StoredZipWriter(output, new DateTimeOffset(2026, 11, 29, 10, 30, 0, TimeSpan.Zero));
        foreach (var (name, data) in entries)
        {
            var crc = Crc32Accumulator.Create();
            crc.Append(data);
            await zip.BeginEntryAsync(new StoredZipEntry(name, data.Length, crc.Value), Ct);
            await zip.WriteAsync(data, Ct);
            zip.EndEntry();
        }

        await zip.FinishAsync(Ct);
        return output.ToArray();
    }

    /// <summary>A stored ZIP built byte by byte (names the real writer refuses; flags, attributes and gaps of a hostile archive).</summary>
    private static byte[] RawZip(IEnumerable<(byte[] Name, byte[] Data)> entries, ushort flags = 0x0800, int gapAfterFirst = 0)
    {
        using var output = new MemoryStream();
        var central = new MemoryStream();
        var count = 0;
        foreach (var (name, data) in entries)
        {
            var crc = Crc32Accumulator.Create();
            crc.Append(data);
            var offset = (uint)output.Position;
            var local = new byte[30];
            BinaryPrimitives.WriteUInt32LittleEndian(local, 0x04034b50);
            BinaryPrimitives.WriteUInt16LittleEndian(local.AsSpan(4), 20);
            BinaryPrimitives.WriteUInt16LittleEndian(local.AsSpan(6), flags);
            BinaryPrimitives.WriteUInt32LittleEndian(local.AsSpan(14), crc.Value);
            BinaryPrimitives.WriteUInt32LittleEndian(local.AsSpan(18), (uint)data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(local.AsSpan(22), (uint)data.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(local.AsSpan(26), (ushort)name.Length);
            output.Write(local);
            output.Write(name);
            output.Write(data);
            if (count == 0 && gapAfterFirst > 0)
            {
                output.Write(new byte[gapAfterFirst]);
            }

            var header = new byte[46];
            BinaryPrimitives.WriteUInt32LittleEndian(header, 0x02014b50);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 20);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 20);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), flags);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), crc.Value);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), (uint)data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), (uint)data.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28), (ushort)name.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(42), offset);
            central.Write(header);
            central.Write(name);
            count++;
        }

        var centralStart = (uint)output.Position;
        central.Position = 0;
        central.CopyTo(output);
        var end = new byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(end, 0x06054b50);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(8), (ushort)count);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(10), (ushort)count);
        BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(12), (uint)(output.Position - centralStart));
        BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(16), centralStart);
        output.Write(end);
        return output.ToArray();
    }

    /// <summary>Offsets of the central directory headers.</summary>
    private static List<int> CentralHeaders(byte[] zip)
    {
        var count = BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(zip.Length - 12));
        var position = (int)BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(zip.Length - 6));
        var result = new List<int>();
        for (var i = 0; i < count; i++)
        {
            result.Add(position);
            position += 46 + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(position + 28));
        }

        return result;
    }

    private static int LocalHeader(byte[] zip, int entry) => (int)BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(CentralHeaders(zip)[entry] + 42));

    private static async Task<ImportParsedSource> ReadAsync(byte[] zip, ImportArchiveExpectations expected, ImportSourceLimits? limits = null, List<string>? scanned = null) =>
        await ArchiveImportReader.ReadAsync(new MemorySource(zip), expected, limits ?? Limits, (bytes, _) =>
        {
            scanned?.Add(ArchiveWorld.Sha(bytes.ToArray()));
            return Task.CompletedTask;
        }, Ct);

    private static async Task<ImportSourceException> RefusalAsync(byte[] zip, ImportArchiveExpectations expected, ImportSourceLimits? limits = null) =>
        await Assert.ThrowsAsync<ImportSourceException>(() => ReadAsync(zip, expected, limits));

    private static async Task<string> RefusedCodeAsync(ArchiveWorld w, ArchiveSpec spec, ImportArchiveExpectations? expected = null, ImportSourceLimits? limits = null) =>
        (await RefusalAsync(await ZipAsync(Entries(w, spec)), expected ?? w.Expect(), limits)).Code;

    // ---------------------------------------------------------------- archive: valid round trip

    [Fact]
    public async Task ArchiveRoundTripOfAC12StyleArchive()
    {
        using var w = new ArchiveWorld();
        var entries = Entries(w);
        var zip = await ZipAsync(entries);
        var scanned = new List<string>();
        var source = await ReadAsync(zip, w.Expect(), scanned: scanned);

        Assert.Equal(ImportSourceFormats.JsonArchive, source.Format);
        Assert.Equal(0, source.ColumnCount);
        Assert.Empty(source.Headers);
        var manifestBytes = entries.Single(e => e.Name == ExportEntryNames.Manifest).Data;
        Assert.Equal(new ImportArchiveStatement(w.Organization, w.Job, w.Authorization, w.Requester, ArchiveWorld.Sha(manifestBytes), w.PublishedOn), source.Archive);

        // Preorder: roots in manifest order (Root1, Root2; Child1 is listed first but has a signed parent), children after their parent.
        Assert.Equal([w.Root1, w.Child1, w.Root2], source.Records.Select(r => Guid.Parse(r.SourceRecordKey!)));
        Assert.Equal([1, 2, 3], source.Records.Select(r => r.RowNumber));
        Assert.Equal([null, 1, null], source.Records.Select(r => r.ParentRowNumber));
        Assert.All(source.Records, r => Assert.Null(r.ParentRelationshipKey));
        Assert.Equal([w.FormA, w.FormB, w.FormA], source.Records.Select(r => r.SourceFormDefinitionId));
        Assert.Equal([false, false, true], source.Records.Select(r => r.PartialSource));
        Assert.All(source.Records, r => Assert.Empty(r.OwnershipClaims));

        var root = source.Records[0];
        Assert.Equal(new[] { w.FieldText, w.FieldNumber, w.FieldBoolean, w.FieldNull, w.FieldOption }.Select(f => f.ToString("D")), root.Values.Select(v => v.SourceKey));
        Assert.Equal((ImportSourceValueKind.Text, "hello"), (root.Values[0].Kind, root.Values[0].Text));
        Assert.Equal((ImportSourceValueKind.Text, "12.50"), (root.Values[1].Kind, root.Values[1].Text));
        Assert.Equal((ImportSourceValueKind.Text, "true"), (root.Values[2].Kind, root.Values[2].Text));
        Assert.Equal((ImportSourceValueKind.Null, null), (root.Values[3].Kind, root.Values[3].Text));
        Assert.Equal(ImportSourceValueKind.List, root.Values[4].Kind);
        Assert.Equal([w.OptionX.ToString("D"), w.OptionY.ToString("D")], root.Values[4].Items!);
        var group = Assert.Single(root.GroupEntries);
        Assert.Null(group.GroupKey);
        Assert.Equal(w.Group1.ToString("D"), group.OccurrenceKey);
        Assert.Equal("in group", Assert.Single(group.Values).Text);

        Assert.Equal(2, root.Documents.Count);
        Assert.Equal([1, 2], root.Documents.Select(d => d.VersionNumber));
        foreach (var (document, bytes) in root.Documents.Zip(new[] { w.DocumentV1, w.DocumentV2 }))
        {
            Assert.Equal(w.Attachment, document.SourceFileAttachmentId);
            Assert.Equal(w.FieldFile, document.FieldDefinitionId);
            Assert.Equal(bytes.Length, document.ByteLength);
            Assert.Equal(ArchiveWorld.Sha(bytes), document.Sha256Hex);
            Assert.Equal(bytes, zip.AsSpan((int)document.DataOffset, (int)document.ByteLength).ToArray());
            Assert.Equal(entries.FindIndex(e => e.Name == w.DocumentName(document.VersionNumber)), document.EntryIndex);
        }

        // Every JSON entry (manifest, signature, records, layout) was scanned; documents are not scanned here (the document pipeline does).
        var json = entries.Where(e => !e.Name.StartsWith("documents/", StringComparison.Ordinal)).Select(e => ArchiveWorld.Sha(e.Data)).Order().ToList();
        Assert.Equal(json, scanned.Order().ToList());
        Assert.DoesNotContain(ArchiveWorld.Sha(w.DocumentV2), scanned);
    }

    [Fact]
    public async Task ArchiveScansManifestAndSignatureBeforeParsingThem()
    {
        using var w = new ArchiveWorld();
        var zip = await ZipAsync(Entries(w));
        var calls = 0;
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => ArchiveImportReader.ReadAsync(new MemorySource(zip), w.Expect(), Limits, (_, _) =>
        {
            calls++;
            throw new InvalidOperationException("scanner refused");
        }, Ct));
        Assert.Equal("scanner refused", refusal.Message);
        Assert.Equal(1, calls);
    }

    // ---------------------------------------------------------------- archive: authenticity

    [Fact]
    public async Task ArchiveRefusesAnUnknownOrUntrustedKey()
    {
        using var w = new ArchiveWorld();
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var zip = await ZipAsync(Entries(w));
        Assert.Equal(ImportSourceErrorCodes.ArchiveSignatureInvalid, (await RefusalAsync(zip, w.Expect(key: other))).Code);
        Assert.Equal(ImportSourceErrorCodes.ArchiveSignatureInvalid, (await RefusalAsync(zip, w.Expect(fingerprints: [new string('c', 64)]))).Code);
        var pinned = ArchiveWorld.Sha(w.Key.ExportSubjectPublicKeyInfo());
        Assert.Equal(3, (await ReadAsync(zip, w.Expect(fingerprints: [pinned]))).Records.Count);
    }

    [Fact]
    public async Task ArchiveIsBoundToTheOrganizationAndByDefaultToTheRequester()
    {
        using var w = new ArchiveWorld();
        var zip = await ZipAsync(Entries(w));
        Assert.Equal(ImportSourceErrorCodes.ArchiveOrganizationMismatch, (await RefusalAsync(zip, w.Expect(organization: Guid.CreateVersion7()))).Code);
        Assert.Equal(ImportSourceErrorCodes.ArchiveRequesterMismatch, (await RefusalAsync(zip, w.Expect(importer: Guid.CreateVersion7()))).Code);
        Assert.Equal(3, (await ReadAsync(zip, w.Expect(importer: Guid.CreateVersion7(), requireBinding: false))).Records.Count);
        Assert.Equal(ImportSourceErrorCodes.ArchiveOrganizationMismatch, (await RefusalAsync(zip, w.Expect(organization: Guid.CreateVersion7(), requireBinding: false))).Code);
    }

    [Fact]
    public async Task ArchiveRefusesASubstitutedManifestAndATamperedStatement()
    {
        using var w = new ArchiveWorld();
        var substitute = ExportManifestJsonV1.Serialize(ExportManifestJsonV1.Parse(Entries(w).Single(e => e.Name == ExportEntryNames.Manifest).Data) with { AuthorizationRevision = 8 });
        Assert.Equal(ImportSourceErrorCodes.ArchiveSignatureInvalid, await RefusedCodeAsync(w, new ArchiveSpec
        {
            EntriesEdit = list => list.Select(e => e.Name == ExportEntryNames.Manifest ? (e.Name, substitute) : e).ToList(),
        }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveSignatureInvalid, await RefusedCodeAsync(w, new ArchiveSpec { StatementTamper = s => s with { RequestedByUserId = Guid.CreateVersion7() } }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveSignatureInvalid, await RefusedCodeAsync(w, new ArchiveSpec { StatementTamper = s => s with { OrganizationId = Guid.CreateVersion7() } }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveSignatureInvalid, await RefusedCodeAsync(w, new ArchiveSpec { StatementEdit = s => s with { ManifestSha256 = new string('d', 64) } }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveSignatureInvalid, await RefusedCodeAsync(w, new ArchiveSpec
        {
            EntriesEdit = list => list.Select(e => e.Name == ExportEntryNames.ManifestSignature ? (e.Name, "{\"statementBase64\":\"\"}"u8.ToArray()) : e).ToList(),
        }));
        // A correctly signed statement for another job (or another format) than the manifest's.
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec { StatementEdit = s => s with { ExportJobId = Guid.CreateVersion7() } }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec { StatementEdit = s => s with { Format = "Csv", ContentSha256 = new string('e', 64) } }));
    }

    // ---------------------------------------------------------------- archive: integrity

    [Fact]
    public async Task ArchiveRefusesMissingExtraAndDuplicateEntries()
    {
        using var w = new ArchiveWorld();
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec { EntriesEdit = l => l.Where(e => e.Name != w.DocumentName(2)).ToList() }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec { EntriesEdit = l => l.Where(e => e.Name != ExportEntryNames.Record(w.Root2)).ToList() }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec { EntriesEdit = l => l.Where(e => e.Name != ExportEntryNames.Manifest).ToList() }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec { EntriesEdit = l => l.Where(e => e.Name != ExportEntryNames.ManifestSignature).ToList() }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec { EntriesEdit = l => [.. l, (ExportEntryNames.Document(Guid.CreateVersion7(), 1, "x.bin"), [1, 2, 3])] }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec { EntriesEdit = l => [.. l, (ExportEntryNames.Record(Guid.CreateVersion7()), "{}"u8.ToArray())] }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec { EntriesEdit = l => [l[0], .. l] }));
        // AC-C13-15: a reordered entry in a consistently rebuilt archive (headers, CRCs, contiguous data) — the signed manifest binds the order:
        // two listed entries swapped, a listed entry moved after the others, the manifest and signature first, and the two swapped at the end.
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec { EntriesEdit = l => [l[1], l[0], .. l.Skip(2)] }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec { EntriesEdit = l => [.. l.Skip(1).Take(l.Count - 3), l[0], .. l.TakeLast(2)] }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec { EntriesEdit = l => [.. l.TakeLast(2), .. l.Take(l.Count - 2)] }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec { EntriesEdit = l => [.. l.Take(l.Count - 2), l[^1], l[^2]] }));
        // A changed document of equal length passes the container and listing checks; its bytes are verified by the executor.
        var changed = await ReadAsync(await ZipAsync(Entries(w, new ArchiveSpec
        {
            EntriesEdit = l => l.Select(e => e.Name == w.DocumentName(1) ? (e.Name, new byte[100]) : e).ToList(),
        })), w.Expect());
        Assert.Equal(ArchiveWorld.Sha(w.DocumentV1), changed.Records[0].Documents[0].Sha256Hex);
        // A changed JSON entry is caught by its recomputed SHA-256.
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec
        {
            EntriesEdit = l => l.Select(e => e.Name == ExportEntryNames.Layout(w.VersionA) ? (e.Name, "{\"layoutSchemaVersion\":2,\"sections\":[1]}"u8.ToArray()) : e).ToList(),
        }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec
        {
            EntriesEdit = l => l.Select(e => e.Name == w.DocumentName(2) ? (e.Name, new byte[201]) : e).ToList(),
        }));
    }

    [Fact]
    public async Task ArchiveRefusesCaseInsensitiveDuplicateAndUnsafeNames()
    {
        using var w = new ArchiveWorld();
        var id = Guid.CreateVersion7().ToString("D");
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec
        {
            EntriesEdit = l => [.. l, ("documents/" + id + "/1/a.pdf", [1]), ("documents/" + id + "/1/A.pdf", [1])],
        }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec
        {
            EntriesEdit = l => [.. l, (ExportEntryNames.Record(w.Root1).ToUpperInvariant(), [1])],
        }));
        foreach (var name in new[] { "../x", "documents/" + id + "/1/../../x", "a\\b.json", "C:x.json", "/abs.json", "records/x\u0001.json", "documents/" + id + "/1/e\u0301.pdf", "notes.txt", "records/" + id.ToUpperInvariant() + ".json" })
        {
            var refusal = await RefusalAsync(RawZip([(Encoding.UTF8.GetBytes(name), [1])]), w.Expect());
            Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, refusal.Code);
            Assert.Equal(0, refusal.EntryIndex);
            Assert.DoesNotContain(name, refusal.Detail, StringComparison.Ordinal);
        }

        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, (await RefusalAsync(RawZip([([0x72, 0xC3, 0x28], [1])]), w.Expect())).Code); // invalid UTF-8 name
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, (await RefusalAsync(RawZip([(Encoding.UTF8.GetBytes(ExportEntryNames.Manifest), [(byte)'{'])], flags: 0), w.Expect())).Code); // no UTF-8 flag
    }

    [Fact]
    public async Task ArchiveRefusesOverlappingGappedAndReorderedLocalData()
    {
        using var w = new ArchiveWorld();
        var zip = await ZipAsync(Entries(w));

        var overlap = (byte[])zip.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(overlap.AsSpan(CentralHeaders(overlap)[1] + 42), 0);
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, (await RefusalAsync(overlap, w.Expect())).Code);

        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, (await RefusalAsync(RawZip([(Encoding.UTF8.GetBytes(ExportEntryNames.Manifest), [(byte)'{']), (Encoding.UTF8.GetBytes(ExportEntryNames.ManifestSignature), [(byte)'{'])], gapAfterFirst: 4), w.Expect())).Code);

        // Bytes after the last entry and before the central directory (shifting the central directory and the end record consistently).
        var centralStart = (int)BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(zip.Length - 6));
        var gapped = zip[..centralStart].Concat(new byte[8]).Concat(zip[centralStart..]).ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(gapped.AsSpan(gapped.Length - 6), (uint)(centralStart + 8));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, (await RefusalAsync(gapped, w.Expect())).Code);

        // The central directory lists the entries in another order than their data.
        var headers = CentralHeaders(zip);
        var first = zip[headers[0]..headers[1]];
        var second = zip[headers[1]..headers[2]];
        var reordered = zip[..headers[0]].Concat(second).Concat(first).Concat(zip[headers[2]..]).ToArray();
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, (await RefusalAsync(reordered, w.Expect())).Code);

        // A local header that differs from its central entry (CRC changed only in the central directory).
        var mismatch = (byte[])zip.Clone();
        mismatch[headers[0] + 16] ^= 0xFF;
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, (await RefusalAsync(mismatch, w.Expect())).Code);

        // An end record that is not at the very end (a comment).
        var comment = zip.Concat(new byte[] { (byte)'x' }).ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(comment.AsSpan(comment.Length - 3), 1);
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, (await RefusalAsync(comment, w.Expect())).Code);

        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, (await RefusalAsync(RandomNumberGenerator.GetBytes(64), w.Expect())).Code);
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, (await RefusalAsync(new byte[10], w.Expect())).Code);
    }

    [Theory]
    [InlineData("deflated")]
    [InlineData("data-descriptor")]
    [InlineData("encrypted")]
    [InlineData("symlink")]
    [InlineData("directory")]
    [InlineData("ratio")]
    [InlineData("extra-field")]
    public async Task ArchiveRefusesNonStoredFlaggedAndSpecialEntries(string defect)
    {
        using var w = new ArchiveWorld();
        var zip = await ZipAsync(Entries(w));
        var central = CentralHeaders(zip)[0];
        var local = LocalHeader(zip, 0);
        switch (defect)
        {
            case "deflated":
                BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(central + 10), 8);
                BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(local + 8), 8);
                break;
            case "data-descriptor":
                BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(central + 8), 0x0808);
                BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(local + 6), 0x0808);
                break;
            case "encrypted":
                BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(central + 8), 0x0801);
                BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(local + 6), 0x0801);
                break;
            case "symlink":
                BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(central + 4), 0x0314);
                BinaryPrimitives.WriteUInt32LittleEndian(zip.AsSpan(central + 38), 0xA1FFu << 16);
                break;
            case "directory":
                BinaryPrimitives.WriteUInt32LittleEndian(zip.AsSpan(central + 38), 0x10);
                break;
            case "ratio":
                BinaryPrimitives.WriteUInt32LittleEndian(zip.AsSpan(central + 20), BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(central + 20)) - 1);
                break;
            case "extra-field":
                BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(central + 30), 4);
                break;
        }

        var refusal = await RefusalAsync(zip, w.Expect());
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, refusal.Code);
        Assert.Equal(0, refusal.EntryIndex);
    }

    [Fact]
    public async Task ArchiveRefusesANestedArchiveInAJsonEntry()
    {
        using var w = new ArchiveWorld();
        var nested = await ZipAsync([("records/x.json", "{}"u8.ToArray())]);
        var refusal = await RefusalAsync(await ZipAsync(Entries(w, new ArchiveSpec { ContentEdit = (name, data) => name == ExportEntryNames.Record(w.Root2) ? nested : data })), w.Expect());
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, refusal.Code);
    }

    [Fact]
    public async Task ArchiveParentLinksComeOnlyFromTheSignedManifest()
    {
        using var w = new ArchiveWorld();
        ExportManifestV1 Children(ExportManifestV1 m, Guid record, params Guid[] children) =>
            m with { Records = m.Records.Select(r => r.FormRecordId == record ? r with { ChildFormRecordIds = children } : r).ToList() };

        // Two parents, a self-reference, a cycle, a child that is not in the archive.
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec { ManifestEdit = m => Children(m, w.Root2, w.Child1) }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec { ManifestEdit = m => Children(m, w.Root2, w.Root2) }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec { ManifestEdit = m => Children(m, w.Child1, w.Root1) }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec { ManifestEdit = m => Children(m, w.Root2, Guid.CreateVersion7()) }));
        // A record entry that names a child the signed manifest does not.
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec { ManifestEdit = m => Children(m, w.Root1) }));
        // With the link removed from both, the child becomes a root in manifest order (listed first).
        var flat = await ReadAsync(await ZipAsync(Entries(w, new ArchiveSpec
        {
            RecordEdit = rs => rs.Select(r => r.FormRecordId == w.Root1 ? r with { ChildFormRecordIds = [] } : r).ToList(),
        })), w.Expect());
        Assert.Equal([w.Child1, w.Root1, w.Root2], flat.Records.Select(r => Guid.Parse(r.SourceRecordKey!)));
        Assert.All(flat.Records, r => Assert.Null(r.ParentRowNumber));
    }

    [Fact]
    public async Task ArchiveRefusesInconsistentRecordsAndDocuments()
    {
        using var w = new ArchiveWorld();
        // Versions out of order, a scalar twice in one occurrence, an unknown projection, an empty document.
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec
        {
            RecordEdit = rs => rs.Select(r => r.FormRecordId == w.Root1 ? r with { Documents = [r.Documents[1], r.Documents[0]] } : r).ToList(),
        }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec
        {
            RecordEdit = rs => rs.Select(r => r.FormRecordId == w.Root2 ? r with { Values = [.. r.Values, r.Values[0] with { ItemId = Guid.CreateVersion7() }] } : r).ToList(),
        }));
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec
        {
            RecordEdit = rs => rs.Select(r => r.FormRecordId == w.Root2 ? r with { Projection = "Everything" } : r).ToList(),
        }));
        // A record entry whose id is not the one in its name.
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec
        {
            ContentEdit = (name, data) => name == ExportEntryNames.Record(w.Root2) ? ExportJson.Serialize(ExportJson.Parse<ExportRecordEntryV1>(data) with { FormRecordId = Guid.CreateVersion7() }) : data,
        }));
        // A record entry with an unknown property (strict parse).
        Assert.Equal(ImportSourceErrorCodes.ArchiveInvalid, await RefusedCodeAsync(w, new ArchiveSpec
        {
            ContentEdit = (name, data) => name == ExportEntryNames.Record(w.Root2) ? [.. data[..^1], .. ",\"owner\":\"x\"}"u8] : data,
        }));
    }

    [Fact]
    public async Task ArchiveEnforcesSizeAndCountLimits()
    {
        using var w = new ArchiveWorld();
        var zip = await ZipAsync(Entries(w));
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, (await RefusalAsync(zip, w.Expect(), Limits with { MaximumArchiveBytes = zip.Length - 1 })).Code);
        Assert.Equal(3, (await ReadAsync(zip, w.Expect(), Limits with { MaximumArchiveBytes = zip.Length })).Records.Count);
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, (await RefusalAsync(zip, w.Expect(), Limits with { MaximumArchiveEntries = 3 })).Code);
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, (await RefusalAsync(zip, w.Expect(), Limits with { MaximumArchiveJsonEntryBytes = 16 })).Code);
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, (await RefusalAsync(zip, w.Expect(), Limits with { MaximumItems = 2 })).Code);
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, (await RefusalAsync(zip, w.Expect(), Limits with { MaximumTreeDepth = 1 })).Code);
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, (await RefusalAsync(zip, w.Expect(), Limits with { MaximumDocumentBytes = 150 })).Code);
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, (await RefusalAsync(zip, w.Expect(), Limits with { MaximumDocumentEntries = 1 })).Code);
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, (await RefusalAsync(zip, w.Expect(), Limits with { MaximumDocumentsPerRecord = 0 })).Code);
        Assert.Equal(ImportSourceErrorCodes.LimitExceeded, (await RefusalAsync(zip, w.Expect(), Limits with { MaximumFieldsPerRow = 5 })).Code);
        Assert.Equal(3, (await ReadAsync(zip, w.Expect(), Limits with { MaximumFieldsPerRow = 6, MaximumTreeDepth = 2, MaximumItems = 3, MaximumDocumentEntries = 2, MaximumDocumentsPerRecord = 1, MaximumDocumentBytes = 200 })).Records.Count);
    }

    // ---------------------------------------------------------------- TR39 identifier guard

    [Fact]
    public void IdentifierGuardResolvesExactNfcMatchesAndRefusesConfusables()
    {
        string[] targets = ["paypal", "family_name", "\u00E9tat"];
        Assert.Equal("paypal", ImportIdentifierGuard.Resolve("paypal", targets));
        Assert.Equal("\u00E9tat", ImportIdentifierGuard.Resolve("e\u0301tat", targets)); // exact after NFC
        Assert.Null(ImportIdentifierGuard.Resolve("given_name", targets));
        var cyrillic = Assert.Throws<ImportSourceException>(() => ImportIdentifierGuard.Resolve("p\u0430ypal", targets)); // CYRILLIC SMALL LETTER A
        Assert.Equal(ImportSourceErrorCodes.IdentifierSpoofed, cyrillic.Code);
        Assert.DoesNotContain("paypal", cyrillic.Detail, StringComparison.Ordinal);
        Assert.Equal(ImportSourceErrorCodes.IdentifierSpoofed, Assert.Throws<ImportSourceException>(() => ImportIdentifierGuard.Resolve("\uFF50\uFF41\uFF59\uFF50\uFF41\uFF4C", targets)).Code); // fullwidth
        Assert.Equal(ImportSourceErrorCodes.IdentifierSpoofed, Assert.Throws<ImportSourceException>(() => ImportIdentifierGuard.Resolve("payp\u0430l", ["paypal"])).Code);
        Assert.Equal(ImportIdentifierGuard.Skeleton("paypal"), ImportIdentifierGuard.Skeleton("p\u0430yp\u0430l"));
        Assert.NotEqual(ImportIdentifierGuard.Skeleton("paypal"), ImportIdentifierGuard.Skeleton("paypa1x"));
        Assert.Null(ImportIdentifierGuard.Resolve("anything", []));
    }

    [Fact]
    public void IdentifierGuardVerifiesThePinnedConfusablesFile()
    {
        using var stream = typeof(ImportIdentifierGuard).Assembly.GetManifestResourceStream(ImportIdentifierGuard.ConfusablesResourceName);
        Assert.NotNull(stream);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        var data = copy.ToArray();
        ImportIdentifierGuard.VerifyPin(data);
        Assert.Equal(ImportIdentifierGuard.ConfusablesSha256, ArchiveWorld.Sha(data));
        Assert.StartsWith("# confusables.txt", Encoding.UTF8.GetString(data), StringComparison.Ordinal);
        Assert.Contains("# Version: 16.0.0", Encoding.UTF8.GetString(data), StringComparison.Ordinal);
        var tampered = (byte[])data.Clone();
        tampered[^3] ^= 1;
        Assert.Throws<InvalidOperationException>(() => ImportIdentifierGuard.VerifyPin(tampered));
        var parsed = ImportIdentifierGuard.Parse(data);
        Assert.Equal("a", parsed[0x0430]);
        Assert.Equal(6355, parsed.Count);
    }
}
