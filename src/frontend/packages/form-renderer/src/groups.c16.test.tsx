import { fireEvent, render, screen, within } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { FormRenderer } from "./FormRenderer";
import { groupPayload, initialGroups, toGroupValueMap, validateGroups, type GroupInfo, type GroupValueMap } from "./groups";
import { formLayoutSchema, type FormLayout } from "./layout";
import type { RendererField } from "./validation";

/** Phase C16 nested repeating sections on the client: entry tree, payload, validation paths and rendering inside the parent entry. */

const people = "0199a2b3-c4d5-7e6f-8123-000000000001";
const phones = "0199a2b3-c4d5-7e6f-8123-000000000002";
const nameId = "0199a2b3-c4d5-7e6f-8123-000000000020";
const numberId = "0199a2b3-c4d5-7e6f-8123-000000000021";
const fields: RendererField[] = [
  { fieldDefinitionId: nameId, fieldKey: "person_name", fieldDisplayName: "Name", fieldDataType: "String", options: [], groupDefinitionId: people },
  { fieldDefinitionId: numberId, fieldKey: "phone_number", fieldDisplayName: "Number", fieldDataType: "String", options: [], groupDefinitionId: phones },
];
const infos: GroupInfo[] = [
  { groupDefinitionId: people, groupKey: "people" },
  { groupDefinitionId: phones, groupKey: "phones" },
];
const placement = { columnSpan: 4, startOnNewRow: false };
const layout: FormLayout = formLayoutSchema.parse({
  layoutSchemaVersion: 2,
  title: "Case",
  sections: [
    { sectionKey: "people", title: "People", repeat: { groupDefinitionId: people, minOccurrences: 0, maxOccurrences: 5, allowAdd: true, allowRemove: true, allowReorder: true }, elements: [{ kind: "field", fieldDefinitionId: nameId, control: "text", label: "Name", layout: placement }] },
    { sectionKey: "phones", title: "Phones", repeat: { groupDefinitionId: phones, minOccurrences: 1, maxOccurrences: 3, allowAdd: true, allowRemove: true, allowReorder: true, parentGroupDefinitionId: people }, elements: [{ kind: "field", fieldDefinitionId: numberId, control: "text", label: "Number", required: true, layout: placement }] },
  ],
});

const P1 = "0199a2b3-c4d5-7e6f-8123-0000000000a1";
const P2 = "0199a2b3-c4d5-7e6f-8123-0000000000a2";
const T1 = "0199a2b3-c4d5-7e6f-8123-0000000000b1";
const T2 = "0199a2b3-c4d5-7e6f-8123-0000000000b2";

const stored = (): GroupValueMap =>
  toGroupValueMap(
    [
      { fieldKey: "person_name", stringValue: "Ada", formRecordGroupId: P1 },
      { fieldKey: "person_name", stringValue: "Bo", formRecordGroupId: P2 },
      { fieldKey: "phone_number", stringValue: "111", formRecordGroupId: T1 },
      { fieldKey: "phone_number", stringValue: "333", formRecordGroupId: T2 },
    ],
    [
      { groupKey: "people", occurrences: [{ formRecordGroupId: P1 }, { formRecordGroupId: P2 }] },
      { groupKey: "phones", occurrences: [{ formRecordGroupId: T1, parentFormRecordGroupId: P1 }, { formRecordGroupId: T2, parentFormRecordGroupId: P2 }] },
    ],
  );

