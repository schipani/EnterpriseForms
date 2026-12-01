import type { Catalog, Message } from "@enterpriseforms/i18n";
import { OperationError } from "@enterpriseforms/app-runtime";
import { catalogParityProblems, resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, within } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { classificationLabel, dataTypeLabel, exportErrorMessage, exportFailureText, exportFormatLabel, exportInvalidationText, exportRunnerStopText, exportStateLabel, formatBytes } from "../model/exportText";
import { en } from "./en";
import { fr } from "./fr";
import { FormName, formNameText } from "./formName";
import { textIn } from "./index";

/**
 * Phase C14 (§3.1–§3.3, AC-C14-01/03/05): the exports feature's interface text follows the rendered interface language, server codes are
 * rendered from the catalog (never the server's English detail), and user data (form names, field labels) is shown as authored.
 */

const ORG = "0199a2b3-c4d5-7e6f-8123-456789abc000";
const FORM = "0199a2b3-c4d5-7e6f-8123-456789abcf00";
const OTHER_FORM = "0199a2b3-c4d5-7e6f-8123-456789abcf01";
const F1 = "0199a2b3-c4d5-7e6f-8123-456789abcd01";
const F2 = "0199a2b3-c4d5-7e6f-8123-456789abcd02";

const preview = {
  recordCount: 2,
  documentCount: 1,
  documentTotalBytes: 2048,
  fields: [
    { fieldDefinitionId: F1, formDefinitionId: FORM, fieldLabel: "Given name", fieldDataType: "String", fieldClassification: "Confidential", recordCount: 2 },
    { fieldDefinitionId: F2, formDefinitionId: OTHER_FORM, fieldLabel: "Case number", fieldDataType: "Integer", fieldClassification: "Internal", recordCount: 1 },
  ],
  documentClassifications: ["Restricted"],
  formDefinitionIds: [FORM, OTHER_FORM],
  boundsHold: false,
  maximumRecords: 500,
  maximumDocuments: 1000,
  maximumArtifactBytes: 2147483648,
  lossy: false,
};

const api = {
  exports: { preview: vi.fn(), create: vi.fn() },
  forms: { list: vi.fn() },
  regional: { timeZones: vi.fn(async () => ({ result: { catalogVersion: "1", organizationCountryCode: "CA", timeZones: [{ ianaTimeZoneId: "America/Toronto", timeZoneDisplayName: "Toronto", countryCodes: ["CA"], timeZoneSortOrder: 1, contextPriority: 1 }] } })) },
};
let search: Record<string, string> = {};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  useSession: () => ({ status: "authenticated", session: { organizationId: ORG }, hasCapability: () => true }),
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
  useNavigate: () => vi.fn(),
  useSearch: () => search,
  useRouterState: ({ select }: { select: (state: { location: { state: Record<string, unknown> } }) => unknown }) => select({ location: { state: {} } }),
}));

const { NewExportPage } = await import("../pages/NewExportPage");

function french(): void {
  setLanguageSource({ getLanguage: () => "fr-CA", subscribe: () => () => undefined });
}

function renderPage() {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}>
      <NewExportPage />
    </QueryClientProvider>,
  );
}

function texts(message: Message): string[] {
  return typeof message === "string" ? [message] : Object.values(message).filter((value): value is string => typeof value === "string");
}

/** The longest static fragment (between `{param}` placeholders) of every English message whose French differs, when ≥ 12 characters. */
function englishFragments(source: Catalog, target: Catalog): string[] {
  const fragments = new Set<string>();
  for (const [key, message] of Object.entries(source)) {
    const english = texts(message);
    const translated = texts(target[key]!);
    english.forEach((text, index) => {
      if (text === translated[index]) return;
      const longest = text.split(/\{[A-Za-z_][A-Za-z0-9_]*\}/).reduce((best, part) => (part.trim().length > best.length ? part.trim() : best), "");
      if (longest.length >= 12) fragments.add(longest);
    });
  }
  return [...fragments];
}

/** Every English fragment found in the rendered text or in a text-carrying attribute. */
function englishLeaks(): string[] {
  const attributes = [...document.body.querySelectorAll("[aria-label],[title],[placeholder]")].flatMap((element) => ["aria-label", "title", "placeholder"].map((name) => element.getAttribute(name) ?? ""));
  const shown = [document.body.textContent ?? "", ...attributes].join("\n");
  return englishFragments(en, fr).filter((fragment) => shown.includes(fragment));
}

beforeEach(() => {
  vi.clearAllMocks();
  Element.prototype.hasPointerCapture = () => false;
  Element.prototype.releasePointerCapture = () => undefined;
  Element.prototype.scrollIntoView = () => undefined;
  search = { form: FORM };
  api.exports.preview.mockResolvedValue({ result: preview });
  api.forms.list.mockResolvedValue({ result: [{ formDefinitionId: FORM, formDefinitionName: "Inspection" }, { formDefinitionId: OTHER_FORM, formDefinitionName: "تفتيش" }] });
});

afterEach(() => resetLanguageSource());

