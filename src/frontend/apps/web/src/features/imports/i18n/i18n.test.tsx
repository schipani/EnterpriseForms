import type { ImportJobResponse } from "@enterpriseforms/api-client";
import { OperationError } from "@enterpriseforms/app-runtime";
import { resetLanguageSource, setLanguageSource, type Catalog, type Message } from "@enterpriseforms/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { en } from "./en";
import { fr } from "./fr";
import { textIn } from "./index";

/**
 * Phase C14 (§3.1, §3.2; AC-C14-01, AC-C14-03): the imports feature renders in French from its catalog, with no English left in the
 * rendered text or in accessible names, plural forms follow the language, server codes become catalog sentences in French and the
 * server's English `detail` is never shown. User data (form names, file names, team and person names, field labels and keys) is shown
 * unchanged.
 */

const ORG = "0199a2b3-c4d5-7e6f-8123-456789abc000";
const FORM = "0199a2b3-c4d5-7e6f-8123-456789abcf00";
const JOB = "0199a2b3-c4d5-7e6f-8123-456789abc001";
const USER = "0199a2b3-c4d5-7e6f-8123-456789abc0aa";

const api = {
  forms: { list: vi.fn(), get: vi.fn(), recordImporters: vi.fn(), updateRecordImporters: vi.fn() },
  imports: { create: vi.fn(), get: vi.fn(), resolveDuplicates: vi.fn(), approve: vi.fn() },
};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  useSession: () => ({ status: "authenticated", session: { organizationId: ORG, userId: USER }, hasCapability: () => true }),
}));

vi.mock("../components/ImportRunnerProvider", () => ({
  useImportRunner: () => null,
  useImportRunnerEntry: () => undefined,
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
  useNavigate: () => vi.fn(),
  useSearch: () => ({}),
}));

const { ImportCenterPage } = await import("../pages/ImportCenterPage");
const { ImportReviewStep } = await import("../components/ImportReviewStep");
const { RecordImportersCard } = await import("../components/RecordImportersCard");
const { importErrorMessage, importStateLabel, importStopText, importTitle, importIssueText } = await import("../model/importText");

const french = { getLanguage: () => "fr-CA", subscribe: () => () => undefined };

function texts(message: Message): string[] {
  return typeof message === "string" ? [message] : Object.values(message).filter((value): value is string => typeof value === "string");
}

/** The longest static fragment (between placeholders) of every English message that French translates differently. */
const ENGLISH_FRAGMENTS = Object.entries(en as Catalog)
  .filter(([key, message]) => JSON.stringify(message) !== JSON.stringify((fr as Catalog)[key]))
  .flatMap(([, message]) => texts(message).map((text) => text.split(/\{[A-Za-z_][A-Za-z0-9_]*\}/).sort((a, b) => b.length - a.length)[0]!.trim()))
  .filter((fragment) => fragment.length >= 12);

function expectNoEnglish(container: HTMLElement) {
  const attributes = [...container.querySelectorAll("[aria-label],[title],[placeholder]")].flatMap((element) => ["aria-label", "title", "placeholder"].map((name) => element.getAttribute(name) ?? ""));
  const shown = [container.textContent ?? "", ...attributes].join("\n");
  const leaks = ENGLISH_FRAGMENTS.filter((fragment) => shown.includes(fragment));
  expect(leaks).toEqual([]);
}

function wrap(children: ReactNode) {
  return <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}>{children}</QueryClientProvider>;
}

function job(overrides: Partial<ImportJobResponse> = {}): ImportJobResponse {
  return {
    importJobId: JOB,
    organizationId: ORG,
    targetFormDefinitionId: FORM,
    targetFormVersionId: null,
    sourceFormat: "Csv",
    importJobState: "ReviewRequired",
    importJobRevision: 4,
    eTag: `"${JOB}:4"`,
    sourceBytes: 64,
    receivedChunkNumbers: [1],
    itemCount: 1234,
    validItemCount: 2,
    errorItemCount: 1,
    excludedItemCount: 0,
    documentEntryCount: 0,
    committedItemCount: 0,
    registeredOnlyItemCount: 0,
    notStartedItemCount: 2,
    rejectedDocumentCount: 0,
    committedDocumentVersionCount: 0,
    ownerSubjectKind: "Team",
    ownerTeamId: null,
    duplicateDetectionEnabled: true,
    mappingConfigured: true,
    lastErrorCode: null,
    stateReasonCode: null,
    retryable: false,
    createdOn: "2026-11-29T10:00:00Z",
    dryRunCompletedOn: "2026-11-29T10:05:00Z",
    approvedOn: null,
    expiresOn: null,
    terminalOn: null,
    processingPausesWhenTabsClosed: true,
    availableReports: ["DryRun"],
    collisionGroups: [{ collisionGroup: 1, collisionKind: "WithinSource", rowNumbers: [2, 3], choice: null }],
    rowIssues: [{ rowNumber: 3, itemPath: "3", outcome: "Invalid", codes: ["IMPORT_VALUE_AMBIGUOUS"], fieldKeys: ["family_name"], columnIndexes: [1] }],
    outcomesProvisional: false,
    outcomesCorrectionStopped: false,
    ...overrides,
  } as ImportJobResponse;
}

beforeEach(() => {
  vi.clearAllMocks();
  Element.prototype.hasPointerCapture = () => false;
  Element.prototype.scrollIntoView = () => undefined;
  api.forms.list.mockResolvedValue({ result: [{ formDefinitionId: FORM, formDefinitionName: "Inspection", canCreateRecord: true, currentFormVersionId: "0199a2b3-c4d5-7e6f-8123-456789abcf01", lifecycleStatus: "Active" }] });
  api.forms.recordImporters.mockResolvedValue({ result: { formDefinitionId: FORM, importers: [{ subjectKind: "User", subjectId: USER, displayName: "Ivy Importer" }] } });
});

