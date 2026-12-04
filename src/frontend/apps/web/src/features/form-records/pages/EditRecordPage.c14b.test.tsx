import type { RecordProjectionResponse } from "@enterpriseforms/api-client";
import type { FormLayout } from "@enterpriseforms/form-renderer";
import { OperationError } from "@enterpriseforms/work-queue";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { beforeAll, beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Phase C14b in the record editor (AC-C14b-05, 13, 17): stored values the organization disabled are kept and marked, the list's
 * disabled items are not offered, dependent choices follow the parent from the organization's list dependencies, refusals map to
 * field errors by cause, and a disabled form language is not offered.
 */

const RECORD = "0199a2b3-c4d5-7e6f-8123-456789abd301";
const VERSION = "0199a2b3-c4d5-7e6f-8123-456789abd303";
const COUNTRY = "0199a2b3-c4d5-7e6f-8123-456789abd311";
const PROVINCE = "0199a2b3-c4d5-7e6f-8123-456789abd312";
const COUNTRY_LIST = "0199a2b3-c4d5-7e6f-8123-456789abd3a1";
const PROVINCE_LIST = "0199a2b3-c4d5-7e6f-8123-456789abd3a2";
const n = (i: number) => `0199a2b3-c4d5-7e6f-8123-4567890000${String(i).padStart(2, "0")}`;
const item = (i: number) => `0199a2b3-c4d5-7e6f-8123-4567891000${String(i).padStart(2, "0")}`;

const layout: FormLayout = {
  layoutSchemaVersion: 3,
  sourceLanguage: "en",
  title: "Address",
  titleTranslations: { fr: { text: "Adresse" }, es: { text: "Dirección" } },
  sections: [
    {
      sectionKey: "main",
      gridColumns: 4,
      elements: [
        { kind: "field", fieldDefinitionId: COUNTRY, control: "select", label: "Country", required: false, layout: { columnSpan: 2, startOnNewRow: false } },
        { kind: "field", fieldDefinitionId: PROVINCE, control: "select", label: "Province", required: false, layout: { columnSpan: 2, startOnNewRow: false }, optionDependency: { parentFieldDefinitionId: COUNTRY } },
      ],
    },
  ],
};

const fields = [
  { fieldDefinitionId: COUNTRY, fieldKey: "country", fieldDisplayName: "Country", fieldDataType: "Option", fieldProtectionMode: "Standard", groupDefinitionId: null, optionSelectionMode: "Single", optionListId: COUNTRY_LIST, options: [
    { fieldOptionId: n(1), optionKey: "ca", optionDisplayText: "Canada", optionSortOrder: 1, isActive: true, optionListItemId: item(1) },
    { fieldOptionId: n(2), optionKey: "us", optionDisplayText: "United States", optionSortOrder: 2, isActive: true, optionListItemId: item(2) },
    { fieldOptionId: n(3), optionKey: "mx", optionDisplayText: "Mexico", optionSortOrder: 3, isActive: true, optionListItemId: item(3) },
  ] },
  { fieldDefinitionId: PROVINCE, fieldKey: "province", fieldDisplayName: "Province", fieldDataType: "Option", fieldProtectionMode: "Standard", groupDefinitionId: null, optionSelectionMode: "Single", optionListId: PROVINCE_LIST, options: [
    { fieldOptionId: n(11), optionKey: "on", optionDisplayText: "Ontario", optionSortOrder: 1, isActive: true, optionListItemId: item(11) },
    { fieldOptionId: n(12), optionKey: "qc", optionDisplayText: "Quebec", optionSortOrder: 2, isActive: true, optionListItemId: item(12) },
    { fieldOptionId: n(13), optionKey: "ny", optionDisplayText: "New York", optionSortOrder: 3, isActive: true, optionListItemId: item(13) },
  ] },
];

function projection(): RecordProjectionResponse {
  return {
    formDefinitionName: "Address",
    versionBehavior: "Latest",
    createdFormVersionNumber: 1,
    layoutVersion: { formVersionId: VERSION, versionNumber: 1, layoutJson: JSON.stringify(layout) },
    fields,
    record: {
      formRecordId: RECORD,
      contentRevision: 2,
      values: [
        { fieldKey: "country", stringValue: "mx", formRecordGroupId: null, availabilityStatus: "DisabledByOrganization" },
      ],
      groups: [],
    },
    permissions: { isCompleteProjection: true, canEdit: true },
    lifecycle: { status: "Draft", contentEditable: true },
  } as unknown as RecordProjectionResponse;
}

const effective = (ids: string[]) => ({ catalogTypeKey: "LIST_OPTION", catalogVersion: "t", policyRevision: 3, nextCursor: null, effectiveOptions: ids.map((id, index) => ({ id, key: id, label: id, databaseSortOrder: index, contextPriority: 2, contextReason: "OTHER", effectiveSortOrder: index, isDefault: false, availabilityStatus: "Available" })) });

const api = {
  records: { projection: vi.fn(async () => ({ result: projection() })), update: vi.fn() },
  regional: { languages: vi.fn(async () => ({ result: { catalogVersion: "t", languages: [], policyRevision: 1, nextCursor: null, effectiveOptions: [{ id: n(90), key: "en", label: "English", databaseSortOrder: 1, contextPriority: 2, contextReason: "OTHER", effectiveSortOrder: 0, isDefault: true, availabilityStatus: "Available" }, { id: n(91), key: "fr", label: "Français", databaseSortOrder: 2, contextPriority: 2, contextReason: "OTHER", effectiveSortOrder: 1, isDefault: false, availabilityStatus: "Available" }] } })) },
  catalogue: {
    listOptions: vi.fn(async (optionListId: string, query: { parentOptionId?: string }) => {
      if (optionListId === COUNTRY_LIST) {
        return { result: effective([item(1), item(2)]) }; // Mexico disabled by the organization
      }
      if (query.parentOptionId === item(1)) {
        return { result: effective([item(11), item(12)]) };
      }
      if (query.parentOptionId === item(2)) {
        return { result: effective([item(13)]) };
      }
      return { result: effective([item(11), item(12), item(13)]) };
    }),
    page: vi.fn(),
  },
};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
}));
vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
  useBlocker: () => ({ status: "idle" }),
  useNavigate: () => vi.fn(),
  useParams: () => ({ formRecordId: RECORD }),
  useSearch: () => ({}),
}));

