import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { axeViolations, option, policiesPage, policyEntry, renderWithClient } from "./catalogueTestSupport";

// User-event interactions over Radix controls are slow on a loaded CI machine; the default 5 s is too tight.
vi.setConfig({ testTimeout: 30_000 });

const api = { lookup: vi.fn(), listOptions: vi.fn(), policies: vi.fn(), updatePolicies: vi.fn(), bulkUpdatePolicies: vi.fn(), listDependencies: vi.fn(), updateListDependencies: vi.fn(), catalogLists: vi.fn(), updateListConfiguration: vi.fn() };
const shared = { regional: { settings: vi.fn() } };

vi.mock("../../api/catalogueApi", async (importOriginal) => ({ ...(await importOriginal<typeof import("../../api/catalogueApi")>()), useCatalogueApi: () => api }));
vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => shared,
  useSession: () => ({ hasCapability: () => true, session: { organizationId: "org-1" } }),
}));

const { FieldOptionPolicyCard, ListOptionPolicyCard, SubdivisionPolicyCard, CountryPolicyCard } = await import("./CatalogueCards");

const FORM_ID = "0199a2b3-c4d5-7e6f-8123-456789abc001";
const OTHER_FORM_ID = "0199a2b3-c4d5-7e6f-8123-456789abc002";

const fieldOption = (optionKey: string, label: string, formDefinitionId: string, formName: string, fieldDefinitionId: string, fieldLabel: string) =>
  policyEntry({ optionKey, label, formDefinitionId, formName, fieldDefinitionId, fieldKey: fieldLabel.toLowerCase(), fieldLabel });

beforeEach(() => {
  vi.clearAllMocks();
});

describe("field options (OD-C14b-9 C)", () => {
  it("groups the server's rows by form and field (formName, fieldLabel), tells same-label options apart, and shows restrictions on unreadable forms as a count only", async () => {
    api.policies.mockResolvedValue(
      policiesPage(
        "FIELD_OPTION",
        [
          fieldOption("yes", "Yes", FORM_ID, "Intake", "fd-1", "Consent given"),
          fieldOption("no", "No", FORM_ID, "Intake", "fd-1", "Consent given"),
          fieldOption("yes", "Yes", FORM_ID, "Intake", "fd-2", "Interpreter needed"),
          fieldOption("other", "Other", OTHER_FORM_ID, "Follow-up", "fd-3", "Outcome"),
        ],
        { unreadableFormRestrictionCount: 3 },
      ),
    );
    const { container } = renderWithClient(<FieldOptionPolicyCard />);
    const notice = await screen.findByText("3 restrictions on forms you cannot read");
    expect(screen.getByTestId("unreadable-restrictions")).toHaveTextContent(/stay restricted; to review them, obtain access to those forms/);
    // Count only: no ids, labels or form names of the unreadable forms (the server sends none and the client invents none).
    expect(notice.closest("[role]")?.textContent ?? "").not.toMatch(/[0-9a-f]{8}-/);
    const groups = await screen.findAllByTestId("catalog-group");
    expect(groups.map((g) => within(g).getByRole("heading").textContent)).toEqual(["Intake — Consent given", "Intake — Interpreter needed", "Follow-up — Outcome"]);
    expect(within(groups[0]!).getAllByTestId("catalog-entry").map((e) => e.getAttribute("data-entry-key"))).toEqual(["yes", "no"]);
    expect(within(groups[1]!).getAllByTestId("catalog-entry").map((e) => e.getAttribute("data-entry-key"))).toEqual(["yes"]);
    expect(container.textContent).not.toContain(FORM_ID);
    // Field options appear in their forms: no picker preview.
    expect(screen.queryByText("Preview of the picker")).not.toBeInTheDocument();
    expect(await axeViolations(container)).toEqual([]);
  });

  it("filters by one readable form (formDefinitionId) chosen from the forms the server returned", async () => {
    api.policies.mockResolvedValue(policiesPage("FIELD_OPTION", [fieldOption("yes", "Yes", FORM_ID, "Intake", "fd-1", "Consent given"), fieldOption("other", "Other", OTHER_FORM_ID, "Follow-up", "fd-3", "Outcome")]));
    const user = userEvent.setup();
    renderWithClient(<FieldOptionPolicyCard />);
    await screen.findAllByTestId("catalog-group");
    await user.click(screen.getByRole("combobox", { name: /Form/ }));
    expect(screen.getAllByRole("option").map((o) => o.textContent)).toEqual(["All forms you can read", "Intake", "Follow-up"]);
    await user.click(screen.getByRole("option", { name: "Follow-up" }));
    await waitFor(() => expect(api.policies).toHaveBeenLastCalledWith("FIELD_OPTION", expect.objectContaining({ formDefinitionId: OTHER_FORM_ID }), expect.anything()));
  });

  it("shows no notice when there are no restrictions on unreadable forms", async () => {
    api.policies.mockResolvedValue(policiesPage("FIELD_OPTION", [], { unreadableFormRestrictionCount: 0 }));
    renderWithClient(<FieldOptionPolicyCard />);
    await screen.findByText("There are no options in this catalogue.");
    expect(screen.queryByText(/restrictions? on forms you cannot read/)).not.toBeInTheDocument();
  });
});

describe("organization lists", () => {
  it("asks for a list first (from GET /organization/catalog-lists), then loads that list's items with its id", async () => {
    api.catalogLists.mockResolvedValue({ policyRevision: 21, listOptionPolicyRevision: 4, lists: [{ optionListId: "L1", optionListName: "Countries", listScope: "Global", globalListKey: "countries", itemCount: 4, isListEnabled: true, defaultOptionListItemId: null, boundFieldCount: 0 }, { optionListId: "L2", optionListName: "Offices", listScope: "Organization", globalListKey: null, itemCount: 2, isListEnabled: true, defaultOptionListItemId: null, boundFieldCount: 1 }] });
    api.policies.mockResolvedValue(policiesPage("LIST_OPTION", [policyEntry({ optionKey: "toronto", label: "Toronto office", optionListId: "L2", optionListName: "Offices" })]));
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
