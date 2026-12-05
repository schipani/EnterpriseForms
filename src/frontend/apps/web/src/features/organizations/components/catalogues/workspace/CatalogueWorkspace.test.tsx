import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { act, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { Outlet, RouterProvider, createMemoryHistory, createRootRoute, createRoute, createRouter } from "@tanstack/react-router";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { CatalogOptionPolicyResponse } from "../../../api/catalogueApi";
import { axeViolations, option, policiesPage, policyEntry, problem, renderWithClient } from "../catalogueTestSupport";
import { CATALOGUE_SECTIONS, cataloguePath } from "./catalogueSections";

// User-event interactions over Radix controls and a real router are slow on a loaded CI machine.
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

const { CatalogueWorkspaceLayout, groupsNeedingReplacement } = await import("./CatalogueWorkspaceLayout");
const { CatalogueSectionPage } = await import("./CatalogueSectionPage");

/** What the (mocked) server holds per catalogue type; the list and summary queries both read it, with the server's own filtering. */
let store: Record<string, { revision: number; entries: CatalogOptionPolicyResponse[] }> = {};

function seed() {
  store = {
    COUNTRY: {
      revision: 7,
      entries: [
        policyEntry({ optionKey: "CA", label: "Canada", isDefault: true }),
        policyEntry({ optionKey: "US", label: "United States" }),
        policyEntry({ optionKey: "MX", label: "Mexico", isOptionEnabled: false, availabilityStatus: "DisabledByOrganization" }),
      ],
    },
    LANGUAGE: {
      revision: 3,
      entries: [
        policyEntry({ optionKey: "en", label: "English", isDefault: true }),
        policyEntry({ optionKey: "fr", label: "French" }),
        policyEntry({ optionKey: "it", label: "Italian", isOptionEnabled: false, availabilityStatus: "AwaitingEnablement" }),
      ],
    },
    ADMINISTRATIVE_DIVISION: {
      revision: 5,
      entries: [policyEntry({ optionKey: "CA-ON", label: "Ontario" }), policyEntry({ optionKey: "CA-QC", label: "Quebec" })],
    },
    TIME_ZONE: { revision: 2, entries: [policyEntry({ optionKey: "America/Toronto", label: "Eastern Time (Toronto)" })] },
  };
}

beforeEach(() => {
  vi.clearAllMocks();
  capabilities = ["organization.manage"];
  seed();
  shared.forms.list.mockResolvedValue({ result: [] });
  shared.optionLists.list.mockResolvedValue({ result: [] });
  shared.regional.settings.mockResolvedValue({ result: { defaultCountryCode: "CA", defaultIanaTimeZoneId: "America/Toronto", defaultLanguageCode: "en", organizationSettingRevision: 4, isSystemDefault: false, catalogVersion: "t", headRevisions: { ORGANIZATION_DEFAULTS: 11 } } });
  api.catalogLists.mockResolvedValue({ policyRevision: 1, listOptionPolicyRevision: 1, lists: [] });
  api.lookup.mockImplementation(async (type: string) => ({
    effectiveOptions: type === "COUNTRY" ? [option({ key: "CA", label: "Canada" }), option({ key: "US", label: "United States" })] : type === "REGION" ? [option({ key: "NORTH_AMERICA", label: "North America" })] : [],
    policyRevision: 1,
    nextCursor: null,
    defaultOptionId: null,
  }));
  api.policies.mockImplementation(async (type: string, query: { search?: string; status?: string }) => {
    const held = store[type];
    if (!held) {
      return policiesPage(type, []);
    }
    const shown = held.entries.filter((entry) => (!query.status || (query.status === "Enabled") === entry.isOptionEnabled) && (!query.search || entry.label.toLowerCase().includes(query.search.toLowerCase())));
    return policiesPage(type, shown, { policyRevision: held.revision });
  });
  api.bulkUpdatePolicies.mockResolvedValue({});
});
afterEach(() => resetLanguageSource());

function renderWorkspace(path = "/app/organization/catalogs/countries") {
  const root = createRootRoute({ component: Outlet });
  const layout = createRoute({ getParentRoute: () => root, path: "/app/organization/catalogs", component: CatalogueWorkspaceLayout });
  const sections = CATALOGUE_SECTIONS.map((section) => createRoute({ getParentRoute: () => layout, path: section.path, component: () => <CatalogueSectionPage sectionKey={section.key} /> }));
  const elsewhere = createRoute({ getParentRoute: () => root, path: "/app/organization/branding", component: () => <h1>Branding page</h1> });
  const router = createRouter({ routeTree: root.addChildren([layout.addChildren(sections), elsewhere]), history: createMemoryHistory({ initialEntries: [path] }) });
  const view = renderWithClient(<RouterProvider router={router} />);
  return { router, ...view };
}

const row = (key: string) => screen.getAllByTestId("catalog-entry").find((li) => li.getAttribute("data-entry-key") === key)!;
const switchOf = (key: string) => within(row(key)).getByRole("switch");
const navigationLink = (name: string) => within(screen.getByRole("list", { name: "Catalogues and Availability" })).getByRole("link", { name });

async function openReview(user: ReturnType<typeof userEvent.setup>) {
  await user.click(screen.getByRole("button", { name: "Review and save changes" }));
  return screen.findByRole("dialog", { name: "Review and apply" });
}

describe("PG-044 Catalogues and Availability workspace (BL-UX-02)", () => {
  it("shows the selected catalogue only, as compact rows with an availability switch and its state in words; passes axe", async () => {
    const { container } = renderWorkspace();
    expect(await screen.findByRole("heading", { level: 1, name: "Countries" })).toBeInTheDocument();
    expect(await screen.findByText("Canada")).toBeInTheDocument();
    expect(screen.getAllByRole("heading", { level: 1 })).toHaveLength(1);
    // One catalogue at a time: no other catalogue's options are on the page.
    expect(screen.queryByText("English")).not.toBeInTheDocument();
    expect(screen.queryByTestId("catalog-section-languages")).not.toBeInTheDocument();
    expect(within(row("CA")).getByRole("switch")).toHaveAttribute("aria-checked", "true");
    expect(row("CA")).toHaveTextContent("Enabled");
    expect(row("CA")).toHaveTextContent("Organization default");
    expect(within(row("MX")).getByRole("switch")).toHaveAttribute("aria-checked", "false");
    expect(row("MX")).toHaveTextContent("Disabled");
    await waitFor(() => expect(screen.getByTestId("catalog-counts")).toHaveTextContent("Enabled2"));
    expect(screen.getByTestId("catalog-counts")).toHaveTextContent("Disabled1");
    expect(screen.queryByTestId("catalog-save-bar")).not.toBeInTheDocument();
    expect(await axeViolations(container)).toEqual([]);
  });

  it("opens the sidebar item at the default section and lists the catalogue sections beneath it, marking the current one", async () => {
    renderWorkspace();
    await screen.findByRole("heading", { level: 1, name: "Countries" });
    const parent = screen.getByRole("link", { name: "Catalogues and Availability" });
    expect(parent).toHaveAttribute("aria-expanded", "true");
    expect(parent).toHaveAttribute("href", cataloguePath(CATALOGUE_SECTIONS[0]!));
    const sections = within(screen.getByRole("list", { name: "Catalogues and Availability" })).getAllByRole("link");
    expect(sections.slice(0, 4).map((a) => a.textContent)).toEqual(["Countries", "Languages", "Provinces and Territories", "Time Zones"]);
    expect(navigationLink("Countries")).toHaveAttribute("aria-current", "page");
  });

  it("changes nothing on the server until the changes are reviewed and saved, then sends one bulk command with the revisions and the reason", async () => {
    const user = userEvent.setup();
    renderWorkspace();
    await screen.findByText("Canada");
    await user.click(switchOf("US"));
    expect(row("US")).toHaveTextContent("Will be disabled");
    expect(screen.getByTestId("catalog-pending")).toHaveTextContent("1 unsaved change");
    expect(screen.getByTestId("catalog-save-bar")).toHaveTextContent("In: Countries");
    await user.click(switchOf("MX"));
    expect(screen.getByTestId("catalog-pending")).toHaveTextContent("2 unsaved changes");
    expect(api.bulkUpdatePolicies).not.toHaveBeenCalled();
    expect(api.updatePolicies).not.toHaveBeenCalled();

    const dialog = await openReview(user);
    expect(within(dialog).getByTestId("catalog-review-list")).toHaveTextContent("United States");
    expect(within(dialog).getByTestId("catalog-review-list")).toHaveTextContent("Mexico");
    // The reason is required and nothing is sent without it.
    await user.click(within(dialog).getByRole("button", { name: "Apply 2 changes" }));
    expect(await within(dialog).findByText("Enter a reason for the change.")).toBeInTheDocument();
    expect(api.bulkUpdatePolicies).not.toHaveBeenCalled();

    await user.type(within(dialog).getByRole("textbox", { name: /Reason for the change/ }), "Region policy");
    await user.click(within(dialog).getByRole("button", { name: "Apply 2 changes" }));
    await waitFor(() => expect(api.bulkUpdatePolicies).toHaveBeenCalledTimes(1));
    const [request, key] = api.bulkUpdatePolicies.mock.calls[0]!;
    expect(request.reasonText).toBe("Region policy");
    expect(request.expectedHeadRevisions).toEqual({ COUNTRY: 7 });
    expect(request.defaultReplacements).toBeUndefined();
    expect(request.changes).toHaveLength(2);
    expect(request.changes).toEqual(expect.arrayContaining([expect.objectContaining({ catalogTypeKey: "COUNTRY", isOptionEnabled: false }), expect.objectContaining({ catalogTypeKey: "COUNTRY", isOptionEnabled: true })]));
    expect(String(key)).toMatch(/^catalog-/);
    expect(await screen.findByText("2 changes applied")).toBeInTheDocument();
    expect(screen.queryByTestId("catalog-save-bar")).not.toBeInTheDocument();
  });

  it("unstages a choice that is returned to its saved state, and Discard changes clears everything", async () => {
    const user = userEvent.setup();
    renderWorkspace();
    await screen.findByText("Canada");
    await user.click(switchOf("US"));
    await user.click(switchOf("US"));
    expect(screen.queryByTestId("catalog-save-bar")).not.toBeInTheDocument();
    await user.click(switchOf("US"));
    await user.click(switchOf("MX"));
    await user.click(screen.getByRole("button", { name: "Discard changes" }));
    expect(screen.queryByTestId("catalog-save-bar")).not.toBeInTheDocument();
    expect(within(row("US")).getByRole("switch")).toHaveAttribute("aria-checked", "true");
    expect(api.bulkUpdatePolicies).not.toHaveBeenCalled();
  });

  it("Enable shown and Disable shown change only the options shown, never those hidden by the search or filter", async () => {
    const user = userEvent.setup();
    renderWorkspace();
    await screen.findByText("Canada");
    await user.type(screen.getByRole("searchbox", { name: /Search Countries/ }), "United");
    await waitFor(() => expect(screen.getAllByTestId("catalog-entry")).toHaveLength(1));
    expect(screen.getByTestId("catalog-scope")).toHaveTextContent("Matching your search or filter: 1 of 3 options in this catalogue.");
    await user.click(screen.getByRole("button", { name: "Disable shown: 1 option" }));
    expect(screen.getByTestId("catalog-pending")).toHaveTextContent("1 unsaved change");
    expect(row("US")).toHaveTextContent("Will be disabled");
    await user.clear(screen.getByRole("searchbox", { name: /Search Countries/ }));
    await waitFor(() => expect(screen.getAllByTestId("catalog-entry")).toHaveLength(3));
    expect(within(row("CA")).getByRole("switch")).toHaveAttribute("aria-checked", "true");
    expect(row("CA")).not.toHaveAttribute("data-changed");
    expect(row("MX")).not.toHaveAttribute("data-changed");
  });

  it("filters by availability on the server", async () => {
    const user = userEvent.setup();
    renderWorkspace();
    await screen.findByText("Canada");
    await user.click(screen.getByRole("button", { name: "Disabled" }));
    await waitFor(() => expect(screen.getAllByTestId("catalog-entry")).toHaveLength(1));
    expect(row("MX")).toBeInTheDocument();
    expect(api.policies).toHaveBeenCalledWith("COUNTRY", expect.objectContaining({ status: "Disabled" }), expect.anything());
  });

  it("keeps unsaved changes while moving between catalogues, and lists every changed catalogue in the one save bar", async () => {
    const user = userEvent.setup();
    renderWorkspace();
    await screen.findByText("Canada");
    await user.click(switchOf("US"));
    await user.click(navigationLink("Languages"));
    expect(await screen.findByRole("heading", { level: 1, name: "Languages" })).toBeInTheDocument();
    await screen.findByText("French");
    expect(navigationLink("Languages")).toHaveAttribute("aria-current", "page");
    expect(screen.getByTestId("catalog-pending")).toHaveTextContent("1 unsaved change");
    await user.click(switchOf("fr"));
    expect(screen.getByTestId("catalog-pending")).toHaveTextContent("2 unsaved changes");
    expect(screen.getByTestId("catalog-save-bar")).toHaveTextContent("In: Countries, Languages");
    // And back: the Countries choice is still staged, and the search/filter of each section is kept per section.
    await user.click(navigationLink("Countries"));
    await screen.findByText("Canada");
    expect(row("US")).toHaveTextContent("Will be disabled");

    const dialog = await openReview(user);
    await user.type(within(dialog).getByRole("textbox", { name: /Reason for the change/ }), "Two catalogues");
    await user.click(within(dialog).getByRole("button", { name: "Apply 2 changes" }));
    await waitFor(() => expect(api.bulkUpdatePolicies).toHaveBeenCalledTimes(1));
    expect(api.bulkUpdatePolicies.mock.calls[0]![0].expectedHeadRevisions).toEqual({ COUNTRY: 7, LANGUAGE: 3 });
    expect(api.bulkUpdatePolicies.mock.calls[0]![0].changes.map((c: { catalogTypeKey: string }) => c.catalogTypeKey).sort()).toEqual(["COUNTRY", "LANGUAGE"]);
  });

  it("asks before leaving the workspace with unsaved changes; Stay keeps them and Leave discards them", async () => {
    const user = userEvent.setup();
    const { router } = renderWorkspace();
    await screen.findByText("Canada");
    await user.click(switchOf("US"));
    await act(async () => {
      void router.navigate({ to: "/app/organization/branding" });
    });
    const dialog = await screen.findByRole("dialog", { name: "Leave without saving?" });
    expect(dialog).toHaveTextContent("You have 1 unsaved change.");
    await user.click(within(dialog).getByRole("button", { name: "Stay" }));
    await waitFor(() => expect(screen.queryByRole("dialog", { name: "Leave without saving?" })).not.toBeInTheDocument());
    expect(router.state.location.pathname).toBe("/app/organization/catalogs/countries");
    expect(screen.getByTestId("catalog-pending")).toHaveTextContent("1 unsaved change");

    await act(async () => {
      void router.navigate({ to: "/app/organization/branding" });
    });
    await user.click(await screen.findByRole("button", { name: "Leave and discard changes" }));
    expect(await screen.findByRole("heading", { level: 1, name: "Branding page" })).toBeInTheDocument();
  });

  it("does not ask when nothing is unsaved", async () => {
    const { router } = renderWorkspace();
    await screen.findByText("Canada");
    await act(async () => {
      await router.navigate({ to: "/app/organization/branding" });
    });
    expect(await screen.findByRole("heading", { level: 1, name: "Branding page" })).toBeInTheDocument();
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
  });

  it("keeps every change when the save is refused as stale, offers reload, and Reload discards the outdated changes", async () => {
    const user = userEvent.setup();
    api.bulkUpdatePolicies.mockRejectedValueOnce(problem(412, "CATALOG_POLICY_CHANGED"));
    renderWorkspace();
    await screen.findByText("Canada");
    await user.click(switchOf("US"));
    const dialog = await openReview(user);
    await user.type(within(dialog).getByRole("textbox", { name: /Reason for the change/ }), "Because");
    await user.click(within(dialog).getByRole("button", { name: "Apply 1 change" }));
    const problemPanel = await within(dialog).findByTestId("catalog-write-problem");
    expect(problemPanel).toHaveAttribute("data-kind", "stale");
    expect(screen.getByTestId("catalog-pending")).toHaveTextContent("1 unsaved change");
    await user.click(within(problemPanel).getByRole("button", { name: "Reload" }));
    await waitFor(() => expect(screen.queryByTestId("catalog-save-bar")).not.toBeInTheDocument());
    expect(within(row("US")).getByRole("switch")).toHaveAttribute("aria-checked", "true");
  });

  it("still explains a stale refusal on the page after the fresh read has cleared the outdated changes and closed the review", async () => {
    const user = userEvent.setup();
    api.bulkUpdatePolicies.mockImplementationOnce(async () => {
      store.COUNTRY!.revision = 8;
      throw problem(412, "CATALOG_POLICY_CHANGED");
    });
    renderWorkspace();
    await screen.findByText("Canada");
    await user.click(switchOf("US"));
    const dialog = await openReview(user);
    await user.type(within(dialog).getByRole("textbox", { name: /Reason for the change/ }), "Because");
    await user.click(within(dialog).getByRole("button", { name: "Apply 1 change" }));
    await waitFor(() => expect(screen.queryByRole("dialog", { name: "Review and apply" })).not.toBeInTheDocument());
    const explanation = await screen.findByTestId("catalog-write-problem");
    expect(explanation).toHaveAttribute("data-kind", "stale");
    expect(screen.queryByTestId("catalog-save-bar")).not.toBeInTheDocument();
    expect(await screen.findByText("Your unapplied changes were cleared")).toBeInTheDocument();
    await user.click(within(explanation).getByRole("button", { name: "Reload" }));
    await waitFor(() => expect(screen.queryByTestId("catalog-write-problem")).not.toBeInTheDocument());
  });

  it("keeps the changes after a refused or failed save and says so; a transport retry reuses the Idempotency-Key", async () => {
    const user = userEvent.setup();
    api.bulkUpdatePolicies.mockRejectedValueOnce(problem(500, "INTERNAL_ERROR")).mockResolvedValueOnce({});
    renderWorkspace();
    await screen.findByText("Canada");
    await user.click(switchOf("US"));
    const dialog = await openReview(user);
    await user.type(within(dialog).getByRole("textbox", { name: /Reason for the change/ }), "Retry");
    await user.click(within(dialog).getByRole("button", { name: "Apply 1 change" }));
    expect(await within(dialog).findByText("Your changes are kept. Go back to editing to correct them, or try again.")).toBeInTheDocument();
    expect(screen.getByTestId("catalog-pending")).toHaveTextContent("1 unsaved change");
    await user.click(within(dialog).getByRole("button", { name: "Apply 1 change" }));
    await waitFor(() => expect(api.bulkUpdatePolicies).toHaveBeenCalledTimes(2));
    expect(api.bulkUpdatePolicies.mock.calls[1]![1]).toBe(api.bulkUpdatePolicies.mock.calls[0]![1]);
  });

  it("needs a replacement before the organization default can be disabled, and sends it in the same command with the defaults revision", async () => {
    const user = userEvent.setup();
    renderWorkspace();
    await screen.findByText("Canada");
    expect(row("CA")).toHaveTextContent("To disable it, you choose its replacement when you save.");
    await user.click(switchOf("CA"));
    const dialog = await openReview(user);
    await user.type(within(dialog).getByRole("textbox", { name: /Reason for the change/ }), "Move default");
    await user.click(within(dialog).getByRole("button", { name: "Apply 1 change" }));
    expect(await within(dialog).findByText("Choose an enabled option to replace the default.")).toBeInTheDocument();
    expect(api.bulkUpdatePolicies).not.toHaveBeenCalled();

    await user.click(within(dialog).getByRole("combobox", { name: /New organization default for Countries/ }));
    await user.click(await screen.findByRole("option", { name: "United States" }));
    await user.click(within(dialog).getByRole("button", { name: "Apply 1 change" }));
    await waitFor(() => expect(api.bulkUpdatePolicies).toHaveBeenCalledTimes(1));
    const request = api.bulkUpdatePolicies.mock.calls[0]![0];
    expect(request.expectedHeadRevisions).toEqual({ COUNTRY: 7, ORGANIZATION_DEFAULTS: 11 });
    expect(request.defaultReplacements).toEqual([expect.objectContaining({ catalogTypeKey: "COUNTRY" })]);
  });

  it("starts again at the first page after a save, because a page cursor is bound to the revision it was issued at", async () => {
    const user = userEvent.setup();
    api.policies.mockImplementation(async (type: string, query: { cursor?: string }) => {
      const held = store[type]!;
      if (query.cursor && query.cursor !== `at-${held.revision}`) {
        throw problem(422, "CURSOR_INVALID");
      }
      return policiesPage(type, held.entries, { policyRevision: held.revision, nextCursor: query.cursor ? null : `at-${held.revision}` });
    });
    api.bulkUpdatePolicies.mockImplementation(async () => {
      store.COUNTRY!.revision = 8;
      return {};
    });
    renderWorkspace();
    await screen.findByText("Canada");
    await user.click(screen.getByRole("button", { name: /next/i }));
    await waitFor(() => expect(api.policies.mock.calls.some(([, query]) => query.cursor === "at-7")).toBe(true));
    await user.click(switchOf("US"));
    const dialog = await openReview(user);
    await user.type(within(dialog).getByRole("textbox", { name: /Reason for the change/ }), "Page two");
    await user.click(within(dialog).getByRole("button", { name: "Apply 1 change" }));
    await waitFor(() => expect(screen.queryByTestId("catalog-save-bar")).not.toBeInTheDocument());
    const staleCursorCalls = () => api.policies.mock.calls.filter(([type, query]) => type === "COUNTRY" && query.cursor === "at-7").length;
    const before = staleCursorCalls();
    // The list is shown again (no error panel), read from the first page at the new revision; the old cursor is never used with it.
    expect(await screen.findByText("Canada")).toBeInTheDocument();
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
    expect(staleCursorCalls()).toBe(before);
  });

  it("asks for a replacement default per list of list items, never one for several lists", () => {
    const entryOf = (optionListId: string, optionKey: string, isDefault: boolean) => policyEntry({ optionKey, label: optionKey, isDefault, optionListId });
    const staged = new Map([
      [
        "LIST_OPTION" as const,
        {
          revision: 4,
          changes: new Map([
            ["a1", { entry: entryOf("list-a", "A1", false), enabled: false }],
            ["b1", { entry: entryOf("list-b", "B1", true), enabled: false }],
            ["c1", { entry: entryOf("list-c", "C1", true), enabled: true }],
          ]),
        },
      ],
    ]);
    const groups = groupsNeedingReplacement(staged, false);
    expect(groups.map((group) => group.optionListId)).toEqual(["list-b"]);
    expect(groupsNeedingReplacement(staged, true).map((group) => group.optionListId)).toEqual(["list-a", "list-b"]);
  });

  it("drops changes chosen at an older revision when the catalogue changed meanwhile, and says so", async () => {
    const user = userEvent.setup();
    renderWorkspace();
    await screen.findByText("Canada");
    await user.click(switchOf("US"));
    store.COUNTRY!.revision = 8;
    await user.click(screen.getByRole("button", { name: "Refresh Countries" }));
    expect(await screen.findByText("Your unapplied changes were cleared")).toBeInTheDocument();
    expect(screen.queryByTestId("catalog-save-bar")).not.toBeInTheDocument();
  });

  it("fails closed for the section when the catalogue cannot be verified: no options and no switches", async () => {
    api.policies.mockRejectedValue(problem(503, "CATALOG_INTEGRITY_UNVERIFIED"));
    renderWorkspace();
    expect(await screen.findByText("This catalogue could not be verified")).toBeInTheDocument();
    expect(screen.queryByRole("switch")).not.toBeInTheDocument();
  });

  it("shows only an owner notice without the owner capability, and loads nothing", async () => {
    capabilities = ["security.administer"];
    renderWorkspace();
    expect(await screen.findByText("Only an organization owner can manage the organization's catalogues.")).toBeInTheDocument();
    expect(api.policies).not.toHaveBeenCalled();
  });

  it("opens a compact preview that states unsaved changes are not included", async () => {
    const user = userEvent.setup();
    renderWorkspace();
    await screen.findByText("Canada");
    await user.click(switchOf("US"));
    await user.click(screen.getByRole("button", { name: "Preview" }));
    const dialog = await screen.findByRole("dialog", { name: "Preview of Countries" });
    expect(within(dialog).getByText("Unsaved changes are not included")).toBeInTheDocument();
    await user.click(within(dialog).getByRole("button", { name: "Close" }));
    expect(screen.queryByRole("dialog", { name: "Preview of Countries" })).not.toBeInTheDocument();
  });
});

describe("Languages (BL-UX-02, BL-LANG-01 entitlements)", () => {
  it("explains English is always available and cannot be switched off, and shows a language awaiting enablement as such", async () => {
    renderWorkspace("/app/organization/catalogs/languages");
    expect(await screen.findByRole("heading", { level: 1, name: "Languages" })).toBeInTheDocument();
    await screen.findByText("Italian");
    expect(switchOf("en")).toBeDisabled();
    expect(row("en")).toHaveTextContent("English always stays available");
    expect(row("it")).toHaveTextContent("Awaiting enablement");
    expect(row("it")).toHaveTextContent("Permitted by the platform; enable it to make it available to your users.");
    expect(within(row("it")).getByRole("switch")).toHaveAttribute("aria-checked", "false");
  });

  it("offers an Awaiting enablement filter only for languages, and shows only those languages", async () => {
    const user = userEvent.setup();
    renderWorkspace("/app/organization/catalogs/languages");
    await screen.findByText("Italian");
    await user.click(screen.getByRole("button", { name: "Awaiting enablement" }));
    await waitFor(() => expect(screen.getAllByTestId("catalog-entry")).toHaveLength(1));
    expect(row("it")).toBeInTheDocument();
  });

  it("says in the review that enabling a language is confirmed in a separate final step (no claim of a single atomic change)", async () => {
    const user = userEvent.setup();
    renderWorkspace("/app/organization/catalogs/languages");
    await screen.findByText("Italian");
    await user.click(within(row("it")).getByRole("switch"));
    const dialog = await openReview(user);
    expect(within(dialog).getByText(/confirmed in a separate final step/)).toBeInTheDocument();
  });

  it("does not offer the Awaiting enablement filter on other catalogues", async () => {
    renderWorkspace();
    await screen.findByText("Canada");
    expect(screen.queryByRole("button", { name: "Awaiting enablement" })).not.toBeInTheDocument();
  });
});

describe("Provinces and Territories (BL-UX-02)", () => {
  it("starts on the organization's own country, never a mixed list, and offers every offered country as the filter", async () => {
    renderWorkspace("/app/organization/catalogs/provinces-territories");
    expect(await screen.findByRole("heading", { level: 1, name: "Provinces and Territories" })).toBeInTheDocument();
    await screen.findByText("Ontario");
    expect(api.policies).toHaveBeenCalledWith("ADMINISTRATIVE_DIVISION", expect.objectContaining({ parentKey: "CA" }), expect.anything());
    expect(api.policies).not.toHaveBeenCalledWith("ADMINISTRATIVE_DIVISION", expect.objectContaining({ parentKey: undefined }), expect.anything());
    expect(screen.getByRole("combobox", { name: "Country" })).toHaveTextContent("Canada");
  });
});

describe("Canadian French (BL-UX-02)", () => {
  it("renders the workspace in Canadian French", async () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    renderWorkspace();
    expect(await screen.findByRole("heading", { level: 1, name: "Pays" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /^Activer les options affichées/ })).toBeInTheDocument();
  });
});
