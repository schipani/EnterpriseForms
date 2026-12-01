import type { ExportJobResponse } from "@enterpriseforms/api-client";
import { resetLanguageSource, setLanguageSource, type Message } from "@enterpriseforms/i18n";
import type { UploadItem } from "@enterpriseforms/upload-manager";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { uploadFailureText, uploadPhaseText, uploadSessionStateText } from "../model/uploadText";
import { en } from "./en";
import { fr } from "./fr";
import { textIn } from "./index";

/**
 * Phase C14 (AC-C14-01, AC-C14-03): the jobs feature's interface text follows the rendered interface language. In French no English text of
 * the jobs catalog leaks into the page or its accessible names; file names, ids, digests and codes are shown as they are.
 */

const ORG = "0199a2b3-c4d5-7e6f-8123-456789abc000";
const JOB = "0199a2b3-c4d5-7e6f-8123-456789abc001";

const french = { getLanguage: () => "fr-CA", subscribe: () => () => undefined };

const items: UploadItem[] = [
  { clientUploadId: "c1", uploadSessionId: "s1", formRecordId: "r1", fileName: "rapport.pdf", phase: "Failed", errorCode: "MALWARE_DETECTED", errorDetail: "Scanner verdict: Infected", sizeBytes: 10, transferredBytes: 10, hasBytes: true, processingStage: null } as unknown as UploadItem,
  { clientUploadId: "c2", uploadSessionId: "s2", formRecordId: "r1", fileName: "photo.png", phase: "Processing", errorCode: null, errorDetail: null, sizeBytes: 10, transferredBytes: 10, hasBytes: true, processingStage: "ScanPending" } as unknown as UploadItem,
];

const uploads = { snapshot: () => items, subscribe: () => () => undefined, retry: vi.fn(), pause: vi.fn(), cancel: vi.fn(), dismiss: vi.fn(), resume: vi.fn() };

const api = {
  uploads: { mine: vi.fn() },
  exports: { get: vi.fn(), manifestSignature: vi.fn(), signingKeys: vi.fn() },
};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  useRuntime: () => ({ uploads }),
  useSession: () => ({ status: "authenticated", session: { organizationId: ORG }, hasCapability: () => true }),
}));

vi.mock("../../exports", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../../exports")>()),
  useExportRunner: () => null,
  useExportRunnerEntry: () => undefined,
}));

vi.mock("@tanstack/react-router", () => ({ Link: ({ children }: { children: ReactNode }) => <a href="#">{children}</a> }));

const { UploadCenterPage } = await import("../pages/UploadCenterPage");
const { ExportJobCard } = await import("../components/ExportJobCard");

function exportJob(state: string): ExportJobResponse {
  return {
    exportJobId: JOB,
    organizationId: ORG,
    exportIntent: "AuthorizedProjection",
    exportFormat: "Csv",
    scopeKind: "RecordList",
    formDefinitionId: null,
    documentsIncluded: true,
    relatedRecordsIncluded: true,
    presentationIanaTimeZoneId: "America/Toronto",
    exportJobState: state,
    jobRevision: 1,
    totalRecordCount: 2,
    processedRecordCount: 1,
    publishedRecordCount: 0,
    committedPartCount: 1,
    exportedDocumentCount: 1,
    artifactPlaintextBytes: 4096,
    manifestSha256: state === "Ready" ? "ab".repeat(32) : null,
    lastErrorCode: null,
    retryable: false,
    invalidationReasonCode: null,
    createdOn: "2026-11-28T10:00:00Z",
    generationDeadlineOn: "2026-11-29T10:00:00Z",
    scopeExpiresOn: null,
    readyOn: null,
    expiresOn: state === "Ready" ? "2026-11-29T10:00:00Z" : null,
    terminalOn: null,
    lossy: false,
  } as ExportJobResponse;
}

function wrap(node: ReactNode) {
  return render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{node}</QueryClientProvider>);
}

/** The longest static fragment (between placeholders) of every English message whose French differs, when it is long enough to be telling. */
function englishFragments(): string[] {
  const texts = (message: Message) => (typeof message === "string" ? [message] : Object.values(message).filter((value): value is string => typeof value === "string"));
  const fragments: string[] = [];
  for (const [key, message] of Object.entries(en)) {
    const translated = (fr as Record<string, Message>)[key]!;
    if (JSON.stringify(translated) === JSON.stringify(message)) continue;
    for (const text of texts(message)) {
      const longest = text.split(/\{[A-Za-z_][A-Za-z0-9_]*\}/).reduce((a, b) => (b.trim().length > a.length ? b.trim() : a), "");
      if (longest.length >= 12) fragments.push(longest);
    }
  }
  return fragments;
}

function expectNoEnglish(container: HTMLElement) {
  const attributes = [...container.ownerDocument.body.querySelectorAll("[aria-label],[title],[placeholder]")].flatMap((element) => ["aria-label", "title", "placeholder"].map((name) => element.getAttribute(name) ?? ""));
  const shown = [container.ownerDocument.body.textContent ?? "", ...attributes].join("\n");
  expect(englishFragments().filter((fragment) => shown.includes(fragment))).toEqual([]);
}

