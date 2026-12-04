import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { describe, expect, it, vi } from "vitest";

const detail = (canCreateRecord: boolean, published: boolean) => ({
  summary: { formDefinitionId: "f1", formDefinitionName: "Case intake", formDefinitionDescription: "Collects the first facts of a case.", lifecycleStatus: "Active", currentVersionNumber: published ? 3 : null, currentFormVersionId: published ? "v3" : null, hasDraft: false, canDesign: false, canCreateRecord, modifiedOn: "2026-11-30T12:00:00Z", formDefinitionRevision: 1, versionBehavior: "Hybrid", formNameSourceLanguage: "en", formNameTranslations: null },
  fields: [
    { fieldDefinitionId: "a", fieldKey: "name", fieldDisplayName: "Full name", fieldDescription: "", fieldDataType: "String", fieldClassification: "Confidential", lifecycleStatus: "Available", options: [] },
    { fieldDefinitionId: "b", fieldKey: "old", fieldDisplayName: "Retired field", fieldDescription: "", fieldDataType: "Date", fieldClassification: "Internal", lifecycleStatus: "Retired", options: [] },
  ],
  currentVersion: published ? { versionNumber: 3 } : null,
  draft: null,
  relationships: [],
});
let current = detail(true, true);
const api = { forms: { get: vi.fn(async () => ({ result: current })) } };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({ ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()), useApi: () => api }));
vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
  useParams: () => ({ formDefinitionId: "f1" }),
}));

const { FormDetailsPage } = await import("./FormDetailsPage");
const renderPage = () => render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><FormDetailsPage /></QueryClientProvider>);

describe("PG-013 form details", () => {
  it("shows purpose, only the available fields and the create action", async () => {
    current = detail(true, true);
    renderPage();
    expect(await screen.findByText("Collects the first facts of a case.")).toBeInTheDocument();
    expect(screen.getByText("Full name")).toBeInTheDocument();
    expect(screen.queryByText("Retired field")).not.toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Create a record" })).toHaveAttribute("href", "/app/forms/$formDefinitionId/records/new");
  });

  it("offers no create action without the permission or a published version", async () => {
    current = detail(false, true);
    const { unmount } = renderPage();
    expect(await screen.findByText(/not allowed to create records/)).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Create a record" })).not.toBeInTheDocument();
    unmount();
    current = detail(true, false);
    renderPage();
    expect(await screen.findByText(/no published version yet/)).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Create a record" })).not.toBeInTheDocument();
  });
});
