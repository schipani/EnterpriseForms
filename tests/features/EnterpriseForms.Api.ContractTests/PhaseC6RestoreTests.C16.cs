using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.History;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.FormRecords;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C16 FR-C6-02 (partial restore with exclusions) and FR-C6-05 (documents in a restore): only the selection is written, excluded
/// and unselected items stay exactly as they are, entry selection never removes a current entry, unknown selections are refused,
/// validation covers the selection; a document version is restored as the next version of the same document or as a new document when
/// it was removed since, only when it scanned clean and the field's current upload policy accepts it.
/// </summary>
public sealed partial class PhaseC6RestoreTests
{
    private static RestorePlanner.RestorePlan Plan(RestorePlanner.Snapshot current, RestorePlanner.Snapshot source, RestoreSelectionRequest selection, FormLayout? layout = null) =>
        InProcessCompletion.Completed(RestorePlanner.BuildAsync(current, source, layout ?? Layout(), Fields, Groups, new Dictionary<Guid, FieldOption>(), Crypto, CancellationToken.None, RestorePlanner.Selection.From(selection)));

    [Fact]
    public void OnlySelectedFieldsAreRestoredAndExcludedOrUnselectedFieldsStayExactlyAsTheyAre()
    {
        var current = new RestorePlanner.Snapshot([Text(Title, "Current title"), Text(Notes, "notes now"), Text(Extra, "only now")], []);
        var source = new RestorePlanner.Snapshot([Text(Title, "Original title"), Text(Notes, "notes then")], []);

        var selected = Plan(current, source, new RestoreSelectionRequest(FieldKeys: ["case_title"]));
        Assert.Equal(new Dictionary<string, string> { ["case_title"] = "Original title" }, selected.Values);
        Assert.Equal(["case_title"], selected.Fields.Select(f => f.FieldKey));
        var applied = Apply(current, selected);
        Assert.Equal(("Original title", "notes now", "only now"), (Value(applied.Rows, Title), Value(applied.Rows, Notes), Value(applied.Rows, Extra)));

        var excluded = Plan(current, source, new RestoreSelectionRequest(ExcludedFieldKeys: ["case_notes", "legacy_code"]));
        Assert.Equal(["case_title"], excluded.Values.Keys);
        Assert.Equal(("Original title", "notes now", "only now"), (Value(Apply(current, excluded).Rows, Title), Value(Apply(current, excluded).Rows, Notes), Value(Apply(current, excluded).Rows, Extra)));
    }

    [Fact]
    public void SelectedEntriesAreRestoredOtherCurrentEntriesAreKeptAndNoneIsRemoved()
    {
        Guid kept = Guid.CreateVersion7(), onlyNow = Guid.CreateVersion7(), sourceOnly = Guid.CreateVersion7();
        var current = new RestorePlanner.Snapshot([Text(Witness, "Kept (edited)", entry: kept), Text(Witness, "Added later", entry: onlyNow)], [Entry(kept, 0), Entry(onlyNow, 1)]);
        var source = new RestorePlanner.Snapshot([Text(Witness, "Original witness", entry: sourceOnly), Text(Witness, "Kept", entry: kept)], [Entry(sourceOnly, 0), Entry(kept, 1)]);

        var plan = Plan(current, source, new RestoreSelectionRequest(GroupEntryIds: [sourceOnly]));
        var write = Assert.Single(plan.GroupWrites);
        Assert.Equal([kept, onlyNow, null], write.Occurrences.Select(o => o.FormRecordGroupId)); // current order, the selected source-only entry appended as new
        var section = Assert.Single(plan.Sections);
        Assert.Equal((2, 3, 1, 0), (section.CurrentEntryCount, section.RestoredEntryCount, section.NewEntryCount, section.RemovedEntryCount));
        Assert.Equal([(sourceOnly, "Added"), (kept, "Changed")], section.Entries!.Select(e => (e.FormRecordGroupId, e.Change)));

        var applied = Apply(current, plan);
        Assert.Equal(3, applied.Occurrences.Count);
        Assert.Equal(("Kept (edited)", "Added later"), (Value(applied.Rows, Witness, kept), Value(applied.Rows, Witness, onlyNow)));
        var added = applied.Occurrences.Single(o => o.FormRecordGroupId != kept && o.FormRecordGroupId != onlyNow);
        Assert.NotEqual(sourceOnly, added.FormRecordGroupId); // identity rule I-R
        Assert.Equal("Original witness", Value(applied.Rows, Witness, added.FormRecordGroupId));
    }