const { EditRecordPage } = await import("./EditRecordPage");

beforeAll(() => {
  Element.prototype.hasPointerCapture ??= () => false;
  Element.prototype.releasePointerCapture ??= () => undefined;
  Element.prototype.scrollIntoView ??= () => undefined;
});
beforeEach(() => vi.clearAllMocks());

function renderPage() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <EditRecordPage />
    </QueryClientProvider>,
  );
}

describe("record editor under organization catalogues (C14b)", () => {
  it("keeps and marks a stored disabled value, offers only enabled items, and follows the parent's dependent choices", async () => {
    renderPage();
    const country = await screen.findByRole("combobox", { name: "Country" });
    const province = screen.getByRole("combobox", { name: "Province" });
    expect(country).toHaveTextContent("Mexico (disabled by organization)");
    expect(screen.getByText(/The saved choice is kept but cannot be chosen again/)).toBeInTheDocument();
    await waitFor(() => expect(api.catalogue.listOptions).toHaveBeenCalledWith(COUNTRY_LIST, {}, expect.anything()));
    fireEvent.keyDown(country, { key: "ArrowDown" });
    await waitFor(() => expect(screen.getByRole("option", { name: "Mexico (disabled by organization)" })).toHaveAttribute("aria-disabled", "true"));
    fireEvent.click(screen.getByRole("option", { name: "Canada" }));
    await waitFor(() => expect(api.catalogue.listOptions).toHaveBeenCalledWith(PROVINCE_LIST, { parentOptionId: item(1) }, expect.anything()));
    await waitFor(() => expect(province).not.toBeDisabled());
    fireEvent.keyDown(province, { key: "ArrowDown" });
    expect(screen.getAllByRole("option").map((option) => option.textContent)).toEqual(["Ontario", "Quebec"]);
  });

  it("maps a refusal's unavailable_options to the field by cause", async () => {
    const user = userEvent.setup();
    api.records.update.mockRejectedValueOnce(new OperationError({ type: "failed", operationId: "op", status: 422, errorCode: "ORGANIZATION_OPTION_DISABLED", retryable: false, problem: { title: "ORGANIZATION_OPTION_DISABLED", field_keys: ["province"], unavailable_options: [{ field_key: "province", field_option_id: n(13), reason: "ORGANIZATION_OPTION_DISABLED", cause: "INCOMPATIBLE_WITH_PARENT" }] } as never }));
    renderPage();
    const country = await screen.findByRole("combobox", { name: "Country" });
    fireEvent.keyDown(country, { key: "ArrowDown" });
    fireEvent.click(await screen.findByRole("option", { name: "Canada" }));
    await user.click(screen.getByRole("button", { name: "Save changes" }));
    expect((await screen.findAllByText(/does not fit the selected parent value/)).length).toBeGreaterThan(0);
  });

  it("does not offer a form display language the organization disabled (OD-C14b-6)", async () => {
    renderPage();
    const selector = await screen.findByRole("combobox", { name: "Form language" });
    // The shared Select: open its list; it offers exactly the enabled languages (English, French), then close it again.
    fireEvent.keyDown(selector, { key: "ArrowDown" });
    await waitFor(() => expect(screen.getAllByRole("option").map((option) => option.textContent)).toEqual(["English", "Français"]));
    fireEvent.keyDown(screen.getAllByRole("option")[0]!, { key: "Escape" });
    await waitFor(() => expect(screen.queryAllByRole("option")).toHaveLength(0));
  });
});
