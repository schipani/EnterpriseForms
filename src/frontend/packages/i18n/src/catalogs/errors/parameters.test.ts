import { describe, expect, it } from "vitest";
import { en } from "./en";
import { REASON_PARAMETER_TYPES } from "./parameters";

/**
 * C-235: a reason's `count` reaches the plural rendering as a number only when its message is a plural entry (`pluralCount`), so
 * plural selection works for grouped numbers; every other numeric parameter is formatted (grouped) before insertion. Both
 * directions are enforced: a plural reason declares `count` as `pluralCount`, and `pluralCount` is used by plural reasons only.
 */
describe("plural reason counts (C-235)", () => {
  const reasons = Object.entries(en).filter(([key]) => key.startsWith("errors.reason."));

  it("every plural reason message declares its count as pluralCount", () => {
    const plural = reasons.filter(([, message]) => typeof message !== "string").map(([key]) => key.slice("errors.reason.".length));
    expect(plural.length).toBeGreaterThan(0);
    for (const reason of plural) {
      expect(REASON_PARAMETER_TYPES[reason]?.["count"], reason).toBe("pluralCount");
    }
  });

  it("pluralCount is declared only for plural reason messages", () => {
    for (const [reason, parameters] of Object.entries(REASON_PARAMETER_TYPES)) {
      for (const [name, type] of Object.entries(parameters)) {
        if (type === "pluralCount") {
          expect(name, reason).toBe("count");
          expect(typeof (en as Record<string, unknown>)[`errors.reason.${reason}`], reason).toBe("object");
        }
      }
    }
  });
});
