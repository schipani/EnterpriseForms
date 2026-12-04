import type { FormLayout } from "@enterpriseforms/form-renderer";
import { OperationError } from "@enterpriseforms/work-queue";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { beforeAll, beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Phase C14b for a new child record (AC-C14b-08, 17, 26): the child form starts with the organization's list default (when available),
 * offers no organization-disabled list item, maps a refusal's unavailable_options to the field by cause, and offers no form display
 * language the organization disabled.
 */

const PARENT = "0199a2b3-c4d5-7e6f-8123-456789abe001";
const RELATIONSHIP = "0199a2b3-c4d5-7e6f-8123-456789abe002";
const CHILD_FORM = "0199a2b3-c4d5-7e6f-8123-456789abe003";
const COUNTRY = "0199a2b3-c4d5-7e6f-8123-456789abe011";
const LIST = "0199a2b3-c4d5-7e6f-8123-456789abe0a1";
const n = (i: number) => `0199a2b3-c4d5-7e6f-8123-4567899000${String(i).padStart(2, "0")}`;
const item = (i: number) => `0199a2b3-c4d5-7e6f-8123-4567899100${String(i).padStart(2, "0")}`;

const layout: FormLayout = {
  layoutSchemaVersion: 3,
  sourceLanguage: "en",
  title: "Address",
  titleTranslations: { fr: { text: "Adresse" }, es: { text: "Dirección" } },
  sections: [{ sectionKey: "main", gridColumns: 4, elements: [{ kind: "field", fieldDefinitionId: COUNTRY, control: "select", label: "Country", required: false, layout: { columnSpan: 4, startOnNewRow: false }, defaultOptionKeys: ["us"] }] }],
};

const childForm = {
  summary: { formDefinitionId: CHILD_FORM, formDefinitionName: "Address" },
  currentVersion: { formVersionId: n(50), versionNumber: 1, layoutJson: JSON.stringify(layout) },
  groups: [],
  fields: [
    { fieldDefinitionId: COUNTRY, fieldKey: "country", fieldDisplayName: "Country", fieldDataType: "Option", fieldProtectionMode: "Standard", groupDefinitionId: null, optionSelectionMode: "Single", optionListId: LIST, options: [
      { fieldOptionId: n(1), optionKey: "ca", optionDisplayText: "Canada", optionSortOrder: 1, isActive: true, optionListItemId: item(1) },
      { fieldOptionId: n(2), optionKey: "us", optionDisplayText: "United States", optionSortOrder: 2, isActive: true, optionListItemId: item(2) },
      { fieldOptionId: n(3), optionKey: "mx", optionDisplayText: "Mexico", optionSortOrder: 3, isActive: true, optionListItemId: item(3) },
    ] },
  ],
};

const option = (id: string, key: string, index: number) => ({ id, key, label: key, databaseSortOrder: index, contextPriority: 2, contextReason: "OTHER", effectiveSortOrder: index, isDefault: false, availabilityStatus: "Available" });

const api = {
  records: { projection: vi.fn(async () => ({ result: { formDefinitionName: "Accused", relationships: [{ formRelationshipDefinitionId: RELATIONSHIP, childFormDefinitionId: CHILD_FORM, relationshipDisplayName: "Addresses", childFormDefinitionName: "Address" }] } })) },
  forms: { get: vi.fn(async () => ({ result: childForm })) },
  related: { create: vi.fn() },
  regional: { languages: vi.fn(async () => ({ result: { catalogVersion: "t", languages: [], policyRevision: 1, nextCursor: null, effectiveOptions: [option(n(90), "en", 0), option(n(91), "fr", 1)] } })) },
  catalogue: {
    // Canada is the organization's list default; Mexico is disabled.
    listOptions: vi.fn(async () => ({ result: { catalogTypeKey: "LIST_OPTION", catalogVersion: "t", policyRevision: 2, nextCursor: null, defaultOptionId: item(1), effectiveOptions: [option(item(1), "ca", 0), option(item(2), "us", 1)] } })),
    page: vi.fn(),
  },
};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
}));
vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
  useNavigate: () => vi.fn(),
  useParams: () => ({ formRecordId: PARENT, formRelationshipDefinitionId: RELATIONSHIP }),
}));

const { NewChildRecordPage } = await import("./NewChildRecordPage");

beforeAll(() => {
  Element.prototype.hasPointerCapture ??= () => false;
  Element.prototype.releasePointerCapture ??= () => undefined;
  Element.prototype.scrollIntoView ??= () => undefined;
});
beforeEach(() => vi.clearAllMocks());

function renderPage() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <NewChildRecordPage />
    </QueryClientProvider>,
  );
}

describe("new child record under organization catalogues (C14b)", () => {
  it("starts with the organization's list default over the form default and offers no disabled item", async () => {
    const user = userEvent.setup();
    renderPage();
    const country = await screen.findByRole("combobox", { name: "Country" });
    await waitFor(() => expect(country).toHaveTextContent("Canada"));
    await user.click(country);
    expect(screen.getAllByRole("option").map((choice) => choice.textContent)).toEqual(["Canada", "United States"]);
  });

  it("maps a refusal's unavailable_options to the field by cause and offers only enabled display languages", async () => {
    const user = userEvent.setup();
    api.related.create.mockRejectedValueOnce(new OperationError({ type: "failed", operationId: "op", status: 422, errorCode: "ORGANIZATION_OPTION_DISABLED", retryable: false, problem: { title: "ORGANIZATION_OPTION_DISABLED", unavailable_options: [{ field_key: "country", field_option_id: n(1), reason: "ORGANIZATION_OPTION_DISABLED", cause: "DISABLED_BY_ORGANIZATION" }] } as never }));
    renderPage();
    await waitFor(() => expect(screen.getByRole("combobox", { name: "Country" })).toHaveTextContent("Canada"));
    const selector = screen.getByRole("combobox", { name: "Form language" });
    // The shared Select: open its list; it offers exactly the enabled languages (English, French), then close it again.
    fireEvent.keyDown(selector, { key: "ArrowDown" });
    await waitFor(() => expect(screen.getAllByRole("option").map((choice) => choice.textContent)).toEqual(["English", "Français"]));
    fireEvent.keyDown(screen.getAllByRole("option")[0]!, { key: "Escape" });
    await waitFor(() => expect(screen.queryAllByRole("option")).toHaveLength(0));
    await user.click(screen.getByRole("button", { name: /Create|Add/ }));
    expect(await screen.findByText(/has been disabled by your organization; choose another option/)).toBeInTheDocument();
  });
});
