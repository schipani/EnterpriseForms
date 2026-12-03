import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { axeViolations, option, problem, renderWithClient } from "./catalogueTestSupport";

// User-event interactions over Radix controls are slow on a loaded CI machine; the default 5 s is too tight.
vi.setConfig({ testTimeout: 30_000 });

const api = { lookup: vi.fn(), listOptions: vi.fn(), policies: vi.fn(), updatePolicies: vi.fn(), bulkUpdatePolicies: vi.fn(), listDependencies: vi.fn(), updateListDependencies: vi.fn() };

vi.mock("../../api/catalogueApi", async (importOriginal) => ({ ...(await importOriginal<typeof import("../../api/catalogueApi")>()), useCatalogueApi: () => api }));
vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useSession: () => ({ hasCapability: () => true, session: { organizationId: "org-1" } }),
  // List items for the add pickers come through the shared typed client (readListOptions over catalogue.listOptions).
  useApi: () => ({ catalogue: { listOptions: (listId: string, query: Record<string, unknown>) => api.listOptions(listId, query).then((result: unknown) => ({ result })) } }),
}));

const { ListDependencyEditor, sortOrders } = await import("./ListDependencyEditor");

const map = { parentOptionListId: "P", parentListName: "Regions", parentListScope: "Organization", childOptionListId: "C", childListName: "Offices", childListScope: "Organization", globalDependencyCount: 1, organizationDependencyCount: 2 };
const dep = (id: string, parent: [string, string], child: [string, string], scope: "Global" | "Organization", order: number, status = "Available") => ({
  listOptionDependencyId: id,
  parentOptionListItemId: parent[0],
  parentOptionKey: parent[0],
  parentLabel: parent[1],
  childOptionListItemId: child[0],
  childOptionKey: child[0],
  childLabel: child[1],
  dependencySortOrder: order,
  dependencyScope: scope,
  childAvailabilityStatus: status,
});
const east: [string, string] = ["east", "East"];

beforeEach(() => {
  vi.clearAllMocks();
  api.listDependencies.mockImplementation((query: { parentOptionListId?: string }) =>
    Promise.resolve(
      query.parentOptionListId
        ? { policyRevision: 5, maps: [map], dependencies: [dep("g1", east, ["hq", "Head office"], "Global", 1), dep("o1", east, ["tor", "Toronto"], "Organization", 1), dep("o2", east, ["ott", "Ottawa"], "Organization", 2, "DisabledByOrganization")], nextCursor: null }
        : { policyRevision: 5, maps: [map], dependencies: [], nextCursor: null },
    ),
  );
  api.listOptions.mockImplementation((listId: string, query: { parentOptionId?: string }) =>
    Promise.resolve(
      listId === "P"
        ? { effectiveOptions: [option({ key: "east", label: "East", id: "east" })], policyRevision: 9, nextCursor: null, defaultOptionId: null }
        : query.parentOptionId
          ? { effectiveOptions: [option({ key: "tor", label: "Toronto", id: "tor" }), option({ key: "ott", label: "Ottawa", id: "ott", availabilityStatus: "DisabledByOrganization" })], policyRevision: 9, nextCursor: null, defaultOptionId: null }
          : { effectiveOptions: [option({ key: "tor", label: "Toronto", id: "tor" }), option({ key: "ott", label: "Ottawa", id: "ott" }), option({ key: "mtl", label: "Montréal", id: "mtl" })], policyRevision: 9, nextCursor: null, defaultOptionId: null },
    ),
  );
});

async function openMap(user: ReturnType<typeof userEvent.setup>) {
  await user.click(await screen.findByRole("combobox", { name: /Dependent list/ }));
  await user.click(await screen.findByRole("option", { name: "Regions → Offices" }));
  await screen.findAllByTestId("organization-dependency");
}

