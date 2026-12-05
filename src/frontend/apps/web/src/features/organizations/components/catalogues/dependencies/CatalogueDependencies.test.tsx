import { resetLanguageSource } from "@enterpriseforms/i18n";
import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { Outlet, RouterProvider, createMemoryHistory, createRootRoute, createRoute, createRouter } from "@tanstack/react-router";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { axeViolations, option, problem, renderWithClient } from "../catalogueTestSupport";
import { useReportUnsavedChanges } from "../unsavedChanges";
import { DEPENDENCY_SECTIONS, dependencyPath } from "./dependencySections";

vi.setConfig({ testTimeout: 30_000 });

const api = { lookup: vi.fn(), listOptions: vi.fn(), policies: vi.fn(), updatePolicies: vi.fn(), bulkUpdatePolicies: vi.fn(), listDependencies: vi.fn(), updateListDependencies: vi.fn(), catalogLists: vi.fn(), updateListConfiguration: vi.fn() };
const shared = { regional: { settings: vi.fn() }, forms: { list: vi.fn() }, optionLists: { list: vi.fn() } };
let capabilities: string[] = ["organization.manage"];

vi.mock("../../../api/catalogueApi", async (importOriginal) => ({ ...(await importOriginal<typeof import("../../../api/catalogueApi")>()), useCatalogueApi: () => api }));
vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => shared,
  useSession: () => ({ hasCapability: (c: string) => capabilities.includes(c), session: { organizationId: "org-1" } }),
}));

const { DependenciesLayout } = await import("./DependenciesLayout");
const { DependencySectionPage } = await import("./DependencySectionPage");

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

/** A stand-in section that holds unsaved changes (the real editors report their own through the same hook). */
function Unsaved() {
  useReportUnsavedChanges("test", 2);
  return <p>unsaved section</p>;
}

function renderSections(path = dependencyPath(DEPENDENCY_SECTIONS[0]!), extra = false) {
  const root = createRootRoute({ component: Outlet });
  const layout = createRoute({ getParentRoute: () => root, path: "/app/organization/catalogs/dependencies", component: DependenciesLayout });
  const sections = DEPENDENCY_SECTIONS.map((section) => createRoute({ getParentRoute: () => layout, path: section.path, component: () => (extra && section.key === "region-country" ? <Unsaved /> : <DependencySectionPage sectionKey={section.key} />) }));
  const elsewhere = createRoute({ getParentRoute: () => root, path: "/app/organization/branding", component: () => <h1>Branding page</h1> });
  const router = createRouter({ routeTree: root.addChildren([layout.addChildren(sections), elsewhere]), history: createMemoryHistory({ initialEntries: [path] }) });
  return { router, ...renderWithClient(<RouterProvider router={router} />) };
}

const navigationLink = (name: string) => within(screen.getByRole("list", { name: "Catalogue Dependencies" })).getByRole("link", { name });

