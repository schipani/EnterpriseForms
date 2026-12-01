import type { FieldSearchCapabilitiesResponse } from "@enterpriseforms/api-client";
import { OperationError } from "@enterpriseforms/app-runtime";
import { resetLanguageSource, setLanguageSource, type Catalog, type LanguageSource } from "@enterpriseforms/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { en } from "./en";
import { fr } from "./fr";
import { textIn } from "./index";

/**
 * Phase C14 (AC-C14-01, -03, -05, -06): the search feature's interface text follows the rendered interface language; operator,
 * failure and result-basis texts are selected by codes; field labels and form names are user content, shown as given and
 * bidi-isolated; the request sent to the server does not depend on the language.
 */

const forms = { fieldSearch: vi.fn(), access: vi.fn(), recordExporters: vi.fn(), recordImporters: vi.fn() };
const organization = { searchApprovals: vi.fn(), users: vi.fn() };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ forms, organization }),
  useSession: () => ({ hasCapability: (capability: string) => capability === "security.administer" }),
}));
vi.mock("@tanstack/react-router", () => ({ Link: ({ to, children, className }: { to: string; children: React.ReactNode; className?: string }) => <a href={to} className={className}>{children}</a> }));

const { AdvancedFieldSearch } = await import("../components/AdvancedFieldSearch");
const { SearchApprovalsPage } = await import("../pages/SearchApprovalsPage");
const { operatorLabel, toFieldSearchRequest, newCondition, setField, setOperator, setValue } = await import("../components/conditionModel");
const { presentSearchFailure } = await import("../components/searchFailure");
const { resultBasisCopy } = await import("../components/resultBasis");

const french: LanguageSource = { getLanguage: () => "fr-CA", subscribe: () => () => undefined };
const english: LanguageSource = { getLanguage: () => "en", subscribe: () => () => undefined };

const formId = "0199a2b3-c4d5-7e6f-8123-456789abc001";
const fieldId = "0199a2b3-c4d5-7e6f-8123-456789abc002";

const capabilities: FieldSearchCapabilitiesResponse = {
  formDefinitionId: formId,
  fieldValueSearchAvailable: true,
  unavailableReasonCode: null,
  maximumConditions: 5,
  conditionJoin: "And",
  policyRevision: null,
  fields: [
    { fieldDefinitionId: fieldId, displayLabel: "Given name", valueType: "String", operators: ["equals", "startsWith"], options: [], minimumTextLength: 3, maximumTextLength: 200, inCurrentVersion: true },
    { fieldDefinitionId: "0199a2b3-c4d5-7e6f-8123-456789abc003", displayLabel: "Amount", valueType: "Decimal", operators: ["between"], options: [], minimumTextLength: null, maximumTextLength: null, inCurrentVersion: true },
  ],
  notSearchableFields: [{ fieldDefinitionId: "0199a2b3-c4d5-7e6f-8123-456789abc009", displayLabel: "Case notes", reasonCode: "ENCRYPTED" }],
};

/** The longest literal fragment (between placeholders) of every English message whose French text differs. */
function englishFragments(): string[] {
  const fragments: string[] = [];
  const sources = en as Catalog;
  const targets = fr as Catalog;
  for (const key of Object.keys(sources)) {
    const source = sources[key]!;
    const target = targets[key]!;
    const pairs = typeof source === "string" ? [[source, target as string]] : [[source.one, (target as { one: string }).one], [source.other, (target as { other: string }).other]];
    for (const [english, translated] of pairs) {
      if (english === translated) continue;
      const longest = english!.split(/\{[A-Za-z_][A-Za-z0-9_]*\}/).sort((a, b) => b.length - a.length)[0]!.trim();
      if (longest.length >= 12) fragments.push(longest);
    }
  }
  return fragments;
}

/** No English catalog text in the rendered text or the text-carrying attributes. */
function expectNoEnglish(container: HTMLElement) {
  const attributes = [...container.querySelectorAll("[aria-label],[title],[placeholder],[aria-description]")].flatMap((element) => ["aria-label", "title", "placeholder", "aria-description"].map((name) => element.getAttribute(name) ?? ""));
  const haystack = [container.textContent ?? "", ...attributes].join("\n");
  const leaks = englishFragments().filter((fragment) => haystack.includes(fragment));
  expect(leaks).toEqual([]);
}

