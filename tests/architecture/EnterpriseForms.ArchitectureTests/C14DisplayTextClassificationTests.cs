using System.Text.RegularExpressions;
using Xunit;

namespace EnterpriseForms.ArchitectureTests;

/// <summary>
/// Phase C14 (WP-0 §3.3; AC-C14-04 "no error classification uses display text", AC-C14-06 "no component or server path classifies by display
/// text"): server code decides by stable codes, typed flags, identifiers and structured values — never by the human-readable text of an
/// exception message, a Problem Details <c>detail</c>, an audit description, a statement or a label, which may be reworded or localized.
/// This source scan covers every production C# file of the business API, application, infrastructure and worker (including the browser
/// session/BFF endpoints in the API), the Authorization Authority (including its pass-through and operator commands), the Platform Console
/// server and the shared integrity library.
/// <para>
/// A line is a finding when it compares or pattern-matches display text: an exception's <c>.Message</c> (<c>==</c>, <c>!=</c>, <c>is "…"</c>,
/// <c>switch</c>, <c>Contains/StartsWith/EndsWith/Equals/IndexOf/Split</c>, <c>string.Equals</c>/<c>Regex</c> over it, or passed to a
/// parser/classifier); a <c>.Detail</c> or <c>"detail"</c> property; or a description, label, display text or statement compared with
/// <c>==</c>/<c>!=</c>/<c>is "…"</c>/<c>string.Equals</c> or matched against a string literal. Matching a driver's structured fields
/// (PostgreSQL <c>SqlState</c>, <c>ConstraintName</c>), stable error codes (<c>ErrorCode</c>, Problem Details <c>title</c>, which carries the
/// code in this API) and character-level input validation (<c>Contains('&lt;')</c>) are not findings.
/// </para>
/// <para>
/// Every remaining line is listed in <see cref="Allowlist"/> with its reason: either <b>Justified</b> (not display text, or not a
/// classification) or <b>OpenFinding</b> (a real classification by message text that needs a contract change beyond this test lane; reported,
/// kept visible here, and to be removed when fixed). A new finding fails the build; an allowlist entry that no longer matches fails too, so
/// the list cannot silently go stale.
/// </para>
/// </summary>
public sealed partial class C14DisplayTextClassificationTests
{
    private enum Verdict
    {
        Justified,
        OpenFinding,
    }

    private sealed record Allowed(string File, string LineFragment, Verdict Verdict, string Reason);

    private static readonly string[] Roots =
    [
        RepositoryPaths.Combine("src", "backend"),
        RepositoryPaths.Combine("src", "authority"),
        RepositoryPaths.Combine("src", "platform-console"),
        RepositoryPaths.Combine("src", "shared"),
    ];

