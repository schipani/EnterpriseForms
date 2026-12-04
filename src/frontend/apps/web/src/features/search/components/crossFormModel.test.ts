import { describe, expect, it } from "vitest";
import type { CrossFormSearchCapabilities } from "../api/crossFormSearchApi";
import { newCrossFormDraft, toCrossFormSearchRequest, validateCrossFormDraft } from "./crossFormModel";

const capabilities: CrossFormSearchCapabilities = {
  available: true,
  unavailableReasonCode: null,
  minimumTextLength: 3,
  maximumTextLength: 200,
  concepts: [
    { fieldConceptId: "c-email", conceptDisplayName: "Email address", conceptDataType: "String", operators: ["equals", "startsWith", "contains"] },
    { fieldConceptId: "c-born", conceptDisplayName: "Date of birth", conceptDataType: "DateTime", operators: ["before", "after", "between"] },
  ],
};
const filters = { recordStatus: "Submitted", includeArchived: false, includeChildren: true, sortBy: "modifiedOn", sortDirection: "desc", pageSize: 25 };

describe("search across forms model (Phase C16)", () => {
  it("all text fields: needs the minimum length and sends only the text and the filters", () => {
    const draft = { ...newCrossFormDraft(), text: "ab" };
    expect(Object.keys(validateCrossFormDraft(draft, capabilities))).toEqual(["value"]);
    const ready = { ...draft, text: "abc" };
    expect(validateCrossFormDraft(ready, capabilities)).toEqual({});
    expect(toCrossFormSearchRequest(ready, capabilities, filters)).toEqual({ searchMode: "FreeText", text: "abc", recordStatus: "Submitted", includeChildren: true, sortBy: "modifiedOn", sortDirection: "desc", pageSize: 25 });
  });

  it("concept: requires a concept and a typed condition; a date-time value goes on the wire as a UTC instant", () => {
    const none = { ...newCrossFormDraft(), mode: "Concept" as const };
    expect(validateCrossFormDraft(none, capabilities)).toEqual({ concept: "missing" });
    const between = { ...none, fieldConceptId: "c-born", condition: { ...none.condition, operator: "between", lowerBound: "2000-01-01T00:00", upperBound: "1990-01-01T00:00" } };
    expect(validateCrossFormDraft(between, capabilities).upperBound).toBeDefined();
    const ok = { ...between, condition: { ...between.condition, upperBound: "2001-01-01T00:00" } };
    expect(validateCrossFormDraft(ok, capabilities)).toEqual({});
    const request = toCrossFormSearchRequest(ok, capabilities, { pageSize: 10 });
    expect(request).toMatchObject({ searchMode: "Concept", fieldConceptId: "c-born", operator: "between", pageSize: 10 });
    expect(request.lowerBound).toMatch(/Z$/);
    expect(request).not.toHaveProperty("value");
  });
});
