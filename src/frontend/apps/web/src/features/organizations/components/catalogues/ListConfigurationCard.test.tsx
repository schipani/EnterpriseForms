import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { axeViolations, option, problem, renderWithClient } from "./catalogueTestSupport";

// User-event interactions over Radix controls are slow on a loaded CI machine; the default 5 s is too tight.
vi.setConfig({ testTimeout: 30_000 });

const api = { catalogLists: vi.fn(), updateListConfiguration: vi.fn() };
const shared = { catalogue: { listOptions: vi.fn() } };

vi.mock("../../api/catalogueApi", async (importOriginal) => ({ ...(await importOriginal<typeof import("../../api/catalogueApi")>()), useCatalogueApi: () => api }));
vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => shared,
  useSession: () => ({ hasCapability: () => true, session: { organizationId: "org-1" } }),
}));

const { ListConfigurationCard } = await import("./ListConfigurationCard");

const TORONTO = "0199a2b3-c4d5-7e6f-8123-4567890b0001";
const lists = (offices: { isListEnabled: boolean; defaultOptionListItemId: string | null }) => ({
  policyRevision: 21,
  listOptionPolicyRevision: 4,
  lists: [
    { optionListId: "L1", optionListName: "Countries", listScope: "Global", globalListKey: "countries", itemCount: 4, isListEnabled: true, defaultOptionListItemId: null, boundFieldCount: 0 },
    { optionListId: "L2", optionListName: "Offices", listScope: "Organization", globalListKey: null, itemCount: 2, boundFieldCount: 3, ...offices },
  ],
});

beforeEach(() => {
  vi.clearAllMocks();
  api.catalogLists.mockResolvedValue(lists({ isListEnabled: true, defaultOptionListItemId: null }));
  shared.catalogue.listOptions.mockResolvedValue({ result: { catalogTypeKey: "LIST_OPTION", catalogVersion: "t", policyRevision: 4, effectiveOptions: [option({ id: TORONTO, key: "toronto", label: "Toronto office" }), option({ key: "ottawa", label: "Ottawa office" })], nextCursor: null } });
});

describe("ListConfigurationCard (PG-044 list configuration)", () => {
  it("lists every governed list with scope, availability and counts; passes axe", async () => {
    const { container } = renderWithClient(<ListConfigurationCard />);
    const rows = await screen.findAllByTestId("list-configuration");
    expect(rows.map((r) => r.querySelector(".font-medium")?.textContent)).toEqual(["Countries", "Offices"]);
    expect(rows[0]).toHaveTextContent("Built in");
    expect(rows[1]).toHaveTextContent("Organization");
    expect(rows[1]).toHaveTextContent("Available for new fields");
    expect(rows[1]).toHaveTextContent("Items: 2; fields using it: 3");
    expect(await axeViolations(container)).toEqual([]);
  });

  it("shows a built-in list's name in French from its key, never translating an organization's own list name", async () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    try {
      renderWithClient(<ListConfigurationCard />);
      const rows = await screen.findAllByTestId("list-configuration");
      expect(rows.map((r) => r.querySelector(".font-medium")?.textContent)).toEqual(["Pays", "Offices"]);
    } finally {
      resetLanguageSource();
    }
  });

  it("disables a list and sets its default in one command with If-Match (ORGANIZATION_DEFAULTS), the LIST_OPTION head and an Idempotency-Key; focus moves to the confirmation", async () => {
    api.updateListConfiguration.mockResolvedValue(lists({ isListEnabled: false, defaultOptionListItemId: TORONTO }));
    const user = userEvent.setup();
    renderWithClient(<ListConfigurationCard />);
    await user.click(await screen.findByRole("button", { name: "Change Offices" }));
    const editor = screen.getByTestId("list-configuration-editor");
    await user.click(within(editor).getByRole("checkbox", { name: "Available for new form fields" }));
    await waitFor(() => expect(shared.catalogue.listOptions).toHaveBeenCalled());
    await user.click(within(editor).getByRole("combobox", { name: /Organization default for Offices/ }));
    await user.click(await screen.findByRole("option", { name: "Toronto office" }));
    await user.type(within(editor).getByRole("textbox", { name: /Reason for the change \(optional\)/ }), "Head office");
    await user.click(within(editor).getByRole("button", { name: "Save list settings" }));
    await waitFor(() => expect(api.updateListConfiguration).toHaveBeenCalledTimes(1));
    const [request, revision, key] = api.updateListConfiguration.mock.calls[0]!;
    expect(request).toEqual({ optionListId: "L2", isListEnabled: false, defaultOptionListItemId: TORONTO, reasonText: "Head office", expectedHeadRevisions: { LIST_OPTION: 4 } });
    expect(revision).toBe(21);
    expect(key).toMatch(/^catalog-/);
    await waitFor(() => expect(screen.getByTestId("list-configuration-saved")).toHaveFocus());
  });

  it("returns focus to the row's Change button on Cancel, and offers a reload after a stale revision", async () => {
    api.updateListConfiguration.mockRejectedValue(problem(412, "PRECONDITION_FAILED"));
    const user = userEvent.setup();
    renderWithClient(<ListConfigurationCard />);
    await user.click(await screen.findByRole("button", { name: "Change Offices" }));
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(screen.getByRole("button", { name: "Change Offices" })).toHaveFocus());
    await user.click(screen.getByRole("button", { name: "Change Offices" }));
    await user.click(screen.getByRole("button", { name: "Save list settings" }));
    expect(await screen.findByText(/Someone else changed these options/)).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Reload" }));
    await waitFor(() => expect(api.catalogLists.mock.calls.length).toBeGreaterThanOrEqual(2));
  });
});
