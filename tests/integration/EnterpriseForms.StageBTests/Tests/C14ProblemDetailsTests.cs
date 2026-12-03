using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EnterpriseForms.SecurityTests.Harness;
using EnterpriseForms.StageBTests.Harness;
using Xunit;
using static EnterpriseForms.StageBTests.Harness.C14LocalizationHarness;

namespace EnterpriseForms.StageBTests.Tests;

/// <summary>
/// Phase C14 focused Stage B (WP-0 §3.3, §11 "error-code and reason behaviour"; AC-C14-03, AC-C14-04): Problem Details on the running
/// business API. Business refusals carry the stable code in <c>title</c>, a <c>reason</c> sub-code and typed <c>reason_parameters</c>
/// (numbers as JSON numbers, keys and codes as strings), a <c>correlation_id</c> and an English diagnostic <c>detail</c> without exception text;
/// authorization refusals are never refined (the same 404 for another organization's form and for a form that does not exist). Framework
/// responses (unknown route 404, 405, 415, malformed JSON 400, missing authentication 401) carry the mapped framework codes with their fixed
/// generic detail. The unhandled-exception 500 path is not exercised here: the stack has no Testing-only hook that raises an unhandled
/// exception (its write-fault hook raises a business 503), so it stays covered by the contract tests (<c>C14TextProblemDetailsTests</c>);
/// see Tests/C14_STAGE_B_COVERAGE.md. Release-testing only (C-131).
/// </summary>
[Collection(StageBStackCollectionDefinition.Name)]
public sealed class C14ProblemDetailsTests(StageBFixture fixture)
{
    private static void Framework(HttpResult result, HttpStatusCode status, string code, string detail)
    {
        var problem = AssertProblem(result, status, code, null);
        Assert.Equal(detail, problem.GetProperty("detail").GetString());
        Assert.True(problem.TryGetProperty("correlation_id", out var correlation) && Guid.TryParse(correlation.GetString(), out _), "no correlation id: " + result.Body);
    }