function failure(status: number, errorCode: string, extra: Record<string, unknown> = {}) {
  return new OperationError({ type: "failed", operationId: "op", status, errorCode, retryable: false, problem: { title: errorCode, detail: "condition 2: enter a value", ...extra } });
}

afterEach(() => resetLanguageSource());

describe("search catalogs", () => {
  it("French has exactly the English keys", () => {
    expect(Object.keys(fr).sort()).toEqual(Object.keys(en).sort());
  });

  it("selects plural forms in both languages (French treats 0 and 1 as singular)", () => {
    const enText = textIn("en");
    const frText = textIn("fr");
    expect(enText("search.validation.textTooShort", { count: 1 })).toBe("Enter at least 1 character.");
    expect(enText("search.validation.textTooShort", { count: 0 })).toBe("Enter at least 0 characters.");
    expect(enText("search.validation.textTooShort", { count: 3 })).toBe("Enter at least 3 characters.");
    expect(frText("search.validation.textTooShort", { count: 0 })).toBe("Entrez au moins 0 caractère.");
    expect(frText("search.validation.textTooShort", { count: 1 })).toBe("Entrez au moins 1 caractère.");
    expect(frText("search.validation.textTooShort", { count: 2 })).toBe("Entrez au moins 2 caractères.");
    expect(enText("search.advanced.maximumReached", { count: 1 })).toBe("You can use up to 1 condition.");
    expect(frText("search.advanced.maximumReached", { count: 5 })).toBe("Vous pouvez utiliser au plus 5 conditions.");
  });
});

describe("search helpers in French", () => {
  beforeEach(() => setLanguageSource(french));

  it("labels operators by code and keeps an unknown code as the code", () => {
    expect(operatorLabel("equals", "String")).toBe("Est exactement");
    expect(operatorLabel("equals", "Date")).toBe("Le");
    expect(operatorLabel("between", "Integer")).toBe("Entre (bornes incluses)");
    expect(operatorLabel("isTrue", "Boolean")).toBe("Est Oui");
    expect(operatorLabel("futureOperator", "String")).toBe("futureOperator");
  });

  it("explains failures by code and reason, never with the server's English detail", () => {
    const busy = presentSearchFailure(failure(503, "SEARCH_VERIFICATION_UNAVAILABLE", { unavailable_reason: "SEARCH_CAPACITY_EXCEEDED" }));
    expect(busy).toMatchObject({ title: "La recherche est occupée", canRetry: true });
    const invalid = presentSearchFailure(failure(422, "SEARCH_REQUEST_INVALID"));
    expect(invalid.title).toBe("Vérifiez les conditions de recherche");
    expect(invalid.message).not.toContain("enter a value");
    expect(presentSearchFailure(failure(422, "SEARCH_VERIFICATION_LIMIT", { limit_kind: "results" })).title).toBe("Trop de fiches correspondantes");
    expect(presentSearchFailure(failure(500, "SOMETHING_NEW")).message).toBe("La recherche n'a pas pu être effectuée. Aucun résultat n'est affiché.");
  });

  it("describes the result basis without calling an indexed result verified", () => {
    expect(resultBasisCopy("VerifiedScan").emptyMessage).toBe("La recherche était complète et vérifiée pour les fiches auxquelles vous avez accès.");
    expect(resultBasisCopy("AuthorityAcceptedContent").emptyMessage).not.toMatch(/vérifi/i);
  });

  it("builds the same request in English and in French (labels are presentation only)", () => {
    const build = () => {
      let conditions = [newCondition()];
      const key = conditions[0]!.key;
      conditions = setField(conditions, key, fieldId, capabilities);
      conditions = setOperator(conditions, key, "startsWith");
      conditions = setValue(conditions, key, "value", "Ali");
      return toFieldSearchRequest(formId, conditions.map((condition) => ({ ...condition, key: "k" })), capabilities, { pageSize: 25 });
    };
    const inFrench = build();
    setLanguageSource(english);
    expect(build()).toEqual(inFrench);
  });
});