afterEach(() => resetLanguageSource());

describe("imports catalog", () => {
  it("has the same keys in French as in English", () => {
    expect(Object.keys(fr).sort()).toEqual(Object.keys(en).sort());
  });

  it("selects plural forms by language (French 0 and 1 are singular)", () => {
    const enText = textIn("en");
    const frText = textIn("fr");
    expect(enText("imports.duplicates.unresolved", { count: 1 })).toBe("1 group needs a saved choice before you can approve.");
    expect(enText("imports.duplicates.unresolved", { count: 2 })).toBe("2 groups need a saved choice before you can approve.");
    expect(enText("imports.mapping.columnsTitle", { count: 0 })).toBe("Map the 0 columns");
    expect(frText("imports.duplicates.unresolved", { count: 0 })).toBe("0 groupe exige un choix enregistré avant que vous puissiez approuver.");
    expect(frText("imports.duplicates.unresolved", { count: 1 })).toBe("1 groupe exige un choix enregistré avant que vous puissiez approuver.");
    expect(frText("imports.duplicates.unresolved", { count: 2 })).toBe("2 groupes exigent un choix enregistré avant que vous puissiez approuver.");
    expect(frText("imports.approve.willCreateUser", { count: 1 })).toMatch(/^1 fiche sera créée comme brouillon/);
    expect(frText("imports.approve.willCreateUser", { count: 3 })).toMatch(/^3 fiches seront créées comme brouillons/);
  });
});

describe("imports in French", () => {
  beforeEach(() => setLanguageSource(french));

  it("renders the start step in French; the form name is user data and stays as entered", async () => {
    const { container } = render(wrap(<ImportCenterPage />));
    expect(await screen.findByRole("combobox", { name: "Formulaire cible" })).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Importer des fiches" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Lancer l'importation" })).toBeDisabled();
    expect(screen.getByRole("navigation", { name: "Étapes de l'importation" })).toBeInTheDocument();
    expect(screen.getByText(/Mio, archives jusqu'à 2 Gio, au plus 2.000 fiches\./u)).toBeInTheDocument();
    expectNoEnglish(container);
  });

  it("renders the review step in French: counts, row issues, duplicates, report link and approval", () => {
    const { container } = render(wrap(<ImportReviewStep job={job()} onChanged={vi.fn()} onApproved={vi.fn()} onChangeMapping={vi.fn()} />));
    expect(screen.getByText("Fiches dans le fichier")).toBeInTheDocument();
    expect(screen.getByText(/^1.234$/u)).toBeInTheDocument();
    expect(screen.getAllByText(/Une date ou un nombre peut être lu de plus d'une façon/).length).toBeGreaterThan(0);
    expect(screen.getByText("colonne 2")).toBeInTheDocument();
    expect(screen.getByRole("group", { name: /^Groupe 1 : Répétée dans ce fichier/ })).toBeInTheDocument();
    expect(screen.getByText("1 groupe exige un choix enregistré avant que vous puissiez approuver.")).toBeInTheDocument();
    expect(screen.getByText(/^2 fiches seront créées comme brouillons .*l'équipe choisie en sera propriétaire/)).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Télécharger le rapport de l'essai à blanc (CSV)" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Approuver et lancer l'importation" })).toBeDisabled();
    expect(screen.getByText("family_name")).toBeInTheDocument();
    expectNoEnglish(container);
  });

  it("renders the importers card in French; person names are unchanged", async () => {
    const { container } = render(wrap(<RecordImportersCard formDefinitionId={FORM} people={[{ userId: USER, displayName: "Ivy Importer" } as never]} />));
    expect(await screen.findByText("Personnes autorisées à importer des fiches (1)")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Retirer l'autorisation d'importer de Ivy Importer" })).toBeDisabled();
    expect(screen.getByRole("button", { name: "Actualiser les personnes autorisées à importer des fiches" })).toBeInTheDocument();
    expectNoEnglish(container);
  });

  it("returns helper text in French and never the server's English detail", () => {
    expect(importStateLabel("Processing")).toBe("Importation en cours");
    expect(importStateLabel("SomethingNew")).toBe("SomethingNew");
    expect(importTitle("Csv")).toBe("Importation CSV");
    expect(importTitle(null)).toBe("Importation");
    expect(importStopText("CANCELLED")).toMatch(/^Vous avez annulé l'importation\./);
    expect(importStopText("IMPORT_LIMIT_EXCEEDED")).toMatch(/CSV et JSON 100 Mio, archives 2 Gio, au plus 2.000 fiches/u);
    expect(importIssueText("FIELD_READ_ONLY")).toBe("Une valeur concerne un champ en lecture seule");
    const known = importErrorMessage(new OperationError({ type: "failed", operationId: "op", status: 409, errorCode: "IMPORT_LIMIT_REACHED", retryable: false, problem: { title: "IMPORT_LIMIT_REACHED", detail: "server detail" } }));
    expect(known.detail).toBe("Vous avez déjà 3 importations en cours. Attendez que l'une se termine ou annulez-en une dans Mes tâches.");
    const unknown = importErrorMessage(new OperationError({ type: "failed", operationId: "op", status: 400, errorCode: "SOMETHING_ELSE", retryable: false, problem: { title: "SOMETHING_ELSE", detail: "server detail" } }));
    expect(unknown.detail).not.toContain("server detail");
    expect(unknown.detail).toMatch(/^Réessayez dans un moment\./);
  });
});
