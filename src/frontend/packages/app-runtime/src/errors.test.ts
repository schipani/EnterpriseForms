import { errorText, resetLanguageSource, setLanguageSource, type LanguageSource } from "@enterpriseforms/i18n";
import { UPLOAD_ERROR_KINDS, uploadFailureText } from "@enterpriseforms/upload-manager";
import { CLIENT_ERROR_CODES, OperationError, type ProblemDetails } from "@enterpriseforms/work-queue";
import { afterEach, describe, expect, it } from "vitest";
import { detailLangProps, errorReasonText, presentError } from "./errors";

const fixed = (language: string): LanguageSource => ({ getLanguage: () => language, subscribe: () => () => undefined });

function failure(status: number, errorCode: string, problem?: ProblemDetails): OperationError {
  return new OperationError({ type: "failed", operationId: "op", status, errorCode, retryable: false, ...(problem ? { problem } : {}), correlationId: "corr-1" });
}

afterEach(() => resetLanguageSource());

describe("presentError (Phase C14 §3.3)", () => {
  it("renders the code's title from the catalog in the interface language, never the server's English title", () => {
    setLanguageSource(fixed("en"));
    expect(presentError(failure(403, "FORBIDDEN")).title).toBe("You do not have permission for this action");
    setLanguageSource(fixed("fr-CA"));
    const presented = presentError(failure(403, "FORBIDDEN", { title: "FORBIDDEN", detail: "The caller lacks records.read" }));
    expect(presented.title).toBe(errorText.textIn("fr")("errors.code.FORBIDDEN"));
    expect(presented).toMatchObject({ code: "FORBIDDEN", kind: "access-denied", correlationId: "corr-1", detail: "" });
  });

  it("never shows the server's English detail for a catalogued code; an uncatalogued code falls back to it, marked lang=en", () => {
    setLanguageSource(fixed("fr"));
    const catalogued = presentError(failure(422, "VALIDATION_FAILED", { title: "VALIDATION_FAILED", detail: "the label exceeds 200 characters", field_keys: ["name", 3 as unknown as string] }));
    expect(catalogued).toMatchObject({ detail: "", detailLanguage: undefined, reasonText: undefined, fieldKeys: ["name"] });
    const future = presentError(failure(422, "SOME_FUTURE_CODE", { title: "SOME_FUTURE_CODE", detail: "diagnostic text" }));
    expect(future).toMatchObject({ detail: "diagnostic text", detailLanguage: "en" });
    expect(future.title).toBe(errorText.textIn("fr")("errors.generic.unknownCode", { code: "SOME_FUTURE_CODE" }));
    expect(detailLangProps(future)).toEqual({ lang: "en" });
    expect(detailLangProps(catalogued)).toEqual({});
    expect(presentError(failure(503, "SOME_FUTURE_CODE")).title).toBe(errorText.textIn("fr")("errors.generic.unavailable"));
  });

  it("renders a catalogued reason with typed parameters: numbers and decimals formatted, a dropped parameter as a dash", () => {
    setLanguageSource({ ...fixed("fr"), formatNumber: (value) => String(value).replace(".", ",") });
    const count = presentError(failure(422, "GROUP_OCCURRENCE_COUNT", { title: "GROUP_OCCURRENCE_COUNT", detail: "English", reason: "ENTRY_COUNT_OUT_OF_RANGE", reason_parameters: { groupKey: "addresses", minEntries: 1, maxEntries: 5, givenEntries: 7 } }));
    expect(count.reasonText).toBe(errorText.textIn("fr")("errors.reason.GROUP_OCCURRENCE_COUNT.ENTRY_COUNT_OUT_OF_RANGE", { groupKey: "addresses", minEntries: 1, maxEntries: 5, givenEntries: 7 }));
    expect(count).toMatchObject({ detail: count.reasonText, detailLanguage: undefined, reason: "ENTRY_COUNT_OUT_OF_RANGE" });
    const range = presentError(failure(422, "VALIDATION_FAILED", { title: "VALIDATION_FAILED", reason: "NUMBER_OUT_OF_RANGE", reason_parameters: { fieldKey: "amount", minimum: "0.5" } }));
    expect(range.reasonText).toContain("0,5");
    expect(range.reasonText).toContain("—");
    expect(range.reasonText).not.toContain("{maximum}");
  });

  it("shows a code parameter by its catalogued name (a contrast pair) and formats decimal ratios", () => {
    setLanguageSource({ ...fixed("fr"), formatNumber: (value) => String(value).replace(".", ",") });
    const contrast = presentError(failure(422, "THEME_CONTRAST_FAILED", { title: "THEME_CONTRAST_FAILED", reason: "CONTRAST_PAIR_BELOW_MINIMUM", reason_parameters: { pairKey: "primaryButtonText", ratio: "2.9", required: "4.5", failedPairCount: 2 } }));
    expect(contrast.reasonText).toContain(errorText.textIn("fr")("errors.parameter.pairKey.primaryButtonText"));
    expect(contrast.reasonText).toContain("2,9");
    expect(contrast.reasonText).toContain("4,5");
    const unknownPair = presentError(failure(422, "THEME_CONTRAST_FAILED", { title: "THEME_CONTRAST_FAILED", reason: "CONTRAST_PAIR_BELOW_MINIMUM", reason_parameters: { pairKey: "futurePair", ratio: "1", required: "3", failedPairCount: 1 } }));
    expect(unknownPair.reasonText).toContain("futurePair");
  });

  it("renders the owned-record count of OWNS_RECORDS with plural forms in Canadian English and French (C-235)", () => {
    const owns = (count: number) =>
      presentError(failure(409, "OWNS_RECORDS", { title: "OWNS_RECORDS", detail: "the person directly owns 9 active record(s); transfer their ownership before disabling the membership", reason: "OWNS_ACTIVE_RECORDS", reason_parameters: { count } }));
    setLanguageSource(fixed("en-CA"));
    expect(owns(1).reasonText).toBe("The person directly owns 1 active record; transfer its ownership before disabling the membership");
    expect(owns(3).reasonText).toBe("The person directly owns 3 active records; transfer their ownership before disabling the membership");
    expect(owns(3)).toMatchObject({ title: "The person still owns records", detail: owns(3).reasonText, detailLanguage: undefined, reasonParameters: { count: 3 } });
    expect(owns(3).reasonText).not.toContain("9"); // the server's English detail is never shown
    // A grouped count still selects the plural form (the plural rendering formats it, after selection).
    setLanguageSource({ ...fixed("fr-CA"), formatNumber: (value) => value.toLocaleString("fr-CA") });
    expect(owns(1).reasonText).toBe("La personne est directement propriétaire de 1 fiche active ; transférez-en la propriété avant de désactiver l'adhésion");
    expect(owns(1234).reasonText).toBe(`La personne est directement propriétaire de ${(1234).toLocaleString("fr-CA")} fiches actives ; transférez-en la propriété avant de désactiver l'adhésion`);
    // French treats 0 as singular (CLDR `one`); the server never sends 0 today, but the rendering is correct if it did.
    expect(owns(0).reasonText).toBe("La personne est directement propriétaire de 0 fiche active ; transférez-en la propriété avant de désactiver l'adhésion");
    // Without the structured count (an older Authority, or an idempotent retry of a rejected command), only the code's title shows.
    const plain = presentError(failure(409, "OWNS_RECORDS", { title: "OWNS_RECORDS", detail: "the person directly owns 2 active record(s)" }));
    expect(plain).toMatchObject({ title: errorText.textIn("fr")("errors.code.OWNS_RECORDS"), detail: "", reasonText: undefined });
  });

  it("formats numeric parameters of plain-string messages with grouping; only a pluralCount stays a raw number (C-235)", () => {
    setLanguageSource({ ...fixed("en-CA"), formatNumber: (value) => value.toLocaleString("en-CA") });
    const text = errorReasonText("GROUP_OCCURRENCE_COUNT", "ENTRY_COUNT_OUT_OF_RANGE", { groupKey: "addresses", minEntries: 1, maxEntries: 1234, givenEntries: 2000 });
    expect(text).toContain("1,234");
    expect(text).toContain("2,000");
    expect(errorReasonText("OWNS_RECORDS", "OWNS_ACTIVE_RECORDS", { count: 2500 })).toBe("The person directly owns 2,500 active records; transfer their ownership before disabling the membership");
  });

  it("formats an instant parameter as a date and time with the shared formatter (Phase C15 lockout end)", () => {
    setLanguageSource({ ...fixed("en-CA"), formatInstant: (value) => `formatted:${value}` });
    expect(errorReasonText("RECORD_CHALLENGE_LOCKED", "RECORD_CHALLENGE_LOCKED_UNTIL", { lockedOutUntil: "2026-12-03T15:30:00Z" })).toBe("Too many passphrase attempts; try again after formatted:2026-12-03T15:30:00Z");
    // A value that is not an instant is not passed to the formatter.
    expect(errorReasonText("RECORD_CHALLENGE_LOCKED", "RECORD_CHALLENGE_LOCKED_UNTIL", { lockedOutUntil: "soon" })).toBe("Too many passphrase attempts; try again after soon");
  });

  it("explains a closed gate by its reason (AUTHORITY_NOT_READY, C-235) and never shows the server's detail", () => {
    setLanguageSource(fixed("fr-CA"));
    const archive = presentError(failure(503, "AUTHORITY_NOT_READY", { title: "AUTHORITY_NOT_READY", detail: "the authorization authority is unavailable; try again shortly", reason: "AWAITING_ARCHIVE" }));
    expect(archive).toMatchObject({ kind: "unavailable", title: errorText.textIn("fr")("errors.code.AUTHORITY_NOT_READY"), reasonText: errorText.textIn("fr")("errors.reason.AUTHORITY_NOT_READY.AWAITING_ARCHIVE") });
    expect(archive.detail).not.toContain("authorization authority");
  });

  it("names a list filter by its display name (FILTER_VALUE_INVALID)", () => {
    setLanguageSource(fixed("fr"));
    const filter = presentError(failure(400, "INVALID_REQUEST", { title: "INVALID_REQUEST", reason: "FILTER_VALUE_INVALID", reason_parameters: { filter: "recordStatus" } }));
    expect(filter.reasonText).toContain(errorText.textIn("fr")("errors.parameter.filter.recordStatus"));
    expect(filter.reasonText).not.toContain("recordStatus");
  });

  it("an unknown reason leaves the code's title alone; malformed reasons and parameters are dropped", () => {
    setLanguageSource(fixed("en"));
    const unknown = presentError(failure(422, "VALIDATION_FAILED", { title: "VALIDATION_FAILED", detail: "diagnostic", reason: "NOT_A_KNOWN_REASON", reason_parameters: { maxLength: 200 } }));
    expect(unknown).toMatchObject({ reason: "NOT_A_KNOWN_REASON", reasonParameters: { maxLength: 200 }, detail: "", reasonText: undefined });
    expect(errorReasonText("VALIDATION_FAILED", "NOT_A_KNOWN_REASON")).toBeUndefined();
    expect(errorReasonText("not a code", "X")).toBeUndefined();
    const malformed = presentError(failure(422, "VALIDATION_FAILED", { title: "VALIDATION_FAILED", reason: "<b>x</b>", reason_parameters: { "bad name": "x", ok: "y", nested: {} as unknown as string } }));
    expect(malformed.reason).toBeUndefined();
    expect(malformed.reasonParameters).toEqual({ ok: "y" });
  });

  it("client transport kinds render from the catalog only; a script error message is a marked fallback", () => {
    setLanguageSource(fixed("fr"));
    const network = presentError(failure(0, "NETWORK_ERROR", { detail: "Failed to fetch" }));
    expect(network.title).toBe(errorText.textIn("fr")("errors.code.NETWORK_ERROR"));
    expect(network).toMatchObject({ detail: "", detailLanguage: undefined });
    const unknown = presentError(new Error("boom"));
    expect(unknown).toMatchObject({ code: "UNKNOWN", title: errorText.textIn("fr")("errors.code.UNKNOWN"), detail: "boom", detailLanguage: "en" });
  });
});