describe("PG-045 Catalogue Dependencies sections (BL-UX-02 follow-up)", () => {
  it("shows only the selected section: its own heading, the read-only notice and its editor; passes axe", async () => {
    const { container } = renderSections();
    expect(await screen.findByRole("heading", { level: 1, name: "Countries by Region" })).toBeInTheDocument();
    expect(screen.getAllByRole("heading", { level: 1 })).toHaveLength(1);
    expect(screen.getByText(/is built in and cannot be changed/)).toBeInTheDocument();
    expect(await screen.findByText("Choose a region to see its countries.")).toBeInTheDocument();
    // The other sections' content is not on the page.
    expect(screen.queryByText("Choose a country to see its provinces, territories or states.")).not.toBeInTheDocument();
    expect(screen.queryByText("There are no dependent lists you can manage.")).not.toBeInTheDocument();
    expect(await axeViolations(container)).toEqual([]);
  });

  it("lists the sections beneath Catalogue Dependencies with the current one marked, and the item itself expanded", async () => {
    renderSections();
    await screen.findByRole("heading", { level: 1, name: "Countries by Region" });
    expect(screen.getByRole("link", { name: "Catalogue Dependencies" })).toHaveAttribute("aria-expanded", "true");
    expect(within(screen.getByRole("list", { name: "Catalogue Dependencies" })).getAllByRole("link").map((a) => a.textContent)).toEqual(["Countries by Region", "Provinces, Territories and States by Country", "Organization Dependent Lists"]);
    expect(navigationLink("Countries by Region")).toHaveAttribute("aria-current", "page");
    expect(screen.getByRole("link", { name: "Catalogues and Availability" })).toHaveAttribute("aria-expanded", "false");
  });

  it("opens each section at its own address and moves between them with the navigation", async () => {
    const user = userEvent.setup();
    const { router } = renderSections();
    await screen.findByRole("heading", { level: 1, name: "Countries by Region" });
    await user.click(navigationLink("Provinces, Territories and States by Country"));
    expect(await screen.findByRole("heading", { level: 1, name: "Provinces, Territories and States by Country" })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe("/app/organization/catalogs/dependencies/subdivisions-by-country");
    expect(await screen.findByText("Choose a country to see its provinces, territories or states.")).toBeInTheDocument();
    expect(screen.queryByText("Choose a region to see its countries.")).not.toBeInTheDocument();
    await user.click(navigationLink("Organization Dependent Lists"));
    expect(await screen.findByText("There are no dependent lists you can manage.")).toBeInTheDocument();
    expect(screen.queryByText(/is built in and cannot be changed/)).not.toBeInTheDocument();
    router.history.back();
    expect(await screen.findByRole("heading", { level: 1, name: "Provinces, Territories and States by Country" })).toBeInTheDocument();
  });

  it("opens directly on a section address (bookmark or refresh)", async () => {
    renderSections("/app/organization/catalogs/dependencies/dependent-lists");
    expect(await screen.findByRole("heading", { level: 1, name: "Organization Dependent Lists" })).toBeInTheDocument();
    expect(navigationLink("Organization Dependent Lists")).toHaveAttribute("aria-current", "page");
  });

  it("shows only an owner notice without the owner capability, and loads nothing", async () => {
    capabilities = ["security.administer"];
    renderSections();
    expect(await screen.findByText("Organization owners only")).toBeInTheDocument();
    expect(api.policies).not.toHaveBeenCalled();
    expect(api.catalogLists).not.toHaveBeenCalled();
  });

  it("asks before leaving a section that holds unsaved changes; Stay keeps it and Leave moves on", async () => {
    const user = userEvent.setup();
    const { router } = renderSections(dependencyPath(DEPENDENCY_SECTIONS[0]!), true);
    await screen.findByText("unsaved section");
    await user.click(navigationLink("Organization Dependent Lists"));
    const dialog = await screen.findByRole("dialog", { name: "Leave without saving?" });
    expect(within(dialog).getByText("You have 2 unsaved changes.")).toBeInTheDocument();
    await user.click(within(dialog).getByRole("button", { name: "Stay" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
    expect(router.state.location.pathname).toBe("/app/organization/catalogs/dependencies/countries-by-region");
    await user.click(navigationLink("Organization Dependent Lists"));
    await user.click(within(await screen.findByRole("dialog", { name: "Leave without saving?" })).getByRole("button", { name: "Leave and discard changes" }));
    expect(await screen.findByRole("heading", { level: 1, name: "Organization Dependent Lists" })).toBeInTheDocument();
  });

  it("does not ask when nothing is unsaved", async () => {
    const user = userEvent.setup();
    renderSections();
    await screen.findByRole("heading", { level: 1, name: "Countries by Region" });
    await user.click(navigationLink("Organization Dependent Lists"));
    expect(await screen.findByRole("heading", { level: 1, name: "Organization Dependent Lists" })).toBeInTheDocument();
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
  });
});
