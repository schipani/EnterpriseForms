import { formLayoutSchema, type FieldElement, type FormLayout } from "@enterpriseforms/form-renderer";
import { fireEvent, render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { ResizeHandle } from "./DesignerCanvas";
import { moveToCell, moveToNewRow, scopeChangeOf } from "./gridEdits";
import { elementKey, groupDepth, nestingParentCandidates } from "./layoutEdits";

/** Phase C16 designer: nesting depth, cross-scope moves (only after the server agreed) and the resize handle's keyboard path. */

const people = "0199a2b3-c4d5-7e6f-8123-000000000001";
const phones = "0199a2b3-c4d5-7e6f-8123-000000000002";
const notes = "0199a2b3-c4d5-7e6f-8123-000000000003";
const id = (n: number) => `0199a2b3-c4d5-7e6f-8123-0000000001${String(n).padStart(2, "0")}`;
const field = (n: number): FieldElement => ({ kind: "field", fieldDefinitionId: id(n), control: "text", label: `F${n}`, required: false, layout: { columnSpan: 2, startOnNewRow: false } });
const repeat = (groupDefinitionId: string, parentGroupDefinitionId?: string) => ({ groupDefinitionId, minOccurrences: 0, maxOccurrences: 5, allowAdd: true, allowRemove: true, allowReorder: true, ...(parentGroupDefinitionId ? { parentGroupDefinitionId } : {}) });

const layout: FormLayout = formLayoutSchema.parse({
  layoutSchemaVersion: 2,
  title: "t",
  sections: [
    { sectionKey: "main", title: "Main", elements: [field(1)] },
    { sectionKey: "people", title: "People", repeat: repeat(people), elements: [field(2)] },
    { sectionKey: "phones", title: "Phones", repeat: repeat(phones, people), elements: [field(3)] },
    { sectionKey: "notes", title: "Notes", repeat: repeat(notes, phones), elements: [] },
    { sectionKey: "empty", title: "Empty", elements: [] },
  ],
});

describe("nested repeating sections in the designer", () => {
  it("measures depth through the parent chain and offers only parents with room for one more level", () => {
    expect(groupDepth(layout, people)).toBe(1);
    expect(groupDepth(layout, phones)).toBe(2);
    expect(groupDepth(layout, notes)).toBe(3);
    // A new repeating section (the empty one) may nest inside people or phones, never inside notes (a fourth level).
    expect(nestingParentCandidates(layout, 4).map((section) => section.sectionKey)).toEqual(["people", "phones"]);
  });

  it("keeps the parent link when the layout is serialized", () => {
    expect(formLayoutSchema.parse(JSON.parse(JSON.stringify(layout))).sections[2]!.repeat!.parentGroupDefinitionId).toBe(people);
  });
});

describe("cross-scope moves", () => {
  const key = (n: number) => elementKey(field(n));

  it("names the field and its target group only when a move crosses scopes", () => {
    expect(scopeChangeOf(layout, key(1), 1)).toEqual({ fieldDefinitionId: id(1), targetGroupDefinitionId: people });
    expect(scopeChangeOf(layout, key(2), 0)).toEqual({ fieldDefinitionId: id(2), targetGroupDefinitionId: null });
    expect(scopeChangeOf(layout, key(1), 4)).toBeNull(); // same scope: an ordinary move
  });

  it("refuses the layout move until the server has changed the field's group", () => {
    const refused = moveToNewRow(layout, key(1), 1);
    expect(refused.ok).toBe(false);
    expect(refused.ok ? null : refused.reason).toBe("different-scope");
    const approved = moveToNewRow(layout, key(1), 1, false, true);
    expect(approved.ok).toBe(true);
    if (approved.ok) {
      expect(approved.layout.sections[0]!.elements).toHaveLength(0);
      expect(approved.layout.sections[1]!.elements.map((element) => element.kind === "field" && element.fieldDefinitionId)).toEqual([id(2), id(1)]);
    }
    expect(moveToCell(layout, key(3), 0, 2, 1, true).ok).toBe(true); // out of a nested section to the record level
  });
});

describe("resize handle", () => {
  it("is a slider whose arrow keys, Home and End change the width within the room of the row", () => {
    const onResize = vi.fn();
    render(<ResizeHandle label="Given name" span={2} max={3} column={1} rtl={false} onResize={onResize} />);
    const handle = screen.getByRole("slider", { name: "Width of Given name" });
    expect(handle.getAttribute("aria-valuenow")).toBe("2");
    expect(handle.getAttribute("aria-valuemax")).toBe("3");
    expect(handle.getAttribute("aria-valuetext")).toBe("2 of 4 columns");
    fireEvent.keyDown(handle, { key: "ArrowRight" });
    fireEvent.keyDown(handle, { key: "ArrowLeft" });
    fireEvent.keyDown(handle, { key: "End" });
    fireEvent.keyDown(handle, { key: "Home" });
    expect(onResize.mock.calls.map((call) => call[0])).toEqual([3, 1, 3, 1]);
  });

  it("follows the inline direction in a right-to-left canvas and never exceeds the room", () => {
    const onResize = vi.fn();
    render(<ResizeHandle label="Nom" span={3} max={3} column={1} rtl onResize={onResize} />);
    const handle = screen.getByRole("slider");
    fireEvent.keyDown(handle, { key: "ArrowRight" }); // narrower in RTL
    fireEvent.keyDown(handle, { key: "ArrowLeft" }); // wider, but no room: nothing
    expect(onResize.mock.calls.map((call) => call[0])).toEqual([2]);
  });
});