describe("search screens in French", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    setLanguageSource(french);
  });

  it("renders Advanced Search in French without English text; field labels stay as given and isolated", async () => {
    const { container } = render(<AdvancedFieldSearch formSelected capabilities={capabilities} defaultExpanded onSearch={vi.fn()} />);
    expect(screen.getByRole("button", { name: /Recherche avancée/ })).toBeInTheDocument();
    expect(screen.getByRole("group", { name: "Condition 1" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Ajouter une condition" })).toBeEnabled();
    expect(screen.getByText("Au plus 5 conditions, qui doivent toutes être remplies.")).toBeInTheDocument();
    const notes = screen.getByText("Case notes");
    expect(notes.tagName).toBe("BDI");
    expect(notes.closest("p")?.textContent).toMatch(/^Chiffrés pour la confidentialité — recherche impossible : Case notes\./);
    await userEvent.click(screen.getByRole("button", { name: "Rechercher des fiches" }));
    expect(screen.getByRole("alert")).toHaveTextContent("Choisissez un champ.");
    expectNoEnglish(container);
  });

  it("renders the unavailable state in French", () => {
    const { container } = render(<AdvancedFieldSearch formSelected capabilities={{ ...capabilities, fieldValueSearchAvailable: false, unavailableReasonCode: "TRUSTED_SEARCH_NOT_ENABLED" }} defaultExpanded />);
    expect(screen.getByText("Pas encore disponible")).toBeInTheDocument();
    expect(screen.getByText("La recherche avancée par champ n'est pas encore disponible")).toBeInTheDocument();
    expectNoEnglish(container);
  });

  it("renders the search approvals page and a form's review in French; the form name is user content, isolated", async () => {
    organization.searchApprovals.mockResolvedValue({
      result: {
        plaintextSearchPermitted: false,
        approvalOperational: false,
        forms: [{ formDefinitionId: formId, formTitle: "Accused", formTitleRegistered: true, registeredFormVersionNumber: 3, fieldCount: 4, eligibleFieldCount: 2, activeApprovalCount: 1, invalidatedApprovalCount: 0, retainedApprovalCount: 0 }],
      },
    });
    organization.users.mockResolvedValue({ result: [] });
    forms.access.mockResolvedValue({ result: { availableTeams: [] } });
    forms.recordExporters.mockResolvedValue({ result: { exporters: [] } });
    forms.recordImporters.mockResolvedValue({ result: { importers: [] } });
    forms.fieldSearch.mockResolvedValue({
      result: {
        formDefinitionId: formId,
        plaintextSearchPermitted: false,
        searchPolicyRevision: 1,
        canApprove: true,
        approvalOperational: false,
        approvalUnavailableReason: "",
        registeredFormVersionNumber: 3,
        retainedFieldApprovalsEnabled: false,
        fieldSearchers: [],
        fields: [
          { fieldDefinitionId: fieldId, fieldLabel: "Given name", fieldDataType: "String", fieldClassification: "Internal", protectionMode: "Standard", eligibility: "OrganizationSearchDisabled", approvalState: "None", invalidationReason: null, approvedOperators: [], permittedOperators: ["equals"], inCurrentVersion: true, lastPlacedVersionNumber: 3, approvalScope: "CurrentVersion" },
        ],
      },
    });
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const { container } = render(
      <QueryClientProvider client={client}>
        <SearchApprovalsPage />
      </QueryClientProvider>,
    );
    expect(await screen.findByRole("heading", { level: 1, name: "Approbations de recherche" })).toBeInTheDocument();
    expect(await screen.findByText("Formulaires publiés (1)")).toBeInTheDocument();
    expect(screen.getByText("2 sur 4")).toBeInTheDocument();
    const name = screen.getByText("Accused");
    expect(name.tagName).toBe("BDI");
    expect(name).toHaveAttribute("dir", "auto");
    await userEvent.click(screen.getByRole("button", { name: "Examiner les champs de Accused" }));
    const heading = await screen.findByRole("heading", { level: 2, name: "Accused — version publiée 3" });
    expect(within(heading).getByText("Accused").tagName).toBe("BDI");
    expect(await screen.findByText("Non autorisé par la politique")).toBeInTheDocument();
    expect(screen.getByText("Interne")).toBeInTheDocument();
    expect(screen.getByText("Texte clair")).toBeInTheDocument();
    expect(await screen.findByText("Qui peut rechercher des valeurs de champ (0)")).toBeInTheDocument();
    expect(await screen.findByText("Qui peut exporter des fiches (0)")).toBeInTheDocument();
    expectNoEnglish(container);
  });
});