    [Fact]
    public void AnUnselectedSectionIsNotWrittenSoASectionThatCannotBeRestoredCanBeLeftOut()
    {
        var orphan = Guid.CreateVersion7();
        var current = new RestorePlanner.Snapshot([Text(Title, "now"), Text(OrphanField, "entry now", entry: orphan)], [Entry(orphan, 0, OrphanGroup)]);
        var source = new RestorePlanner.Snapshot([Text(Title, "then"), Text(OrphanField, "entry then", entry: orphan)], [Entry(orphan, 0, OrphanGroup)]);

        Assert.NotNull(Plan(current, source).Unsupported);
        var partial = Plan(current, source, new RestoreSelectionRequest(GroupKeys: ["witnesses"]));
        Assert.Null(partial.Unsupported);
        Assert.Empty(partial.GroupWrites);
        Assert.Equal(new Dictionary<string, string> { ["case_title"] = "then" }, partial.Values);
    }

    [Fact]
    public void ValidationCoversTheSelectionSoAFieldThatFailsTheCurrentFormCanBeLeftOut()
    {
        var current = new RestorePlanner.Snapshot([Text(Title, "now")], []);
        var source = new RestorePlanner.Snapshot([Text(Notes, "title was empty then")], []);
        var layout = Layout(titleRequired: true);

        Assert.Throws<BusinessException>(() => Apply(current, Plan(current, source, layout), layout));
        var applied = Apply(current, Plan(current, source, new RestoreSelectionRequest(ExcludedFieldKeys: ["case_title"]), layout), layout);
        Assert.Equal(("now", "title was empty then"), (Value(applied.Rows, Title), Value(applied.Rows, Notes)));
    }

    public static TheoryData<string, RestoreSelectionRequest> UnknownSelections => new()
    {
        { "unknown field", new RestoreSelectionRequest(FieldKeys: ["no_such_field"]) },
        { "section field named as a top-level field", new RestoreSelectionRequest(FieldKeys: ["witness_name"]) },
        { "unknown section", new RestoreSelectionRequest(GroupKeys: ["no_such_section"]) },
        { "entry not in the version", new RestoreSelectionRequest(GroupEntryIds: [Guid.CreateVersion7()]) },
        { "unknown exclusion", new RestoreSelectionRequest(ExcludedFieldKeys: ["no_such_field"]) },
    };

    [Theory]
    [MemberData(nameof(UnknownSelections))]
    public void ASelectionNamingAnythingOutsideTheFormAndVersionIsRefused(string because, RestoreSelectionRequest selection)
    {
        _ = because;
        var current = new RestorePlanner.Snapshot([Text(Title, "now")], []);
        var source = new RestorePlanner.Snapshot([Text(Title, "then")], []);

        var refused = Assert.Throws<BusinessException>(() => Plan(current, source, selection));
        Assert.Equal(("RESTORE_SELECTION_INVALID", 422), (refused.ErrorCode, refused.HttpStatusCode));
    }

    // ---- FR-C6-05 documents ----

    private static FormLayout DocumentLayout(int maxFiles = 3, string allowed = "application/pdf") => FormLayoutCodec.Parse($$$"""
        {"layoutSchemaVersion":2,"title":"Case","sections":[{"sectionKey":"main","title":"Case","gridColumns":4,"elements":[
          {"kind":"documentCollection","fieldDefinitionId":"{{{Documents.FieldDefinitionId}}}","control":"fileUpload","label":"Files","layout":{"columnSpan":4,"startOnNewRow":false},"required":false,"validation":{},
           "upload":{"allowMultiple":true,"maxFiles":{{{maxFiles}}},"maxFileSizeBytes":1048576,"allowedContentTypes":["{{{allowed}}}"]}}]}]}
        """);

