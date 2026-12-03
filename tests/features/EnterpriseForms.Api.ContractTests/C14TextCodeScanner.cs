using System.Text.RegularExpressions;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C14 (AC-C14-03, design §3.3): source scan of the error codes and reasons the business API emits, for the coverage tests in
/// <see cref="C14TextCoverageScanTests"/>. A lexical scan (no compiler): comments are removed, string constants are resolved by
/// declaring type and name, and the first argument of every coded exception is read with balanced parentheses.
/// <para>
/// A code is emitted when it is (a) the code argument of <c>new BusinessException</c>, <c>SearchException</c>,
/// <c>AuthorityClientException</c> or <c>ImportSourceException</c> (a literal, a resolved constant, or the literals and constants
/// of a conditional), or the <c>base(...)</c> code of a <c>BusinessException</c> subclass; (b) a Problem Details code written by the
/// API (<c>Build(status, "CODE", …)</c>, <c>title = "CODE"</c>); (c) a constant of a <c>*ErrorCodes</c> class. A code argument
/// that is a variable or call (it carries a code from elsewhere in the file) is a <i>dynamic site</i>: such sites are pinned by the
/// tests, and every code-shaped literal of their file counts as emitted. Re-raising a caught coded exception (<c>ex.ErrorCode</c>,
/// <c>ex.Code</c>, <c>ex.ReasonCode</c>) needs neither, because the code is collected where it is raised.
/// </para>
/// A reason is emitted by <c>ErrorReason.Of("REASON")</c>; its parameters are the literal names of the fluent adders that follow.
/// </summary>
internal static partial class C14TextCodeScanner
{
    public sealed record CodeSite(string Code, string RelativePath);

    public sealed record DynamicSite(string RelativePath, string Expression);

    public sealed record ReasonSite(string Reason, IReadOnlySet<string> Parameters, string RelativePath);

    public sealed record ScanResult(IReadOnlyList<CodeSite> Codes, IReadOnlyList<DynamicSite> DynamicSites, IReadOnlyList<ReasonSite> Reasons);

    /// <summary>The Authority classes whose codes the business API may pass through unchanged (AuthorityClientException).</summary>
    public static readonly IReadOnlyList<string> AuthorityPassThroughClasses = ["AuthorityErrorCodes", "ExportErrorCodes", "ImportErrorCodes", "IndexedSearchErrorCodes", "RecordChallengeErrorCodes"]; // RecordChallengeErrorCodes: Phase C15

    private static readonly Dictionary<string, string> AdderTypes = new(StringComparer.Ordinal)
    {
        ["Number"] = "number",
        ["Boolean"] = "boolean",
        ["Key"] = "key",
        ["Code"] = "code",
        ["Identifier"] = "id",
        ["DecimalNumber"] = "decimal",
        ["Instant"] = "instant", // Phase C15
    };

    public static bool IsCode(string value) => CodePattern().IsMatch(value);

    public static bool IsFormsFeature(string relativePath) =>
        relativePath.Contains("/Features/FormDefinitions/", StringComparison.Ordinal) || relativePath.Contains("/Features/FormDesigner/", StringComparison.Ordinal);

