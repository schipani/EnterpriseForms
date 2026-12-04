import type { RestorePreviewResponse } from "@enterpriseforms/api-client";
import { describe, expect, it } from "vitest";
import { changedSections, exclusions, fieldGroups, initialSelection, restorableDocuments, selectionIsEmpty, selectionOffered, selectionPayload, toggled } from "./restoreModel";

/** Phase C16 FR-C6-02 / FR-C6-05: the selection a restore sends; the server validates it again and restores only the selection. */
function preview(partial: Partial<RestorePreviewResponse> = {}): RestorePreviewResponse {
  return {
    blockedReasonCode: null,
    fields: [
      { fieldKey: "title", sectionPath: null, change: "Changed" },
      { fieldKey: "notes", sectionPath: null, change: "Unchanged" },
      { fieldKey: "code", sectionPath: null, change: "Cleared" },
      { fieldKey: "witnesses[1].name", sectionPath: "witnesses[1]", change: "Changed" },
    ],
    sections: [
      { groupKey: "witnesses", currentEntryCount: 2, restoredEntryCount: 2, newEntryCount: 1, removedEntryCount: 1, entries: [{ formRecordGroupId: "e1", position: 1, change: "Added" }, { formRecordGroupId: "e2", position: 2, change: "Changed" }] },
      { groupKey: "vehicles", currentEntryCount: 1, restoredEntryCount: 1, newEntryCount: 0, removedEntryCount: 0, entries: [{ formRecordGroupId: "v1", position: 1, change: "Unchanged" }] },
    ],
    documents: [
      { fileAttachmentId: "d1", change: "Replaced", restorable: true, blockedCode: null },
      { fileAttachmentId: "d2", change: "Readded", restorable: false, blockedCode: "DOCUMENT_NOT_SCANNED_CLEAN" },
      { fileAttachmentId: "d3", change: "Unchanged", restorable: false, blockedCode: null },
    ],
    unchangedDocumentCount: 2,
    formHasRelatedRecords: false,
    ...partial,
  } as unknown as RestorePreviewResponse;
}

describe("restore selection (Phase C16)", () => {
  it("selects every change and every restorable document at first", () => {
    const selection = initialSelection(preview());
    expect(selection).toEqual({ fieldKeys: ["title", "code"], groupKeys: ["witnesses"], excludedEntryIds: [], documentIds: ["d1"] });
    expect(changedSections(preview()).map((s) => s.groupKey)).toEqual(["witnesses"]);
    expect(restorableDocuments(preview()).map((d) => d.fileAttachmentId)).toEqual(["d1"]);
  });

  it("sends nothing extra for the whole version without documents, and an explicit selection otherwise", () => {
    const data = preview();
    expect(selectionPayload({ ...initialSelection(data), documentIds: [] }, data)).toBeNull();
    expect(selectionPayload(initialSelection(data), data)).toEqual({ fieldKeys: ["code", "title"], groupKeys: ["witnesses"], groupEntryIds: null, excludedFieldKeys: null, documentIds: ["d1"] });
    const withoutTitle = { ...initialSelection(data), fieldKeys: toggled(["title", "code"], "title", false), documentIds: [] };
    expect(selectionPayload(withoutTitle, data)?.fieldKeys).toEqual(["code"]);
  });

  it("restores the remaining entries of a section when one entry is left out", () => {
    const data = preview();
    const payload = selectionPayload({ ...initialSelection(data), excludedEntryIds: ["e1"] }, data);
    expect(payload?.groupEntryIds).toEqual(["e2"]);
  });

  it("knows an empty selection and when the selection is offered", () => {
    expect(selectionIsEmpty({ fieldKeys: [], groupKeys: [], excludedEntryIds: [], documentIds: [] })).toBe(true);
    expect(selectionOffered(preview())).toBe(true);
    expect(selectionOffered(preview({ blockedReasonCode: "RECORD_NOT_EDITABLE" }))).toBe(false);
    // A version whose values are the same can still restore a document.
    expect(selectionOffered(preview({ fields: [], sections: [] }))).toBe(true);
    expect(selectionOffered(preview({ fields: [], sections: [], documents: [] }))).toBe(false);
  });

  it("says documents are chosen above when some can be restored", () => {
    expect(exclusions(preview())[0]).toMatch(/only when selected/);
    expect(exclusions(preview({ documents: [] }))[0]).toContain("2 current documents stay");
  });
});

describe("restore field groups (Phase C16)", () => {
  it("groups changed top-level fields by the form's sections and keeps fields no longer placed apart", () => {
    const layout = {
      sections: [
        { sectionKey: "main", title: "Case", elements: [{ fieldDefinitionId: "f-title" }, { fieldDefinitionId: "f-notes" }] },
        { sectionKey: "people", title: "Witnesses", repeat: {}, elements: [{ fieldDefinitionId: "f-name" }] },
      ],
    };
    const fields = [
      { fieldDefinitionId: "f-title", fieldKey: "title" },
      { fieldDefinitionId: "f-notes", fieldKey: "notes" },
      { fieldDefinitionId: "f-code", fieldKey: "code" },
    ];
    expect(fieldGroups(layout, fields, preview())).toEqual([
      { sectionKey: "main", title: "Case", fieldKeys: ["title"] },
      { sectionKey: null, title: "", fieldKeys: ["code"] },
    ]);
  });
});