    private static FileAttachmentVersion Document(Guid attachment, int version, string verdict = ScanVerdicts.Clean, long size = 1000, FieldDefinition? field = null) => new()
    {
        FileAttachmentVersionId = Guid.CreateVersion7(), TenantId = Tenant, FormRecordId = Record, FileAttachmentId = attachment, FieldDefinitionId = (field ?? Documents).FieldDefinitionId,
        VersionNumber = version, OriginalFileName = "file.pdf", DetectedContentType = "application/pdf", PlaintextSizeBytes = size, ScanVerdict = verdict, UploadedOn = DateTimeOffset.UtcNow,
    };

    [Fact]
    public void AReplacedDocumentBecomesTheNextVersionARemovedOneANewDocumentAndNothingElseIsTouched()
    {
        Guid replaced = Guid.CreateVersion7(), removed = Guid.CreateVersion7(), same = Guid.CreateVersion7(), onlyNow = Guid.CreateVersion7(), readded = Guid.CreateVersion7();
        var current = new[] { Document(replaced, 3), Document(same, 1), Document(onlyNow, 1) };
        var source = new[] { Document(replaced, 1), Document(removed, 2), Document(same, 1) };

        var none = RestoreDocumentPlanner.Plan(current, source, DocumentLayout(), Fields, null);
        Assert.Empty(none.Restores); // no selection: documents stay (C6 behaviour)
        Assert.Equal(
            [(replaced, RestoreDocumentPlanner.Changes.Replaced, (int?)3, 1, true), (removed, RestoreDocumentPlanner.Changes.Readded, null, 2, true), (same, RestoreDocumentPlanner.Changes.Unchanged, 1, 1, false)],
            none.Documents.OrderBy(d => d.FileAttachmentId == replaced ? 0 : d.FileAttachmentId == removed ? 1 : 2).Select(d => (d.FileAttachmentId, d.Change, d.CurrentVersionNumber, d.RestoredVersionNumber, d.Restorable)));

        var plan = RestoreDocumentPlanner.Plan(current, source, DocumentLayout(maxFiles: 5), Fields, [replaced, removed, same], () => readded);
        plan.RequireRestorable();
        Assert.Equal([(replaced, 4, false), (readded, 1, true)], plan.Restores.OrderBy(r => r.Readded).Select(r => (r.TargetFileAttachmentId, r.TargetVersionNumber, r.Readded)));
        Assert.DoesNotContain(plan.Restores, r => r.TargetFileAttachmentId == removed); // a removed identity never returns (I-R)
        Assert.DoesNotContain(plan.Restores, r => r.Source.FileAttachmentId == same || r.Source.FileAttachmentId == onlyNow);
    }

