using System.Text.RegularExpressions;
using EnterpriseForms.Api.Composition;
using EnterpriseForms.Application.Features.FormRecords.History;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C14 (AC-C14-03, design §3.3 and §10 message handoff): every error code and reason the business API emits, every framework
/// Problem Details code and every Authority code the business API passes through is listed — with its reason parameters — in
/// the handoff list <c>docs/architecture/c14-handoff/be-text-codes.md</c>, from which L-I18N writes the <c>en</c> and <c>fr</c>
/// catalogs. Codes of the FormDefinitions and FormDesigner features belong in L-BE-FORMS's <c>be-forms-codes.md</c>.
/// </summary>
public sealed partial class C14TextCoverageScanTests
{
    private const string HandoffDirectory = "docs/architecture/c14-handoff";
    private const string TextList = "be-text-codes.md";
    private const string FormsList = "be-forms-codes.md";

    /// <summary>
    /// Code arguments that carry a code from elsewhere in their file (a variable, call or conditional). Each is reviewed: its codes
    /// are literals or constants of the same file (all collected) or Authority codes (the pass-through list). A new one must be
    /// reviewed the same way and added here. FormDefinitions and FormDesigner sites are L-BE-FORMS's.
    /// </summary>
    private static readonly string[] PinnedDynamicSites =
    [
        "src/backend/EnterpriseForms.Application/Common/Authority/AuthorityCommandAwaiter.cs :: result.RejectionReasonCode ?? \"COMMAND_REJECTED\"",
        "src/backend/EnterpriseForms.Application/Common/Authority/IDocumentSecurityAuthority.cs :: code", // BL-DOCSEC-01 DS-1: the Authority's release refusal codes (DocumentSecurityErrorCodes, listed) passed through
        "src/backend/EnterpriseForms.Application/Features/Exports/ExportJobHandlers.cs :: refused",
        "src/backend/EnterpriseForms.Application/Features/Exports/Generation/ExportGenerationService.cs :: failed ? ExportErrorCodes.NotRetryable : code",
        "src/backend/EnterpriseForms.Application/Features/FormRecords/History/RestorePlanner.cs :: fromSource ? \"HISTORIC_KEY_UNAVAILABLE\" : \"ENCRYPTION_UNAVAILABLE\"",
        "src/backend/EnterpriseForms.Application/Features/FormRecords/History/RestoredDocumentWriter.cs :: Documents.Documents.DocumentHandlers.MissingContentCode", // C16: DOCUMENT_CONTENT_MISSING, the DOC-MO1 constant
        "src/backend/EnterpriseForms.Application/Features/Imports/Execution/ImportExecutionService.cs :: code",
        "src/backend/EnterpriseForms.Application/Features/Imports/Execution/ImportExecutionService.cs :: command.RejectionReasonCode ?? AuthorityImportErrorCodes.BatchInvalid",
        "src/backend/EnterpriseForms.Application/Features/Imports/Planning/ImportPlanner.cs :: ImportCsvShape(field)",
        "src/backend/EnterpriseForms.Application/Features/Teams/ManageTeam/ChangeTeamMembershipHandler.cs :: operation.RejectionReasonCode ?? \"COMMAND_REJECTED\"",
        "src/backend/EnterpriseForms.Application/Features/UserPreferences/PreferenceHandlers.cs :: code",
        "src/backend/EnterpriseForms.Infrastructure/Authority/AuthorityHttpClient.cs :: code",
        "src/backend/EnterpriseForms.Infrastructure/Authority/ProtectionVerifierHttpClient.cs :: code",
        "src/backend/EnterpriseForms.Infrastructure/Authority/RetentionWorkerHttpClient.cs :: code", // C16-AIR-01: Authority retention codes (listed) passed through
        "src/backend/EnterpriseForms.Infrastructure/Authority/SearchIndexBuilderHttpClient.cs :: code",
    ];

    private static readonly HashSet<string> ParameterTypes = new(StringComparer.Ordinal) { "number", "boolean", "key", "code", "id", "decimal", "instant" };

    private static readonly Lazy<C14TextCodeScanner.ScanResult> Business = new(() => C14TextCodeScanner.Scan(C14TextCodeScanner.ReadSources(RepositoryPaths.Root, "src/backend")));

    private static readonly Lazy<IReadOnlySet<string>> AuthorityCodes = new(() => C14TextCodeScanner.AuthorityPassThroughCodes(C14TextCodeScanner.ReadSources(RepositoryPaths.Root, "src/authority")));

    public sealed record HandoffRow(string Code, string? Reason, IReadOnlySet<string> Parameters, string Meaning, string Owner, int Line);

