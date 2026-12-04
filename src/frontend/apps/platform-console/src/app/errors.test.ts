import { resetLanguageSource } from "@enterpriseforms/i18n";
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from "vitest";
import { ConsoleApiError } from "../api/client";
import { en } from "../i18n/en";
import { fr } from "../i18n/fr";
import { bindConsoleLanguage, chooseConsoleLanguage, reloadConsoleLanguageChoice } from "../i18n/language";
import { CONSOLE_ERROR_CODES, describeError, ERROR_GROUPS, errorKeys, FALLBACK_GROUPS, refusalMessage } from "./errors";
import { codedList, codedParts, codedText, codeLabel, environmentNoticeText, keyCustodyDetail, modeText, templateParts } from "./format";

/**
 * Console error catalog coverage (Phase C14 §3.3, AC-C14-03/04/21): every code the Console can receive has an English and a
 * French title and message, and the list of codes is kept complete by scanning the C# sources of the Platform Console BFF and of
 * the Authority platform plane it passes refusals through.
 */

/**
 * The few `node:fs` functions the source scan needs, typed locally: the Console's TypeScript program is browser-only (no Node
 * types), and file URLs keep the paths platform-independent.
 */
type FileSystem = {
  readdirSync(path: string): string[];
  readFileSync(path: string, encoding: "utf8"): string;
  statSync(path: string): { isDirectory(): boolean };
};

/**
 * A module URL as a local path. Under jsdom the module URL is served by Vite (`http://…/@fs/C:/…`), elsewhere it is a `file:` URL;
 * `/@fs` is dropped and `/C:/x` becomes `C:/x` on Windows. Strings are passed to `fs` (the environment's URL class is not Node's).
 */
function toPath(url: URL): string {
  const path = decodeURIComponent(url.pathname).replace(/^\/@fs(?=\/)/, "");
  return /^\/[A-Za-z]:\//.test(path) ? path.slice(1) : path;
}
let fs: FileSystem;
beforeAll(async () => {
  const name = "node:fs";
  fs = (await import(/* @vite-ignore */ name)) as FileSystem;
});

// This file is src/frontend/apps/platform-console/src/app/errors.test.ts: five levels up is the repository root.
const repositoryRoot = new URL("../../../../../", import.meta.url);
const catalog = { en: en as Record<string, unknown>, fr: fr as Record<string, unknown> };

function filesUnder(directory: URL, found: URL[] = []): URL[] {
  for (const entry of fs.readdirSync(toPath(directory))) {
    const path = new URL(entry, directory);
    if (fs.statSync(toPath(path)).isDirectory()) {
      if (entry !== "bin" && entry !== "obj") filesUnder(new URL(`${entry}/`, directory), found);
    } else if (entry.endsWith(".cs")) {
      found.push(path);
    }
  }
  return found;
}

/** `public const string Name = "VALUE";` declarations of a C# file. */
function constants(source: string): Map<string, string> {
  const map = new Map<string, string>();
  for (const match of source.matchAll(/public const string (\w+) = "([A-Z][A-Z0-9_]+)";/g)) {
    map.set(match[1]!, match[2]!);
  }
  return map;
}