beforeEach(() => {
  vi.clearAllMocks();
  api.uploads.mine.mockResolvedValue({
    result: [{ uploadSessionId: "s9", originalFileName: "ancien.pdf", sessionState: "Open", failureReasonCode: null, sessionExpiresOn: "2026-11-29T10:00:00Z", receivedChunkIndexes: [0], expectedChunkCount: 3 }],
  });
  api.exports.get.mockImplementation(async () => ({ result: exportJob("Ready") }));
  api.exports.manifestSignature.mockResolvedValue({ result: { signingKeyName: "export-manifest-seal-v1", signingKeyVersion: 2 } });
  api.exports.signingKeys.mockResolvedValue({ result: { keys: [{ keyName: "export-manifest-seal-v1", keyVersion: 2, sha256Fingerprint: "cd".repeat(32), notBefore: null, notAfter: null, currentSigningKey: true }] } });
});

afterEach(() => resetLanguageSource());

describe("jobs interface text", () => {
  it("has a complete French catalog with the same keys", () => {
    expect(Object.keys(fr).sort()).toEqual(Object.keys(en).sort());
  });

  it("renders the Upload Center in French; file names and codes are not translated and the server detail is never shown", async () => {
    setLanguageSource(french);
    const { container } = wrap(<UploadCenterPage />);
    expect(screen.getByRole("heading", { name: "Centre de téléversement" })).toBeInTheDocument();
    expect(screen.getByText("rapport.pdf")).toBeInTheDocument();
    expect(screen.getByText("L'analyse antimaliciel a refusé le fichier. Il n'a pas été ajouté à la fiche.")).toBeInTheDocument();
    expect(screen.getByText("Traitement (en attente de l'analyse antimaliciel)")).toBeInTheDocument();
    expect(screen.getByRole("progressbar", { name: "Transfert de rapport.pdf" })).toBeInTheDocument();
    expect(await screen.findByText("ancien.pdf")).toBeInTheDocument();
    expect(screen.getByText("1 / 3 segments")).toBeInTheDocument();
    expect(screen.getByText("En attente du reste du fichier")).toBeInTheDocument();
    expect(screen.queryByText(/Scanner verdict|Infected/)).toBeNull();
    expectNoEnglish(container);
  });

  it("renders a ready export card in French with counts, the verification steps and the signing key; ids and digests unchanged", async () => {
    setLanguageSource(french);
    const { container } = wrap(<ExportJobCard initial={exportJob("Ready")} />);
    expect(await screen.findByText("Comment vérifier cette exportation")).toBeInTheDocument();
    expect(screen.getByText("· 2 fiches sélectionnées")).toBeInTheDocument();
    expect(screen.getByText("· avec les documents")).toBeInTheDocument();
    expect(screen.getByText("ab".repeat(32))).toBeInTheDocument();
    expect(await screen.findByRole("list", { name: "Clés de signature" })).toHaveTextContent(/export-manifest-seal-v1, version 2 \(actuelle\).*valide depuis le début, sans date de fin/);
    expect(screen.getByRole("button", { name: "Télécharger" })).toBeInTheDocument();
    expectNoEnglish(container);
  });

  it("selects plural forms by language (French 0 and 1 are singular)", () => {
    const fren = textIn("fr");
    const engl = textIn("en");
    expect([0, 1, 2].map((count) => fren("jobs.exportCard.documents", { count }))).toEqual(["0 document", "1 document", "2 documents"]);
    expect([0, 1, 2].map((count) => engl("jobs.exportCard.documents", { count }))).toEqual(["0 documents", "1 document", "2 documents"]);
    expect([1, 2].map((count) => fren("jobs.importCard.itemsInFile", { count }))).toEqual(["1 fiche dans le fichier", "2 fiches dans le fichier"]);
    expect([1, 2].map((count) => engl("jobs.exportCard.processedRecords", { processed: 1, count }))).toEqual(["1 of 1 record", "1 of 2 records"]);
  });

  it("maps upload states, phases and failure codes in French and never looks past the code", () => {
    setLanguageSource(french);
    expect(uploadSessionStateText("Committed")).toBe("Ajouté à la fiche");
    expect(uploadSessionStateText("SomethingNew")).toBe("En cours");
    expect(uploadFailureText("PROCESSING_ERROR:Npgsql connection reset")).toBe("Le fichier n'a pas pu être traité ; il n'a donc pas été ajouté à la fiche. Téléversez-le de nouveau plus tard.");
    expect(uploadFailureText("UNKNOWN_CODE:detail")).toBe("Le téléversement n'a pas pu être terminé. Téléversez le fichier de nouveau.");
    expect(uploadPhaseText("Ready", null)).toBe("Prêt");
    expect(uploadPhaseText("Processing", null)).toBe("Traitement (en file d'attente)");
  });
});
