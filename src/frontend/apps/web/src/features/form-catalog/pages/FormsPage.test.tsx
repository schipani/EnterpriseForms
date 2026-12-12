import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, within } from "@testing-library/react";
import type { ReactNode } from "react";
import { describe, expect, it, vi } from "vitest";

/** P1 (G0 row 17, A5): one primary action per view; row actions are secondary anchors, never a Button inside a Link. */

const forms = [
  { formDefinitionId: "f1", formDefinitionName: "Case intake", formDefinitionDescription: "", lifecycleStatus: "Active", currentVersionNumber: 2, currentFormVersionId: "v2", hasDraft: false, canDesign: true, canCreateRecord: true, modifiedOn: "2026-11-30T12:00:00Z", formDefinitionRevision: 3, versionBehavior: "Latest", formNameSourceLanguage: "en", formNameTranslations: {} },
  { formDefinitionId: "f2", formDefinitionName: "Witness statement", formDefinitionDescription: "", lifecycleStatus: "Active", currentVersionNumber: 1, currentFormVersionId: "v1", hasDraft: false, canDesign: false, canCreateRecord: true, modifiedOn: "2026-11-30T12:00:00Z", formDefinitionRevision: 1, versionBehavior: "Latest", formNameSourceLanguage: "en", formNameTranslations: {} },
];
const api = { forms: { list: vi.fn(async () => ({ result: forms })) } };

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  useSession: () => ({ hasCapability: () => true }),
  useRuntime: () => ({ coordinator: { execute: vi.fn() } }),
}));
vi.mock("@tanstack/react-router", () => ({
  Link: ({ to, params, children, className }: { to: string; params?: Record<string, string>; children: ReactNode; className?: string }) => (
    <a href={Object.entries(params ?? {}).reduce((path, [key, value]) => path.replace("$" + key, value), to)} className={className}>
      {children}
    </a>
  ),
  useNavigate: () => vi.fn(),
}));

const { FormsPage } = await import("./FormsPage");

describe("FormsPage actions (A5)", () => {
  it("has one primary action (New form); Design and New record are secondary links with the row's route, not buttons inside links", async () => {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={client}>
        <FormsPage />
      </QueryClientProvider>,
    );
    const table = await screen.findByRole("table", { name: "Form definitions" });
    const newForm = screen.getByRole("link", { name: "New form" });
    expect(newForm).toHaveAttribute("href", "/app/forms/new");
    expect(newForm.className).toContain("bg-primary");
    const rows = within(table).getAllByRole("row").slice(1);
    expect(rows).toHaveLength(2);
    const design = within(rows[0]!).getByRole("link", { name: "Design" });
    expect(design).toHaveAttribute("href", "/app/forms/f1/design");
    expect(design.className).toContain("bg-secondary");
    for (const row of rows) {
      const newRecord = within(row).getByRole("link", { name: "New record" });
      expect(newRecord.className).toContain("bg-secondary");
      expect(newRecord.className).not.toContain("bg-primary");
    }
    expect(within(rows[1]!).queryByRole("link", { name: "Design" })).toBeNull();
    expect(document.querySelectorAll("a button")).toHaveLength(0);
    expect(document.querySelectorAll('[data-card-variant="plain"]')).toHaveLength(0);
  });
});
