using System.Globalization;
using System.Text.RegularExpressions;

namespace EnterpriseForms.Application.Common;

/// <summary>Type of one safe reason parameter. The client catalogs format each type in the rendered language.</summary>
public enum ErrorReasonParameterKind
{
    /// <summary>A 64-bit integer (limits, counts, positions, revisions).</summary>
    Number,

    /// <summary>A boolean flag.</summary>
    Boolean,

    /// <summary>
    /// A designer-defined or record-addressing key: field, group, section or option key, or a <c>groupKey[n].fieldKey</c> path.
    /// Letters, digits, <c>_ . - [ ]</c> only; never free text.
    /// </summary>
    Key,

    /// <summary>A structured code (an error or status code, a language tag, a format or catalog key); never free text.</summary>
    Code,

    /// <summary>A stable id (uuid), for an item the caller already addresses (for example a field option id).</summary>
    Identifier,

    /// <summary>
    /// A decimal number (a configured bound), emitted as an invariant-culture string (<c>-?digits[.digits]</c>, no exponent, no
    /// trailing fraction zeros) so no precision is lost; the client parses it and formats it in the rendered language.
    /// </summary>
    DecimalNumber,

    /// <summary>
    /// Phase C15: an instant, emitted as ISO 8601 UTC to the second (<c>yyyy-MM-ddTHH:mm:ssZ</c>); the client formats it in the viewer's
    /// time zone and language (for example the end of a record challenge lockout).
    /// </summary>
    Instant,
}

/// <summary>One safe reason parameter: a camelCase name, its type and its invariant value (never protected or free text).</summary>
public sealed record ErrorReasonParameter(string Name, ErrorReasonParameterKind Kind, object Value);

/// <summary>
/// C14 (OD-C14-12 B, design §3.3): the stable machine-readable sub-code of a user-facing error, with typed safe parameters. The
/// host serializes it as the additive Problem Details extensions <c>reason</c> and <c>reason_parameters</c>; the client renders
/// the code's title and the reason's sentence from its catalogs, inserting the parameters as text. The Problem Details
/// <c>detail</c> stays an English diagnostic only.
/// <para>
/// Safety: parameters are typed scalars allowlisted per reason (listed with their types in the C14 handoff lists). A string
/// value that is not a key or a code of the expected shape is <b>not emitted</b> (the parameter is dropped), so free text, user
/// values, exception text or protected values can never travel as a parameter. Construct with <see cref="Of"/> and the typed
/// adders; instances are immutable.
/// </para>
/// </summary>
public sealed partial class ErrorReason
{
    /// <summary>The most parameters one reason carries.</summary>
    public const int MaximumParameters = 8;

    private readonly ErrorReasonParameter[] parameters;

    private ErrorReason(string reasonCode, ErrorReasonParameter[] parameters)
    {
        ReasonCode = reasonCode;
        this.parameters = parameters;
    }

    /// <summary>The stable sub-code, upper snake case (for example <c>LABEL_TOO_LONG</c>).</summary>
    public string ReasonCode { get; }

    /// <summary>The emitted parameters, in the order added.</summary>
    public IReadOnlyList<ErrorReasonParameter> Parameters => parameters;

    /// <summary>Starts a reason. <paramref name="reasonCode"/> must be upper snake case (programming error otherwise).</summary>
    public static ErrorReason Of(string reasonCode)
    {
        ArgumentNullException.ThrowIfNull(reasonCode);
        if (!CodePattern().IsMatch(reasonCode))
        {
            throw new ArgumentException("a reason code is upper snake case, 2 to 64 characters", nameof(reasonCode));
        }

        return new ErrorReason(reasonCode, []);
    }

    /// <summary>An integer (a limit, count, position or revision).</summary>
    public ErrorReason Number(string name, long value) => With(name, ErrorReasonParameterKind.Number, value);

    public ErrorReason Boolean(string name, bool value) => With(name, ErrorReasonParameterKind.Boolean, value);

    /// <summary>A key or key path; dropped when <paramref name="value"/> is not of the key shape.</summary>
    public ErrorReason Key(string name, string? value) => value is not null && KeyPattern().IsMatch(value) ? With(name, ErrorReasonParameterKind.Key, value) : Checked(name);

    /// <summary>A structured code; dropped when <paramref name="value"/> is not of the code shape.</summary>
    public ErrorReason Code(string name, string? value) => value is not null && ValueCodePattern().IsMatch(value) ? With(name, ErrorReasonParameterKind.Code, value) : Checked(name);

    /// <summary>Phase C15: an instant as ISO 8601 UTC to the second.</summary>
    public ErrorReason Instant(string name, DateTimeOffset value) =>
        With(name, ErrorReasonParameterKind.Instant, value.ToUniversalTime().ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss'Z'", CultureInfo.InvariantCulture));

    public ErrorReason Identifier(string name, Guid value) => With(name, ErrorReasonParameterKind.Identifier, value.ToString("D", CultureInfo.InvariantCulture));

    /// <summary>A decimal number as an invariant string; dropped when <paramref name="value"/> is null (an unset bound).</summary>
    public ErrorReason DecimalNumber(string name, decimal? value)
    {
        if (value is not { } number)
        {
            return Checked(name);
        }

        var text = number.ToString("0.############################", CultureInfo.InvariantCulture);
        return DecimalPattern().IsMatch(text) ? With(name, ErrorReasonParameterKind.DecimalNumber, text) : Checked(name);
    }

    /// <summary>The parameters as the Problem Details extension value: name → invariant JSON scalar.</summary>
    public IReadOnlyDictionary<string, object> ToExtensionValue()
    {
        var map = new SortedDictionary<string, object>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            map[parameter.Name] = parameter.Value;
        }

        return map;
    }

    /// <summary>The reason as a response DTO field (for responses that report a refusal without failing).</summary>
    public Contracts.Features.ErrorReasonResponse ToResponse() => new(ReasonCode, ToExtensionValue());

    private ErrorReason With(string name, ErrorReasonParameterKind kind, object value)
    {
        Checked(name);
        if (parameters.Any(p => string.Equals(p.Name, name, StringComparison.Ordinal)))
        {
            throw new ArgumentException($"reason parameter '{name}' is already set", nameof(name));
        }

        if (parameters.Length >= MaximumParameters)
        {
            throw new ArgumentException($"a reason carries at most {MaximumParameters} parameters", nameof(name));
        }

        return new ErrorReason(ReasonCode, [.. parameters, new ErrorReasonParameter(name, kind, value)]);
    }

    /// <summary>Validates the parameter name only (used when the value is dropped, so a wrong name still fails in tests).</summary>
    private ErrorReason Checked(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!NamePattern().IsMatch(name))
        {
            throw new ArgumentException("a reason parameter name is camelCase, 1 to 40 characters", nameof(name));
        }

        return this;
    }

    [GeneratedRegex("^(?=.{2,64}$)[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)*$", RegexOptions.CultureInvariant)]
    internal static partial Regex CodePattern();

    [GeneratedRegex("^[a-z][A-Za-z0-9]{0,39}$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.\-\[\]]{0,199}$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_.\-]{0,99}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValueCodePattern();

    [GeneratedRegex(@"^-?(?:0|[1-9][0-9]{0,28})(?:\.[0-9]{1,28})?$", RegexOptions.CultureInvariant)]
    private static partial Regex DecimalPattern();
}
