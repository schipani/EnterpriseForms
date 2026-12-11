import type { DocumentSummaryResponse } from "@enterpriseforms/api-client";
import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

/** Phase C14: the document collection renders its interface in French; file names stay as stored; the label keeps its language. */

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ documents: { remove: vi.fn(), get: vi.fn() } }),
  useRuntime: () => ({ uploads: { enqueue: vi.fn(), retry: vi.fn(), pause: vi.fn(), cancel: vi.fn(), dismiss: vi.fn() } }),
}));

vi.mock("../../jobs", () => ({ useUploadItems: () => [], phaseTone: () => "neutral" }));

const { DocumentCollection, formatBytes } = await import("./DocumentCollection");

const document: DocumentSummaryResponse = {
  fileAttachmentId: "a1",
  fieldDefinitionId: "f1",
  originalFileName: "statement.pdf",
  currentVersionNumber: 2,
  detectedContentType: "application/pdf",
  plaintextSizeBytes: 2048,
  scanVerdict: "Clean",
  attachmentLifecycleState: "Ready",
  uploadedOn: "2026-11-30T12:00:00Z",
  uploadedByUserId: "u1",
  inAcceptedManifest: true,
};

afterEach(() => resetLanguageSource());

describe("document collection in French", () => {
  it("renders interface text, codes and sizes in French and keeps data and the label's language", () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    render(
      <QueryClientProvider client={new QueryClient()}>
        <DocumentCollection formRecordId="r1" fieldDefinitionId="f1" label="Pièces" labelAttributes={{ lang: "fr", dir: "ltr" }} documents={[document]} policy={undefined} canEdit contentRevision={3} onChanged={vi.fn()} />
      </QueryClientProvider>,
    );
    expect(screen.getByText("Déposez des fichiers ici ou")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Parcourir les fichiers pour Pièces" })).toBeInTheDocument();
    expect(screen.getByText("1 document")).toBeInTheDocument();
    expect(screen.getByText("Version 2")).toBeInTheDocument();
    expect(screen.getByText("statement.pdf")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Télécharger statement.pdf" })).toBeInTheDocument();
    expect(screen.getByRole("list", { name: "Pièces" })).toBeInTheDocument();
    expect(screen.getAllByText("Pièces").some((node) => node.tagName === "BDI" && node.getAttribute("lang") === "fr")).toBe(true);
    expect(screen.queryByText("Browse files")).not.toBeInTheDocument();
  });

  it("formats sizes with the localized unit", () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    expect(formatBytes(512)).toMatch(/^512 o$/);
    expect(formatBytes(2048)).toMatch(/Ko$/);
    resetLanguageSource();
    expect(formatBytes(2048)).toMatch(/KB$/);
  });
});