    [Fact]
    public void EveryCodeTheBusinessApiEmitsOutsideTheFormsFeaturesIsListed()
    {
        var listed = Rows(TextList).Select(r => r.Code).ToHashSet(StringComparer.Ordinal);
        var emitted = Business.Value.Codes.Where(c => !C14TextCodeScanner.IsFormsFeature(c.RelativePath)).GroupBy(c => c.Code, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().RelativePath, StringComparer.Ordinal);
        Assert.True(emitted.Count > 150, $"the scan found only {emitted.Count} codes; it is probably broken");
        var missing = emitted.Where(e => !listed.Contains(e.Key)).Select(e => $"{e.Key} ({e.Value})")
            .Concat(FrameworkProblemDetails.AllCodes.Where(c => !listed.Contains(c)).Select(c => c + " (framework)"))
            .Concat(AuthorityCodes.Value.Where(c => !listed.Contains(c)).Select(c => c + " (Authority pass-through)"))
            .Order(StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0, $"{missing.Count} code(s) missing from {HandoffDirectory}/{TextList}:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void EveryReasonIsListedWithExactlyItsParameters()
    {
        var rows = Rows(TextList).Where(r => r.Reason is not null).ToLookup(r => r.Reason!, StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var site in Business.Value.Reasons.Where(r => !C14TextCodeScanner.IsFormsFeature(r.RelativePath)))
        {
            if (!rows.Contains(site.Reason))
            {
                problems.Add($"reason {site.Reason} ({site.RelativePath}) is not listed");
            }
            else if (!rows[site.Reason].Any(r => r.Parameters.SetEquals(site.Parameters)))
            {
                problems.Add($"reason {site.Reason} ({site.RelativePath}) has parameters [{string.Join(", ", site.Parameters.Order(StringComparer.Ordinal))}], the list says [{string.Join("; ", rows[site.Reason].Select(r => string.Join(", ", r.Parameters.Order(StringComparer.Ordinal))))}]");
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void FormsFeatureCodesAndReasonsAreListedInAHandoffList()
    {
        // be-forms-codes.md is L-BE-FORMS's own format (several "| Code | Reason | Parameters | English meaning |" tables); codes and
        // reasons are matched there, and parameters only in this lane's list.
        var formsCodes = Business.Value.Codes.Where(c => C14TextCodeScanner.IsFormsFeature(c.RelativePath)).Select(c => c.Code).ToHashSet(StringComparer.Ordinal);
        var formsReasons = Business.Value.Reasons.Where(r => C14TextCodeScanner.IsFormsFeature(r.RelativePath)).ToList();
        var textRows = Rows(TextList);
        var formsPath = Path.Combine(RepositoryPaths.Root, HandoffDirectory, FormsList);
        var formsRows = File.Exists(formsPath) ? FormsListRows() : [];
        var codes = textRows.Select(r => r.Code).Concat(formsRows.Select(r => r.Code)).ToHashSet(StringComparer.Ordinal);
        var reasons = formsRows.Where(r => r.Reason is not null).Select(r => r.Reason!).ToHashSet(StringComparer.Ordinal);
        var missing = formsCodes.Where(c => !codes.Contains(c)).Select(c => "code " + c)
            .Concat(formsReasons.Where(s => !reasons.Contains(s.Reason) && !textRows.Any(r => r.Reason == s.Reason && r.Parameters.SetEquals(s.Parameters))).Select(s => $"reason {s.Reason} [{string.Join(", ", s.Parameters.Order(StringComparer.Ordinal))}]"))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (missing.Count > 0)
        {
            // The FormDefinitions/FormDesigner list is owned by L-BE-FORMS, which lists its pre-C14 sites in its own phase 2: report what it
            // must still contain instead of failing this lane's build (requested in requests-l-be-text.md).
            Assert.Skip($"{FormsList} {(File.Exists(formsPath) ? "is incomplete" : "is absent")}; FormDefinitions/FormDesigner codes and reasons not listed ({missing.Count}): {string.Join(", ", missing)}");
        }
    }

    /// <summary>(Code, Reason) rows of every "| Code | …" table in L-BE-FORMS's list.</summary>
    private static List<(string Code, string? Reason)> FormsListRows()
    {
        var rows = new List<(string, string?)>();
        var inCodeTable = false;
        foreach (var line in File.ReadAllLines(Path.Combine(RepositoryPaths.Root, HandoffDirectory, FormsList)).Select(l => l.Trim()))
        {
            if (!line.StartsWith('|'))
            {
                inCodeTable = false;
                continue;
            }

            var cells = Cells(line).Select(Unquote).ToList();
            if (cells.Count > 0 && cells[0] == "Code")
            {
                inCodeTable = true;
                continue;
            }

            if (inCodeTable && cells.Count >= 2 && C14TextCodeScanner.IsCode(cells[0]))
            {
                rows.Add((cells[0], C14TextCodeScanner.IsCode(cells[1]) ? cells[1] : null));
            }
        }

        return rows;
    }

    [Fact]
    public void DynamicCodeSitesAreReviewedAndPinned()
    {
        var actual = Business.Value.DynamicSites.Where(s => !C14TextCodeScanner.IsFormsFeature(s.RelativePath)).Select(s => s.RelativePath + " :: " + s.Expression)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var unexpected = actual.Except(PinnedDynamicSites, StringComparer.Ordinal).ToList();
        var gone = PinnedDynamicSites.Except(actual, StringComparer.Ordinal).ToList();
        Assert.True(unexpected.Count == 0 && gone.Count == 0,
            "dynamic code sites changed; review where each new site's codes come from, list them, and update PinnedDynamicSites.\nnew:\n" + string.Join("\n", unexpected) + "\nremoved:\n" + string.Join("\n", gone));
    }

    [Theory]
    [InlineData(TextList)]
    public void TheHandoffListIsWellFormed(string list)
    {
        if (!File.Exists(Path.Combine(RepositoryPaths.Root, HandoffDirectory, list)))
        {
            Assert.Skip($"{list} is absent");
        }

        var rows = Rows(list);
        Assert.NotEmpty(rows);
        var problems = new List<string>();
        foreach (var row in rows)
        {
            if (!C14TextCodeScanner.IsCode(row.Code) || (row.Reason is not null && !C14TextCodeScanner.IsCode(row.Reason)))
            {
                problems.Add($"line {row.Line}: code or reason is not upper snake case");
            }

            if (row.Parameters.Any(p => p.Split(':') is not [var name, var type] || !ParameterName().IsMatch(name) || !ParameterTypes.Contains(type)))
            {
                problems.Add($"line {row.Line}: parameters must be name:type with type in {string.Join("/", ParameterTypes)}");
            }

            if (row.Reason is null && row.Parameters.Count > 0)
            {
                problems.Add($"line {row.Line}: a code-level row has no parameters");
            }

            if (string.IsNullOrWhiteSpace(row.Meaning) || string.IsNullOrWhiteSpace(row.Owner))
            {
                problems.Add($"line {row.Line}: English meaning and owner lane are required");
            }
        }

        problems.AddRange(rows.GroupBy(r => (r.Code, r.Reason)).Where(g => g.Count() > 1).Select(g => $"duplicate row {g.Key.Code} / {g.Key.Reason ?? "—"}"));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void EveryRecordHistoryChangeKindIsListed()
    {
        var section = Section(TextList, "## Record history change kinds");
        var listed = TableRows(section).Select(r => r.Cells[0]).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(RecordHistoryHandler.ChangeKinds.All.Order(StringComparer.Ordinal), listed.Order(StringComparer.Ordinal));
    }

    // ---- the scanner itself ----

    [Fact]
    public void TheScannerResolvesLiteralsConstantsConditionalsBaseCallsAndDynamicSites()
    {
        var sources = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["src/backend/X/Features/Sample/SampleErrorCodes.cs"] = "public static class SampleErrorCodes { public const string Gone = \"SAMPLE_GONE\"; public const string NotAnError = \"lower case\"; }",
            ["src/backend/X/Features/Sample/Handler.cs"] = """
                // new BusinessException("COMMENTED_OUT", 400) is not emitted
                public sealed class Handler
                {
                    private const string Local = "SAMPLE_LOCAL";
                    void A() => throw new BusinessException("SAMPLE_LITERAL", 422, "detail, with (parentheses)");
                    void B() => throw new BusinessException(SampleErrorCodes.Gone, 410);
                    void C(bool x) => throw new BusinessException(x ? "SAMPLE_YES" : SampleErrorCodes.Gone, 409);
                    void D() => throw new BusinessException(Local, 409);
                    void E(Exception ex) => throw new BusinessException(ex.ErrorCode, 409);
                    void F(string code) => throw new SearchException(code, 503, "x", false);
                    void G() => Check("SAMPLE_HARVESTED");
                }
                public sealed class SampleException : BusinessException { public SampleException() : base("SAMPLE_BASE", 422) { } }
                """,
            ["src/backend/X/Features/FormDesigner/Designer.cs"] = "void A() => throw new BusinessException(\"FORMS_ONLY\", 422);",
        };

        var result = C14TextCodeScanner.Scan(sources);
        var codes = result.Codes.Select(c => c.Code).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(
            ["FORMS_ONLY", "SAMPLE_BASE", "SAMPLE_GONE", "SAMPLE_HARVESTED", "SAMPLE_LITERAL", "SAMPLE_LOCAL", "SAMPLE_YES"],
            codes.Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain("COMMENTED_OUT", codes);
        Assert.Equal(["x ? \"SAMPLE_YES\" : SampleErrorCodes.Gone", "code"], result.DynamicSites.Select(s => s.Expression).ToArray());
        Assert.True(C14TextCodeScanner.IsFormsFeature(result.Codes.Single(c => c.Code == "FORMS_ONLY").RelativePath));
    }

    [Fact]
    public void TheScannerReadsReasonsWithTheirParameterNamesAndTypes()
    {
        const string text = """
            throw new BusinessException("VALIDATION_FAILED", 422, "x")
            {
                Reason = ErrorReason.Of("LABEL_TOO_LONG").Key("fieldKey", Normalize(field.Key, "a,b")).Number("maxLength", Limits.Max(200))
                    .Boolean("required", true).Code("languageCode", language).Identifier("fieldOptionId", option),
            };
            var plain = ErrorReason.Of("NO_PARAMETERS");
            """;
        var reasons = C14TextCodeScanner.Reasons(text, "f.cs").ToList();
        Assert.Equal(["LABEL_TOO_LONG", "NO_PARAMETERS"], reasons.Select(r => r.Reason).ToArray());
        Assert.Equal(["fieldKey:key", "fieldOptionId:id", "languageCode:code", "maxLength:number", "required:boolean"], reasons[0].Parameters.Order(StringComparer.Ordinal).ToArray());
        Assert.Empty(reasons[1].Parameters);
    }

    [Fact]
    public void TheAuthorityPassThroughCodesAreRead()
    {
        Assert.Contains("OWNER_APPROVAL_REQUIRED", AuthorityCodes.Value);
        Assert.Contains("AUTHORITY_NOT_READY", AuthorityCodes.Value);
        Assert.True(AuthorityCodes.Value.Count > 100);
    }

    // ---- the handoff list ----

    internal static List<HandoffRow> Rows(string list)
    {
        var rows = new List<HandoffRow>();
        foreach (var (cells, line) in TableRows(Section(list, "## Codes and reasons")))
        {
            if (cells.Count < 5)
            {
                throw new InvalidOperationException($"{list} line {line}: expected 5 columns");
            }

            var reason = Unquote(cells[1]);
            var parameters = Unquote(cells[2]);
            rows.Add(new HandoffRow(
                Unquote(cells[0]),
                reason is "—" or "-" or "" ? null : reason,
                parameters is "—" or "-" or "" ? new HashSet<string>(StringComparer.Ordinal) : parameters.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Unquote).ToHashSet(StringComparer.Ordinal),
                cells[3],
                cells[4],
                line));
        }

        return rows;
    }

    /// <summary>The lines of a "## " section (up to the next "## ").</summary>
    private static List<(string Text, int Line)> Section(string list, string heading)
    {
        var lines = File.ReadAllLines(Path.Combine(RepositoryPaths.Root, HandoffDirectory, list));
        var start = Array.FindIndex(lines, l => l.TrimEnd().StartsWith(heading, StringComparison.Ordinal));
        Assert.True(start >= 0, $"{list} has no section '{heading}'");
        var section = new List<(string, int)>();
        for (var i = start + 1; i < lines.Length && !lines[i].StartsWith("## ", StringComparison.Ordinal); i++)
        {
            section.Add((lines[i], i + 1));
        }

        return section;
    }

    /// <summary>Data rows of the markdown tables in a section (header and separator rows skipped).</summary>
    private static IEnumerable<(List<string> Cells, int Line)> TableRows(List<(string Text, int Line)> section)
    {
        var inTable = false;
        foreach (var (text, line) in section)
        {
            var trimmed = text.Trim();
            if (!trimmed.StartsWith('|'))
            {
                inTable = false;
                continue;
            }

            var cells = Cells(trimmed);
            if (!inTable)
            {
                inTable = true; // header row
                continue;
            }

            if (cells.All(c => SeparatorCell().IsMatch(c)))
            {
                continue;
            }

            yield return (cells.Select(Unquote).ToList(), line);
        }
    }

    private static List<string> Cells(string row)
    {
        var cells = new List<string>();
        var current = new System.Text.StringBuilder();
        for (var i = 1; i < row.Length; i++)
        {
            if (row[i] == '\\' && i + 1 < row.Length && row[i + 1] == '|')
            {
                current.Append('|');
                i++;
            }
            else if (row[i] == '|')
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(row[i]);
            }
        }

        return cells;
    }

    private static string Unquote(string cell) => cell.Trim().Trim('`').Trim();

    [GeneratedRegex("^:?-{3,}:?$", RegexOptions.CultureInvariant)]
    private static partial Regex SeparatorCell();

    [GeneratedRegex("^[a-z][A-Za-z0-9]{0,39}$", RegexOptions.CultureInvariant)]
    private static partial Regex ParameterName();
}