describe("client and upload error coverage", () => {
  it("every code the browser produces has an en and fr catalog entry", () => {
    for (const code of [...CLIENT_ERROR_CODES, "UNKNOWN"]) {
      expect(errorText.has(`errors.code.${code}`), code).toBe(true);
      expect(errorText.lookup(`errors.code.${code}`, undefined, "fr"), code).not.toBe(errorText.lookup(`errors.code.${code}`, undefined, "en"));
    }
  });

  it("every upload failure kind has a catalog entry and server text is never used", () => {
    for (const kind of UPLOAD_ERROR_KINDS) {
      expect(errorText.has(`errors.upload.${kind}`), kind).toBe(true);
    }
    setLanguageSource(fixed("fr"));
    expect(uploadFailureText("EDIT_LAYOUT_CHANGED")).toBe(errorText.textIn("fr")("errors.upload.FORM_CHANGED"));
    expect(uploadFailureText("PROCESSING_ERROR:stack trace text")).toBe(errorText.textIn("fr")("errors.upload.PROCESSING_ERROR"));
    expect(uploadFailureText("FILE_TOO_LARGE")).toBe(errorText.textIn("fr")("errors.code.FILE_TOO_LARGE"));
    expect(uploadFailureText("SOMETHING_ELSE")).toBe(errorText.textIn("fr")("errors.upload.UPLOAD_FAILED"));
    expect(uploadFailureText("MALWARE_DETECTED", "Infected")).toContain("Infected");
  });
});
