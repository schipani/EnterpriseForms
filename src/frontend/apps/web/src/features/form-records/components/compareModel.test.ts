import type { RecordProjectionResponse } from "@enterpriseforms/api-client";
import { describe, expect, it } from "vitest";
import { compareDocuments, compareRows, parseRecordCompareSearch } from "./compareModel";

/** Phase C16 FR-C6-06: values are matched by field and stable entry id, never by position; both sides come from the server. */
function side(values: Array<{ field: string; value: string; entry?: string; encrypted?: boolean }>, groups: Array<{ id: string; order: number }> = [], documents: Array<{ id: string; version: number }> = []): RecordProjectionResponse {
  return {
    record: {
      values: values.map((v) => ({ fieldDefinitionId: v.field, fieldKey: v.field, stringValue: v.value, formRecordGroupId: v.entry ?? null, applicationEncrypted: v.encrypted ?? false })),
      groups: [{ groupDefinitionId: "g", groupKey: "witnesses", occurrences: groups.map((g) => ({ formRecordGroupId: g.id, groupSortOrder: g.order })) }],
    },
    fields: [
      { fieldDefinitionId: "title", fieldKey: "title", fieldDisplayName: "Title", fieldDataType: "String", options: [] },
      { fieldDefinitionId: "secret", fieldKey: "secret", fieldDisplayName: "Secret", fieldDataType: "String", options: [] },
      { fieldDefinitionId: "name", fieldKey: "name", fieldDisplayName: "Name", fieldDataType: "String", options: [], groupDefinitionId: "g" },
    ],
    documents: documents.map((d) => ({ fileAttachmentId: d.id, originalFileName: `${d.id}.pdf`, currentVersionNumber: d.version })),
    layoutVersion: { layoutJson: JSON.stringify({ sections: [{ sectionKey: "main", title: "Case", elements: [{ fieldDefinitionId: "title" }, { fieldDefinitionId: "secret" }] }, { sectionKey: "w", title: "Witnesses", repeat: { groupDefinitionId: "g" }, elements: [{ fieldDefinitionId: "name" }] }] }) },
  } as unknown as RecordProjectionResponse;
}

describe("record version comparison (Phase C16)", () => {
  it("matches values by field and stable entry id and marks differences", () => {
    const left = side([{ field: "title", value: "Old" }, { field: "secret", value: "S1", encrypted: true }, { field: "name", value: "Ann", entry: "e1" }], [{ id: "e1", order: 0 }]);
    const right = side([{ field: "title", value: "New" }, { field: "secret", value: "S1", encrypted: true }, { field: "name", value: "Bob", entry: "e2" }, { field: "name", value: "Ann", entry: "e1" }], [{ id: "e2", order: 0 }, { id: "e1", order: 1 }]);
    const rows = compareRows(left, right);
    expect(rows.map((r) => [r.label, r.left, r.right, r.changed])).toEqual([
      ["Title", "Old", "New", true],
      ["Secret", "S1", "S1", false],
      ["Name", "Empty", "Bob", true],
      ["Name", "Ann", "Ann", false], // the same entry, though it moved: matched by id, not by position
    ]);
    expect(rows[1]!.leftEncrypted && rows[1]!.rightEncrypted).toBe(true);
    expect(rows[2]!.sectionLabel).toBe("Witnesses");
  });

  it("compares documents by identity and version", () => {
    const rows = compareDocuments(side([], [], [{ id: "a", version: 1 }, { id: "b", version: 1 }]), side([], [], [{ id: "a", version: 2 }, { id: "c", version: 1 }]));
    expect(rows.map((r) => [r.fileAttachmentId, r.leftVersion, r.rightVersion, r.changed])).toEqual([
      ["a", 1, 2, true],
      ["b", 1, null, true],
      ["c", null, 1, true],
    ]);
  });

  it("accepts only positive version numbers in the URL", () => {
    expect(parseRecordCompareSearch({ from: "2", to: 5 })).toEqual({ from: 2, to: 5 });
    expect(parseRecordCompareSearch({ from: "0", to: "x" })).toEqual({ from: undefined, to: undefined });
  });
});