describe("exports catalog", () => {
  it("French has exactly the English keys, shapes and placeholders", () => {
    expect(catalogParityProblems(en, fr)).toEqual([]);
    expect(englishFragments(en, fr).length).toBeGreaterThan(100);
  });

  it("selects plural forms in both languages (French 0 and 1 are singular)", () => {
    const english = textIn("en");
    const frenchText = textIn("fr");
    expect([0, 1, 2].map((count) => english("exports.count.records", { count }))).toEqual(["0 records", "1 record", "2 records"]);
    expect([0, 1, 2].map((count) => frenchText("exports.count.records", { count }))).toEqual(["0 fiche", "1 fiche", "2 fiches"]);
    expect(frenchText("exports.fields.readableIn", { count: 1 })).toBe("lisible dans 1 fiche");
    expect(english("exports.before.includes", { count: 1 })).toBe("This export includes 1 record.");
  });
});

describe("exports helpers in French", () => {
  it("render states, formats, classifications, data types, sizes and code sentences in French", () => {
    french();
    expect(exportStateLabel("Ready")).toBe("Prête à télécharger");
    expect(exportStateLabel("SomethingNew")).toBe("SomethingNew");
    expect(exportFormatLabel("JsonArchive")).toBe("Archive JSON");
    expect(classificationLabel("Restricted")).toBe("Restreint");
    expect(dataTypeLabel("String")).toBe("Texte");
    expect(formatBytes(512)).toMatch(/^512 o$/);
    expect(formatBytes(2048)).toMatch(/^2[.,]0 Kio$/);
    expect(exportFailureText(null)).toBe("L'exportation a échoué.");
    expect(exportInvalidationText("UNKNOWN_REASON")).toBe(fr["exports.invalidation.default"]);
    expect(exportRunnerStopText("EXPORT_BUSY")).toBe(fr["exports.error.EXPORT_BUSY"]);
    expect(exportFailureText("EXPORT_SCOPE_TOO_LARGE")).toMatch(/Gio\)/);
  });

  it("never shows the server's English detail: a catalogued code gets the catalog sentence, any other code the shared title", () => {
    french();
    const catalogued = exportErrorMessage(new OperationError({ type: "failed", operationId: "op", status: 409, errorCode: "EXPORT_LIMIT_REACHED", retryable: false, problem: { title: "EXPORT_LIMIT_REACHED", detail: "server detail" } }));
    expect(catalogued.detail).toBe("Vous avez déjà 3 exportations en cours. Attendez qu'une se termine ou annulez-en une dans Mes tâches.");
    const other = exportErrorMessage(new OperationError({ type: "failed", operationId: "op", status: 400, errorCode: "SOMETHING_ELSE", retryable: false, problem: { title: "SOMETHING_ELSE", detail: "server detail" } }));
    expect(other.detail).toBe(other.title);
    expect(other.detail).not.toContain("server detail");
  });
});

describe("PG-068 in French", () => {
  it("renders the page in French with no English interface text; form names and field labels stay as authored, bidi-isolated", async () => {
    french();
    renderPage();
    expect(await screen.findByText("Given name")).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Nouvelle exportation" })).toBeInTheDocument();
    expect(screen.getByRole("checkbox", { name: "Confirmer avec l'authentification renforcée réservée au développement" })).toBeInTheDocument();
    const fields = screen.getByRole("list", { name: "Champs lisibles" });
    expect(within(fields).getByText("Texte")).toBeInTheDocument();
    expect(within(fields).getByText("Confidentiel")).toBeInTheDocument();
    expect(within(fields).getByText("lisible dans 2 fiches")).toBeInTheDocument();
    expect(screen.getByText("Cette exportation est trop volumineuse")).toBeInTheDocument();
    expect(screen.getByText(/^Cette exportation comprend 2 fiches et 1 document \(/)).toBeInTheDocument();
    // The form names (user content) are shown unchanged and isolated, inside the translated sentence and on the field rows.
    const name = screen.getAllByText("Inspection").find((element) => element.tagName === "BDI");
    expect(name).toHaveAttribute("dir", "auto");
    expect(name?.closest("p")?.textContent).toBe("Toutes les fiches du formulaire Inspection que vous pouvez trouver.");
    const arabic = within(fields).getByText("تفتيش");
    expect(arabic.tagName).toBe("BDI");
    expect(englishLeaks()).toEqual([]);
  });

  it("renders the form picker in French when no scope is chosen", async () => {
    french();
    search = {};
    renderPage();
    expect(await screen.findByText(/^Choisissez un formulaire pour exporter/)).toBeInTheDocument();
    expect(screen.getByText("Choisissez quoi exporter pour voir ce que l'exportation contiendrait.")).toBeInTheDocument();
    expect(englishLeaks()).toEqual([]);
  });
});

describe("leak check sanity", () => {
  it("finds English interface text when the page renders in English", async () => {
    setLanguageSource({ getLanguage: () => "en-CA", subscribe: () => () => undefined });
    renderPage();
    expect(await screen.findByText("Given name")).toBeInTheDocument();
    expect(englishLeaks().length).toBeGreaterThan(10);
  });
});

describe("form-name helper", () => {
  it("shows the stored name unchanged, bidi-isolated; the string form is unchanged", () => {
    render(<FormName name="Dossier ‏RTL" />);
    expect(screen.getByText("Dossier ‏RTL").tagName).toBe("BDI");
    expect(formNameText("Inspection")).toBe("Inspection");
  });
});