    private static readonly Allowed[] Allowlist =
    [
        // ---- Justified: not display text, or not a classification ----
        new("src/backend/EnterpriseForms.Application/Features/FormDefinitions/Layout/FormLayoutComparison.cs", "if (!string.Equals(before.Label, option.Label, StringComparison.Ordinal))",
            Verdict.Justified, "The semantic diff detects that the designer changed an option's label (content comparison of authored text between two versions); it classifies nothing."),
        new("src/backend/EnterpriseForms.Application/Features/FormDesigner/ProtectionMigration/FieldProtectionMigrationService.cs", "ex.Message == ex.ErrorCode ? ex.ErrorCode",
            Verdict.Justified, "Formats the stored operator error text without repeating the code when the message is the code itself; the error is classified by ErrorCode."),
        new("src/backend/EnterpriseForms.Application/Features/FormDesigner/Translations/FormDesignerHandlers.NameTranslations.cs", "var textChanged = !string.Equals(row.TranslatedFormDefinitionName, entry.Name",
            Verdict.Justified, "Change detection of the designer's own translated form name and description (is this an edit?); the texts are content being saved, not display text being interpreted."),
        new("src/backend/EnterpriseForms.Application/Features/FormRecords/History/RecordHistoryHandler.cs", "string.Equals(local.Description, UpdateFormRecord.UpdateFormRecordHandler.SharedEditAuditDescription",
            Verdict.Justified, "Legacy compatibility, documented at the call site: shared edits recorded before the sharedEdit metadata flag are recognized by the server's own fixed audit description constant (written by the server, never localized or user-entered); new events use the flag."),
        new("src/backend/EnterpriseForms.Application/Features/FormRecords/History/RecordHistoryHandler.cs", "local.Description.StartsWith(\"Restored version \", StringComparison.Ordinal)",
            Verdict.Justified, "Selects only which deprecated English label fallback to show (the server-written restore description); the change kind is decided by the audit action code, and the client renders from the change kind."),
        new("src/backend/EnterpriseForms.Application/Features/Search/FieldSearch/FieldSearchShadowComparer.cs", "v1.Detail is \"RECORD_VERIFICATION_FAILED\" or \"RECORD_NOT_VERIFIED\" && indexedError == \"RECORD_QUARANTINED\"",
            Verdict.Justified, "FieldSearchV1Outcome.Detail is the SearchException's UnavailableReason/LimitKind code (FieldSearchV1Outcome.Failure), not a Problem Details detail."),
        new("src/backend/EnterpriseForms.Application/Features/Search/FieldSearch/FieldSearchShadowComparer.cs", "v1.Detail is \"records\" && ids is not null",
            Verdict.Justified, "FieldSearchV1Outcome.Detail is the SearchException's LimitKind code."),
        new("src/backend/EnterpriseForms.Application/Features/Search/FieldSearch/FieldSearchShadowComparer.cs", "v1.Detail is \"RECORD_VERIFICATION_FAILED\" or \"RECORD_NOT_VERIFIED\" && ids is not null",
            Verdict.Justified, "FieldSearchV1Outcome.Detail is the SearchException's UnavailableReason code."),
        new("src/authority/AuthorizationAuthority.Application/Features/Content/EnvelopeAcceptancePolicyObserver.cs", "root.GetProperty(\"detail\").GetProperty(\"policy_digest_hex\")",
            Verdict.Justified, "\"detail\" is the structured object of a journal event body (it holds a digest), not a Problem Details text."),
        new("src/authority/AuthorizationAuthority.Application/Features/Journal/Recovery/DPlusRecoveryLedger.cs", "view.Statement.StopSetSha256Hex",
            Verdict.Justified, "Statement is a structured recovery statement object; the comparison is of two SHA-256 digests."),

        // ---- OpenFinding: a real classification by message text; needs a typed field in a contract (reported, not fixed in C14) ----
        new("src/backend/EnterpriseForms.Application/Features/Search/FieldSearch/FieldSearchIndexedEngine.cs", "SearchException.FieldNotAllowed(ConditionNumber(ex.Message))",
            Verdict.OpenFinding, "Parses the condition number out of the Authority's problem detail text (\"condition N: …\"); needs a structured condition number in the Authority's indexed-search problem. The error itself is classified by ErrorCode."),
        new("src/backend/EnterpriseForms.Application/Features/Search/FieldSearch/FieldSearchIndexedEngine.cs", "SearchException.OperatorNotSupported(ConditionNumber(ex.Message))",
            Verdict.OpenFinding, "As above (condition number parsed from the Authority's detail text)."),
        new("src/backend/EnterpriseForms.Application/Features/Search/FieldSearch/FieldSearchIndexedEngine.cs", "ex.Message is \"discoverable\" or \"items\" or \"results\" or \"time\" ? ex.Message : \"records\"",
            Verdict.OpenFinding, "The verification limit kind is read from the Authority's detail text (a code-valued token today); needs a structured limit_kind in the Authority's problem. An unknown text falls back to \"records\" (fail-safe), never to a broader result."),
        new("src/authority/AuthorizationAuthority.Application/Features/Content/ContentService.cs", "ex.Message == \"AwaitingArchive\"",
            Verdict.OpenFinding, "AuthorityException.NotReady(\"AwaitingArchive\") carries a sub-code in the message channel and the batch verifier matches it; a code-valued token, not localized text, but it should be a typed reason on the exception."),
        new("src/authority/AuthorizationAuthority.Api/Composition/SealThroughputCommand.cs", "ex.Message.Contains(\"429\", StringComparison.Ordinal) ? \"THROTTLED\" : \"UNAVAILABLE\"",
            Verdict.OpenFinding, "Operator-only throughput diagnostic (not a request path): labels a counter as THROTTLED when the seal signer's message mentions HTTP 429; should use a typed status on SearchSealUnavailableException."),
    ];

