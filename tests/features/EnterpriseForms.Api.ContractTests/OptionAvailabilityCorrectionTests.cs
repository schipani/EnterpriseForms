using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using EnterpriseForms.Api.Composition;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormDesigner.ProtectionMigration;
using EnterpriseForms.Application.Features.FormRecords.Staging;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.FormRecords;
using EnterpriseForms.Infrastructure.Features.Documents;
using EnterpriseForms.Infrastructure.Features.FormRecords;
using EnterpriseForms.Integrity.Canonical;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// OPT-4G1 (C-222): CLAUDE.md §4G historical values and save blocking for no-longer-available (designer-deactivated) options.
/// 4G1-1: a stored deactivated option outside the effective editable submission scope (field or section no longer placed, not
/// shown, read-only, hidden by a rule) is carried unchanged and never blocks an unrelated owner save, submit or restore; inside the
/// scope it still blocks, and changing it or selecting a deactivated option is still refused. 4G1-3: the refusal carries the
/// field path, the historical option id and the reason. 4G1-4: the protection migration (decrypt direction) and the protection
/// reconciliation carry a deactivated option as stored. The share-editor counterpart (4G1-2) is in PhaseC5SharedEditTests.
/// </summary>
public sealed class OptionAvailabilityCorrectionTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Record = Guid.CreateVersion7();
    private static readonly Guid Actor = Guid.CreateVersion7();
    private static readonly Guid FormId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly AesGcmFieldEncryptionService Encryption = new(new LocalDevelopmentKeyProvider(Options.Create(new EncryptionOptions { KeyProvider = "LocalDevelopment", LocalDevelopmentKekBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) })));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FieldDefinition Field(string key, string type, GroupDefinition? group = null, string mode = "Single", string protection = "Standard") => new()
    {
        FieldDefinitionId = Guid.CreateVersion7(), FormDefinitionId = FormId, FieldKey = key, FieldDisplayName = key, FieldDataType = type, FieldClassification = protection == "Standard" ? "Internal" : "Confidential", FieldProtectionMode = protection, OptionSelectionMode = mode, GroupDefinitionId = group?.GroupDefinitionId,
    };

    private static GroupDefinition Group(string key) => new() { GroupDefinitionId = Guid.CreateVersion7(), FormDefinitionId = FormId, GroupKey = key, GroupDisplayName = key, LifecycleStatus = "Available", CreatedOn = Now, CreatedByUserId = Actor };

    private static List<FieldOption> Opts(FieldDefinition field, params string[] keys) =>
        keys.Select((k, i) => new FieldOption { FieldOptionId = Guid.CreateVersion7(), FieldDefinitionId = field.FieldDefinitionId, OptionKey = k, OptionDisplayText = k, OptionSortOrder = i, IsActive = true }).ToList();

    private static LayoutElement Element(FieldDefinition field, bool readOnly = false, bool showInForm = true, RuleCondition? visibleWhen = null) =>
        new(LayoutElementKinds.Field, field.FieldDefinitionId, null, field.FieldDataType == "Option" ? (field.OptionSelectionMode == "Multiple" ? "multiselect" : "select") : "text", field.FieldDisplayName, null, new LayoutPlacement(4, false), new LayoutValidation(false, null, null, null, null, null, null, null), null, null,
            ShowInForm: showInForm, ReadOnly: readOnly, VisibleWhen: visibleWhen);

    private static LayoutSection Top(params LayoutElement[] elements) => new("main", "Main", 4, elements);

    private static LayoutSection Repeating(GroupDefinition group, params LayoutElement[] elements) => new(group.GroupKey, "Entries", 4, elements, null, new LayoutRepeat(group.GroupDefinitionId, 0, 5, true, true, true));

    private static FormLayout Layout(params LayoutSection[] sections) => new(2, "Test", sections);

    private static RuleComparison Eq(FieldDefinition field, string value) => new(RuleOperators.Equal, field.FieldDefinitionId, value, null);

    private sealed record State(List<FieldValueRowBase> Values, List<FormRecordGroupRevision> Occurrences);

    private static CandidateBuilder.ApplyResult Apply(FormLayout layout, IReadOnlyList<FieldDefinition> fields, IReadOnlyList<FieldOption> options, IReadOnlyList<GroupDefinition> groups, State? current, Dictionary<string, string>? values, IReadOnlyList<CandidateBuilder.GroupWrite>? writes = null, bool creating = false) =>
        InProcessCompletion.Completed(CandidateBuilder.ApplyValuesDetailedAsync(VerifiedFixtureRows.AsCommitted(current?.Values ?? []), values ?? [], layout, fields, options, null, Tenant, Record, Now, Actor, options.ToDictionary(o => o.FieldOptionId), Encryption, CancellationToken.None, RecordWriteOrigin.User, creating,
            new CandidateBuilder.GroupInput(groups, current?.Occurrences ?? [], writes)));

    private static State StateOf(CandidateBuilder.ApplyResult result) => new(result.Rows, result.Occurrences);

    private static FieldOptionValue SelectionOf(IEnumerable<FieldValueRowBase> rows, FieldDefinition field) => Assert.IsType<FieldOptionValue>(Assert.Single(rows, r => r.FieldDefinitionId == field.FieldDefinitionId));

    // ---- 4G1-1: the confirmed defect ----------------------------------------------------------------------------------

    [Fact]
    public void AFieldNoLongerPlacedHoldingADeactivatedOptionDoesNotBlockAnUnrelatedSaveOrSubmit()
    {
        var title = Field("case_title", "String");
        var legacy = Field("legacy_status", "Option");
        var options = Opts(legacy, "open", "retired");
        var fields = new[] { title, legacy };
        var created = StateOf(Apply(Layout(Top(Element(title), Element(legacy))), fields, options, [], null, new() { ["case_title"] = "Case 1", ["legacy_status"] = "retired" }, creating: true));
        var storedSelection = SelectionOf(created.Values, legacy);
        options[1].IsActive = false;

        // A later version no longer places the field: the owner changes only the title; the historical value is carried unchanged.
        var edit = Layout(Top(Element(title)));
        var updated = Apply(edit, fields, options, [], created, new() { ["case_title"] = "Case 1 (renamed)" });
        var carried = SelectionOf(updated.Rows, legacy);
        Assert.Equal(storedSelection.FieldValueItemId, carried.FieldValueItemId);
        Assert.Equal(options[1].FieldOptionId, carried.FieldOptionId);

        // Submission validation (no values) and a write that repeats the stored value unchanged are not blocked either.
        Apply(edit, fields, options, [], created, []);
        Apply(edit, fields, options, [], created, new() { ["legacy_status"] = "retired", ["case_title"] = "Case 1 (again)" });
    }

    [Fact]
    public void ARepeatingSectionNoLongerPlacedHoldingADeactivatedOptionDoesNotBlockAnUnrelatedSave()
    {
        var people = Group("people");
        var title = Field("case_title", "String");
        var role = Field("person_role", "Option", people);
        var options = Opts(role, "witness", "informant");
        var fields = new[] { title, role };
        var created = StateOf(Apply(Layout(Top(Element(title)), Repeating(people, Element(role))), fields, options, [people], null, new() { ["case_title"] = "Case 1" },
            [new CandidateBuilder.GroupWrite("people", [new CandidateBuilder.OccurrenceWrite(null, new Dictionary<string, string> { ["person_role"] = "informant" })])], creating: true));
        options[1].IsActive = false;

        var updated = Apply(Layout(Top(Element(title))), fields, options, [people], created, new() { ["case_title"] = "Case 1 (renamed)" });
        Assert.Equal(created.Occurrences.Single().FormRecordGroupId, Assert.Single(updated.Occurrences).FormRecordGroupId);
        Assert.Equal(options[1].FieldOptionId, SelectionOf(updated.Rows, role).FieldOptionId);
    }

    [Fact]
    public void PlacedFieldsTheUserCannotChangeInThisSubmissionDoNotBlockButAFieldMadeVisibleDoes()
    {
        var title = Field("case_title", "String");
        var toggle = Field("show_details", "Option");
        var hidden = Field("hidden_status", "Option");
        var locked = Field("locked_status", "Option");
        var unshown = Field("unshown_status", "Option");
        var options = Opts(toggle, "show", "hide").Concat(Opts(hidden, "open", "retired")).Concat(Opts(locked, "open", "retired")).Concat(Opts(unshown, "open", "retired")).ToList();
        var fields = new[] { title, toggle, hidden, locked, unshown };
        var created = StateOf(Apply(Layout(Top(fields.Select(f => Element(f)).ToArray())), fields, options, [], null,
            new() { ["case_title"] = "Case 1", ["show_details"] = "hide", ["hidden_status"] = "retired", ["locked_status"] = "retired", ["unshown_status"] = "retired" }, creating: true));
        foreach (var option in options.Where(o => o.OptionKey == "retired"))
        {
            option.IsActive = false;
        }

        var edit = Layout(Top(Element(title), Element(toggle), Element(hidden, visibleWhen: Eq(toggle, "show")), Element(locked, readOnly: true), Element(unshown, showInForm: false)));
        var updated = Apply(edit, fields, options, [], created, new() { ["case_title"] = "Case 1 (renamed)" });
        foreach (var field in new[] { hidden, locked, unshown })
        {
            Assert.Equal(SelectionOf(created.Values, field).FieldOptionId, SelectionOf(updated.Rows, field).FieldOptionId);
        }

        // Showing the hidden field brings its historical value into the editable scope: the save is refused until it is replaced.
        var refusal = Assert.Throws<OptionUnavailableException>(() => Apply(edit, fields, options, [], created, new() { ["show_details"] = "show" }));
        Assert.Equal(["hidden_status"], refusal.FieldKeys);
        Assert.Equal(SelectionOf(created.Values, hidden).FieldOptionId, Assert.Single(refusal.UnavailableOptions).FieldOptionId);
        Apply(edit, fields, options, [], created, new() { ["show_details"] = "show", ["hidden_status"] = "open" });
    }

    [Fact]
    public void AnEditableFieldStillHoldingADeactivatedOptionBlocksTheSaveWithItsPathAndHistoricalOptionId()
    {
        var people = Group("people");
        var title = Field("case_title", "String");
        var status = Field("case_status", "Option");
        var role = Field("person_role", "Option", people);
        var options = Opts(status, "open", "retired").Concat(Opts(role, "witness", "informant")).ToList();
        var fields = new[] { title, status, role };
        var layout = Layout(Top(Element(title), Element(status)), Repeating(people, Element(role)));
        var created = StateOf(Apply(layout, fields, options, [people], null, new() { ["case_title"] = "Case 1", ["case_status"] = "retired" },
            [new CandidateBuilder.GroupWrite("people", [new CandidateBuilder.OccurrenceWrite(null, new Dictionary<string, string> { ["person_role"] = "witness" }), new CandidateBuilder.OccurrenceWrite(null, new Dictionary<string, string> { ["person_role"] = "informant" })])], creating: true));
        var retired = options.Single(o => o.OptionKey == "retired");
        var informant = options.Single(o => o.OptionKey == "informant");
        retired.IsActive = false;
        informant.IsActive = false;

        // Only the title changed: both historical selections in the editable scope are named (top level, and entry 2 by its path).
        var refusal = Assert.Throws<OptionUnavailableException>(() => Apply(layout, fields, options, [people], created, new() { ["case_title"] = "Case 1 (renamed)" }));
        Assert.Equal(OptionUnavailableException.Code, refusal.ErrorCode);
        Assert.Equal(422, refusal.HttpStatusCode);
        Assert.Equal(["case_status", "people[2].person_role"], refusal.FieldKeys.Order(StringComparer.Ordinal));
        Assert.Contains(refusal.UnavailableOptions, o => o.FieldPath == "case_status" && o.FieldOptionId == retired.FieldOptionId);
        Assert.Contains(refusal.UnavailableOptions, o => o.FieldPath == "people[2].person_role" && o.FieldOptionId == informant.FieldOptionId);

        // Submission validation is blocked the same way; replacing both values succeeds.
        Assert.Throws<OptionUnavailableException>(() => Apply(layout, fields, options, [people], created, []));
        var occurrences = created.Occurrences.OrderBy(o => o.GroupSortOrder).ToList();
        Apply(layout, fields, options, [people], created, new() { ["case_status"] = "open" },
            [new CandidateBuilder.GroupWrite("people", [new CandidateBuilder.OccurrenceWrite(occurrences[0].FormRecordGroupId, new Dictionary<string, string>()), new CandidateBuilder.OccurrenceWrite(occurrences[1].FormRecordGroupId, new Dictionary<string, string> { ["person_role"] = "witness" })])]);
    }

    [Fact]
    public void ChangingAHeldValueOrSelectingADeactivatedOptionIsStillRefusedOutsideTheLayoutToo()
    {
        var title = Field("case_title", "String");
        var legacy = Field("legacy_status", "Option");
        var tags = Field("legacy_tags", "Option", mode: "Multiple");
        var options = Opts(legacy, "open", "retired", "withdrawn").Concat(Opts(tags, "red", "green", "retired")).ToList();
        var fields = new[] { title, legacy, tags };
        var created = StateOf(Apply(Layout(Top(fields.Select(f => Element(f)).ToArray())), fields, options, [], null, new() { ["case_title"] = "Case 1", ["legacy_status"] = "open", ["legacy_tags"] = "red,retired" }, creating: true));
        foreach (var option in options.Where(o => o.OptionKey is "retired" or "withdrawn"))
        {
            option.IsActive = false;
        }

        var edit = Layout(Top(Element(title)));
        // A new selection of a deactivated option is refused even for a field that is no longer placed (no option id disclosed for a request value).
        var selection = Assert.Throws<BusinessException>(() => Apply(edit, fields, options, [], created, new() { ["legacy_status"] = "withdrawn" }));
        Assert.Equal(OptionUnavailableException.Code, selection.ErrorCode);
        Assert.IsNotType<OptionUnavailableException>(selection);
        // Changing a multi-select that keeps its historical option is a change: refused, naming the kept option.
        var kept = Assert.Throws<OptionUnavailableException>(() => Apply(edit, fields, options, [], created, new() { ["legacy_tags"] = "retired" }));
        Assert.Equal(options.Single(o => o.FieldDefinitionId == tags.FieldDefinitionId && o.OptionKey == "retired").FieldOptionId, Assert.Single(kept.UnavailableOptions).FieldOptionId);
        // Replacing the historical value with an available option is an ordinary change.
        Apply(edit, fields, options, [], created, new() { ["legacy_tags"] = "green" });
    }

    [Fact]
    public void ChangingAReadOnlyOrRuleHiddenSelectionIsRefusedForThatReasonBeforeOptionAvailability()
    {
        var toggle = Field("show_details", "Option");
        var locked = Field("locked_tags", "Option", mode: "Multiple");
        var hidden = Field("hidden_tags", "Option", mode: "Multiple");
        var options = Opts(toggle, "show", "hide").Concat(Opts(locked, "red", "retired")).Concat(Opts(hidden, "red", "retired")).ToList();
        var fields = new[] { toggle, locked, hidden };
        var created = StateOf(Apply(Layout(Top(fields.Select(f => Element(f)).ToArray())), fields, options, [], null, new() { ["show_details"] = "hide", ["locked_tags"] = "red,retired", ["hidden_tags"] = "red,retired" }, creating: true));
        foreach (var option in options.Where(o => o.OptionKey == "retired"))
        {
            option.IsActive = false;
        }

        var edit = Layout(Top(Element(toggle), Element(locked, readOnly: true), Element(hidden, visibleWhen: Eq(toggle, "show"))));
        // Each change keeps the deactivated key; the field's own refusal comes first (as for any change of such a field).
        var readOnly = Assert.Throws<BusinessException>(() => Apply(edit, fields, options, [], created, new() { ["locked_tags"] = "retired" }));
        Assert.Equal(("FIELD_READ_ONLY", 403), (readOnly.ErrorCode, readOnly.HttpStatusCode));
        var hiddenByRule = Assert.Throws<BusinessException>(() => Apply(edit, fields, options, [], created, new() { ["hidden_tags"] = "retired" }));
        Assert.Equal(("FIELD_HIDDEN_BY_RULE", 422), (hiddenByRule.ErrorCode, hiddenByRule.HttpStatusCode));
        // Unchanged, both are outside the editable scope and do not block.
        Apply(edit, fields, options, [], created, []);
    }

    [Fact]
    public void AStoredRowMayHoldADeactivatedOptionButNeverAnUnknownOne()
    {
        var status = Field("case_status", "Option");
        var options = Opts(status, "open", "retired");
        options[1].IsActive = false;
        var stored = Assert.IsType<FieldOptionValue>(FieldValueCodec.CreateStoredRow(status, null, options, "retired", Tenant, Record, Guid.CreateVersion7(), Now, Actor));
        Assert.Equal(options[1].FieldOptionId, stored.FieldOptionId);
        Assert.Equal("VALIDATION_FAILED", Assert.Throws<BusinessException>(() => FieldValueCodec.CreateStoredRow(status, null, options, "forged", Tenant, Record, Guid.CreateVersion7(), Now, Actor)).ErrorCode);
        Assert.Equal(OptionUnavailableException.Code, Assert.Throws<BusinessException>(() => FieldValueCodec.CreateRow(status, null, options, "retired", Tenant, Record, Guid.CreateVersion7(), Now, Actor)).ErrorCode);
    }

    // ---- 4G1-3: Problem Details ---------------------------------------------------------------------------------------

    [Fact]
    public async Task TheRefusalCarriesFieldPathHistoricalOptionIdAndReasonAsAnAdditiveExtension()
    {
        var optionId = Guid.CreateVersion7();
        var (status, problem) = await ProblemOf(new OptionUnavailableException([new UnavailableOptionReference("people[2].person_role", optionId, "informant")]));
        Assert.Equal(422, status);
        Assert.Equal(OptionUnavailableException.Code, problem.GetProperty("title").GetString());
        Assert.Equal(["people[2].person_role"], problem.GetProperty("field_keys").EnumerateArray().Select(e => e.GetString()));
        var entry = Assert.Single(problem.GetProperty("unavailable_options").EnumerateArray().ToList());
        Assert.Equal("people[2].person_role", entry.GetProperty("field_key").GetString());
        Assert.Equal(optionId.ToString("D"), entry.GetProperty("field_option_id").GetString());
        Assert.Equal(OptionUnavailableException.Code, entry.GetProperty("reason").GetString());

        // A refusal of a requested (new) selection keeps its existing shape: no option id is added.
        var (_, plain) = await ProblemOf(new BusinessException(OptionUnavailableException.Code, 422, "option 'x' of field 'y' is no longer available") { FieldKeys = ["y"] });
        Assert.False(plain.TryGetProperty("unavailable_options", out _));
    }

    private static async Task<(int Status, JsonElement Problem)> ProblemOf(Exception exception)
    {
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().BuildServiceProvider() };
        http.Response.Body = new MemoryStream();
        Assert.True(await new BusinessProblemHandler().TryHandleAsync(http, exception, Ct));
        http.Response.Body.Position = 0;
        using var document = await JsonDocument.ParseAsync(http.Response.Body, cancellationToken: Ct);
        return (http.Response.StatusCode, document.RootElement.Clone());
    }

    // ---- 4G1-4: protection migration and reconciliation ---------------------------------------------------------------

    /// <summary>
    /// The decrypt-direction migration re-encodes each encrypted value as its typed row. Before the correction, a value holding a
    /// deactivated option threw ORGANIZATION_OPTION_DISABLED outside the per-record outcome handling: the migration was parked
    /// as Blocked/UNEXPECTED_WORKER_FAILURE, the item was never recorded (no attempt counted) and every retry repeated it — a stall.
    /// </summary>
    [Fact]
    public async Task TheDecryptMigrationCarriesADeactivatedOptionInsteadOfStalling()
    {
        var world = MigrationWorld.Create();
        var service = new FieldProtectionMigrationService(world.Store, world.Authority, new RecordCandidateStager(world.Store, world.Authority, TimeProvider.System, NoWriteFaults.Instance), Encryption, TimeProvider.System);

        Assert.True(await service.ProcessOnceAsync("worker-a", Ct));

        // The candidate reached the Authority with the stored option unchanged (same item, same historical option id, plaintext row).
        var prepared = Assert.Single(world.Prepared);
        var item = Assert.Single(prepared.CandidateItems, i => i.ItemId == world.Value.FieldValueItemId);
        Assert.Equal(ManifestItemKind.FieldSelection, item.ItemKind);
        Assert.Equal(world.Retired.FieldOptionId, RowCanonicalDecoder.Decode(Convert.FromBase64String(item.CanonicalBytesBase64)).Column("field_option_id")!.AsUuid());
        // The record's outcome was recorded (the Authority's test refusal counts as one attempt); the migration did not stall.
        Assert.Equal(1, world.Item.AttemptCount);
        Assert.NotEqual("UNEXPECTED_WORKER_FAILURE", world.Migration.LastErrorCode);
        Assert.Equal(FieldProtectionMigrationStates.Running, world.Migration.MigrationState);
    }

    /// <summary>A plaintext the field cannot hold (an option key the field does not have) fails that record's self-check; it never escapes as a worker failure.</summary>
    [Fact]
    public async Task ADecryptedValueTheFieldCannotHoldFailsOnlyThatRecordAndNeverStallsTheMigration()
    {
        var world = MigrationWorld.Create(unknownStoredOption: true);
        var service = new FieldProtectionMigrationService(world.Store, world.Authority, new RecordCandidateStager(world.Store, world.Authority, TimeProvider.System, NoWriteFaults.Instance), Encryption, TimeProvider.System);

        Assert.True(await service.ProcessOnceAsync("worker-a", Ct));

        Assert.Empty(world.Prepared); // nothing reached the Authority
        Assert.Equal(1, world.Item.AttemptCount);
        Assert.Equal("DEPROTECT_SELF_CHECK_FAILED", world.Item.LastErrorCode);
        Assert.Equal(FieldProtectionMigrationItemStates.Pending, world.Item.ItemState); // bounded attempts, then Failed
        Assert.NotEqual("UNEXPECTED_WORKER_FAILURE", world.Migration.LastErrorCode);
        Assert.Equal(FieldProtectionMigrationStates.Running, world.Migration.MigrationState);
    }

    [Fact]
    public async Task TheReconciliationTypeCheckAcceptsADeactivatedOptionButNotAForeignValue()
    {
        var status = Field("case_status", "Option", protection: "ApplicationEncrypted");
        var options = Opts(status, "open", "retired");
        var optionsById = options.ToDictionary(o => o.FieldOptionId);
        var sealedRetired = await SealAsync(status, options, "retired");
        options[1].IsActive = false;

        Assert.Equal((true, true), await FieldProtectionReconciliationService.DecryptsToTheFieldTypeAsync(Encryption, sealedRetired, status, options, optionsById, Ct));
        // An option the field does not have is still a logical-type mismatch.
        var other = Field("other_status", "Option", protection: "ApplicationEncrypted");
        var otherOptions = Opts(other, "elsewhere");
        var sealedForeign = await SealAsync(status, otherOptions.Select(o => new FieldOption { FieldOptionId = o.FieldOptionId, FieldDefinitionId = status.FieldDefinitionId, OptionKey = o.OptionKey, OptionDisplayText = o.OptionDisplayText, IsActive = true }).ToList(), "elsewhere");
        Assert.Equal((false, true), await FieldProtectionReconciliationService.DecryptsToTheFieldTypeAsync(Encryption, sealedForeign, status, options, optionsById, Ct));
    }

    private static async Task<FieldEncryptedValue> SealAsync(FieldDefinition field, List<FieldOption> options, string key)
    {
        var typed = FieldValueCodec.CreateRow(field, null, options, key, Tenant, Record, Guid.CreateVersion7(), Now, Actor);
        var sealedRow = Assert.IsType<FieldEncryptedValue>(await FieldValueCodec.ProtectAsync(typed, field, options.ToDictionary(o => o.FieldOptionId), Encryption, Ct));
        return Stored(sealedRow);
    }

    /// <summary>What the store returns for a sealed row: a new instance with the same bytes (not this process's own seal).</summary>
    private static FieldEncryptedValue Stored(FieldEncryptedValue e) => new()
    {
        FieldEncryptedValueId = Guid.CreateVersion7(), TenantId = e.TenantId, FormRecordId = e.FormRecordId, FieldDefinitionId = e.FieldDefinitionId, FieldValueItemId = e.FieldValueItemId,
        EncryptedValueBytes = e.EncryptedValueBytes.ToArray(), EncryptionNonceBytes = e.EncryptionNonceBytes.ToArray(), EncryptionAuthTagBytes = e.EncryptionAuthTagBytes.ToArray(), WrappedDataKeyBytes = e.WrappedDataKeyBytes.ToArray(),
        EncryptionAlgorithmName = e.EncryptionAlgorithmName, EncryptionKeyReference = e.EncryptionKeyReference, EncryptionEnvelopeVersion = e.EncryptionEnvelopeVersion, EncryptedLogicalType = e.EncryptedLogicalType,
        CreatedOn = e.CreatedOn, CreatedByUserId = e.CreatedByUserId, RowSignatureSchemaVersion = 1, RowSignatureKeyVersion = 1, RowSignature = new byte[32],
    };

    /// <summary>One decrypt-direction migration with one record whose released field holds a deactivated option (stubbed store and Authority).</summary>
    private sealed class MigrationWorld
    {
        public required IBusinessStore Store { get; init; }
        public required IAuthorizationAuthorityClient Authority { get; init; }
        public required FieldProtectionMigration Migration { get; init; }
        public required FieldProtectionMigrationItem Item { get; init; }
        public required FieldEncryptedValue Value { get; init; }
        public required FieldOption Retired { get; init; }
        public List<PrepareContentChangeRequest> Prepared { get; } = [];

        public static MigrationWorld Create(bool unknownStoredOption = false)
        {
            var status = Field("case_status", "Option", protection: "ApplicationEncrypted");
            var options = Opts(status, "open", "retired");
            var value = InProcessCompletion.Completed(SealAsync(status, options, "retired"));
            options[1].IsActive = false;
            var retired = options[1];
            if (unknownStoredOption)
            {
                options.RemoveAt(1); // the stored plaintext names an option the field does not have
            }

            status.FieldProtectionMode = "Standard"; // released (Amendment A1): the migration rewrites the ciphertext as typed plaintext

            var committedOperation = Guid.CreateVersion7();
            value.ContentChangeOperationId = committedOperation;
            value.ContentRevision = 1;
            value.RowRevision = 1;
            var header = new FormRecordRevision
            {
                FormRecordRevisionId = Guid.CreateVersion7(), TenantId = Tenant, FormRecordId = Record, FormDefinitionId = FormId, CreatedFormVersionId = Guid.CreateVersion7(), CreatedByUserId = Actor, RecordStatus = "Draft",
                ContentChangeOperationId = committedOperation, ContentRevision = 1, RowRevision = 1, RowSignatureKeyVersion = 1, RowSignature = new byte[32],
            };
            header.RowSignatureSchemaVersion = Application.Features.FormRecords.Integrity.BusinessSignedSchemas.CurrentSchemaVersion(header);
            var migration = new FieldProtectionMigration
            {
                FieldProtectionMigrationId = Guid.CreateVersion7(), TenantId = Tenant, FormDefinitionId = FormId, FieldDefinitionId = status.FieldDefinitionId, AuthorityCommandId = Guid.CreateVersion7(),
                MigrationState = FieldProtectionMigrationStates.Queued, MigrationDirection = FieldProtectionMigrationDirections.Decrypt, TotalRecordCount = 1, NextAttemptOn = Now,
            };
            var item = new FieldProtectionMigrationItem { FieldProtectionMigrationItemId = Guid.CreateVersion7(), FieldProtectionMigrationId = migration.FieldProtectionMigrationId, TenantId = Tenant, FormRecordId = Record };
            var head = new AcceptedContentRevision(Record, 1, committedOperation, Convert.ToBase64String(new byte[32]), 5, 1, 1, "Anchored", Guid.CreateVersion7());

            MigrationWorld? world = null;
            var scope = Stubs.Create<IBusinessScope>((method, args) => method.Name switch
            {
                nameof(IBusinessScope.LeaseNextProtectionMigrationAsync) => Task.FromResult<FieldProtectionMigration?>(migration),
                nameof(IBusinessScope.FindFieldDefinitionAsync) => Task.FromResult<FieldDefinition?>(status),
                nameof(IBusinessScope.GetFieldOptionsAsync) => Task.FromResult(options),
                nameof(IBusinessScope.GetPendingProtectionMigrationItemsAsync) => Task.FromResult(item.ItemState == FieldProtectionMigrationItemStates.Pending ? new List<FieldProtectionMigrationItem> { item } : []),
                nameof(IBusinessScope.FindStagedHeaderAsync) => Task.FromResult<FormRecordRevision?>((Guid)args[1]! == committedOperation ? header : null),
                nameof(IBusinessScope.GetStagedRowsAsync) => Task.FromResult((Guid)args[1]! == committedOperation ? new List<ISignedContentRow> { value } : []),
                nameof(IBusinessScope.FindProtectionMigrationAsync) => Task.FromResult<FieldProtectionMigration?>(migration),
                nameof(IBusinessScope.FindProtectionMigrationItemAsync) => Task.FromResult<FieldProtectionMigrationItem?>(item),
                nameof(IBusinessScope.AddAuditEvent) => null,
                nameof(IBusinessScope.CommitAsync) => Task.CompletedTask,
                nameof(IAsyncDisposable.DisposeAsync) => default(ValueTask),
                _ => throw new NotSupportedException(method.Name),
            });
            var store = Stubs.Create<IBusinessStore>((method, _) => method.Name == nameof(IBusinessStore.BeginScopeAsync) ? Task.FromResult(scope) : throw new NotSupportedException(method.Name));
            var authority = Stubs.Create<IAuthorizationAuthorityClient>((method, args) =>
            {
                switch (method.Name)
                {
                    case nameof(IAuthorizationAuthorityClient.GetCommittedContentRevisionForReprotectionAsync):
                        return Task.FromResult(head);
                    case nameof(IAuthorizationAuthorityClient.PrepareReprotectionAsync):
                        world!.Prepared.Add((PrepareContentChangeRequest)args[0]!);
                        throw new AuthorityClientException("TEST_STOP_AFTER_PREPARE", 422, false);
                    default:
                        throw new NotSupportedException(method.Name);
                }
            });
            world = new MigrationWorld { Store = store, Authority = authority, Migration = migration, Item = item, Value = value, Retired = retired };
            return world;
        }
    }

    public class Stub<T> : DispatchProxy
        where T : class
    {
        public Func<MethodInfo, object?[], object?> Handler { get; set; } = (method, _) => throw new NotSupportedException(method.Name);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args ?? []);
    }

    private static class Stubs
    {
        public static T Create<T>(Func<MethodInfo, object?[], object?> handler)
            where T : class
        {
            var proxy = DispatchProxy.Create<T, Stub<T>>();
            ((Stub<T>)(object)proxy).Handler = handler;
            return proxy;
        }
    }
}