    [Fact]
    public void ADocumentIsRestorableOnlyWhenItScannedCleanAndTheFieldsCurrentUploadPolicyAcceptsIt()
    {
        Guid infected = Guid.CreateVersion7(), large = Guid.CreateVersion7(), removed = Guid.CreateVersion7(), elsewhere = Guid.CreateVersion7();
        var current = new[] { Document(infected, 2), Document(large, 2), Document(Guid.CreateVersion7(), 1) };
        var source = new[] { Document(infected, 1, ScanVerdicts.Infected), Document(large, 1, size: 2_000_000), Document(removed, 1), Document(elsewhere, 1, field: Title) };

        var plan = RestoreDocumentPlanner.Plan(current, source, DocumentLayout(maxFiles: 3), Fields, [infected, large, removed, elsewhere]);
        Assert.Equal(
            new Dictionary<Guid, string?>
            {
                [infected] = RestoreDocumentPlanner.BlockedCodes.NotScannedClean,
                [large] = RestoreDocumentPlanner.BlockedCodes.FileTooLarge,
                [removed] = RestoreDocumentPlanner.BlockedCodes.FileCountExceeded,
                [elsewhere] = RestoreDocumentPlanner.BlockedCodes.FieldNotInForm,
            },
            plan.Documents.ToDictionary(d => d.FileAttachmentId, d => d.BlockedCode));
        Assert.Empty(plan.Restores);
        var refused = Assert.Throws<BusinessException>(plan.RequireRestorable);
        Assert.Equal(("RESTORE_DOCUMENT_NOT_RESTORABLE", 422), (refused.ErrorCode, refused.HttpStatusCode));
        Assert.Equal(4, refused.FieldKeys!.Count);

        var typeRefused = RestoreDocumentPlanner.Plan([], [Document(removed, 1)], DocumentLayout(allowed: "image/png"), Fields, [removed]);
        Assert.Equal(RestoreDocumentPlanner.BlockedCodes.ContentTypeNotAllowed, Assert.Single(typeRefused.BlockedSelections).BlockedCode);
    }

    [Fact]
    public void ADocumentSelectionNamingADocumentOutsideTheVersionIsRefused()
    {
        var refused = Assert.Throws<BusinessException>(() => RestoreDocumentPlanner.Plan([], [Document(Guid.CreateVersion7(), 1)], DocumentLayout(), Fields, [Guid.CreateVersion7()]));
        Assert.Equal(("RESTORE_SELECTION_INVALID", 422), (refused.ErrorCode, refused.HttpStatusCode));
    }

    [Fact]
    public void AFieldWhoseVersionValueWasDisposedByRetentionIsNeverClearedByARestore()
    {
        // C16-AIR-04: the Authority lists the field's disposed history; its absence in the version is not "no value".
        var current = new RestorePlanner.Snapshot([Text(Title, "Current title"), Text(Notes, "notes now")], []);
        var source = new RestorePlanner.Snapshot([Text(Title, "Original title")], []); // the Notes rows of this version were disposed

        var plan = InProcessCompletion.Completed(RestorePlanner.BuildAsync(current, source, Layout(), Fields, Groups, new Dictionary<Guid, FieldOption>(), Crypto, CancellationToken.None,
            RestorePlanner.Selection.All, new HashSet<Guid> { Notes.FieldDefinitionId }));

        Assert.Equal(new Dictionary<string, string> { ["case_title"] = "Original title" }, plan.Values); // Notes is not written
        Assert.Empty(plan.ClearedFieldKeys);
        Assert.Equal(["case_notes"], plan.RetentionDisposedFieldKeys);
        var notes = plan.Fields.Single(f => f.FieldKey == "case_notes");
        Assert.Equal((RestorePlanner.Changes.DisposedByRetention, "notes now", "notes now"), (notes.Change, notes.CurrentValue, notes.RestoredValue));
        Assert.Equal("notes now", Value(Apply(current, plan).Rows, Notes));

        // Without the Authority's list the same version would clear Notes (the defect this guards against).
        var unaware = Plan(current, source, new RestoreSelectionRequest());
        Assert.Contains("case_notes", unaware.ClearedFieldKeys);
    }

    [Fact]
    public void ADocumentVersionDisposedByRetentionIsShownAsDisposedAndNotRestorable()
    {
        // C16-AIR-14: the Authority-recorded disposal blocks the version in the preview (not an integrity failure at restore time).
        Guid replaced = Guid.CreateVersion7();
        var plan = RestoreDocumentPlanner.Plan([Document(replaced, 2)], [Document(replaced, 1)], DocumentLayout(maxFiles: 5), Fields, [replaced],
            retentionDisposedVersions: new HashSet<(Guid, int)> { (replaced, 1) });
        Assert.Equal(RestoreDocumentPlanner.BlockedCodes.DisposedByRetention, Assert.Single(plan.BlockedSelections).BlockedCode);
        Assert.Empty(plan.Restores);
    }
}