describe("ListDependencyEditor (PG-045)", () => {
  it("shows built-in associations read-only and the organization's own with move and remove controls; passes axe", async () => {
    const user = userEvent.setup();
    const { container } = renderWithClient(<ListDependencyEditor />);
    await openMap(user);
    const builtIn = screen.getByTestId("global-dependency");
    expect(builtIn).toHaveTextContent("Head office");
    expect(builtIn).toHaveTextContent("Built in");
    expect(within(builtIn).queryAllByRole("button")).toHaveLength(0);
    const own = screen.getAllByTestId("organization-dependency");
    expect(own.map((li) => li.textContent)).toEqual([expect.stringContaining("Toronto"), expect.stringContaining("Ottawa")]);
    expect(own[1]).toHaveTextContent("Disabled by organization");
    expect(within(own[0]!).getByRole("button", { name: "Move Toronto up" })).toBeDisabled();
    expect(await axeViolations(container)).toEqual([]);
  });

  it("reorders with the keyboard, keeps focus on the moved item, and saves with If-Match, the LIST_OPTION head, a reason and sort orders", async () => {
    api.updateListDependencies.mockResolvedValue({ policyRevision: 6, maps: [map], dependencies: [], nextCursor: null });
    const user = userEvent.setup();
    renderWithClient(<ListDependencyEditor />);
    await openMap(user);
    screen.getByRole("button", { name: "Move Toronto down" }).focus();
    await user.keyboard("{Enter}");
    expect(screen.getAllByTestId("organization-dependency").map((li) => li.textContent)).toEqual([expect.stringContaining("Ottawa"), expect.stringContaining("Toronto")]);
    await waitFor(() => expect(screen.getByRole("button", { name: "Move Toronto up" })).toHaveFocus());
    expect(screen.getByText("Toronto moved to position 2 of 2")).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Save dependent list" }));
    expect(await screen.findByText("Enter a reason for the change.")).toBeInTheDocument();
    await user.type(screen.getByRole("textbox", { name: /Reason for the change/ }), "Ottawa first");
    await user.click(screen.getByRole("button", { name: "Save dependent list" }));
    await waitFor(() => expect(api.updateListDependencies).toHaveBeenCalledTimes(1));
    const [request, revision, key] = api.updateListDependencies.mock.calls[0]!;
    expect(request).toEqual({
      parentOptionListId: "P",
      childOptionListId: "C",
      dependencies: [
        { parentOptionListItemId: "east", childOptionListItemId: "ott", dependencySortOrder: 1 },
        { parentOptionListItemId: "east", childOptionListItemId: "tor", dependencySortOrder: 2 },
      ],
      reasonText: "Ottawa first",
      expectedHeadRevisions: { LIST_OPTION: 9 },
    });
    expect(revision).toBe(5);
    expect(key).toMatch(/^catalog-/);
  });

  it("adds and removes associations; refuses duplicates locally; shows the server's cycle refusal", async () => {
    api.updateListDependencies.mockRejectedValue(problem(422, "DEPENDENCY_CYCLE"));
    const user = userEvent.setup();
    renderWithClient(<ListDependencyEditor />);
    await openMap(user);
    await user.click(screen.getAllByRole("combobox", { name: /Parent option \(Regions\)/ })[0]!);
    await user.click(await screen.findByRole("option", { name: "East" }));
    await user.click(screen.getByRole("combobox", { name: /Dependent option \(Offices\)/ }));
    await user.click(await screen.findByRole("option", { name: "Toronto" }));
    await user.click(screen.getByRole("button", { name: "Add association" }));
    expect(screen.getByRole("alert")).toHaveTextContent("This association already exists.");
    await user.click(screen.getByRole("combobox", { name: /Dependent option \(Offices\)/ }));
    await user.click(await screen.findByRole("option", { name: "Montréal" }));
    await user.click(screen.getByRole("button", { name: "Add association" }));
    expect(screen.getAllByTestId("organization-dependency")).toHaveLength(3);
    await user.click(screen.getByRole("button", { name: "Remove Ottawa" }));
    expect(screen.getAllByTestId("organization-dependency")).toHaveLength(2);
    await user.type(screen.getByRole("textbox", { name: /Reason for the change/ }), "r");
    await user.click(screen.getByRole("button", { name: "Save dependent list" }));
    expect(await screen.findByText("These dependencies would form a cycle")).toBeInTheDocument();
  });

  it("previews the dependent picker for a parent with disabled children marked", async () => {
    const user = userEvent.setup();
    renderWithClient(<ListDependencyEditor />);
    await openMap(user);
    const previewSection = screen.getByRole("region", { name: "Preview" });
    await user.click(within(previewSection).getByRole("combobox"));
    await user.click(await screen.findByRole("option", { name: "East" }));
    const preview = await within(previewSection).findByTestId("picker-preview");
    const items = within(preview).getAllByRole("listitem");
    expect(items[1]).toHaveAttribute("aria-disabled", "true");
    expect(items[1]).toHaveTextContent("Disabled by organization");
    expect(api.listOptions).toHaveBeenCalledWith("C", expect.objectContaining({ parentOptionId: "east", includeUnavailable: true }), expect.anything());
  });

  it("numbers dependency_sort_order per parent", () => {
    expect(sortOrders([
      { parentItemId: "a", parentLabel: "A", childItemId: "1", childLabel: "1", childAvailabilityStatus: "Available" },
      { parentItemId: "b", parentLabel: "B", childItemId: "2", childLabel: "2", childAvailabilityStatus: "Available" },
      { parentItemId: "a", parentLabel: "A", childItemId: "3", childLabel: "3", childAvailabilityStatus: "Available" },
    ]).map((d) => d.dependencySortOrder)).toEqual([1, 1, 2]);
  });

  it("keeps focus on a sensible target after Remove, Save and Discard (WCAG 2.4.3)", async () => {
    api.updateListDependencies.mockResolvedValue({ policyRevision: 6, maps: [map], dependencies: [], nextCursor: null });
    const user = userEvent.setup();
    renderWithClient(<ListDependencyEditor />);
    await openMap(user);
    // Removing the first row moves focus to the next row's Remove button; removing the last one to the "Add an association" heading.
    await user.click(screen.getByRole("button", { name: "Remove Toronto" }));
    await waitFor(() => expect(screen.getByRole("button", { name: "Remove Ottawa" })).toHaveFocus());
    await user.click(screen.getByRole("button", { name: "Remove Ottawa" }));
    await waitFor(() => expect(screen.getByRole("heading", { name: "Add an association" })).toHaveFocus());
    // Discard returns focus to the card heading.
    await user.click(screen.getByRole("button", { name: "Discard changes" }));
    await waitFor(() => expect(document.activeElement?.textContent).toBe("Organization dependent lists"));
    // A successful save moves focus to the confirmation.
    await waitFor(() => expect(screen.getAllByTestId("organization-dependency")).toHaveLength(2));
    await user.click(screen.getByRole("button", { name: "Remove Toronto" }));
    await user.type(screen.getByRole("textbox", { name: /Reason for the change/ }), "r");
    await user.click(screen.getByRole("button", { name: "Save dependent list" }));
    await waitFor(() => expect(screen.getByTestId("dependencies-saved")).toHaveFocus());
  });

  it("refuses to save after an incomplete read: rows that were not read would be deleted", async () => {
    let calls = 0;
    api.listDependencies.mockImplementation((query: { parentOptionListId?: string }) => {
      if (!query.parentOptionListId) {
        return Promise.resolve({ policyRevision: 5, maps: [map], dependencies: [], nextCursor: null });
      }
      calls += 1;
      return Promise.resolve({ policyRevision: 5, maps: [map], dependencies: [dep(`o${calls}`, east, [`c${calls}`, `Child ${calls}`], "Organization", calls)], nextCursor: `next-${calls}` });
    });
    const user = userEvent.setup();
    renderWithClient(<ListDependencyEditor />);
    await openMap(user);
    expect(screen.getByText("This dependent list is too large to edit here.")).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Remove Child 1" }));
    expect(screen.getByRole("button", { name: "Save dependent list" })).toBeDisabled();
    expect(api.updateListDependencies).not.toHaveBeenCalled();
  });
});
