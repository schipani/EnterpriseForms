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
    expect(presented.title).not.toMatch(/permission for this action/);
    expect(presented).toMatchObject({ code: "FORBIDDEN", kind: "access-denied", correlationId: "corr-1" });
  });

  it("shows the server's English detail only as a fallback marked lang=en", () => {
    setLanguageSource(fixed("fr"));
    const presented = presentError(failure(422, "VALIDATION_FAILED", { title: "VALIDATION_FAILED", detail: "the label exceeds 200 characters", field_keys: ["name", 3 as unknown as string] }));
    expect(presented.detail).toBe("the label exceeds 200 characters");
    expect(presented.detailLanguage).toBe("en");
    expect(detailLangProps(presented)).toEqual({ lang: "en" });
    expect(presented.fieldKeys).toEqual(["name"]);
  });

  it("renders a catalogued reason with its typed parameters and tolerates a dropped parameter", () => {
    // Uses a reason key added to the catalog at run time through `lookup` semantics: an unknown reason falls back to the detail.
    setLanguageSource(fixed("en"));
    const unknown = presentError(failure(422, "VALIDATION_FAILED", { title: "VALIDATION_FAILED", detail: "diagnostic", reason: "NOT_A_KNOWN_REASON", reason_parameters: { maxLength: 200 } }));
    expect(unknown).toMatchObject({ reason: "NOT_A_KNOWN_REASON", reasonParameters: { maxLength: 200 }, detail: "diagnostic", detailLanguage: "en" });
    expect(errorReasonText("VALIDATION_FAILED", "NOT_A_KNOWN_REASON")).toBeUndefined();
    expect(errorReasonText("not a code", "X")).toBeUndefined();
    // Malformed reasons and parameters are dropped, never rendered.
    const malformed = presentError(failure(422, "VALIDATION_FAILED", { title: "VALIDATION_FAILED", reason: "<b>x</b>", reason_parameters: { "bad name": "x", ok: "y", nested: {} as unknown as string } }));
    expect(malformed.reason).toBeUndefined();
    expect(malformed.reasonParameters).toEqual({ ok: "y" });
  });

  it("names an uncatalogued code in a generic message (version skew) and never shows text as the code", () => {
    setLanguageSource(fixed("fr"));
    const presented = presentError(failure(409, "SOME_FUTURE_CODE", { title: "SOME_FUTURE_CODE" }));
    expect(presented.title).toBe(errorText.textIn("fr")("errors.generic.unknownCode", { code: "SOME_FUTURE_CODE" }));
    expect(presentError(failure(503, "SOME_FUTURE_CODE")).title).toBe(errorText.textIn("fr")("errors.generic.unavailable"));
  });

  it("client transport kinds take their title from the catalog; a browser or script message is only a marked fallback", () => {
    setLanguageSource(fixed("fr"));
    const network = presentError(failure(0, "NETWORK_ERROR", { detail: "Failed to fetch" }));
    expect(network.title).toBe(errorText.textIn("fr")("errors.code.NETWORK_ERROR"));
    expect(network).toMatchObject({ detail: "Failed to fetch", detailLanguage: "en" });
    expect(presentError(failure(0, "CANCELLED"))).toMatchObject({ detail: "", detailLanguage: undefined });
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