describe("nested repeating sections", () => {
  it("places stored nested entries under their parent entry, never at the record level", () => {
    const groups = stored();
    expect(Object.keys(groups)).toEqual(["people"]);
    expect(groups.people!.map((entry) => entry.values.person_name)).toEqual(["Ada", "Bo"]);
    expect(groups.people![0]!.children!.phones!.map((entry) => entry.values.phone_number)).toEqual(["111"]);
    expect(groups.people![1]!.children!.phones!.map((entry) => entry.values.phone_number)).toEqual(["333"]);
  });

  it("sends nested entry lists inside their parent entry, and omits a nested list that was never loaded", () => {
    const groups = stored();
    groups.people![0]!.values.person_name = "Ada";
    const unloaded = { ...groups.people![1]! };
    delete unloaded.children;
    groups.people![1] = unloaded;
    const payload = groupPayload(layout, fields, {}, groups, infos);
    expect(payload).toHaveLength(1);
    expect(payload[0]!.occurrences[0]!.groups).toEqual([{ groupKey: "phones", occurrences: [{ formRecordGroupId: T1, values: { phone_number: "111" } }] }]);
    expect(payload[0]!.occurrences[1]!.groups).toBeUndefined();
  });

  it("starts a new parent entry with the nested section's minimum and validates nested entries under their full path", () => {
    const created = initialGroups(layout, fields, infos);
    expect(created.people).toEqual([]);
    const errors = validateGroups(layout, fields, {}, { people: [{ formRecordGroupId: null, clientKey: "n1", values: { person_name: "Ada" }, children: { phones: [] } }, { formRecordGroupId: null, clientKey: "n2", values: { person_name: "Bo" }, children: { phones: [{ formRecordGroupId: null, clientKey: "n3", values: {} }] } }] }, infos);
    expect(Object.keys(errors).sort()).toEqual(["people[1].phones", "people[2].phones[1].phone_number"]);
  });

  it("renders a nested section inside each parent entry and adds a parent entry with its minimum nested entries", () => {
    let current: GroupValueMap = stored();
    const view = render(<FormRenderer layout={layout} fields={fields} values={{}} groups={current} groupInfos={infos} onGroupsChange={(next) => (current = next)} breakpoint="desktop" />);
    const entries = view.container.querySelectorAll("[data-repeating-section='people'] > ol > li");
    expect(entries).toHaveLength(2);
    expect(within(entries[0] as HTMLElement).getByDisplayValue("111")).toBeTruthy();
    expect(within(entries[1] as HTMLElement).getByDisplayValue("333")).toBeTruthy();
    expect(view.container.querySelectorAll("[data-repeating-section='phones']")).toHaveLength(2);
    expect(view.container.querySelector("[data-repeating-section='phones'][data-nesting-path='people[1].']")).toBeTruthy();

    // Editing a nested value changes only that nested entry.
    fireEvent.change(within(entries[1] as HTMLElement).getByDisplayValue("333"), { target: { value: "334" } });
    expect(current.people![1]!.children!.phones![0]!.values.phone_number).toBe("334");
    expect(current.people![0]!.children!.phones![0]!.values.phone_number).toBe("111");

    fireEvent.click(screen.getAllByRole("button").find((button) => button.textContent?.includes("People"))!);
    expect(current.people).toHaveLength(3);
    expect(current.people![2]!.children!.phones).toHaveLength(1);
  });

  it("evaluates a nested entry's rules on its parent entry's values, as the server does (C16-AIR-15)", () => {
    // Phones are required only for a person named Ada: the rule in the nested section reads the parent section's field.
    const ruled: FormLayout = formLayoutSchema.parse({
      ...layout,
      sections: [
        layout.sections[0],
        { ...layout.sections[1], elements: [{ kind: "field", fieldDefinitionId: numberId, control: "text", label: "Number", requiredWhen: { op: "equals", fieldDefinitionId: nameId, value: "Ada" }, layout: placement }] },
      ],
    });
    const groups: GroupValueMap = {
      people: [
        { formRecordGroupId: null, clientKey: "a", values: { person_name: "Ada" }, children: { phones: [{ formRecordGroupId: null, clientKey: "a1", values: {} }] } },
        { formRecordGroupId: null, clientKey: "b", values: { person_name: "Bo" }, children: { phones: [{ formRecordGroupId: null, clientKey: "b1", values: {} }] } },
      ],
    };
    expect(Object.keys(validateGroups(ruled, fields, {}, groups, infos))).toEqual(["people[1].phones[1].phone_number"]);
  });
});