    /// <summary>The C# sources of a tree (relative paths with '/'), without build output and migrations.</summary>
    public static IReadOnlyDictionary<string, string> ReadSources(string root, string relativeDirectory)
    {
        var directory = Path.Combine(root, relativeDirectory);
        return Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(path => !path.Contains("/obj/", StringComparison.Ordinal) && !path.Contains("/bin/", StringComparison.Ordinal) && !path.Contains("/Migrations/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToDictionary(path => path, path => StripComments(File.ReadAllText(Path.Combine(root, path))), StringComparer.Ordinal);
    }

    public static ScanResult Scan(IReadOnlyDictionary<string, string> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var constants = new Dictionary<(string? Owner, string Name), string>();
        var byName = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var source in sources.Values)
        {
            foreach (var (owner, name, value) in Constants(StripComments(source)))
            {
                constants[(owner, name)] = value;
                (byName.TryGetValue(name, out var set) ? set : byName[name] = new HashSet<string>(StringComparer.Ordinal)).Add(value);
            }
        }

        var codes = new List<CodeSite>();
        var dynamics = new List<DynamicSite>();
        var reasons = new List<ReasonSite>();
        foreach (var (path, source) in sources)
        {
            var text = StripComments(source);
            var harvest = false;
            foreach (Match match in CodedException().Matches(text))
            {
                var expression = Arguments(text, match.Index + match.Length)[0];
                codes.AddRange(Resolve(expression, constants, byName).Select(code => new CodeSite(code, path)));
                if (!SingleCode().IsMatch(expression) && !ReRaise().IsMatch(expression))
                {
                    dynamics.Add(new DynamicSite(path, Whitespace().Replace(expression, " ")));
                    harvest = true;
                }
            }

            if (text.Contains(": BusinessException", StringComparison.Ordinal))
            {
                foreach (Match match in BaseCall().Matches(text))
                {
                    codes.AddRange(Resolve(Arguments(text, match.Index + match.Length)[0], constants, byName).Select(code => new CodeSite(code, path)));
                }
            }

            foreach (Match match in ProblemBuild().Matches(text))
            {
                AddIfCode(codes, match.Groups[1].Value, path);
            }

            foreach (Match match in ProblemTitle().Matches(text))
            {
                AddIfCode(codes, match.Groups[1].Value, path);
            }

            foreach (var (owner, _, value) in Constants(text))
            {
                if (owner is not null && owner.EndsWith("ErrorCodes", StringComparison.Ordinal))
                {
                    AddIfCode(codes, value, path);
                }
            }

            if (harvest)
            {
                // Reason sub-codes and parameter names are not error codes (they are read by Reasons below).
                foreach (Match literal in Literal().Matches(ReasonStart().Replace(text, string.Empty)))
                {
                    if (MultiSegmentCode().IsMatch(literal.Groups[1].Value))
                    {
                        codes.Add(new CodeSite(literal.Groups[1].Value, path));
                    }
                }
            }

            reasons.AddRange(Reasons(text, path));
        }

        return new ScanResult(codes, dynamics, reasons);
    }

    /// <summary>The code constants of the Authority classes whose codes the business API passes through.</summary>
    public static IReadOnlySet<string> AuthorityPassThroughCodes(IReadOnlyDictionary<string, string> authoritySources)
    {
        ArgumentNullException.ThrowIfNull(authoritySources);
        return authoritySources.Values
            .SelectMany(Constants)
            .Where(c => c.Owner is not null && AuthorityPassThroughClasses.Contains(c.Owner) && IsCode(c.Value))
            .Select(c => c.Value)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary><c>ErrorReason.Of("R")</c> followed by fluent adders with literal parameter names.</summary>
    public static IEnumerable<ReasonSite> Reasons(string text, string path)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (Match match in ReasonStart().Matches(text))
        {
            var parameters = new HashSet<string>(StringComparer.Ordinal);
            var position = match.Index + match.Length;
            while (true)
            {
                var adder = ReasonAdder().Match(text, position);
                if (!adder.Success || adder.Index != position)
                {
                    break;
                }

                var arguments = Arguments(text, adder.Index + adder.Length);
                var name = Literal().Match(arguments[0]) is { Success: true } literal ? literal.Groups[1].Value : "?" + arguments[0];
                parameters.Add(name + ":" + AdderTypes[adder.Groups[1].Value]);
                position = ClosingParenthesis(text, adder.Index + adder.Length) + 1;
            }

            yield return new ReasonSite(match.Groups[1].Value, parameters, path);
        }
    }

    public static string StripComments(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return LineComment().Replace(BlockComment().Replace(text, string.Empty), string.Empty);
    }

    private static void AddIfCode(List<CodeSite> codes, string value, string path)
    {
        if (IsCode(value))
        {
            codes.Add(new CodeSite(value, path));
        }
    }

    private static List<string> Resolve(string expression, Dictionary<(string? Owner, string Name), string> constants, Dictionary<string, HashSet<string>> byName)
    {
        var found = Literal().Matches(expression).Select(m => m.Groups[1].Value).Where(IsCode).ToList();
        var withoutLiterals = Literal().Replace(expression, "\"\"");
        foreach (Match member in MemberReference().Matches(withoutLiterals))
        {
            if (constants.TryGetValue((member.Groups[1].Value, member.Groups[2].Value), out var value) && IsCode(value))
            {
                found.Add(value);
            }
        }

        foreach (Match identifier in BareIdentifier().Matches(withoutLiterals))
        {
            if (byName.TryGetValue(identifier.Groups[1].Value, out var values) && values.Count == 1 && IsCode(values.First()))
            {
                found.Add(values.First());
            }
        }

        return found;
    }

    private static IEnumerable<(string? Owner, string Name, string Value)> Constants(string text)
    {
        var declarations = TypeDeclaration().Matches(text).Select(m => (m.Index, Name: m.Groups[1].Value)).ToList();
        foreach (Match match in StringConstant().Matches(text))
        {
            var owner = declarations.LastOrDefault(d => d.Index < match.Index).Name;
            yield return (owner, match.Groups[1].Value, match.Groups[2].Value);
        }
    }

    /// <summary>Top-level arguments from <paramref name="start"/> (just after '(') to the matching ')'.</summary>
    private static List<string> Arguments(string text, int start)
    {
        var arguments = new List<string>();
        var depth = 0;
        var argumentStart = start;
        var inString = false;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inString = false;
                }
            }
            else if (c == '"')
            {
                inString = true;
            }
            else if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                if (depth == 0)
                {
                    arguments.Add(text[argumentStart..i].Trim());
                    return arguments;
                }

                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                arguments.Add(text[argumentStart..i].Trim());
                argumentStart = i + 1;
            }
        }

        arguments.Add(text[argumentStart..].Trim());
        return arguments;
    }

    private static int ClosingParenthesis(string text, int start)
    {
        var depth = 0;
        var inString = false;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inString = false;
                }
            }
            else if (c == '"')
            {
                inString = true;
            }
            else if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                if (depth == 0)
                {
                    return i;
                }

                depth--;
            }
        }

        return text.Length - 1;
    }

    [GeneratedRegex("^(?=.{2,64}$)[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    [GeneratedRegex("^(?=.{2,64}$)[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSegmentCode();

    [GeneratedRegex(@"new\s+(?:BusinessException|SearchException|AuthorityClientException|ImportSourceException)\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex CodedException();

    [GeneratedRegex(@":\s*base\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex BaseCall();

    [GeneratedRegex(@"Build\(\s*[^,()]+,\s*""([^""]+)""\s*,", RegexOptions.CultureInvariant)]
    private static partial Regex ProblemBuild();

    [GeneratedRegex(@"\btitle\s*[:=]\s*""([^""]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex ProblemTitle();

    [GeneratedRegex(@"^(?:""[^""]*""|[A-Z]\w*(?:\.[A-Z]\w*)?)$", RegexOptions.CultureInvariant)]
    private static partial Regex SingleCode();

    [GeneratedRegex(@"^[a-z]\w*\.(?:ErrorCode|Code|ReasonCode)$", RegexOptions.CultureInvariant)]
    private static partial Regex ReRaise();

    [GeneratedRegex(@"""((?:[^""\\]|\\.)*)""", RegexOptions.CultureInvariant)]
    private static partial Regex Literal();

    [GeneratedRegex(@"\b([A-Z]\w*)\.([A-Z]\w*)\b", RegexOptions.CultureInvariant)]
    private static partial Regex MemberReference();

    [GeneratedRegex(@"(?<![\.\w])([A-Z]\w*)\b(?!\s*[\.(])", RegexOptions.CultureInvariant)]
    private static partial Regex BareIdentifier();

    [GeneratedRegex(@"\b(?:class|record|struct|interface)\s+(\w+)", RegexOptions.CultureInvariant)]
    private static partial Regex TypeDeclaration();

    [GeneratedRegex(@"\bconst\s+string\s+(\w+)\s*=\s*""([^""]*)""\s*;", RegexOptions.CultureInvariant)]
    private static partial Regex StringConstant();

    [GeneratedRegex(@"ErrorReason\s*\.\s*Of\s*\(\s*""([^""]*)""\s*\)", RegexOptions.CultureInvariant)]
    private static partial Regex ReasonStart();

    [GeneratedRegex(@"\G\s*\.\s*(Number|Boolean|Key|Code|Identifier|DecimalNumber|Instant)\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex ReasonAdder();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex BlockComment();

    [GeneratedRegex(@"(?m)^\s*//.*$", RegexOptions.CultureInvariant)]
    private static partial Regex LineComment();
}