    private static readonly Regex[] Patterns =
    [
        // An exception's message compared, pattern-matched, switched on, searched or handed to a parser/classifier.
        MessageComparison(),
        MessagePattern(),
        MessageSearch(),
        MessageEqualsOrRegex(),
        MessageSwitch(),
        MessageParsed(),

        // A Problem Details detail (property or JSON member) compared or matched.
        DetailComparison(),
        DetailSearch(),
        DetailJsonMember(),

        // A description, label, display text or statement compared, or matched against a string literal.
        TextComparison(),
        TextLiteralSearch(),
        TextEquals(),
    ];

    private static IEnumerable<string> ProductionSources() =>
        Roots.Where(Directory.Exists)
            .SelectMany(root => Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            .Where(f =>
            {
                var relative = Relative(f);
                return !relative.Contains("/obj/", StringComparison.Ordinal) && !relative.Contains("/bin/", StringComparison.Ordinal)
                       && !relative.Contains("/Migrations/", StringComparison.Ordinal) && !relative.Contains("/FloorMigrations/", StringComparison.Ordinal);
            });

    private static string Relative(string path) => Path.GetRelativePath(RepositoryPaths.Root, path).Replace('\\', '/');

    /// <summary>Every (file, trimmed line) that matches a display-text classification pattern, comments excluded.</summary>
    private static List<(string File, int Line, string Text)> Findings()
    {
        var findings = new List<(string, int, string)>();
        foreach (var file in ProductionSources())
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var text = lines[i].Trim();
                if (text.StartsWith("//", StringComparison.Ordinal) || text.StartsWith('*') || text.StartsWith("/*", StringComparison.Ordinal))
                {
                    continue;
                }

                if (Patterns.Any(p => p.IsMatch(text)))
                {
                    findings.Add((Relative(file), i + 1, text));
                }
            }
        }

