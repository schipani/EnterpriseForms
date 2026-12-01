import { resetLanguageSource } from "@enterpriseforms/i18n";
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from "vitest";
import { ConsoleApiError } from "../api/client";
import { en } from "../i18n/en";
import { fr } from "../i18n/fr";
import { bindConsoleLanguage, chooseConsoleLanguage, reloadConsoleLanguageChoice } from "../i18n/language";
import { CONSOLE_ERROR_CODES, describeError, ERROR_GROUPS, errorKeys, FALLBACK_GROUPS, refusalMessage } from "./errors";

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
