using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.FormRecords.History;
using EnterpriseForms.Application.Features.FormRecords.ListRecords;
using EnterpriseForms.Application.Features.FormRecords.UpdateFormRecord;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Application.Features.Search.FieldSearch;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.FormDefinitions;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C14 phase 2 (OD-C14-12 B, design §3.3): reasons at the error sites, search failures' reasons, the restore preview's codes, the audit
/// explorer's codes and keys, the translation audit actions, and history's sharedEdit flag and actor name kinds.
/// </summary>
public sealed class C14TextReasonSitesTests
{
    private static readonly Guid Owner = Guid.CreateVersion7();
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly string[] SalaryKeys = ["salary"];

    [Theory]
    [InlineData("Integer", "12.5", "INTEGER_REQUIRED")]
    [InlineData("Decimal", "1.23456", "DECIMAL_FORMAT_INVALID")]
    [InlineData("Date", "31/12/2026", "DATE_FORMAT_INVALID")]
    [InlineData("DateTime", "2026-12-31 10:00", "DATE_TIME_FORMAT_INVALID")]
    [InlineData("Guid", "not-a-uuid", "UUID_FORMAT_INVALID")]
    [InlineData("Boolean", "maybe", "BOOLEAN_REQUIRED")]
    public void ATypedValueErrorCarriesItsReasonAndTheFieldKeyButNeverTheValue(string dataType, string wire, string reason)
    {
        var field = new FieldDefinition { FieldDefinitionId = Guid.CreateVersion7(), FieldKey = "amount_due", FieldDisplayName = "Amount", FieldDataType = dataType, FieldProtectionMode = "Standard", FieldClassification = "Internal" };
        var error = Assert.ThrowsAny<BusinessException>(() => FieldValueCodec.CreateRow(field, null, [], wire, Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), DateTimeOffset.UtcNow, Owner));
        Assert.Equal(("VALIDATION_FAILED", reason), (error.ErrorCode, error.Reason?.ReasonCode));
        Assert.Contains(error.Reason!.Parameters, p => p is { Name: "fieldKey", Value: "amount_due" });
        Assert.DoesNotContain(error.Reason.Parameters, p => Equals(p.Value, wire));
    }

    [Fact]
    public void ListQueryRefusalsNameTheirRule()
    {
        Assert.Equal("SORT_FIELD_INVALID", Assert.Throws<BusinessException>(() => RecordListQuery.Create(null, null, false, "given_name", null, 25)).Reason?.ReasonCode);
        Assert.Equal("SORT_DIRECTION_INVALID", Assert.Throws<BusinessException>(() => RecordListQuery.Create(null, null, false, "createdOn", "sideways", 25)).Reason?.ReasonCode);
        var status = Assert.Throws<BusinessException>(() => RecordListQuery.Create(null, "Secret", false, null, null, 25));
        Assert.Equal(("FILTER_VALUE_INVALID", "recordStatus"), (status.Reason?.ReasonCode, status.Reason?.Parameters.Single(p => p.Name == "filter").Value));
    }

    [Fact]
    public void SearchFailuresCarryReasonsIncludingTheUnavailableReasonAndLimitKind()
    {
        Assert.Equal("CONDITION_FIELD_NOT_ALLOWED", SearchException.FieldNotAllowed(3).Reason?.ReasonCode);
        Assert.Equal(3L, SearchException.FieldNotAllowed(3).Reason!.Parameters.Single().Value);
        Assert.Equal("CONDITION_OPERATOR_NOT_SUPPORTED", SearchException.OperatorNotSupported(1).Reason?.ReasonCode);
        var limit = SearchException.VerificationLimit("bytes");
        Assert.Equal(("VERIFICATION_LIMIT_REACHED", "bytes", "bytes"), (limit.Reason?.ReasonCode, limit.Reason?.Parameters.Single().Value, limit.LimitKind));
        foreach (var unavailable in new[] { "RECORD_QUARANTINED", "AUTHORITY_GATE_CLOSED", "SEARCH_INDEX_NOT_READY", FieldSearchAdmission.CapacityExceeded })
        {
            var ex = SearchException.VerificationUnavailable(unavailable, retryable: true);
            Assert.Equal((unavailable, unavailable), (ex.UnavailableReason, ex.Reason?.ReasonCode));
        }

        Assert.Equal("FORM_PUBLICATION_PENDING", SearchException.FormPublicationPending().Reason?.ReasonCode);
        Assert.Equal("TRUSTED_SEARCH_NOT_ENABLED", SearchException.TrustedSearchNotEnabled().Reason?.ReasonCode);
        Assert.Null(SearchException.VerificationUnavailable("SOMETHING_NEW", retryable: false).Reason); // unknown: the code alone
        Assert.Null(SearchException.SnapshotChanged().Reason);
    }

    [Fact]
    public void SearchRequestValidationNamesTheRuleAndTheCondition()
    {
        var empty = Assert.Throws<SearchException>(() => FieldSearchRequestValidator.Validate(null, new FieldSearchLimits()));
        Assert.Equal(("SEARCH_REQUEST_INVALID", "REQUEST_BODY_REQUIRED"), (empty.ErrorCode, empty.Reason?.ReasonCode));
    }

    [Fact]
    public void AReasonBecomesAResponseFieldWithTheSameShape()
    {
        var response = ErrorReason.Of("SECTION_REMOVED_AND_CHANGED").Key("groupKey", "people").ToResponse();
        Assert.Equal("SECTION_REMOVED_AND_CHANGED", response.Reason);
        Assert.Equal("people", response.Parameters["groupKey"]);
        var json = JsonSerializer.Serialize(new RestoreValidationResponse("VALIDATION_FAILED", "x", ["a"], ErrorReason.Of("INTEGER_REQUIRED").Key("fieldKey", "a").ToResponse()), WebJson);
        Assert.Contains("\"reason\":{\"reason\":\"INTEGER_REQUIRED\",\"parameters\":{\"fieldKey\":\"a\"}}", json, StringComparison.Ordinal);
    }

    // ---- audit explorer ----

    [Fact]
    public void WithheldItemsCarryTheirKeyAndPolicyCode()
    {
        var rendered = AuditEventCatalog.Render(Event(AuditActions.RecordAccessGranted, new { role = "Reader", fieldKeys = SalaryKeys }));
        var withheld = Assert.Single(rendered.Withheld);
        Assert.Equal(("fieldKeys", "RECORD_SCOPE"), (withheld.Key, withheld.PolicyCode));
        Assert.Equal(AuditEventCatalog.CatalogDescriptionSource, rendered.DescriptionSource);
        Assert.Equal("role", Assert.Single(rendered.Metadata).Key);

        var shape = AuditEventCatalog.Render(Event(AuditActions.RecordAccessGranted, new { role = "not a code!" }));
        Assert.Equal(("role", "UNEXPECTED_SHAPE"), (Assert.Single(shape.Withheld).Key, shape.Withheld[0].PolicyCode));
    }

    [Fact]
    public void TheTranslationActionsShowLanguageCodeListsAndCountsButNoText()
    {
        var published = AuditEventCatalog.Render(Event(AuditActions.FormTranslationsPublished, new { versionNumber = 4, sourceLanguage = "en", translationLanguages = "fr,ar,zh-Hans", translationLanguageCount = 3, translatedTextCount = 41, label = "SENTINEL label" }));
        Assert.True(published.Recognized);
        Assert.Equal("fr, ar, zh-Hans", published.Metadata.Single(m => m.Key == "translationLanguages").Value);
        Assert.DoesNotContain(published.Metadata, m => m.Value.Contains("SENTINEL", StringComparison.Ordinal));

        var names = AuditEventCatalog.Render(Event(AuditActions.FormDefinitionTranslationsUpdated, new { languagesAdded = "fr", languagesRemoved = "es,de", previousNameSourceLanguage = "en", nameSourceLanguage = "fr", nameTranslationsRevision = 7 }));
        Assert.Equal(["languagesAdded", "languagesRemoved", "nameSourceLanguage", "nameTranslationsRevision", "previousNameSourceLanguage"], names.Metadata.Select(m => m.Key).Order(StringComparer.Ordinal).ToArray());
        var forged = AuditEventCatalog.Render(Event(AuditActions.FormDefinitionTranslationsUpdated, new { languagesAdded = "fr,<b>x</b>" }));
        Assert.Equal("UNEXPECTED_SHAPE", Assert.Single(forged.Withheld).PolicyCode);
    }

    [Fact]
    public void TheUpdateHandlerFlagsSharedEditsInTheMetadata()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "src", "backend", "EnterpriseForms.Application", "Features", "FormRecords", "UpdateFormRecord", "UpdateFormRecordHandler.cs"));
        Assert.Contains("sharedEdit = editBasis == \"share\"", source, StringComparison.Ordinal);
        Assert.Contains(AuditEventCatalog.Find(AuditActions.RecordUpdated)!.Shown, r => r.Key == "sharedEdit");
    }

    // ---- record history ----

    [Fact]
    public void HistoryReadsTheSharedEditFlagAndReportsActorNameKinds()
    {
        var labels = new Dictionary<long, (string, Guid?, string)>
        {
            [2] = (AuditActions.RecordUpdated, Owner, "record content revision committed"), // flagged in the metadata
            [3] = (AuditActions.RecordUpdated, Owner, UpdateFormRecordHandler.SharedEditAuditDescription), // older event: no flag
            [4] = (AuditActions.RecordUpdated, Owner, "record content revision committed"),
        };
        var names = new Dictionary<Guid, string> { [Owner] = "Avery Owner" };
        var shared = new HashSet<long> { 2 };
        Assert.Equal(["SharedEdited", "SharedEdited", "Edited"], new long[] { 2, 3, 4 }.Select(r => RecordHistoryHandler.ToItem(Entry(r), names, labels, null, shared).ChangeKind).ToArray());

        Assert.Equal(RecordHistoryHandler.ActorNameKinds.Directory, RecordHistoryHandler.ToItem(Entry(1), names, labels).ActorNameKind);
        var unknown = RecordHistoryHandler.ToItem(Entry(1, actor: Guid.CreateVersion7()), names, labels);
        Assert.Equal((RecordHistoryHandler.ActorNameKinds.UnknownUser, "Unknown user"), (unknown.ActorNameKind, unknown.ActorDisplayName));
        Assert.Equal(RecordHistoryHandler.ActorNameKinds.ProtectionMigrationSystem, RecordHistoryHandler.ToItem(Entry(5, "ProtectionMigration"), names, labels).ActorNameKind);
        Assert.Null(RecordHistoryHandler.ToItem(Entry(6, "Unknown"), names, labels).ActorNameKind);
    }

    private static ContentHistoryEntry Entry(long revision, string actorKind = "User", Guid? actor = null) =>
        new(revision, Guid.CreateVersion7(), DateTimeOffset.UtcNow, actorKind, actorKind == "User" ? actor ?? Owner : null, actorKind == "ProtectionMigration" ? Guid.CreateVersion7() : null, 4, 1, true, false);

    private static AuditEvent Event(string action, object metadata) => new()
    {
        AuditEventId = Guid.CreateVersion7(), TenantId = Guid.CreateVersion7(), AuditSequence = 1, EventOccurredOn = DateTimeOffset.UtcNow, EventCategory = "Record", EventAction = action, EventOutcome = "Success",
        ActorUserId = Owner, ActorType = "User", CorrelationIdentifier = Guid.CreateVersion7(), EventDescription = "stored description",
        EventMetadataJson = JsonSerializer.Serialize(metadata, WebJson), EventSchemaVersion = 1,
    };
}
