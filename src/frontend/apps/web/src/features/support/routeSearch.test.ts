import { describe, expect, it } from "vitest";
import { isDegradedFailure, parseConflictSearch, parseUnavailableSearch, unavailableVariant } from "./routeSearch";

describe("support route search (PG-062, PG-063)", () => {
  it("keeps only a stable code and a safe correlation token", () => {
    expect(parseUnavailableSearch({ code: "RECORD_QUARANTINED", correlation: "0a1b-2c3d" })).toEqual({ code: "RECORD_QUARANTINED", correlation: "0a1b-2c3d" });
    // Free text, markup or lower-case codes never reach the page.
    expect(parseUnavailableSearch({ code: "<script>", correlation: "has spaces and <b>" })).toEqual({});
    expect(parseUnavailableSearch({ code: "lower_case" })).toEqual({});
  });

  it("accepts only a record identifier for the conflict page", () => {
    expect(parseConflictSearch({ record: "0199a2b3-c4d5-7e6f-8123-456789abcdef" })).toEqual({ record: "0199a2b3-c4d5-7e6f-8123-456789abcdef" });
    expect(parseConflictSearch({ record: "../../etc" })).toEqual({});
  });

  it("explains quarantines, an Authority catching up and outages differently", () => {
    expect(unavailableVariant("INTEGRITY_QUARANTINE")).toBe("quarantine");
    expect(unavailableVariant("SEARCH_INDEX_QUARANTINED")).toBe("quarantine");
    expect(unavailableVariant("AUTHORITY_NOT_READY")).toBe("catchingUp");
    expect(unavailableVariant(undefined)).toBe("degraded");
    expect(isDegradedFailure({ kind: "unavailable", code: "X" })).toBe(true);
    expect(isDegradedFailure({ kind: "conflict", code: "RECORD_QUARANTINED" })).toBe(true);
    expect(isDegradedFailure({ kind: "validation", code: "VALIDATION_FAILED" })).toBe(false);
  });
});
