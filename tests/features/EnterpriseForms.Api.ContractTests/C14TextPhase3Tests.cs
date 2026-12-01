using System.Text.Json;
using EnterpriseForms.Api.Composition;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.FormDefinitions;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C14 phase 3 (OD-C14-12 B): the decimal reason parameter (NUMBER_OUT_OF_RANGE bounds), audit boolean values, the Security Home /
/// incident / member directory statement codes, and the sweep's justified-exceptions list.
/// </summary>
public sealed class C14TextPhase3Tests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(12.5, "12.5")]
    [InlineData(200.0000, "200")]
    [InlineData(-0.0001, "-0.0001")]
    [InlineData(0, "0")]
    [InlineData(1234567.4567, "1234567.4567")]
    public void ADecimalParameterIsAnInvariantStringWithoutExponentOrTrailingZeros(decimal value, string expected)
    {
        var parameter = Assert.Single(ErrorReason.Of("NUMBER_OUT_OF_RANGE").DecimalNumber("minimum", value).Parameters);
        Assert.Equal((ErrorReasonParameterKind.DecimalNumber, expected), (parameter.Kind, parameter.Value));
    }

    [Fact]
    public void ADecimalParameterIsCultureIndependentAndAnUnsetBoundIsAbsent()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("fr-CA");
            Assert.Equal("1.5", ErrorReason.Of("NUMBER_OUT_OF_RANGE").DecimalNumber("maximum", 1.5m).Parameters[0].Value);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }

        Assert.Empty(ErrorReason.Of("NUMBER_OUT_OF_RANGE").DecimalNumber("minimum", null).Parameters);
        Assert.Throws<ArgumentException>(() => ErrorReason.Of("NUMBER_OUT_OF_RANGE").DecimalNumber("Minimum", null)); // name still checked
    }

    [Fact]
    public async Task NumberOutOfRangeCarriesItsBoundsAsDecimalStrings()
    {
        var field = new FieldDefinition { FieldDefinitionId = Guid.CreateVersion7(), FieldKey = "rate", FieldDisplayName = "Rate", FieldDataType = "Decimal", FieldProtectionMode = "Standard", FieldClassification = "Internal" };
        var element = new Application.Features.FormDefinitions.Layout.LayoutElement(Application.Features.FormDefinitions.Layout.LayoutElementKinds.Field, field.FieldDefinitionId, null, "number", "Rate", null,
            new Application.Features.FormDefinitions.Layout.LayoutPlacement(4, false), new Application.Features.FormDefinitions.Layout.LayoutValidation(false, null, null, null, 0.5m, 10m, null, null), null, null);
        var error = Assert.ThrowsAny<BusinessException>(() => FieldValueCodec.CreateRow(field, element, [], "10.25", Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), DateTimeOffset.UtcNow, Guid.CreateVersion7()));
        Assert.Equal("NUMBER_OUT_OF_RANGE", error.Reason?.ReasonCode);

        var context = new DefaultHttpContext { Response = { Body = new MemoryStream() } };
        Assert.True(await new BusinessProblemHandler().TryHandleAsync(context, error, TestContext.Current.CancellationToken));
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body, cancellationToken: TestContext.Current.CancellationToken);
        var parameters = body.RootElement.GetProperty("reason_parameters");
        Assert.Equal(("0.5", "10", "rate"), (parameters.GetProperty("minimum").GetString(), parameters.GetProperty("maximum").GetString(), parameters.GetProperty("fieldKey").GetString()));
        Assert.DoesNotContain("10.25", body.RootElement.GetProperty("reason_parameters").GetRawText(), StringComparison.Ordinal); // never the entered value
    }

    [Fact]
    public void ABooleanAuditValueIsReportedAsABooleanBesideTheDeprecatedYesNo()
    {
        var rendered = AuditEventCatalog.Render(Event(AuditActions.RecordUpdated, new { contentRevision = 3, complete = true, sharedEdit = false, editBasis = "owner" }));
        var complete = rendered.Metadata.Single(m => m.Key == "complete");
        Assert.Equal((true, "Yes"), (complete.BooleanValue, complete.Value));
        Assert.False(rendered.Metadata.Single(m => m.Key == "sharedEdit").BooleanValue);
        Assert.Null(rendered.Metadata.Single(m => m.Key == "editBasis").BooleanValue); // a status word, not a boolean
        Assert.Null(rendered.Metadata.Single(m => m.Key == "contentRevision").BooleanValue);
        var json = JsonSerializer.Serialize(new AuditMetadataItemResponse("complete", "Complete projection", "Status", "Yes", true), WebJson);
        Assert.Contains("\"booleanValue\":true", json, StringComparison.Ordinal);
    }

    [Fact]
    public void SecurityHomeIncidentAndDirectoryStatementsHaveCodes()
    {
        var commands = new SecurityOverviewCommandsResponse([], null, null, [], 20, "English", "SECURITY_COMMANDS_UNRESOLVED_LIST", new Dictionary<string, object> { ["listLimit"] = 20 });
        Assert.Contains("\"listStatementParameters\":{\"listLimit\":20}", JsonSerializer.Serialize(commands, WebJson), StringComparison.Ordinal);
        string[] codes =
        [
            Application.Features.Audit.Overview.SecurityOverviewHandler.ListStatementCode, Application.Features.Audit.Overview.SecurityOverviewHandler.ArchiveStatementCode,
            Application.Features.Audit.Overview.SecurityOverviewHandler.CoverageStatementCode, Application.Features.Audit.Overview.SecurityOverviewHandler.StalenessStatementCode,
            Application.Features.Audit.Overview.SecurityOverviewHandler.FormNameStatementCode, Application.Features.SecurityOperations.Incidents.SecurityIncidentHandlers.CoverageStatementCode,
            Application.Features.SecurityOperations.Incidents.SecurityIncidentHandlers.EvidenceStatementCode, Application.Features.Identity.MemberDirectory.GetMemberDirectoryHandler.SourceCode,
            Application.Features.Identity.MemberDirectory.GetMemberDirectoryHandler.FallbackSourceCode, Application.Features.Identity.MemberDirectory.GetMemberDirectoryHandler.CompleteCoverageCode,
            Application.Features.Identity.MemberDirectory.GetMemberDirectoryHandler.FallbackCoverageCode, Application.Features.Identity.MemberDirectory.GetMemberDirectoryHandler.RolesUnavailableCode,
        ];
        Assert.All(codes, c => Assert.True(C14TextCodeScanner.IsCode(c), c));
        Assert.Equal(codes.Length, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.All(codes, c => Assert.Contains(C14TextAuditCoverageTests.PresentationCodes, p => p.Code == c));

        // Each handler passes its code beside the deprecated English statement.
        foreach (var (file, needle) in new[]
        {
            ("Audit/Overview/SecurityOverviewHandler.cs", "ListStatementCode,"), ("Audit/Overview/SecurityOverviewHandler.cs", "ArchiveStatementCode);"),
            ("Audit/Overview/SecurityOverviewHandler.cs", "CoverageStatementCode, StalenessStatementCode, FormNameStatementCode);"),
            ("SecurityOperations/Incidents/SecurityIncidentHandlers.cs", "CoverageStatementCode);"), ("SecurityOperations/Incidents/SecurityIncidentHandlers.cs", "EvidenceStatementCode);"),
            ("Identity/MemberDirectory/GetMemberDirectoryHandler.cs", "available ? SourceCode : FallbackSourceCode"),
        })
        {
            Assert.Contains(needle, File.ReadAllText(Path.Combine(RepositoryPaths.Root, "src", "backend", "EnterpriseForms.Application", "Features", file)), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheSweepExceptionsAreListed()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "docs", "architecture", "c14-handoff", "be-text-codes.md"));
        Assert.Contains("## Server-side English kept as justified exceptions (phase 3 sweep)", text, StringComparison.Ordinal);
        Assert.Contains("minimum:decimal, maximum:decimal", text, StringComparison.Ordinal);
    }

    private static AuditEvent Event(string action, object metadata) => new()
    {
        AuditEventId = Guid.CreateVersion7(), TenantId = Guid.CreateVersion7(), AuditSequence = 1, EventOccurredOn = DateTimeOffset.UtcNow, EventCategory = "Record", EventAction = action, EventOutcome = "Success",
        ActorType = "User", CorrelationIdentifier = Guid.CreateVersion7(), EventDescription = "stored", EventMetadataJson = JsonSerializer.Serialize(metadata, WebJson), EventSchemaVersion = 1,
    };
}
