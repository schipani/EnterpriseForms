import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { axeViolations, option, policiesPage, policyEntry, renderWithClient } from "./catalogueTestSupport";

// User-event interactions over Radix controls are slow on a loaded CI machine; the default 5 s is too tight.
vi.setConfig({ testTimeout: 30_000 });

const api = { lookup: vi.fn(), listOptions: vi.fn(), policies: vi.fn(), updatePolicies: vi.fn(), bulkUpdatePolicies: vi.fn(), listDependencies: vi.fn(), updateListDependencies: vi.fn() };
const shared = { regional: { settings: vi.fn() }, forms: { list: vi.fn() }, optionLists: { list: vi.fn() } };

vi.mock("../../api/catalogueApi", async (importOriginal) => ({ ...(await importOriginal<typeof import("../../api/catalogueApi")>()), useCatalogueApi: () => api }));
vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => shared,
  useSession: () => ({ hasCapability: () => true, session: { organizationId: "org-1" } }),
}));

const { FieldOptionPolicyCard, ListOptionPolicyCard, SubdivisionPolicyCard, CountryPolicyCard } = await import("./CatalogueCards");

const FORM_ID = "0199a2b3-c4d5-7e6f-8123-456789abc001";

beforeEach(() => {
  vi.clearAllMocks();
  shared.forms.list.mockResolvedValue({ result: [{ formDefinitionId: FORM_ID, formDefinitionName: "Intake" }] });
  shared.optionLists.list.mockRejectedValue(new Error("not a designer"));
});

describe("field options (OD-C14b-9 C)", () => {
  it("lists only what the server returned, names the readable form, and shows restrictions on unreadable forms as a count only", async () => {
    api.policies.mockResolvedValue(policiesPage("FIELD_OPTION", [policyEntry({ optionKey: "red", label: "Red", formDefinitionId: FORM_ID, fieldDefinitionId: "fd-1" })], { unreadableFormRestrictionCount: 3 }));
    const { container } = renderWithClient(<FieldOptionPolicyCard />);
    const notice = await screen.findByText("3 restrictions on forms you cannot read");
    expect(screen.getByTestId("unreadable-restrictions")).toHaveTextContent(/stay restricted; to review them, obtain access to those forms/);
    // Count only: no ids, labels or form names of the unreadable forms (the server sends none and the client invents none).
    expect(notice.closest("[role]")?.textContent ?? "").not.toMatch(/[0-9a-f]{8}-/);
    const entry = await screen.findByTestId("catalog-entry");
    expect(entry).toHaveTextContent("Form: Intake");
    expect(entry).not.toHaveTextContent(FORM_ID);
    // Field options appear in their forms: no picker preview.
    expect(screen.queryByText("Preview of the picker")).not.toBeInTheDocument();
    expect(await axeViolations(container)).toEqual([]);
  });

  it("shows no notice when there are no restrictions on unreadable forms", async () => {
    api.policies.mockResolvedValue(policiesPage("FIELD_OPTION", [], { unreadableFormRestrictionCount: 0 }));
    renderWithClient(<FieldOptionPolicyCard />);
    await screen.findByText("There are no options in this catalogue.");
    expect(screen.queryByText(/restrictions? on forms you cannot read/)).not.toBeInTheDocument();
  });
});

describe("organization lists", () => {
  it("asks for a list first, then loads that list's items with its id", async () => {
    api.listDependencies.mockResolvedValue({ policyRevision: 2, maps: [{ parentOptionListId: "L1", parentListName: "Countries", parentListScope: "Global", childOptionListId: "L2", childListName: "Offices", childListScope: "Organization", globalDependencyCount: 0, organizationDependencyCount: 1 }], dependencies: [], nextCursor: null });
    api.policies.mockResolvedValue(policiesPage("LIST_OPTION", [policyEntry({ optionKey: "toronto", label: "Toronto office", optionListId: "L2" })]));
    const user = userEvent.setup();
    renderWithClient(<ListOptionPolicyCard />);
    expect(await screen.findByText("Choose a list to see its options.")).toBeInTheDocument();
    expect(api.policies).not.toHaveBeenCalled();
    await user.click(screen.getByRole("combobox", { name: /List/ }));
    await user.click(await screen.findByRole("option", { name: "Offices" }));
    expect(await screen.findByText("Toronto office")).toBeInTheDocument();
    expect(api.policies).toHaveBeenCalledWith("LIST_OPTION", expect.objectContaining({ optionListId: "L2" }), expect.anything());
  });
});

describe("filters", () => {
  it("filters subdivisions by country (parent key) and previews that country's picker", async () => {
    api.lookup.mockResolvedValue({ effectiveOptions: [option({ key: "CA", label: "Canada" }), option({ key: "US", label: "United States" })], policyRevision: 1, nextCursor: null, defaultOptionId: null });
    api.policies.mockResolvedValue(policiesPage("ADMINISTRATIVE_DIVISION", [policyEntry({ optionKey: "CA-ON", label: "Ontario", parentKey: "CA" })]));
    const user = userEvent.setup();
    renderWithClient(<SubdivisionPolicyCard />);
    await screen.findByText("Ontario");
    await user.click(screen.getByRole("combobox", { name: /Country/ }));
    await user.click(await screen.findByRole("option", { name: "Canada" }));
    await waitFor(() => expect(api.policies).toHaveBeenLastCalledWith("ADMINISTRATIVE_DIVISION", expect.objectContaining({ parentKey: "CA" }), expect.anything()));
    expect(screen.getByText("Preview of the picker")).toBeInTheDocument();
  });

  it("requires a region on the dependencies page view of countries", async () => {
    api.lookup.mockResolvedValue({ effectiveOptions: [option({ key: "EUROPE", label: "Europe" })], policyRevision: 1, nextCursor: null, defaultOptionId: null });
    renderWithClient(<CountryPolicyCard title="Countries by region" requireRegion />);
    const card = await screen.findByTestId("catalog-card-COUNTRY");
    expect(within(card).getByText("Choose a region to see its countries.")).toBeInTheDocument();
    expect(api.policies).not.toHaveBeenCalled();
  });
});