        return findings;
    }

    private static bool IsAllowed((string File, int Line, string Text) finding) =>
        Allowlist.Any(a => a.File == finding.File && finding.Text.Contains(a.LineFragment, StringComparison.Ordinal));

    [Fact]
    public void NoServerPathClassifiesByDisplayText()
    {
        var unexpected = Findings().Where(f => !IsAllowed(f)).Select(f => $"{f.File}:{f.Line}: {f.Text}").ToList();
        Assert.True(unexpected.Count == 0,
            "C14 (AC-C14-04/-06): these lines classify by display text (exception message, problem detail, description, label or statement). " +
            "Decide by a stable code, a typed flag or a structured value instead; if the text is provably not display text, add an allowlist entry with its reason.\n"
            + string.Join("\n", unexpected));
    }

    [Fact]
    public void EveryAllowlistEntryStillMatchesExactlyOneFinding()
    {
        var findings = Findings();
        var stale = Allowlist
            .Where(a => findings.Count(f => f.File == a.File && f.Text.Contains(a.LineFragment, StringComparison.Ordinal)) != 1)
            .Select(a => $"{a.File}: \"{a.LineFragment}\" ({a.Verdict})")
            .ToList();
        Assert.True(stale.Count == 0, "Allowlist entries that no longer match exactly one finding (remove fixed ones; make ambiguous fragments precise):\n" + string.Join("\n", stale));
        Assert.All(Allowlist, a => Assert.False(string.IsNullOrWhiteSpace(a.Reason), a.File));
    }

    [Theory]
    [InlineData("if (ex.Message == \"record not found\")")]
    [InlineData("when (ex.Message.StartsWith(\"security command rejected\", StringComparison.Ordinal))")]
    [InlineData("var kind = ex.Message is \"time\" ? 1 : 2;")]
    [InlineData("return ex.Message switch { \"x\" => 1, _ => 2 };")]
    [InlineData("if (string.Equals(failure.Message, expected, StringComparison.Ordinal))")]
    [InlineData("if (Regex.IsMatch(ex.Message, \"^timeout\"))")]
    [InlineData("var n = ConditionNumber(ex.Message);")]
    [InlineData("if (problem.Detail == \"the record was not found\")")]
    [InlineData("if (problem.Detail?.Contains(\"quota\", StringComparison.Ordinal) == true)")]
    [InlineData("var detail = root.GetProperty(\"detail\").GetString();")]
    [InlineData("if (auditEvent.EventDescription == \"Record created\")")]
    [InlineData("if (rendered.ActionLabel != \"Unrecognized action\")")]
    [InlineData("if (change.Label.StartsWith(\"(no\", StringComparison.Ordinal))")]
    [InlineData("var shared = string.Equals(local.Description, constant, StringComparison.Ordinal);")]
    public void ThePatternsRecognizeDisplayTextClassification(string line) => Assert.Contains(Patterns, p => p.IsMatch(line));

    [Theory]
    [InlineData("catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)")]
    [InlineData("if (pg.SqlState == CheckViolation && pg.ConstraintName is GuardTrigger)")]
    [InlineData("catch (AuthorityClientException ex) when (ex.ErrorCode == \"NOT_FOUND\")")]
    [InlineData("throw new AuthorityClientException(\"AUTHORITY_UNAVAILABLE\", 503, true, \"authority unreachable: \" + ex.Message);")]
    [InlineData("LogLoopError(logger, ex.GetType().Name, ex.Message);")]
    [InlineData("if (request.GroupDisplayName.Contains('<', StringComparison.Ordinal))")]
    [InlineData("problem = Build(ex.HttpStatusCode, ex.ErrorCode, ex.Message);")]
    [InlineData("ex is { CommandRejected: true, HttpStatusCode: 422, Retryable: false };")]
    public void ThePatternsLeaveCodesStructuredFieldsAndPassThroughAlone(string line) => Assert.DoesNotContain(Patterns, p => p.IsMatch(line));

    [GeneratedRegex(@"\.Message\s*(==|!=)", RegexOptions.CultureInvariant)]
    private static partial Regex MessageComparison();

    [GeneratedRegex(@"\.Message\s+is\s+(not\s+)?""", RegexOptions.CultureInvariant)]
    private static partial Regex MessagePattern();

    [GeneratedRegex(@"\.Message\??\.(Contains|StartsWith|EndsWith|Equals|IndexOf|Split)\(", RegexOptions.CultureInvariant)]
    private static partial Regex MessageSearch();

    [GeneratedRegex(@"(string\.Equals|Regex\.(IsMatch|Match)|\.IsMatch)\([^;]*\.Message\b", RegexOptions.CultureInvariant)]
    private static partial Regex MessageEqualsOrRegex();

    [GeneratedRegex(@"\.Message\s+switch\b", RegexOptions.CultureInvariant)]
    private static partial Regex MessageSwitch();

    [GeneratedRegex(@"\b\w*(Parse|Number|Kind|Classify|Code)\w*\(\s*\w+\.Message\s*\)", RegexOptions.CultureInvariant)]
    private static partial Regex MessageParsed();

    [GeneratedRegex(@"\.Detail\s*(==|!=|is\s+(not\s+)?"")", RegexOptions.CultureInvariant)]
    private static partial Regex DetailComparison();

    [GeneratedRegex(@"\.Detail\??\.(Contains|StartsWith|EndsWith|Equals)\(", RegexOptions.CultureInvariant)]
    private static partial Regex DetailSearch();

    [GeneratedRegex(@"(GetProperty|TryGetProperty)\(""detail""", RegexOptions.CultureInvariant)]
    private static partial Regex DetailJsonMember();

    [GeneratedRegex(@"(Description|ActionLabel|Label|DisplayText|Statement|DisplayLabel|OptionLabel|FieldLabel)\??\s*(==|!=|is\s+(not\s+)?"")", RegexOptions.CultureInvariant)]
    private static partial Regex TextComparison();

    [GeneratedRegex(@"(Description|ActionLabel|Label|DisplayText|Statement|DisplayLabel|OptionLabel|FieldLabel)\??\.(StartsWith|EndsWith|Contains|Equals)\(""", RegexOptions.CultureInvariant)]
    private static partial Regex TextLiteralSearch();

    [GeneratedRegex(@"string\.Equals\([^;]*\.(Description|ActionLabel|Label|DisplayText|Statement|DisplayLabel)\b", RegexOptions.CultureInvariant)]
    private static partial Regex TextEquals();
}
