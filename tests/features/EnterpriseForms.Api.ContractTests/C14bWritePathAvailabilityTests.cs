using System.Security.Cryptography;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Integrity;
using EnterpriseForms.Application.Features.FormRecords.Projection;
using EnterpriseForms.Application.Features.FormRecords.SharedEdits;
using EnterpriseForms.Application.Features.FormRecords.Staging;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.FormRecords;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Infrastructure.Features.Documents;
using EnterpriseForms.Infrastructure.Features.FormRecords;
using Microsoft.Extensions.Options;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C14b (WP-0 §3.2, §3.4, §3.6, §3.7.3; AC-C14b-05/06/08/11/13/18/19): organization option availability on the record write paths,
/// through the one OPT-4G1 validator — new selections, held values in and out of the effective editable scope (§4G scenarios 4 and 5),
/// repeating entries, relational dependent selections, the share editor's closure, verification and pending heads, the commit fence and
/// the projection statuses. Stored values are never rewritten (AC-19).
/// </summary>
public sealed class C14bWritePathAvailabilityTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Record = Guid.CreateVersion7();
    private static readonly Guid Actor = Guid.CreateVersion7();
    private static readonly Guid FormId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static readonly AesGcmFieldEncryptionService Encryption = new(new LocalDevelopmentKeyProvider(Options.Create(new EncryptionOptions { KeyProvider = "LocalDevelopment", LocalDevelopmentKekBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) })));

    private static FieldDefinition Field(string key, string type, GroupDefinition? group = null, Guid? listId = null) => new()
    {
        FieldDefinitionId = Guid.CreateVersion7(), FormDefinitionId = FormId, FieldKey = key, FieldDisplayName = key, FieldDataType = type, FieldClassification = "Internal", FieldProtectionMode = "Standard",
        OptionSelectionMode = "Single", GroupDefinitionId = group?.GroupDefinitionId, OptionListId = listId,
    };

    private static GroupDefinition Group(string key) => new() { GroupDefinitionId = Guid.CreateVersion7(), FormDefinitionId = FormId, GroupKey = key, GroupDisplayName = key, LifecycleStatus = "Available", CreatedOn = Now, CreatedByUserId = Actor };

    /// <summary>Options with list-item links (list-bound fields: copy-on-bind keeps the item id).</summary>
    private static List<FieldOption> Opts(FieldDefinition field, params (string Key, Guid? Item)[] keys) =>
        keys.Select((k, i) => new FieldOption { FieldOptionId = Guid.CreateVersion7(), FieldDefinitionId = field.FieldDefinitionId, OptionKey = k.Key, OptionDisplayText = k.Key, OptionSortOrder = i, IsActive = true, OptionListItemId = k.Item }).ToList();

    private static List<FieldOption> Opts(FieldDefinition field, params string[] keys) => Opts(field, keys.Select(k => (k, (Guid?)null)).ToArray());

    private static LayoutElement Element(FieldDefinition field, Guid? dependsOn = null, bool showInForm = true) =>
        new(LayoutElementKinds.Field, field.FieldDefinitionId, null, field.FieldDataType == "Option" ? "select" : "text", field.FieldDisplayName, null, new LayoutPlacement(4, false), new LayoutValidation(false, null, null, null, null, null, null, null), null, null,
            ShowInForm: showInForm, OptionDependency: dependsOn is { } parent ? new LayoutOptionDependency(parent) : null);

    private static LayoutSection Top(params LayoutElement[] elements) => new("main", "Main", 4, elements);

    private static LayoutSection Repeating(GroupDefinition group, params LayoutElement[] elements) => new(group.GroupKey, "Entries", 4, elements, null, new LayoutRepeat(group.GroupDefinitionId, 0, 5, true, true, true));

    private static FormLayout Layout(params LayoutSection[] sections) => new(3, "Test", sections);

    private static readonly CatalogHeadObservation[] VerifiedHeads =
    [
        new(CatalogTypeKeys.FieldOption, 4, CatalogHeadVerification.Verified), new(CatalogTypeKeys.ListOption, 7, CatalogHeadVerification.Verified),
        new(CatalogHeadKeys.ListDependency, 2, CatalogHeadVerification.Verified), new(CatalogHeadKeys.OrganizationDefaults, 3, CatalogHeadVerification.Verified),
        new(CatalogTypeKeys.Language, 1, CatalogHeadVerification.Verified), new(CatalogTypeKeys.TimeZone, 5, CatalogHeadVerification.Verified),
    ];

    private static OptionAvailability Org(IEnumerable<Guid>? disabledOptions = null, IEnumerable<Guid>? unavailableItems = null, IEnumerable<(Guid, Guid)>? edges = null, IEnumerable<CatalogHeadObservation>? heads = null) =>
        OptionAvailability.ForOrganization(disabledOptions ?? [], unavailableItems ?? [], edges ?? [], [], [], [], heads ?? VerifiedHeads);

    private sealed record State(List<FieldValueRowBase> Values, List<FormRecordGroupRevision> Occurrences);

    private static CandidateBuilder.ApplyResult Apply(FormLayout layout, IReadOnlyList<FieldDefinition> fields, IReadOnlyList<FieldOption> options, OptionAvailability availability, State? current, Dictionary<string, string>? values,
        IReadOnlyList<GroupDefinition>? groups = null, IReadOnlyList<CandidateBuilder.GroupWrite>? writes = null, bool creating = false) =>
        InProcessCompletion.Completed(CandidateBuilder.ApplyValuesDetailedAsync(VerifiedFixtureRows.AsCommitted(current?.Values ?? []), values ?? [], layout, fields, options, null, Tenant, Record, Now, Actor, options.ToDictionary(o => o.FieldOptionId), Encryption, CancellationToken.None, RecordWriteOrigin.User, creating,
            new CandidateBuilder.GroupInput(groups ?? [], current?.Occurrences ?? [], writes), availability: availability));

    private static State StateOf(CandidateBuilder.ApplyResult result) => new(result.Rows, result.Occurrences);

    private static FieldOptionValue SelectionOf(IEnumerable<FieldValueRowBase> rows, FieldDefinition field) => Assert.IsType<FieldOptionValue>(Assert.Single(rows, r => r.FieldDefinitionId == field.FieldDefinitionId));

    // ---- New selections (AC-C14b-08) -------------------------------------------------------------------------------------------------

    [Fact]
    public void ANewSelectionOfAnOrganizationDisabledOptionIsRefusedWithItsCauseWhileTheReasonStaysOrganizationOptionDisabled()
    {
        var status = Field("case_status", "Option");
        var options = Opts(status, "open", "closed");
        var org = Org(disabledOptions: [options[1].FieldOptionId]);

        // A new selection keeps the OPT-4G1 refusal shape (code and the caller's own field key); the cause is the reason.
        var refused = Assert.Throws<BusinessException>(() => Apply(Layout(Top(Element(status))), [status], options, org, null, new() { ["case_status"] = "closed" }, creating: true));
        Assert.Equal(("ORGANIZATION_OPTION_DISABLED", "DISABLED_BY_ORGANIZATION", "case_status"), (refused.ErrorCode, refused.Reason?.ReasonCode, Assert.Single(refused.FieldKeys)));

        // The enabled option is accepted.
        Assert.Equal(options[0].FieldOptionId, SelectionOf(Apply(Layout(Top(Element(status))), [status], options, org, null, new() { ["case_status"] = "open" }, creating: true).Rows, status).FieldOptionId);
    }

    [Fact]
    public void AListBoundOptionWhoseListItemTheOrganizationDisabledIsRefused()
    {
        var item = Guid.CreateVersion7();
        var country = Field("country", "Option", listId: Guid.CreateVersion7());
        var options = Opts(country, ("ca", Guid.CreateVersion7()), ("mx", item));
        var refused = Assert.Throws<BusinessException>(() => Apply(Layout(Top(Element(country))), [country], options, Org(unavailableItems: [item]), null, new() { ["country"] = "mx" }, creating: true));
        Assert.Equal(("ORGANIZATION_OPTION_DISABLED", "DISABLED_BY_ORGANIZATION"), (refused.ErrorCode, refused.Reason?.ReasonCode));
    }

    [Fact]
    public void AnOverlayCanNeverMakeADesignerDeactivatedOptionAvailableAndDesignerDeactivationIsTheReportedCause()
    {
        var status = Field("case_status", "Option");
        var options = Opts(status, "open", "retired");
        options[1].IsActive = false;
        // Not disabled by the organization (no overlay row): the designer's deactivation still applies and is the cause.
        var refused = Assert.Throws<BusinessException>(() => Apply(Layout(Top(Element(status))), [status], options, Org(), null, new() { ["case_status"] = "retired" }, creating: true));
        Assert.Equal(("ORGANIZATION_OPTION_DISABLED", "DESIGNER_DEACTIVATED"), (refused.ErrorCode, refused.Reason?.ReasonCode));
        Assert.Equal(CatalogAvailabilityStatus.DeactivatedByDesigner, Org(disabledOptions: [options[1].FieldOptionId]).StatusOf(options[1]));
    }

    // ---- Held values: §4G scenarios 4 and 5 (AC-C14b-06), AC-C14b-19 ---------------------------------------------------------------

    [Fact]
    public void AHeldDisabledValueInTheEditableScopeBlocksASaveThatChangedOnlyAnotherFieldAndNothingIsChanged()
    {
        var title = Field("case_title", "String");
        var status = Field("case_status", "Option");
        var options = Opts(status, "open", "closed");
        var fields = new[] { title, status };
        var layout = Layout(Top(Element(title), Element(status)));
        var created = StateOf(Apply(layout, fields, options, Org(), null, new() { ["case_title"] = "Case 1", ["case_status"] = "closed" }, creating: true));
        var stored = SelectionOf(created.Values, status);

        var refused = Assert.Throws<OptionUnavailableException>(() => Apply(layout, fields, options, Org(disabledOptions: [options[1].FieldOptionId]), created, new() { ["case_title"] = "Case 1 (renamed)" }));
        var reference = Assert.Single(refused.UnavailableOptions);
        Assert.Equal(("case_status", stored.FieldOptionId, "DISABLED_BY_ORGANIZATION"), (reference.FieldPath, reference.FieldOptionId, reference.Cause));
        Assert.Equal(["case_status"], refused.FieldKeys);
        // The refusal changes nothing: the committed rows are those of the creation.
        Assert.Equal(stored.FieldOptionId, SelectionOf(created.Values, status).FieldOptionId);
    }

    [Fact]
    public void AHeldDisabledValueOutsideTheEditableScopeNeverBlocksAndIsCarriedByteIdentical()
    {
        var title = Field("case_title", "String");
        var status = Field("case_status", "Option");
        var options = Opts(status, "open", "closed");
        var fields = new[] { title, status };
        var created = StateOf(Apply(Layout(Top(Element(title), Element(status))), fields, options, Org(), null, new() { ["case_title"] = "Case 1", ["case_status"] = "closed" }, creating: true));
        var stored = SelectionOf(created.Values, status);
        var disabled = Org(disabledOptions: [options[1].FieldOptionId]);

        // Not placed in the edit layout, or placed but not shown in the form: outside the scope.
        foreach (var edit in new[] { Layout(Top(Element(title))), Layout(Top(Element(title), Element(status, showInForm: false))) })
        {
            var carried = SelectionOf(Apply(edit, fields, options, disabled, created, new() { ["case_title"] = "Case 1 (renamed)" }).Rows, status);
            Assert.Equal((stored.FieldValueItemId, stored.FieldOptionId), (carried.FieldValueItemId, carried.FieldOptionId));
        }
    }

    [Fact]
    public void AHeldDisabledValueInARepeatingEntryIsReportedWithTheEntryPath()
    {
        var people = Group("people");
        var role = Field("person_role", "Option", people);
        var options = Opts(role, "witness", "informant");
        var layout = Layout(Top(), Repeating(people, Element(role)));
        var created = StateOf(Apply(layout, [role], options, Org(), null, [], [people],
            [new CandidateBuilder.GroupWrite("people", [new CandidateBuilder.OccurrenceWrite(null, new Dictionary<string, string> { ["person_role"] = "informant" })])], creating: true));

        var refused = Assert.Throws<OptionUnavailableException>(() => Apply(layout, [role], options, Org(disabledOptions: [options[1].FieldOptionId]), created, [], [people]));
        Assert.Equal("people[1].person_role", Assert.Single(refused.UnavailableOptions).FieldPath);
    }

    [Fact]
    public void SelectingADisabledOptionInANewRepeatingEntryNamesTheEntryPathWithTheCause()
    {
        var people = Group("people");
        var role = Field("person_role", "Option", people);
        var options = Opts(role, "witness", "informant");
        var refused = Assert.Throws<BusinessException>(() => Apply(Layout(Top(), Repeating(people, Element(role))), [role], options, Org(disabledOptions: [options[1].FieldOptionId]), null, [], [people],
            [new CandidateBuilder.GroupWrite("people", [new CandidateBuilder.OccurrenceWrite(null, new Dictionary<string, string> { ["person_role"] = "informant" })])], creating: true));
        Assert.Equal(("people[1].person_role", "DISABLED_BY_ORGANIZATION"), (Assert.Single(refused.FieldKeys), refused.Reason?.ReasonCode));
    }

    // ---- Relational dependent selections (AC-C14b-13) ------------------------------------------------------------------------------

    private sealed record Geography(FieldDefinition Country, FieldDefinition Province, List<FieldOption> Options, (Guid, Guid)[] Edges, FormLayout Layout);

    private static Geography Countries(GroupDefinition? provinceGroup = null)
    {
        Guid ca = Guid.CreateVersion7(), us = Guid.CreateVersion7(), on = Guid.CreateVersion7(), qc = Guid.CreateVersion7(), ny = Guid.CreateVersion7();
        var country = Field("country", "Option", listId: Guid.CreateVersion7());
        var province = Field("province", "Option", provinceGroup, Guid.CreateVersion7());
        var options = Opts(country, ("ca", ca), ("us", us)).Concat(Opts(province, ("on", on), ("qc", qc), ("ny", ny))).ToList();
        var layout = provinceGroup is null
            ? Layout(Top(Element(country), Element(province, country.FieldDefinitionId)))
            : Layout(Top(Element(country)), Repeating(provinceGroup, Element(province, country.FieldDefinitionId)));
        return new Geography(country, province, options, [(ca, on), (ca, qc), (us, ny)], layout);
    }

    [Fact]
    public void ADependentSelectionMustBeAChildOfTheParentsListItemAndAnIncompatiblePairIsRefused()
    {
        var g = Countries();
        var org = Org(edges: g.Edges);
        Apply(g.Layout, [g.Country, g.Province], g.Options, org, null, new() { ["country"] = "ca", ["province"] = "qc" }, creating: true);
        var refused = Assert.Throws<BusinessException>(() => Apply(g.Layout, [g.Country, g.Province], g.Options, org, null, new() { ["country"] = "ca", ["province"] = "ny" }, creating: true));
        Assert.Equal(("DEPENDENT_OPTION_INVALID", "province"), (refused.ErrorCode, Assert.Single(refused.FieldKeys)));
    }

    [Fact]
    public void ChangingTheParentLeavesTheIncompatibleChildToBeClearedByTheClientTheServerRefusesAndNeverClearsIt()
    {
        var g = Countries();
        var org = Org(edges: g.Edges);
        var fields = new[] { g.Country, g.Province };
        var created = StateOf(Apply(g.Layout, fields, g.Options, org, null, new() { ["country"] = "ca", ["province"] = "on" }, creating: true));
        Assert.Equal("DEPENDENT_OPTION_INVALID", Assert.Throws<BusinessException>(() => Apply(g.Layout, fields, g.Options, org, created, new() { ["country"] = "us" })).ErrorCode);
        // Changing both together is accepted.
        Apply(g.Layout, fields, g.Options, org, created, new() { ["country"] = "us", ["province"] = "ny" });
    }

    [Fact]
    public void AHeldHistoricalIncompatiblePairIsPreservedAndBlocksOnlyInsideTheEditableScopeWithCauseIncompatibleWithParent()
    {
        var g = Countries();
        var title = Field("case_title", "String");
        var fields = new[] { title, g.Country, g.Province };
        var layout = new FormLayout(3, "Test", [Top([Element(title), .. g.Layout.Sections[0].Elements])]);
        var created = StateOf(Apply(layout, fields, g.Options, Org(edges: g.Edges), null, new() { ["case_title"] = "A", ["country"] = "ca", ["province"] = "on" }, creating: true));
        var mappingRemoved = Org(edges: g.Edges.Skip(1)); // the organization removed CA -> ON

        var refused = Assert.Throws<OptionUnavailableException>(() => Apply(layout, fields, g.Options, mappingRemoved, created, new() { ["case_title"] = "B" }));
        Assert.Equal(("province", "INCOMPATIBLE_WITH_PARENT"), (Assert.Single(refused.UnavailableOptions).FieldPath, refused.UnavailableOptions[0].Cause));

        // Outside the scope (the province not placed in the edit layout) it is carried unchanged.
        var stored = SelectionOf(created.Values, g.Province);
        var carried = SelectionOf(Apply(Layout(Top(Element(title), Element(g.Country))), fields, g.Options, mappingRemoved, created, new() { ["case_title"] = "B" }).Rows, g.Province);
        Assert.Equal((stored.FieldValueItemId, stored.FieldOptionId), (carried.FieldValueItemId, carried.FieldOptionId));
    }

    [Fact]
    public void AChildInARepeatingEntryResolvesItsTopLevelParent()
    {
        var addresses = Group("addresses");
        var g = Countries(addresses);
        var org = Org(edges: g.Edges);
        Apply(g.Layout, [g.Country, g.Province], g.Options, org, null, new() { ["country"] = "ca" }, [addresses],
            [new CandidateBuilder.GroupWrite("addresses", [new CandidateBuilder.OccurrenceWrite(null, new Dictionary<string, string> { ["province"] = "on" })])], creating: true);
        var refused = Assert.Throws<BusinessException>(() => Apply(g.Layout, [g.Country, g.Province], g.Options, org, null, new() { ["country"] = "us" }, [addresses],
            [new CandidateBuilder.GroupWrite("addresses", [new CandidateBuilder.OccurrenceWrite(null, new Dictionary<string, string> { ["province"] = "on" })])], creating: true));
        Assert.Equal(("DEPENDENT_OPTION_INVALID", "addresses[1].province"), (refused.ErrorCode, Assert.Single(refused.FieldKeys)));
    }

    [Fact]
    public void TheShareEditorsEligibilityClosureIncludesTheOptionDependencyParentSoAHiddenParentMakesTheChildNotEditable()
    {
        var g = Countries();
        var elements = g.Layout.Elements.ToDictionary(e => e.FieldDefinitionId!.Value);
        Assert.Contains(g.Country.FieldDefinitionId, SharedFieldEligibility.Closure(g.Province.FieldDefinitionId, elements));

        // The editor may edit the province but cannot read the country: the province is not editable (RuleDependency) and a write naming it
        // gets the one indistinguishable refusal — never DEPENDENT_OPTION_INVALID, which could reveal the hidden parent value (AC-C14b-18).
        var fields = new Dictionary<Guid, FieldDefinition> { [g.Country.FieldDefinitionId] = g.Country, [g.Province.FieldDefinitionId] = g.Province };
        var province = OptionRow(g.Province, g.Options.First(o => o.OptionKey == "on"));
        var access = SharedFieldEligibility.Compute(g.Layout, fields, [province], new HashSet<Guid> { province.FieldValueItemId });
        Assert.Equal(SharedEditReasons.RuleDependency, access[g.Province.FieldDefinitionId].NotEditableReason);
    }

    // ---- Verification, pending heads and the commit fence (AC-C14b-02, AC-C14b-11) -------------------------------------------------

    [Fact]
    public void AnUnverifiedOptionHeadFailsTheWriteClosedAndAPendingOneRefusesRetryably()
    {
        var status = Field("case_status", "Option");
        var options = Opts(status, "open");
        var unverified = Org(heads: VerifiedHeads.Select(h => h.HeadKey == CatalogTypeKeys.FieldOption ? h with { Verification = CatalogHeadVerification.Unverified } : h));
        var pending = Org(heads: VerifiedHeads.Select(h => h.HeadKey == CatalogTypeKeys.ListOption ? h with { Verification = CatalogHeadVerification.Pending } : h));
        var layout = Layout(Top(Element(status)));
        Assert.Equal(("CATALOG_INTEGRITY_UNVERIFIED", 503), Codes(Assert.ThrowsAny<BusinessException>(() => Apply(layout, [status], options, unverified, null, new() { ["case_status"] = "open" }, creating: true))));
        Assert.Equal(("CATALOG_POLICY_PENDING", 409), Codes(Assert.ThrowsAny<BusinessException>(() => Apply(layout, [status], options, pending, null, new() { ["case_status"] = "open" }, creating: true))));
        Assert.True(CatalogPolicyCodes.IsRetryable("CATALOG_POLICY_PENDING") && CatalogPolicyCodes.IsRetryable("CATALOG_POLICY_CHANGED"));

        // A form without dropdowns validates no option head and is not affected.
        var title = Field("case_title", "String");
        Apply(Layout(Top(Element(title))), [title], [], unverified, null, new() { ["case_title"] = "A" }, creating: true);
    }

    [Fact]
    public void TheRecordFenceNamesTheConsultedHeadsWithTheirCommittedRevisionsAndNeverOptionAffinity()
    {
        var g = Countries();
        var org = Org(edges: g.Edges);
        Assert.Equal([new CatalogPolicyFenceEntry("FIELD_OPTION", 4), new CatalogPolicyFenceEntry("LIST_DEPENDENCY", 2), new CatalogPolicyFenceEntry("LIST_OPTION", 7)],
            org.RecordFence(g.Layout, [g.Country, g.Province]));
        var status = Field("case_status", "Option");
        Assert.Equal(["FIELD_OPTION", "LIST_OPTION"], org.RecordFence(Layout(Top(Element(status))), [status]).Select(e => e.CatalogTypeKey));
        var title = Field("case_title", "String");
        Assert.Empty(org.RecordFence(Layout(Top(Element(title))), [title]));
        Assert.Empty(OptionAvailability.DesignerOnly.RecordFence(g.Layout, [g.Country, g.Province]));
        Assert.DoesNotContain("OPTION_AFFINITY", OptionAvailability.ConsultedHeads);
    }

    [Fact]
    public void TheStagerMapsTheAuthorityFenceRefusalsToARetryableConflictOrAFailClosedUnavailableCatalogue()
    {
        Assert.Equal(("CATALOG_POLICY_CHANGED", 409), Codes(Assert.Throws<BusinessException>(() => InProcessCompletion.Completed(RecordCandidateStager.CatalogFenced<int>(() => throw new AuthorityClientException("CATALOG_POLICY_CHANGED", 409, true))))));
        Assert.Equal(("CATALOG_POLICY_PENDING", 409), Codes(Assert.Throws<BusinessException>(() => InProcessCompletion.Completed(RecordCandidateStager.CatalogFenced<int>(() => throw new AuthorityClientException("CATALOG_POLICY_PENDING", 409, true))))));
        Assert.Equal(("CATALOG_INTEGRITY_UNVERIFIED", 503), Codes(Assert.Throws<BusinessException>(() => InProcessCompletion.Completed(RecordCandidateStager.CatalogFenced<int>(() => throw new AuthorityClientException("CATALOG_RECOVERY_BLOCKED", 409, false))))));
        Assert.Equal(("CATALOG_INTEGRITY_UNVERIFIED", 503), Codes(Assert.Throws<BusinessException>(() => InProcessCompletion.Completed(RecordCandidateStager.CatalogFenced<int>(() => throw new AuthorityClientException("CATALOG_HEAD_MISSING", 409, false))))));
        // The commit of an earlier attempt's operation that the fence refused is abandoned, so the request continues with its own operation.
        Assert.Throws<RecordCandidateStager.CatalogFenceAbandonedException>(() => InProcessCompletion.Completed(RecordCandidateStager.CatalogFenced<int>(() => throw new AuthorityClientException("CATALOG_POLICY_CHANGED", 409, true), abandonOnPolicyChanged: true)));
    }

    private static (string, int) Codes(BusinessException ex) => (ex.ErrorCode, ex.HttpStatusCode);

    // ---- Projection statuses (AC-C14b-05, AC-C14b-18, m3, M4) ----------------------------------------------------------------------

    private static FieldOptionValue OptionRow(FieldDefinition field, FieldOption option)
    {
        var row = new FieldOptionValue { FieldOptionValueId = Guid.CreateVersion7(), FieldOptionId = option.FieldOptionId, TenantId = Tenant, FormRecordId = Record, FieldDefinitionId = field.FieldDefinitionId, FieldValueItemId = Guid.CreateVersion7(), CreatedOn = Now, CreatedByUserId = Actor };
        row.ContentChangeOperationId = Guid.CreateVersion7();
        row.ContentRevision = 1;
        row.RowRevision = 1;
        row.RowSignatureKeyVersion = 1;
        row.RowSignatureSchemaVersion = BusinessSignedSchemas.CurrentSchemaVersion(row);
        row.RowSignature = new byte[32];
        return row;
    }

    private static VerifiedRecord Verified(FormLayout layout, IReadOnlyList<FieldDefinition> fields, IReadOnlyList<FieldOption> options, IReadOnlyList<FieldValueRowBase> rows, bool complete) =>
        new(null!, new VerifyRecordProjectionResult(true, null, 1, Guid.CreateVersion7(), 5, [], complete, Guid.CreateVersion7()), null!, [.. rows], [.. rows], new FormDefinition(), new FormVersion(), layout, [.. fields], [.. options], Encryption, [], []);

    private static List<FieldValueResponse> Responses(IReadOnlyList<FieldDefinition> fields, IReadOnlyList<FieldOption> options, IReadOnlyList<FieldOptionValue> rows) =>
        rows.Select(r => new FieldValueResponse(r.FieldDefinitionId, fields.First(f => f.FieldDefinitionId == r.FieldDefinitionId).FieldKey, r.FieldValueItemId, options.First(o => o.FieldOptionId == r.FieldOptionId).OptionKey, "Option")).ToList();

    [Fact]
    public void ProjectionsCarryTheStatusOfStoredValuesAndIncompatibleWithParentOnlyWhenTheParentIsInTheProjection()
    {
        var g = Countries();
        var fields = new[] { g.Country, g.Province };
        var caRow = OptionRow(g.Country, g.Options.First(o => o.OptionKey == "ca"));
        var nyRow = OptionRow(g.Province, g.Options.First(o => o.OptionKey == "ny")); // CA -> NY is not a dependency: incompatible
        var org = Org(edges: g.Edges);

        var complete = RecordAvailabilityProjection.Annotate(Verified(g.Layout, fields, g.Options, [caRow, nyRow], complete: true), Responses(fields, g.Options, [caRow, nyRow]), org);
        Assert.Equal(["Available", "IncompatibleWithParent"], complete.Select(v => v.AvailabilityStatus));
        Assert.Equal([caRow.FieldValueItemId, nyRow.FieldValueItemId], complete.Select(v => v.FieldValueItemId)); // stored values unchanged

        // A partial projection without the parent: no incompatibility status (it would reveal the hidden parent value), only other statuses.
        var partial = RecordAvailabilityProjection.Annotate(Verified(g.Layout, fields, g.Options, [nyRow], complete: false), Responses(fields, g.Options, [nyRow]), org);
        Assert.Equal("Available", Assert.Single(partial).AvailabilityStatus);
        var disabled = RecordAvailabilityProjection.Annotate(Verified(g.Layout, fields, g.Options, [nyRow], complete: false), Responses(fields, g.Options, [nyRow]), Org(disabledOptions: [nyRow.FieldOptionId], edges: g.Edges));
        Assert.Equal("DisabledByOrganization", Assert.Single(disabled).AvailabilityStatus);
    }

    [Fact]
    public void AnUnverifiedOptionHeadOmitsStatusesAndIsListedButTheStoredValuesAreStillReturned()
    {
        var status = Field("case_status", "Option");
        var options = Opts(status, "open");
        var row = OptionRow(status, options[0]);
        var unverified = Org(heads: VerifiedHeads.Where(h => h.HeadKey != CatalogTypeKeys.ListOption));
        var record = Verified(Layout(Top(Element(status))), [status], options, [row], complete: true);
        var values = RecordAvailabilityProjection.Annotate(record, Responses([status], options, [row]), unverified);
        Assert.Equal(("open", null), (Assert.Single(values).StringValue, values[0].AvailabilityStatus));
        Assert.Equal(["LIST_OPTION"], RecordAvailabilityProjection.UnverifiedTypes(record, unverified));
        Assert.Empty(RecordAvailabilityProjection.UnverifiedTypes(record, Org()));
    }

    // ---- Wiring pin: every user write path passes the organization's availability and fences its commit ---------------------------

    [Fact]
    public void EveryRecordAndImportWritePathPassesTheOrganizationAvailabilityAndEveryValidatingCommitCarriesTheFence()
    {
        var root = Path.Combine(RepositoryPaths.Root, "src", "backend", "EnterpriseForms.Application", "Features");
        var problems = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories).Where(f => !f.EndsWith("CandidateBuilder.cs", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(file);
            foreach (var (call, required) in new[] { ("CandidateBuilder.ApplyValuesDetailedAsync(", "availability:"), ("SharedFieldWriteBuilder.BuildAsync(", "availability"), ("FieldValueCodec.CreateRow(", "availability"), ("FieldValueCodec.CreateSelectionRows(", "availability") })
            {
                for (var at = text.IndexOf(call, StringComparison.Ordinal); at >= 0; at = text.IndexOf(call, at + call.Length, StringComparison.Ordinal))
                {
                    var statement = text[at..text.IndexOf(';', at)];
                    if (!statement.Contains(required, StringComparison.Ordinal) && !file.EndsWith("FieldValueCodec.cs", StringComparison.Ordinal))
                    {
                        problems.Add(Path.GetFileName(file) + ": " + call);
                    }
                }
            }
        }

        // Paths that validate values fence their content commit (reopen and archive copy verbatim: their fence is null by design).
        foreach (var handler in new[] { "CreateFormRecord/CreateFormRecordHandler.cs", "UpdateFormRecord/UpdateFormRecordHandler.cs", "History/RecordRestoreHandler.cs", "Lifecycle/RecordLifecycleHandler.cs" })
        {
            var text = File.ReadAllText(Path.Combine(root, "FormRecords", handler));
            if (!text.Contains("catalogFence", StringComparison.Ordinal))
            {
                problems.Add(handler + ": no catalogue fence");
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }
}