/** Codes the Platform Console BFF can return: its constants and every literal code given to a ConsoleException. */
function bffCodes(): Set<string> {
  const codes = new Set<string>();
  for (const file of filesUnder(new URL("src/platform-console/", repositoryRoot))) {
    const source = fs.readFileSync(toPath(file), "utf8");
    if (file.pathname.endsWith("ConsoleProblems.cs")) {
      for (const value of constants(source).values()) codes.add(value);
    }
    for (const match of source.matchAll(/new ConsoleException\("([A-Z][A-Z0-9_]+)"/g)) codes.add(match[1]!);
  }
  return codes;
}

/** Authority codes reachable through the platform plane the BFF calls (passed through by AuthorityPlatformClient). */
function authorityPlatformCodes(): Set<string> {
  const authority = new URL("src/authority/", repositoryRoot);
  const names = constants(fs.readFileSync(toPath(new URL("AuthorizationAuthority.Application/Common/AuthorityException.cs", authority)), "utf8"));
  const sources = [
    ...filesUnder(new URL("AuthorizationAuthority.Application/Features/PlatformOperators/", authority)),
    ...filesUnder(new URL("AuthorizationAuthority.Application/Features/OrganizationOnboarding/", authority)),
    ...filesUnder(new URL("AuthorizationAuthority.Application/Features/OrganizationOffboarding/", authority)),
    ...filesUnder(new URL("AuthorizationAuthority.Api/Features/PlatformOperators/", authority)),
    new URL("AuthorizationAuthority.Application/Features/Membership/MembershipProvisioningService.cs", authority),
    new URL("AuthorizationAuthority.Api/Composition/AuthorityJson.cs", authority),
  ];
  const codes = new Set<string>();
  for (const file of sources) {
    for (const match of fs.readFileSync(toPath(file), "utf8").matchAll(/AuthorityErrorCodes\.(\w+)/g)) {
      const value = names.get(match[1]!);
      expect(value, `${file.pathname}: AuthorityErrorCodes.${match[1]} resolves to a code`).toBeDefined();
      codes.add(value!);
    }
  }
  return codes;
}

beforeEach(() => {
  window.localStorage.clear();
  reloadConsoleLanguageChoice();
  bindConsoleLanguage();
});
afterEach(() => {
  window.localStorage.clear();
  reloadConsoleLanguageChoice();
  resetLanguageSource();
  vi.unstubAllGlobals();
});

describe("Console error catalog coverage", () => {
  it("covers every code the Platform Console BFF can return", () => {
    expect(bffCodes().size).toBeGreaterThan(10);
    const missing = [...bffCodes()].filter((code) => !(code in CONSOLE_ERROR_CODES));
    expect(missing).toEqual([]);
  });

  it("covers every Authority platform-plane code the BFF passes through", () => {
    expect(authorityPlatformCodes().size).toBeGreaterThan(30);
    const missing = [...authorityPlatformCodes()].filter((code) => !(code in CONSOLE_ERROR_CODES));
    expect(missing).toEqual([]);
  });

  it("gives every code and every fallback a non-empty English and French title and message", () => {
    const groups = [...new Set(Object.values(CONSOLE_ERROR_CODES)), ...Object.keys(FALLBACK_GROUPS)] as Array<Parameters<typeof errorKeys>[0]>;
    for (const group of groups) {
      const keys = errorKeys(group);
      for (const language of ["en", "fr"] as const) {
        for (const key of [keys.title, keys.message]) {
          const message = catalog[language][key];
          expect(typeof message === "string" && message.trim().length > 0, `${language} ${key}`).toBe(true);
        }
      }
    }
  });

  it("has no unused message group", () => {
    // `unexpected` is the group of a failure that is not a Console API refusal (no code).
    const used = new Set<string>([...Object.values(CONSOLE_ERROR_CODES), "unexpected"]);
    expect(Object.keys(ERROR_GROUPS).filter((group) => !used.has(group))).toEqual([]);
  });
});

describe("describeError", () => {
  it("renders a known code from the catalog in the rendered language, never the English detail", () => {
    const error = new ConsoleApiError(409, "APPROVAL_STATEMENT_CHANGED", "statement digest mismatch (internal English detail)", false, "corr-1");
    const english = describeError(error);
    expect(english).toMatchObject({ code: "APPROVAL_STATEMENT_CHANGED", title: "The request changed", tone: "warning", reload: true, retryable: false, reference: "corr-1" });
    expect(english.englishDetail).toBeUndefined();
    chooseConsoleLanguage("fr");
    const french = describeError(error);
    expect(french.title).toBe(fr["console.error.statementChanged.title"]);
    expect(french.message).toBe(fr["console.error.statementChanged.message"]);
    expect(`${french.title} ${french.message}`).not.toContain("internal English detail");
  });

  it("renders every known code in French with its own (non-English) message", () => {
    chooseConsoleLanguage("fr");
    for (const code of Object.keys(CONSOLE_ERROR_CODES)) {
      const view = describeError(new ConsoleApiError(400, code, "English detail", false));
      const group = CONSOLE_ERROR_CODES[code as keyof typeof CONSOLE_ERROR_CODES];
      expect(view.title, code).toBe(fr[errorKeys(group).title as keyof typeof fr]);
      expect(view.message, code).not.toBe(en[errorKeys(group).message as keyof typeof en]);
      expect(view.englishDetail, code).toBeUndefined();
    }
  });

  it("gives an unknown code a localized generic message naming the code, by status, with the English detail only as a labelled fallback", () => {
    const forbidden = describeError(new ConsoleApiError(403, "SOME_FUTURE_CODE", "detail in English", false));
    expect(forbidden.title).toBe("Not allowed");
    expect(forbidden.message).toContain("SOME_FUTURE_CODE");
    expect(forbidden.englishDetail).toBe("detail in English");
    expect(describeError(new ConsoleApiError(409, "X_CHANGED", "", false))).toMatchObject({ reload: true, englishDetail: undefined });
    expect(describeError(new ConsoleApiError(503, "X_DOWN", "", true))).toMatchObject({ retryable: true });
    expect(describeError(new ConsoleApiError(423, "X_LOCKED", "", false)).title).toBe("Service unavailable");
    expect(describeError(new ConsoleApiError(400, "HTTP_400", "", false)).message).toContain("HTTP_400");
    chooseConsoleLanguage("fr");
    const french = describeError(new ConsoleApiError(403, "SOME_FUTURE_CODE", "detail in English", false));
    expect(french.title).toBe(fr["console.error.fallbackForbidden.title"]);
    expect(french.message).toContain("SOME_FUTURE_CODE");
  });

  it("renders a transport failure and a non-API error from the catalog", () => {
    chooseConsoleLanguage("fr");
    expect(describeError(new ConsoleApiError(0, "NETWORK", "The Platform Console could not be reached.", true)).title).toBe(fr["console.error.serviceUnavailable.title"]);
    expect(describeError(new TypeError("boom")).title).toBe(fr["console.error.unexpected.title"]);
  });

  it("renders eligibility refusals from their codes only", () => {
    expect(refusalMessage("OPERATOR_ALREADY_APPROVED")).toBe(en["console.error.alreadyApproved.message"]);
    expect(refusalMessage(null)).toBeNull();
    chooseConsoleLanguage("fr");
    expect(refusalMessage("OPERATOR_ALREADY_APPROVED")).toBe(fr["console.error.alreadyApproved.message"]);
  });
});

/**
 * Coded server texts (phase 4, R-CONSOLE-2): every consequence, warning and key-custody detail code of the Authority's
 * `AuthorityTextCodes`, every `AssuranceModes` code and the BFF's authentication-mode and environment-notice codes have English and
 * French Console catalog entries; parameters fill every placeholder; an unknown code falls back to the marked English text.
 */
function authorityTextCodes(): Record<"consequence" | "warning" | "keyCustodyDetail" | "assurance", string[]> {
  const source = fs.readFileSync(toPath(new URL("src/authority/AuthorizationAuthority.Contracts/V1/TextCodeContracts.cs", repositoryRoot)), "utf8");
  const result = { consequence: [] as string[], warning: [] as string[], keyCustodyDetail: [] as string[], assurance: [] as string[] };
  let section: keyof typeof result | null = null;
  for (const line of source.split("\n")) {
    if (/class AssuranceModes/.test(line)) section = "assurance";
    else if (/class AuthorityTextCodes/.test(line)) section = null;
    else if (/\/\/ Consequences/.test(line)) section = "consequence";
    else if (/\/\/ Dry-run warnings/.test(line)) section = "warning";
    else if (/\/\/ Key custody/.test(line)) section = "keyCustodyDetail";
    else if (/\/\/ Protection attestation/.test(line)) section = null; // a web-app statement, not shown by the Console
    const constant = /public const string \w+ = "([A-Za-z_]+)";/.exec(line);
    if (constant && section) result[section].push(constant[1]!);
  }
  return result;
}

const SAMPLE_PARAMETERS = {
  subjectIdentifier: "person-1",
  issuerUri: "https://idp.example.invalid",
  organizationDisplayName: "Harbour Legal",
  role: "Designer",
  ownerUserId: "01a194d8-0000-7000-8000-000000000001",
  expiresOn: "2099-11-06T12:00:00Z",
  count: 2,
  recommended: 3,
  assuranceMode: "SyntheticDevelopment",
  incidentReference: "INC-1",
  removedCount: 1,
  organizationCount: 4,
};

describe("Coded server texts (R-CONSOLE-2)", () => {
  it("has English and French entries for every Authority text code, assurance mode and BFF code", () => {
    const codes = authorityTextCodes();
    expect(codes.consequence.length).toBeGreaterThanOrEqual(11);
    expect(codes.warning.length).toBeGreaterThanOrEqual(3);
    expect(codes.keyCustodyDetail.length).toBeGreaterThanOrEqual(7);
    expect(codes.assurance).toEqual(expect.arrayContaining(["SyntheticDevelopment", "None"]));
    const bff = fs.readFileSync(toPath(new URL("src/platform-console/EnterpriseForms.PlatformConsole/Features/Session/SessionEndpoints.cs", repositoryRoot)), "utf8");
    const authenticationMode = /AuthenticationModeCode = "(\w+)"/.exec(bff)?.[1];
    const environmentNotice = /EnvironmentNoticeCode = "(\w+)"/.exec(bff)?.[1];
    const keys = [
      ...codes.consequence.map((c) => `console.consequence.${c}`),
      ...codes.warning.map((c) => `console.warning.${c}`),
      ...codes.keyCustodyDetail.map((c) => `console.keyCustodyDetail.${c}`),
      ...codes.assurance.flatMap((c) => [`console.assurance.${c}`, `console.assuranceName.${c}`]),
      `console.authenticationMode.${authenticationMode}`,
      `console.environmentNotice.${environmentNotice}`,
      "console.consequenceRole.None",
      "console.consequenceRole.Designer",
    ];
    for (const key of keys) {
      for (const language of ["en", "fr"] as const) {
        const message = catalog[language][key];
        expect(typeof message === "string" && message.trim().length > 0, `${language} ${key}`).toBe(true);
      }
    }
  });

  it("fills every placeholder of every consequence and warning in both languages", () => {
    const codes = authorityTextCodes();
    for (const language of ["en", "fr"] as const) {
      chooseConsoleLanguage(language);
      for (const [area, list] of [["consequence", codes.consequence], ["warning", codes.warning]] as const) {
        for (const code of list) {
          const text = codedText(area, { code, parameters: SAMPLE_PARAMETERS });
          expect(text, `${language} ${area} ${code}`).not.toBeNull();
          expect(text, `${language} ${area} ${code}`).not.toMatch(/\{\w+\}/);
        }
      }
    }
  });

  it("renders codes in the rendered language, formats parameters and falls back to the marked English text for an unknown code", () => {
    chooseConsoleLanguage("fr");
    const list = codedList(
      "consequence",
      [
        { code: "MEMBERSHIP_GRANTED", parameters: { subjectIdentifier: "person-1", issuerUri: "https://idp", organizationDisplayName: "Harbour Legal", role: "Designer" } },
        { code: "APPROVALS_REQUIRED_PLATFORM_OPERATORS", parameters: { count: 2, assuranceMode: "SyntheticDevelopment" } },
        { code: "SOME_FUTURE_CONSEQUENCE", parameters: {} },
        { code: "REQUESTED_BY_OWNER", parameters: { ownerUserId: "u-1" } },
      ],
      ["English 1", "English 2", "English 3", "English 4"],
    );
    expect(list[0]).toMatchObject({ text: "person-1 (https://idp) devient membre de «\u00a0Harbour Legal\u00a0» avec le rôle de concepteur.", english: false });
    // Free-text parameter values are separate parts marked for bidi isolation; catalog words and formatted values are not.
    expect(list[0]!.parts!.filter((part) => part.kind === "value" && part.isolate).map((part) => part.text)).toEqual(["person-1", "https://idp", "Harbour Legal"]);
    expect(list[0]!.parts!.find((part) => part.text === "le rôle de concepteur")).toMatchObject({ kind: "value", isolate: false });
    expect(list[1]!.text).toContain("preuve de développement synthétique");
    expect(list[1]!.english).toBe(false);
    expect(list[2]).toEqual({ text: "English 3", english: true });
    expect(list[3]).toEqual({ text: "English 4", english: true }); // a missing parameter never leaves a placeholder on screen
    expect(codedList("warning", null, ["Legacy warning"])).toEqual([{ text: "Legacy warning", english: true }]);
    expect(codedText("warning", { code: "FEWER_THAN_RECOMMENDED_OWNERS", parameters: { count: 2, recommended: 3, extra: { nested: true } } })).toBeNull();
  });

  it("renders key custody details, modes and the environment notice from codes, else the marked English", () => {
    chooseConsoleLanguage("fr");
    expect(keyCustodyDetail("KEY_NOT_HMAC", "the key is not an HMAC key")).toEqual({ text: fr["console.keyCustodyDetail.KEY_NOT_HMAC"], english: false });
    expect(keyCustodyDetail("FUTURE_DETAIL", "some English detail")).toEqual({ text: "some English detail", english: true });
    expect(keyCustodyDetail(null, null)).toBeNull();
    expect(modeText("assurance", "None", "None (not available)")).toEqual({ text: fr["console.assurance.None"], english: false });
    expect(modeText("assurance", "FutureMode", "FutureMode (described)")).toEqual({ text: "FutureMode (described)", english: true });
    // The explicit mode field decides; the English text's leading word is never consulted when the field is present.
    expect(modeText("assurance", "None", "SyntheticDevelopment (development-only operator keys)")).toEqual({ text: fr["console.assurance.None"], english: false });
    expect(modeText("assurance", null, "SyntheticDevelopment (development-only operator keys)").english).toBe(false);
    expect(modeText("authenticationMode", "SyntheticDevelopment", "x")).toEqual({ text: fr["console.authenticationMode.SyntheticDevelopment"], english: false });
    expect(environmentNoticeText("DEVELOPMENT_OPERATORS_SYNTHETIC", "x").english).toBe(false);
    expect(environmentNoticeText("FUTURE_NOTICE", "English notice")).toEqual({ text: "English notice", english: true });
  });
});

describe("Coded-text templates and unknown codes (accessibility review m4, m6)", () => {
  it("checks placeholders against the template, so a value containing braces is shown as given", () => {
    for (const language of ["en", "fr"] as const) {
      chooseConsoleLanguage(language);
      const text = codedText("consequence", {
        code: "MEMBERSHIP_GRANTED",
        parameters: { subjectIdentifier: "person-{1}", issuerUri: "https://idp/{tenant}", organizationDisplayName: "Acme {Canada}", role: "None" },
      });
      expect(text, language).not.toBeNull();
      expect(text).toContain("Acme {Canada}");
      expect(text).toContain("person-{1}");
      expect(text).toContain(language === "en" ? "no organization role" : "aucun rôle dans l'organisation");
    }
  });

  it("falls back when the template needs a parameter the server did not send, before inserting anything", () => {
    expect(codedParts("warning", { code: "FEWER_THAN_RECOMMENDED_OWNERS", parameters: { count: 2 } })).toBeNull();
    expect(templateParts("A {x} and {y}", { x: "{y}" })).toBeNull();
    expect(templateParts("A {x} and {y}", { x: "{y}", y: "z" })?.map((part) => part.text).join("")).toBe("A {y} and z");
  });

  it("frames an unknown code in sentences and chips with a localized label", () => {
    expect(codeLabel("state", "Frozen")).toBe("Unrecognized value (Frozen)");
    chooseConsoleLanguage("fr");
    expect(codeLabel("state", "Frozen")).toBe("Valeur non reconnue (Frozen)");
    expect(codeLabel("state", "Pending")).toBe(fr["console.state.Pending"]);
  });
});
