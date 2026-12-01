using System.Text.Json;
using AuthorizationAuthority.Application.Features.Audit;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.FormRecords.Ports;
using EnterpriseForms.Application.Features.FormRecords.UpdateFormRecord;
using EnterpriseForms.Domain.Features.Audit;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C14 phase 5 (R-L-WEB-2-1..3): every value the security-command timeline and the record activity return for the client to label —
/// detail keys, withheld field names, sources, evidence bases, reporters, archive and receipt states, command states, kinds and the trust
/// note — is listed with an English meaning, and record activity events carry <c>sharedEdit</c>.
/// </summary>
public sealed class C14TextTimelineCodesTests
{
    private const string Section = "## Security-command timeline and record activity codes (phase 5)";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<(string Value, string Kind, string English)> Expected { get; } = Build();

    [Fact]
    public void EveryTimelineAndActivityValueIsListedWithAnEnglishMeaning()
    {
        var listed = Rows().Where(r => r.Count >= 4 && r[2].Length > 0).Select(r => (r[0], r[1])).ToHashSet();
        var missing = Expected.Where(e => !listed.Contains((e.Value, e.Kind))).Select(e => $"| `{e.Value}` | {e.Kind} | {e.English} | L-BE-TEXT |").ToList();
        Assert.True(missing.Count == 0, $"{missing.Count} row(s) missing from '{Section}':\n" + string.Join("\n", missing));
        Assert.True(SecurityCommandTimelineCatalog.DetailKeys.Count > 100, "the timeline catalog lists suspiciously few detail keys");
    }

    [Fact(Explicit = true)]
    public void WriteExpectedRows() =>
        File.WriteAllLines(Environment.GetEnvironmentVariable("C14_HANDOFF_ROWS") ?? Path.Combine(Path.GetTempPath(), "c14-timeline-rows.md"),
            Expected.Select(e => $"| `{e.Value}` | {e.Kind} | {e.English} | L-BE-TEXT |"));

    [Theory]
    [InlineData("{\"contentRevision\":3,\"sharedEdit\":true}", "record content revision committed", true)]
    [InlineData("{\"contentRevision\":3}", UpdateFormRecordHandler.SharedEditAuditDescription, true)]
    [InlineData("{\"contentRevision\":3,\"sharedEdit\":false}", "record content revision committed", false)]
    [InlineData("not json", "record content revision committed", false)]
    public void ARecordEditIsClassifiedAsSharedByItsFlagOrTheLegacyConstant(string metadata, string description, bool shared) =>
        Assert.Equal(shared, SharedEditClassifier.Of(new AuditEvent { EventAction = AuditActions.RecordUpdated, EventMetadataJson = metadata, EventDescription = description }));

    [Fact]
    public void OtherActionsHaveNoSharedEditValueAndTheActivitySurfacesPassIt()
    {
        Assert.Null(SharedEditClassifier.Of(new AuditEvent { EventAction = AuditActions.RecordSubmitted, EventMetadataJson = "{\"sharedEdit\":true}", EventDescription = "x" }));
        var root = Path.Combine(RepositoryPaths.Root, "src", "backend", "EnterpriseForms.Application", "Features");
        foreach (var file in new[] { "Audit/GetRecordActivityHandler.cs", "Dashboard/DashboardSectionHandlers.cs", "SecurityOperations/Incidents/SecurityIncidentHandlers.cs" })
        {
            var source = File.ReadAllText(Path.Combine(root, file));
            Assert.Equal(CountOf(source, "new AuditEventResponse("), CountOf(source, "SharedEditClassifier.Of("));
        }

        Assert.Contains("\"sharedEdit\":true", JsonSerializer.Serialize(new Contracts.Features.AuditEventResponse(Guid.Empty, default, "Record", AuditActions.RecordUpdated, "Success", null, null, "d", Guid.Empty, null, null, true), WebJson), StringComparison.Ordinal);
    }

    private static int CountOf(string text, string needle) => (text.Length - text.Replace(needle, string.Empty, StringComparison.Ordinal).Length) / needle.Length;

    private static List<(string, string, string)> Build()
    {
        static string Human(string key)
        {
            var words = key.Replace('_', ' ').Replace('.', ' ').Trim();
            return words.Length == 0 ? key : char.ToUpperInvariant(words[0]) + words[1..];
        }

        var rows = new List<(string, string, string)>();
        rows.AddRange(SecurityCommandTimelineCatalog.DetailKeys.Select(k => (k, "timelineDetailKey", Human(k))));
        rows.AddRange(SecurityCommandTimelineCatalog.WithheldFieldNames.Select(k => (k, "timelineWithheldField", Human(k) + " (withheld by policy)")));
        rows.Add((SecurityCommandTimelineCatalog.CommandSource, "timelineSource", "Security command"));
        rows.Add((SecurityCommandTimelineCatalog.AuditStreamSource, "timelineSource", "Audit-stream entry"));
        rows.Add((SecurityCommandTimelineCatalog.JournalBacked, "timelineEvidenceBasis", "Journal-backed: a journal entry naming the item was found"));
        rows.Add((SecurityCommandTimelineCatalog.CommandRowOnly, "timelineEvidenceBasis", "Command row only (expected for most rejected commands; not a sign of tampering)"));
        rows.Add((SecurityCommandTimelineCatalog.ReportedByAuthority, "timelineReportedBy", "Reported by the Authorization Authority"));
        rows.Add((SecurityCommandTimelineCatalog.ReportedByBusinessRuntime, "timelineReportedBy", "Reported by the business runtime"));
        rows.Add(("Pending", "timelineArchiveState", "Archive delivery pending"));
        rows.Add(("Anchored", "timelineArchiveState", "A local archive receipt was recorded"));
        rows.Add(("VerificationFailed", "timelineArchiveState", "Archive verification failed"));
        rows.AddRange(SecurityCommandTimelineCatalog.CommandStates.Order(StringComparer.Ordinal).Select(s => (s, "timelineCommandState", Human(System.Text.RegularExpressions.Regex.Replace(s, "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant()))));
        rows.AddRange(SecurityCommandTimelineCatalog.CommandKinds.Keys.Concat(SecurityCommandTimelineCatalog.AuditKinds.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(k => (k, "timelineKind", System.Text.RegularExpressions.Regex.Replace(k, "(?<=[a-z])(?=[A-Z])", " "))));
        rows.Add(("None", "auditReceiptState", "No archive receipt (business projection; AUD-C7-01/G24 open)"));
        rows.Add((GetRecordActivityHandler.TrustNoteCode, "statement", GetRecordActivityHandler.TrustNote));
        return rows;
    }

    private static List<List<string>> Rows()
    {
        var lines = File.ReadAllLines(Path.Combine(RepositoryPaths.Root, "docs", "architecture", "c14-handoff", "be-text-codes.md"));
        var start = Array.FindIndex(lines, l => l.TrimEnd() == Section);
        Assert.True(start >= 0, $"the handoff file has no section '{Section}'");
        var rows = new List<List<string>>();
        for (var i = start + 1; i < lines.Length && !lines[i].StartsWith("## ", StringComparison.Ordinal); i++)
        {
            var line = lines[i].Trim();
            if (line.StartsWith("| `", StringComparison.Ordinal))
            {
                rows.Add(line.Trim('|').Split('|').Select(c => c.Trim().Trim('`').Trim()).ToList());
            }
        }

        return rows;
    }
}