    [Fact]
    public async Task BusinessRefusalsCarryCodeReasonTypedParametersAndNoExceptionTextAndAuthorizationRefusalsAreNotRefined()
    {
        var s = new StageBScenario(fixture, "c14-problems");
        await s.BootstrapAsync();
        await s.BuildAccusedWorkspaceAsync();
        var h = new C14LocalizationHarness(s);

        // A layout refusal: title = code, reason, typed parameters, correlation id, English diagnostic detail.
        var layout = V3(s.AccusedLayout(), elements: new Dictionary<Guid, JsonObject> { [s.AccusedFields["given_name"]] = Labels(("ar", "ا‮ب")) });
        var refused = AssertProblem(await h.SaveDraftRawAsync(s.AccusedFormId, layout), HttpStatusCode.UnprocessableEntity, "LAYOUT_INVALID", "TRANSLATION_FORMAT_CHARACTER");
        Assert.Equal(JsonValueKind.Object, refused.GetProperty("reason_parameters").ValueKind);
        Assert.Equal(JsonValueKind.Number, ReasonParameter(refused, "codePoint").ValueKind);
        Assert.Equal(0x202E, ReasonParameter(refused, "codePoint").GetInt32());
        Assert.Equal(JsonValueKind.String, ReasonParameter(refused, "property").ValueKind);
        Assert.True(refused.TryGetProperty("correlation_id", out _));
        Assert.Equal(JsonValueKind.String, refused.GetProperty("detail").ValueKind);
        Assert.DoesNotContain("‮", refused.GetRawText(), StringComparison.Ordinal); // the offending text is never echoed
        Assert.All(refused.GetProperty("reason_parameters").EnumerateObject(), p => Assert.True(p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False, p.Name));

        // A reason with a number parameter and a precondition reason.
        var tooLong = AssertProblem(await h.SaveDraftRawAsync(s.AccusedFormId, V3(s.AccusedLayout(), elements: new Dictionary<Guid, JsonObject> { [s.AccusedFields["given_name"]] = Labels(("fr", new string('e', 201))) })), HttpStatusCode.UnprocessableEntity, "LAYOUT_INVALID", "TRANSLATION_TOO_LONG");
        Assert.Equal(200, ReasonParameter(tooLong, "maxLength").GetInt32());
        AssertProblem(await h.PutNameTranslationsAsync(s.AccusedFormId, s.Designer, null, "en"), (HttpStatusCode)428, "PRECONDITION_REQUIRED", "NAME_TRANSLATIONS_ETAG_REQUIRED");
        var stale = await h.SaveDraftRawAsync(s.AccusedFormId, s.AccusedLayout(), 0);
        Assert.Equal(HttpStatusCode.Conflict, stale.Status);
        Assert.Equal("DRAFT_REVISION_CONFLICT", stale.ErrorCode);
        AssertNoExceptionText(stale.Body);

        // Authorization refusals are not refined: another organization's form and a form that does not exist read the same.
        var other = new StageBScenario(fixture, "c14-problems-other");
        await other.BootstrapAsync();
        var foreign = AssertProblem(await fixture.Api.GetAsync($"/api/v1/form-definitions/{s.AccusedFormId:D}/name-translations", other.Token(other.Designer)), HttpStatusCode.NotFound, "NOT_FOUND", null);
        var absent = AssertProblem(await fixture.Api.GetAsync($"/api/v1/form-definitions/{Guid.CreateVersion7():D}/name-translations", other.Token(other.Designer)), HttpStatusCode.NotFound, "NOT_FOUND", null);
        Assert.Equal(absent.GetProperty("detail").GetString(), foreign.GetProperty("detail").GetString());
        Assert.False(foreign.TryGetProperty("reason_parameters", out _));
        Assert.DoesNotContain(s.AccusedFormId.ToString("D"), foreign.GetProperty("detail").GetString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FrameworkResponsesCarryTheirStableCodesAndAFixedGenericDetail()
    {
        var s = new StageBScenario(fixture, "c14-framework");
        await s.BootstrapAsync();
        var form = await s.CreateFormAsync("Framework " + s.Name);
        var token = s.Token(s.Designer);

        Framework(await fixture.Api.GetAsync("/api/v1/c14-no-such-route", token), HttpStatusCode.NotFound, "NOT_FOUND", "the resource was not found");
        Framework(await fixture.Api.SendAsync(HttpMethod.Delete, $"/api/v1/form-definitions/{form:D}/name-translations", token, null, Guid.NewGuid().ToString("N")), HttpStatusCode.MethodNotAllowed, "METHOD_NOT_ALLOWED", "the method is not allowed for this resource");
        Framework(await fixture.SendBytesAsync(HttpMethod.Put, $"/api/v1/form-definitions/{form:D}/draft", token, Encoding.UTF8.GetBytes("expectedDraftRevision=1"), "text/plain"), HttpStatusCode.UnsupportedMediaType, "UNSUPPORTED_MEDIA_TYPE", "the request content type is not supported");
        Framework(await fixture.Api.GetAsync($"/api/v1/form-definitions/{form:D}/name-translations", string.Empty), HttpStatusCode.Unauthorized, "UNAUTHORIZED", "authentication is required");

        // Malformed JSON: a generic 400 whose detail carries nothing of the parser's exception (type, path, line or byte position).
        var malformed = await fixture.SendBytesAsync(HttpMethod.Put, $"/api/v1/form-definitions/{form:D}/name-translations", token, Encoding.UTF8.GetBytes("{\"nameSourceLanguage\": \"en\", \"translations\": [ {\"languageCode\": "), "application/json");
        Assert.True(malformed.Status is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity, malformed.Body); // framework 400, or the binding exception mapped to 422
        Assert.Equal("INVALID_REQUEST", malformed.ErrorCode);
        AssertNoExceptionText(malformed.Body);
        Assert.DoesNotContain("$.translations", malformed.Body, StringComparison.Ordinal);

        // Nothing was written by any of these requests.
        Assert.Equal("0", fixture.Stack.AttackerSqlStdin($"SELECT count(*) FROM form_definition_translations WHERE form_definition_id = '{form:D}';").Trim());
    }
}
