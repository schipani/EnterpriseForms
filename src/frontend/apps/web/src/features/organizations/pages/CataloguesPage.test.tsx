import { resetLanguageSource } from "@enterpriseforms/i18n";
import { screen } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { axeViolations, option, problem, renderWithClient } from "../components/catalogues/catalogueTestSupport";

// User-event interactions over Radix controls are slow on a loaded CI machine; the default 5 s is too tight.
vi.setConfig({ testTimeout: 30_000 });

const api = { lookup: vi.fn(), listOptions: vi.fn(), policies: vi.fn(), updatePolicies: vi.fn(), bulkUpdatePolicies: vi.fn(), listDependencies: vi.fn(), updateListDependencies: vi.fn(), catalogLists: vi.fn(), updateListConfiguration: vi.fn() };
const shared = { regional: { settings: vi.fn() }, forms: { list: vi.fn() }, optionLists: { list: vi.fn() } };
let capabilities: string[] = ["organization.manage"];

vi.mock("../api/catalogueApi", async (importOriginal) => ({ ...(await importOriginal<typeof import("../api/catalogueApi")>()), useCatalogueApi: () => api }));
vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => shared,
  useSession: () => ({ hasCapability: (c: string) => capabilities.includes(c), session: { organizationId: "org-1" } }),
}));
vi.mock("@tanstack/react-router", () => ({
  Link: ({ to, children, className }: { to: string; children: ReactNode; className?: string }) => <a href={to} className={className}>{children}</a>,
  useRouterState: () => "/app/organization/catalogs/dependencies",
}));

const { CatalogueDependenciesPage, canManageCatalogues } = await import("./CataloguesPage");

beforeEach(() => {
  vi.clearAllMocks();
  capabilities = ["organization.manage"];
  shared.forms.list.mockResolvedValue({ result: [] });
  shared.optionLists.list.mockResolvedValue({ result: [] });
  api.listDependencies.mockResolvedValue({ policyRevision: 1, maps: [], dependencies: [], nextCursor: null });
  api.catalogLists.mockResolvedValue({ policyRevision: 1, listOptionPolicyRevision: 1, lists: [] });
  api.lookup.mockResolvedValue({ effectiveOptions: [option({ key: "CA", label: "Canada" })], policyRevision: 1, nextCursor: null, defaultOptionId: null });
  api.policies.mockRejectedValue(problem(503, "CATALOG_INTEGRITY_UNVERIFIED"));
});
afterEach(() => resetLanguageSource());

describe("PG-044 owner capability", () => {
  it("accepts the finer catalogue capabilities as navigation hints", () => {
    expect(canManageCatalogues((c) => c === "organization.catalog.manage")).toBe(true);
    expect(canManageCatalogues((c) => c === "security.administer")).toBe(false);
  });
});

describe("PG-045 Catalogue dependencies", () => {
  it("shows the built-in associations as read-only views and the organization list editor; passes axe", async () => {
    const { container } = renderWithClient(<CatalogueDependenciesPage />);
    expect(screen.getByRole("heading", { level: 1, name: "Catalogue Dependencies" })).toBeInTheDocument();
    expect(screen.getByText(/is built in and cannot be changed/)).toBeInTheDocument();
    expect(await screen.findByText("Choose a region to see its countries.")).toBeInTheDocument();
    expect(screen.getByText("Choose a country to see its provinces, territories or states.")).toBeInTheDocument();
    expect(await screen.findByText("There are no dependent lists you can manage.")).toBeInTheDocument();
    expect(await axeViolations(container)).toEqual([]);
  }, 30_000);
});
