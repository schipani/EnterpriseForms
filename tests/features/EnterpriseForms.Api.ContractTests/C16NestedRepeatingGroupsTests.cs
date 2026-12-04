using System.Security.Cryptography;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Staging;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.FormRecords;
using EnterpriseForms.Infrastructure.Features.Documents;
using EnterpriseForms.Infrastructure.Features.FormRecords;
using Microsoft.Extensions.Options;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// Phase C16 nested repeating groups: layout schema evolution (backward-compatible, null-omitted parent), design-time nesting rules
/// (depth limit 3, no cycles, parent placed, parent fixed by the catalogue) and the record engine (parent entry identity, per-entry
/// slots, no value crossover between nested entries, forged or re-parented ids refused, removing a parent removes its nested entries).
/// </summary>
public sealed class C16NestedRepeatingGroupsTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Record = Guid.CreateVersion7();
    private static readonly Guid Actor = Guid.CreateVersion7();
    private static readonly Guid FormId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private static readonly AesGcmFieldEncryptionService Encryption = new(new LocalDevelopmentKeyProvider(Options.Create(new EncryptionOptions { KeyProvider = "LocalDevelopment", LocalDevelopmentKekBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) })));

    private static GroupDefinition Group(string key, GroupDefinition? parent = null) => new() { GroupDefinitionId = Guid.CreateVersion7(), FormDefinitionId = FormId, GroupKey = key, GroupDisplayName = key, LifecycleStatus = "Available", CreatedOn = Now, CreatedByUserId = Actor, ParentGroupDefinitionId = parent?.GroupDefinitionId };

    private static FieldDefinition Field(string key, GroupDefinition? group = null) => new()
    {
        FieldDefinitionId = Guid.CreateVersion7(), FormDefinitionId = FormId, FieldKey = key, FieldDisplayName = key, FieldDataType = "String", FieldClassification = "Internal", FieldProtectionMode = "Standard", GroupDefinitionId = group?.GroupDefinitionId,
    };

    private static LayoutElement Element(FieldDefinition field, bool required = false) =>
        new(LayoutElementKinds.Field, field.FieldDefinitionId, null, "text", field.FieldDisplayName, null, new LayoutPlacement(4, false), new LayoutValidation(required, null, null, null, null, null, null, null), null, null);

    private static LayoutSection Section(GroupDefinition group, int min, params LayoutElement[] elements) =>
        new(group.GroupKey, group.GroupKey, 4, elements, null, new LayoutRepeat(group.GroupDefinitionId, min, 5, true, true, true, group.ParentGroupDefinitionId));

    private sealed record State(List<FieldValueRowBase> Values, List<FormRecordGroupRevision> Occurrences);

    private static CandidateBuilder.OccurrenceWrite Entry(Guid? id, string? name = null) =>
        new(id, name is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["person_name"] = name });

    private static CandidateBuilder.OccurrenceWrite Phone(Guid? id, string? number = null) =>
        new(id, number is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["phone_number"] = number });

    /// <summary>Record → people (entries) → phones (entries inside each person) → notes (entries inside each phone).</summary>
    private sealed class Fixture
    {
        public GroupDefinition People { get; } = Group("people");
        public GroupDefinition Phones { get; }
        public GroupDefinition Notes { get; }
        public FieldDefinition Name { get; }
        public FieldDefinition Number { get; }
        public FieldDefinition Note { get; }
        public FormLayout Layout { get; }

        public Fixture(int phoneMinimum = 0)
        {
            Phones = Group("phones", People);
            Notes = Group("notes", Phones);
            Name = Field("person_name", People);
            Number = Field("phone_number", Phones);
            Note = Field("note_text", Notes);
            Layout = new FormLayout(2, "Nested", [Section(People, 0, Element(Name)), Section(Phones, phoneMinimum, Element(Number)), Section(Notes, 0, Element(Note))]);
        }

        public List<FieldDefinition> Fields => [Name, Number, Note];

        public List<GroupDefinition> Groups => [People, Phones, Notes];

        public CandidateBuilder.ApplyResult Write(State? current, IReadOnlyList<CandidateBuilder.GroupWrite> writes, bool creating = false) =>
            InProcessCompletion.Completed(CandidateBuilder.ApplyValuesDetailedAsync(VerifiedFixtureRows.AsCommitted(current?.Values ?? []), new Dictionary<string, string>(), Layout, Fields, [], null, Tenant, Record, Now, Actor,
                new Dictionary<Guid, FieldOption>(), Encryption, CancellationToken.None, RecordWriteOrigin.User, creating, new CandidateBuilder.GroupInput(Groups, current?.Occurrences ?? [], writes)));
    }

    private static State StateOf(CandidateBuilder.ApplyResult result) => new(result.Rows, result.Occurrences);

    private static string? TextIn(State state, FieldDefinition field, Guid occurrence) =>
        state.Values.OfType<FieldStringValue>().SingleOrDefault(v => v.FieldDefinitionId == field.FieldDefinitionId && v.FormRecordGroupId == occurrence)?.StringValue;

    private static CandidateBuilder.GroupWrite People(params CandidateBuilder.OccurrenceWrite[] entries) => new("people", entries);

    private static CandidateBuilder.GroupWrite Phones(params CandidateBuilder.OccurrenceWrite[] entries) => new("phones", entries);

    private static BusinessException Fails(Action action, string code)
    {
        var ex = Assert.Throws<BusinessException>(action);
        Assert.Equal(code, ex.ErrorCode);
        return ex;
    }

    // ---- record engine ------------------------------------------------------------------------------------------------

    [Fact]
    public void NestedEntriesAreSavedPerParentEntryWithoutCrossover()
    {
        var f = new Fixture();
        var state = StateOf(f.Write(null, [People(
            new CandidateBuilder.OccurrenceWrite(null, new Dictionary<string, string> { ["person_name"] = "Ada" }, [Phones(Phone(null, "111"), Phone(null, "222"))]),
            new CandidateBuilder.OccurrenceWrite(null, new Dictionary<string, string> { ["person_name"] = "Bo" }, [Phones(Phone(null, "333"))]))], creating: true));

        var people = state.Occurrences.Where(o => o.GroupDefinitionId == f.People.GroupDefinitionId).OrderBy(o => o.GroupSortOrder).ToList();
        Assert.Equal(2, people.Count);
        Assert.All(people, p => Assert.Null(p.ParentFormRecordGroupId));
        var adaPhones = state.Occurrences.Where(o => o.ParentFormRecordGroupId == people[0].FormRecordGroupId).OrderBy(o => o.GroupSortOrder).ToList();
        var boPhones = state.Occurrences.Where(o => o.ParentFormRecordGroupId == people[1].FormRecordGroupId).ToList();
        Assert.Equal([0L, 1L], adaPhones.Select(p => p.GroupSortOrder));
        Assert.Equal(0L, Assert.Single(boPhones).GroupSortOrder); // positions are per parent entry
        Assert.All(adaPhones.Concat(boPhones), p => Assert.Equal(f.Phones.GroupDefinitionId, p.GroupDefinitionId));
        Assert.Equal("111", TextIn(state, f.Number, adaPhones[0].FormRecordGroupId));
        Assert.Equal("222", TextIn(state, f.Number, adaPhones[1].FormRecordGroupId));
        Assert.Equal("333", TextIn(state, f.Number, boPhones[0].FormRecordGroupId));

        // Edit one nested value; every other nested value and identity stays where it was.
        var edited = StateOf(f.Write(state, [People(
            new CandidateBuilder.OccurrenceWrite(people[0].FormRecordGroupId, new Dictionary<string, string>(), [Phones(Phone(adaPhones[0].FormRecordGroupId), Phone(adaPhones[1].FormRecordGroupId, "222-edited"))]),
            Entry(people[1].FormRecordGroupId))]));
        Assert.Equal("111", TextIn(edited, f.Number, adaPhones[0].FormRecordGroupId));
        Assert.Equal("222-edited", TextIn(edited, f.Number, adaPhones[1].FormRecordGroupId));
        Assert.Equal("333", TextIn(edited, f.Number, boPhones[0].FormRecordGroupId));
        Assert.Equal(state.Occurrences.Select(o => (o.FormRecordGroupId, o.ParentFormRecordGroupId)).OrderBy(x => x.FormRecordGroupId), edited.Occurrences.Select(o => (o.FormRecordGroupId, o.ParentFormRecordGroupId)).OrderBy(x => x.FormRecordGroupId));
    }

    [Fact]
    public void ANestedEntrysRulesReadItsParentEntrysValues()
    {
        // C16-AIR-15: a phone number is required only for a person named Ada (the rule in the nested section reads the parent
        // section's field). The server evaluates the nested entry on the record, its parent entries and itself, as the renderer does.
        var f = new Fixture();
        var ruled = f.Layout with
        {
            Sections = [f.Layout.Sections[0], f.Layout.Sections[1] with { Elements = [Element(f.Number) with { RequiredWhen = new RuleComparison(RuleOperators.Equal, f.Name.FieldDefinitionId, "Ada", null) }] }, f.Layout.Sections[2]],
        };
        CandidateBuilder.ApplyResult Write(string name) =>
            InProcessCompletion.Completed(CandidateBuilder.ApplyValuesDetailedAsync(VerifiedFixtureRows.AsCommitted(new List<FieldValueRowBase>()), new Dictionary<string, string>(), ruled, f.Fields, [], null, Tenant, Record, Now, Actor,
                new Dictionary<Guid, FieldOption>(), Encryption, CancellationToken.None, RecordWriteOrigin.User, true, new CandidateBuilder.GroupInput(f.Groups, [],
                    [People(new CandidateBuilder.OccurrenceWrite(null, new Dictionary<string, string> { ["person_name"] = name }, [Phones(Phone(null))]))])));

        var missing = Fails(() => Write("Ada"), "VALIDATION_FAILED");
        Assert.Equal(["people[1].phones[1].phone_number"], missing.FieldKeys);
        Write("Bo"); // the rule does not apply: nothing is required
    }

    [Fact]
    public void ANestedEntryCannotBeMovedToAnotherParentOrSentOutsideItsParent()
    {
        var f = new Fixture();
        var state = StateOf(f.Write(null, [People(
            new CandidateBuilder.OccurrenceWrite(null, new Dictionary<string, string> { ["person_name"] = "Ada" }, [Phones(Phone(null, "111"))]),
            Entry(null, "Bo"))], creating: true));
        var people = state.Occurrences.Where(o => o.ParentFormRecordGroupId is null).OrderBy(o => o.GroupSortOrder).ToList();
        var phone = state.Occurrences.Single(o => o.ParentFormRecordGroupId == people[0].FormRecordGroupId);

        // Listing Ada's phone under Bo is a foreign id there: refused, never adopted or re-parented.
        Fails(() => f.Write(state, [People(Entry(people[0].FormRecordGroupId), new CandidateBuilder.OccurrenceWrite(people[1].FormRecordGroupId, new Dictionary<string, string>(), [Phones(Phone(phone.FormRecordGroupId))]))]), "OCCURRENCE_UNKNOWN");

        // A nested section is only ever written inside its parent entry.
        var outside = Fails(() => f.Write(state, [Phones(Phone(null, "999"))]), "INVALID_REQUEST");
        Assert.Equal("NESTED_SECTION_OUTSIDE_ENTRY", outside.Reason!.ReasonCode);

        // A record-level section cannot be nested inside an entry.
        var wrong = Fails(() => f.Write(state, [People(new CandidateBuilder.OccurrenceWrite(people[0].FormRecordGroupId, new Dictionary<string, string>(), [People(Entry(null, "Cy"))]))]), "INVALID_REQUEST");
        Assert.Equal("NOT_A_NESTED_SECTION", wrong.Reason!.ReasonCode);
    }

    [Fact]
    public void RemovingAParentEntryRemovesItsNestedEntriesAndNewParentsGetTheirMinimum()
    {
        var f = new Fixture(phoneMinimum: 1);
        var state = StateOf(f.Write(null, [People(Entry(null, "Ada"), Entry(null, "Bo"))], creating: true));
        var people = state.Occurrences.Where(o => o.ParentFormRecordGroupId is null).OrderBy(o => o.GroupSortOrder).ToList();
        // Each new person starts with the nested section's minimum (one phone).
        Assert.All(people, p => Assert.Single(state.Occurrences, o => o.ParentFormRecordGroupId == p.FormRecordGroupId));

        var kept = StateOf(f.Write(state, [People(Entry(people[1].FormRecordGroupId))]));
        Assert.DoesNotContain(kept.Occurrences, o => o.FormRecordGroupId == people[0].FormRecordGroupId || o.ParentFormRecordGroupId == people[0].FormRecordGroupId);
        Assert.Single(kept.Occurrences, o => o.ParentFormRecordGroupId == people[1].FormRecordGroupId);

        // The per-parent bound is enforced when a parent's nested list changes.
        var bound = Fails(() => f.Write(kept, [People(new CandidateBuilder.OccurrenceWrite(people[1].FormRecordGroupId, new Dictionary<string, string>(), [Phones()]))]), "GROUP_OCCURRENCE_COUNT");
        Assert.Equal("ENTRY_COUNT_OUT_OF_RANGE", bound.Reason!.ReasonCode);
    }

    [Fact]
    public void ValidationErrorsOfNestedEntriesNameTheFullPath()
    {
        var f = new Fixture();
        var layout = f.Layout with { Sections = [f.Layout.Sections[0], f.Layout.Sections[1] with { Elements = [Element(f.Number, required: true)] }, f.Layout.Sections[2]] };
        var ex = Assert.Throws<BusinessException>(() => InProcessCompletion.Completed(CandidateBuilder.ApplyValuesDetailedAsync([], new Dictionary<string, string>(), layout, f.Fields, [], null, Tenant, Record, Now, Actor,
            new Dictionary<Guid, FieldOption>(), Encryption, CancellationToken.None, RecordWriteOrigin.User, true,
            new CandidateBuilder.GroupInput(f.Groups, [], [People(Entry(null, "Ada"), new CandidateBuilder.OccurrenceWrite(null, new Dictionary<string, string> { ["person_name"] = "Bo" }, [Phones(Phone(null, "1"), Phone(null))]))]))));
        Assert.Equal("VALIDATION_FAILED", ex.ErrorCode);
        Assert.Equal(["people[2].phones[2].phone_number"], ex.FieldKeys);
    }

    // ---- layout contract and design-time rules ------------------------------------------------------------------------

    [Fact]
    public void ParentLinkRoundTripsAndOlderLayoutsSerializeUnchanged()
    {
        var f = new Fixture();
        var json = FormLayoutCodec.Serialize(f.Layout);
        var parsed = FormLayoutCodec.Parse(json);
        Assert.Equal(json, FormLayoutCodec.Serialize(parsed));
        Assert.Null(parsed.Sections[0].Repeat!.ParentGroupDefinitionId);
        Assert.Equal(f.People.GroupDefinitionId, parsed.Sections[1].Repeat!.ParentGroupDefinitionId);

        // A C3 layout (no nesting) has no parent property at all: byte-for-byte the serialization it had before C16.
        var legacy = "{\"layoutSchemaVersion\":2,\"title\":\"t\",\"sections\":[{\"sectionKey\":\"people\",\"title\":\"People\",\"repeat\":{\"groupDefinitionId\":\"" + f.People.GroupDefinitionId.ToString("D") + "\",\"minOccurrences\":0,\"maxOccurrences\":5,\"allowAdd\":true,\"allowRemove\":true,\"allowReorder\":true},\"gridColumns\":4,\"elements\":[]}]}";
        var reserialized = FormLayoutCodec.Serialize(FormLayoutCodec.Parse(legacy));
        Assert.DoesNotContain("parentGroupDefinitionId", reserialized, StringComparison.Ordinal);
        Assert.Null(FormLayoutCodec.Parse(legacy).Sections[0].Repeat!.ParentGroupDefinitionId);
    }

    private static void Validate(FormLayout layout, Fixture f, IReadOnlyList<GroupDefinition>? groups = null) =>
        FormRules.ValidateLayout(layout, f.Fields.ToDictionary(x => x.FieldDefinitionId), NoOptions, (groups ?? f.Groups).Select(g => g.GroupDefinitionId).ToHashSet(), (groups ?? f.Groups).ToDictionary(g => g.GroupDefinitionId, g => g.ParentGroupDefinitionId));

    private static readonly Dictionary<Guid, List<FieldOption>> NoOptions = [];

    private static readonly string[] LoopReasons = ["GROUP_NESTING_CYCLE", "GROUP_NESTING_TOO_DEEP"];

    private static string ReasonOf(Action action) => Fails(action, "LAYOUT_INVALID").Reason!.ReasonCode;

    [Fact]
    public void NestingIsAtMostThreeLevelsAcyclicPlacedAndFixedByTheCatalogue()
    {
        var f = new Fixture();
        Validate(f.Layout, f);

        // A fourth level.
        var extra = Group("extras", f.Notes);
        var extraField = Field("extra_text", extra);
        var deep = f.Layout with { Sections = [.. f.Layout.Sections, Section(extra, 0, Element(extraField))] };
        Assert.Equal("GROUP_NESTING_TOO_DEEP", ReasonOf(() => FormRules.ValidateLayout(deep, f.Fields.Append(extraField).ToDictionary(x => x.FieldDefinitionId), NoOptions, f.Groups.Append(extra).Select(g => g.GroupDefinitionId).ToHashSet())));

        // A loop: people inside notes.
        var loop = f.Layout with { Sections = [f.Layout.Sections[0] with { Repeat = f.Layout.Sections[0].Repeat! with { ParentGroupDefinitionId = f.Notes.GroupDefinitionId } }, f.Layout.Sections[1], f.Layout.Sections[2]] };
        Assert.Contains(ReasonOf(() => FormRules.ValidateLayout(loop, f.Fields.ToDictionary(x => x.FieldDefinitionId), NoOptions, f.Groups.Select(g => g.GroupDefinitionId).ToHashSet())), LoopReasons);

        // The parent section must be placed.
        var orphan = f.Layout with { Sections = [f.Layout.Sections[1]] };
        Assert.Equal("GROUP_PARENT_NOT_PLACED", ReasonOf(() => Validate(orphan, f)));

        // The layout cannot nest a group differently from its permanent catalogue parent.
        var moved = f.Layout with { Sections = [f.Layout.Sections[0], f.Layout.Sections[1], f.Layout.Sections[2] with { Repeat = f.Layout.Sections[2].Repeat! with { ParentGroupDefinitionId = f.People.GroupDefinitionId } }] };
        Assert.Equal("GROUP_PARENT_MISMATCH", ReasonOf(() => Validate(moved, f)));
    }

    [Fact]
    public void GroupDepthFollowsThePermanentParentChain()
    {
        var f = new Fixture();
        var parents = f.Groups.ToDictionary(g => g.GroupDefinitionId, g => g.ParentGroupDefinitionId);
        Assert.Equal(1, GroupNesting.Depth(f.People.GroupDefinitionId, parents));
        Assert.Equal(3, GroupNesting.Depth(f.Notes.GroupDefinitionId, parents));
        var unknownParent = new Dictionary<Guid, Guid?> { [f.People.GroupDefinitionId] = Guid.CreateVersion7() };
        Assert.Equal("GROUP_NESTING_CYCLE", Assert.Throws<BusinessException>(() => GroupNesting.Depth(f.People.GroupDefinitionId, unknownParent)).Reason!.ReasonCode);
    }
}
