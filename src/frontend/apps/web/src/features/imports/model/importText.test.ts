import { describe, expect, it } from "vitest";
import { importCodeText, importIssueText, importRetentionText } from "./importText";

describe("importIssueText duplicate yields (fourth AI review F5)", () => {
  it("says the other import may not have finished or may not have confirmed its results", () => {
    const text = importIssueText("IMPORT_DUPLICATE_IN_ACTIVE_IMPORT");
    expect(text).toMatch(/has not finished, or whose results are not yet confirmed/);
    expect(text).toMatch(/once the other import has finished and its results are confirmed/);
  });

  it("routes a key held by an import whose results will not be confirmed automatically to a security administrator", () => {
    const text = importIssueText("IMPORT_DUPLICATE_HELD_BY_STOPPED_IMPORT");
    expect(text).toMatch(/will not be confirmed automatically/);
    expect(text).toMatch(/Ask a security administrator/);
    expect(text).not.toMatch(/after the other import ends/);
    // Fifth AI review F5-1: the importer learns only that the other import's results could not be verified, never that another import
    // failed a security verification or had a security incident.
    expect(text).toMatch(/its results could not be verified/);
    expect(text).not.toMatch(/security verification/);
    expect(text).not.toMatch(/incident/);
  });
});

describe("importCodeText cancellation refusal (eighth AI review 5)", () => {
  it("says that nothing was cancelled and that the approval expires by itself, not that the import does not exist", () => {
    const text = importCodeText("IMPORT_CANCEL_REFUSED");
    expect(text).toMatch(/Nothing was cancelled/);
    expect(text).toMatch(/expires by itself/);
    expect(text).not.toMatch(/does not exist/);
  });
});

describe("importRetentionText (final AI review F4)", () => {
  it("says the artifacts of an import that ended through the expiry were deleted at once", () => {
    expect(importRetentionText({ stateReasonCode: "IMPORT_EXPIRED", lastErrorCode: "IMPORT_EXPIRED" })).toMatch(/deleted when the import's approval expired/);
    expect(importRetentionText({ stateReasonCode: "CONTENT_HEAD_QUARANTINED", lastErrorCode: "IMPORT_EXPIRED" })).toMatch(/deleted when the import's approval expired/);
    expect(importRetentionText({ stateReasonCode: null, lastErrorCode: null })).toMatch(/7 days after the import ended/);
  });
});
