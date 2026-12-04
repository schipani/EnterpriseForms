import { OperationError } from "@enterpriseforms/app-runtime";
import { getActiveFormatter } from "@enterpriseforms/ui";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { parseNewExportSearch } from "../model/exportScope";

/**
 * Phase C12 PG-068 (WP-0 §3.2, §5; AC-C12-13): the preview renders counts and classification badges, CSV disables documents and related
 * records, every refusal is one fixed sentence (a single answer for an unavailable scope), and one submission keeps one Idempotency-Key
 * across retries while a changed request gets a new one.
 */

const ORG = "0199a2b3-c4d5-7e6f-8123-456789abc000";
const FORM = "0199a2b3-c4d5-7e6f-8123-456789abcf00";
const R1 = "0199a2b3-c4d5-7e6f-8123-456789abc101";
const R2 = "0199a2b3-c4d5-7e6f-8123-456789abc102";
const F1 = "0199a2b3-c4d5-7e6f-8123-456789abcd01";
const F2 = "0199a2b3-c4d5-7e6f-8123-456789abcd02";

const preview = {
  recordCount: 2,
  documentCount: 3,
  documentTotalBytes: 2048,
  fields: [
    { fieldDefinitionId: F1, formDefinitionId: FORM, fieldLabel: "Given name", fieldDataType: "String", fieldClassification: "Confidential", recordCount: 2 },
    { fieldDefinitionId: F2, formDefinitionId: FORM, fieldLabel: "Case number", fieldDataType: "Integer", fieldClassification: "Internal", recordCount: 1 },
  ],
  documentClassifications: ["Restricted"],
  formDefinitionIds: [FORM],
  boundsHold: true,
  maximumRecords: 500,
  maximumDocuments: 1000,
  maximumArtifactBytes: 2147483648,
  lossy: false,
};

const api = {
  exports: { preview: vi.fn(), create: vi.fn() },
  forms: { list: vi.fn<() => Promise<{ result: { formDefinitionId: string; formDefinitionName: string }[] }>>() },
  regional: { timeZones: vi.fn(async () => ({ result: { catalogVersion: "1", organizationCountryCode: "CA", timeZones: [{ ianaTimeZoneId: "America/Toronto", timeZoneDisplayName: "Toronto", countryCodes: ["CA"], timeZoneSortOrder: 1, contextPriority: 1 }, { ianaTimeZoneId: "Asia/Kolkata", timeZoneDisplayName: "Kolkata", countryCodes: ["IN"], timeZoneSortOrder: 2, contextPriority: 3 }] } })) },
};
const navigate = vi.fn();
let routerState: Record<string, unknown> = {};
let search: Record<string, string> = {};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  useSession: () => ({ status: "authenticated", session: { organizationId: ORG }, hasCapability: () => true }),
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
  useNavigate: () => navigate,
  useRouter: () => null, // the ErrorPanel degraded-failure link (C16 PG-062) is omitted without a router
  useSearch: () => search,
  useRouterState: ({ select }: { select: (state: { location: { state: Record<string, unknown> } }) => unknown }) => select({ location: { state: routerState } }),
}));

const { NewExportPage } = await import("./NewExportPage");

function renderPage() {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}>
      <NewExportPage />
    </QueryClientProvider>,
  );
}

const refused = (status: number, code: string) => new OperationError({ type: "failed", operationId: "op", status, errorCode: code, retryable: status === 503, problem: { title: code, detail: "server detail" } });

beforeEach(() => {
  vi.clearAllMocks();
  // Radix Select needs these in jsdom (the time zone picker).
  Element.prototype.hasPointerCapture = () => false;
  Element.prototype.releasePointerCapture = () => undefined;
  Element.prototype.scrollIntoView = () => undefined;
  routerState = { exportScope: { scopeKind: "RecordList", formRecordIds: [R1, R2], source: "search", organizationId: ORG } };
  search = {};
  api.exports.preview.mockResolvedValue({ result: preview });
  api.forms.list.mockImplementation(async () => ({ result: [{ formDefinitionId: FORM, formDefinitionName: "Inspection" }] }));
});

describe("PG-068 New export", () => {
  it("previews the selected records in the effective time zone: counts, every readable field with its type and classification, and document classifications", async () => {
    renderPage();
    expect(await screen.findByText("Given name")).toBeInTheDocument();
    expect(api.exports.preview).toHaveBeenCalledWith(expect.objectContaining({ exportIntent: "AuthorizedProjection", scopeKind: "RecordList", formRecordIds: [R1, R2], formDefinitionId: null, selectedFieldDefinitionIds: null, presentationIanaTimeZoneId: getActiveFormatter().settings.timeZone }));
    expect(screen.getByText("The 2 records of your search results.")).toBeInTheDocument();
    const fields = screen.getByRole("list", { name: "Readable fields" });
    expect(within(fields).getByText("Confidential")).toBeInTheDocument();
    expect(within(fields).getByText("Internal")).toBeInTheDocument();
    expect(within(fields).getByText("Text")).toBeInTheDocument();
    expect(screen.getByText("Restricted")).toBeInTheDocument();
    expect(screen.getByText(/This export includes 2 records and 3 documents/)).toBeInTheDocument();
    expect(screen.getByText(/A downloaded file is not encrypted on your device/)).toBeInTheDocument();
    expect(screen.getByText(/expires 24 hours after it is ready/)).toBeInTheDocument();
    expect(screen.getByText(/If any included record changes before you download/)).toBeInTheDocument();
  });

  it("a form scope from the query previews the form", async () => {
    routerState = {};
    search = { form: FORM };
    renderPage();
    await screen.findByText("Given name");
    expect(api.exports.preview).toHaveBeenCalledWith(expect.objectContaining({ scopeKind: "Form", formDefinitionId: FORM, formRecordIds: null }));
  });

  it("CSV disables documents and related records, says it is lossy and sends neither", async () => {
    renderPage();
    await screen.findByText("Given name");
    await userEvent.click(screen.getByRole("radio", { name: /CSV \(lossy\)/ }));
    expect(screen.getByRole("checkbox", { name: "Include documents" })).toBeDisabled();
    expect(screen.getByRole("checkbox", { name: "Include related records" })).toBeDisabled();
    expect(screen.getByText(/CSV is lossy/)).toBeInTheDocument();
    await waitFor(() => expect(api.exports.preview).toHaveBeenLastCalledWith(expect.objectContaining({ exportFormat: "Csv", documentsIncluded: false, relatedRecordsIncluded: false })));
  });

  it.each([
    [404, "EXPORT_SCOPE_NOT_AVAILABLE", "One or more of the selected records are not available to you. Nothing was exported."],
    [403, "EXPORT_PERMISSION_REQUIRED", "You need export permission on every form in this selection"],
    [422, "EXPORT_SCOPE_TOO_LARGE", "larger than an export allows"],
    [422, "EXPORT_FORMAT_NOT_AVAILABLE", "CSV exports one form only"],
  ])("maps a %s %s preview refusal to its fixed sentence", async (status, code, text) => {
    api.exports.preview.mockRejectedValue(refused(status, code));
    renderPage();
    // Plain substring match (no RegExp built from the sentence, so nothing needs escaping; CodeQL alert #9).
    expect(await screen.findByText((content) => content.includes(text))).toBeInTheDocument();
    expect(screen.queryByText("server detail")).toBeNull();
    expect(screen.getByRole("button", { name: "Create export" })).toBeDisabled();
  });

  it("submits with step-up, keeps the Idempotency-Key across a retry of the same submission and navigates to My jobs", async () => {
    api.exports.create.mockRejectedValueOnce(refused(503, "AUTHORIZATION_STATE_CHANGED")).mockResolvedValueOnce({ result: { exportJobId: "job-1", organizationId: ORG, exportJobState: "Admitted", jobRevision: 1 } });
    renderPage();
    await screen.findByText("Given name");
    const create = screen.getByRole("button", { name: "Create export" });
    expect(create).toBeDisabled(); // no step-up yet
    await userEvent.click(screen.getByRole("checkbox", { name: "Confirm with the development-only step-up" }));
    await userEvent.click(create);
    expect(await screen.findByText("Access changed while this was being checked. Try again.")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Create export" }));
    await waitFor(() => expect(navigate).toHaveBeenCalledWith({ to: "/app/jobs", state: { createdExportJobId: "job-1" } }));
    const [first, second] = api.exports.create.mock.calls;
    expect(first![0]).toEqual(expect.objectContaining({ useDevelopmentStepUp: true, selectedFieldDefinitionIds: null, formRecordIds: [R1, R2] }));
    expect(second![1]).toBe(first![1]);
    expect(typeof first![1]).toBe("string");
  });

  it("a changed submission gets a new Idempotency-Key; explicit fields are sent sorted", async () => {
    api.exports.create.mockRejectedValue(refused(429, "EXPORT_LIMIT_REACHED"));
    renderPage();
    await screen.findByText("Given name");
    await userEvent.click(screen.getByRole("checkbox", { name: "Confirm with the development-only step-up" }));
    await userEvent.click(screen.getByRole("button", { name: "Create export" }));
    expect(await screen.findByText(/You already have 3 exports in progress/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole("radio", { name: "Choose fields" }));
    expect(screen.getByRole("button", { name: "Create export" })).toBeDisabled();
    await userEvent.click(screen.getByRole("checkbox", { name: "Case number" }));
    await userEvent.click(screen.getByRole("checkbox", { name: "Given name" }));
    await userEvent.click(screen.getByRole("button", { name: "Create export" }));
    await waitFor(() => expect(api.exports.create).toHaveBeenCalledTimes(2));
    const [first, second] = api.exports.create.mock.calls;
    expect(second![0].selectedFieldDefinitionIds).toEqual([F1, F2]);
    expect(second![1]).not.toBe(first![1]);
  });

  it("refuses to submit when the bounds do not hold", async () => {
    api.exports.preview.mockResolvedValue({ result: { ...preview, boundsHold: false } });
    renderPage();
    expect(await screen.findByText("This export is too large")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("checkbox", { name: "Confirm with the development-only step-up" }));
    expect(screen.getByRole("button", { name: "Create export" })).toBeDisabled();
  });

  it("a single record arrives in navigation state bound to the organization; the address never carries a record id (review findings 4, 13)", async () => {
    expect(parseNewExportSearch({ record: R1 })).toEqual({});
    expect(parseNewExportSearch({ form: FORM, record: R1 })).toEqual({ form: FORM });
    routerState = { exportScope: { scopeKind: "RecordList", formRecordIds: [R1], source: "record", organizationId: ORG } };
    renderPage();
    expect(await screen.findByText("This record.")).toBeInTheDocument();
    await waitFor(() => expect(api.exports.preview).toHaveBeenCalledWith(expect.objectContaining({ scopeKind: "RecordList", formRecordIds: [R1] })));
  });

  it("ignores a handoff made in another organization and previews nothing (review finding 13)", async () => {
    routerState = { exportScope: { scopeKind: "RecordList", formRecordIds: [R1, R2], source: "search", organizationId: "0199a2b3-c4d5-7e6f-8123-456789abc999" } };
    renderPage();
    expect(await screen.findByText(/Choose a form to export every record of it/)).toBeInTheDocument();
    expect(api.exports.preview).not.toHaveBeenCalled();
  });

  it("keeps the chosen fields while a changed option is previewed again, and choosing a time zone does not preview again (review finding 3)", async () => {
    renderPage();
    await screen.findByText("Given name");
    await userEvent.click(screen.getByRole("radio", { name: "Choose fields" }));
    await userEvent.click(screen.getByRole("checkbox", { name: "Given name" }));
    let answer: (value: { result: typeof preview }) => void = () => undefined;
    api.exports.preview.mockImplementationOnce(() => new Promise((resolve) => (answer = resolve)));
    await userEvent.click(screen.getByRole("checkbox", { name: "Include documents" }));
    await waitFor(() => expect(api.exports.preview).toHaveBeenLastCalledWith(expect.objectContaining({ documentsIncluded: false })));
    // While the new preview is pending the picker and the choice stay; the previous answer cannot be submitted.
    expect(screen.getByRole("checkbox", { name: "Given name" })).toBeChecked();
    await userEvent.click(screen.getByRole("checkbox", { name: "Confirm with the development-only step-up" }));
    expect(screen.getByRole("button", { name: "Create export" })).toBeDisabled();
    answer({ result: preview });
    await waitFor(() => expect(screen.getByRole("button", { name: "Create export" })).toBeEnabled());
    expect(screen.getByRole("checkbox", { name: "Given name" })).toBeChecked();

    const calls = api.exports.preview.mock.calls.length;
    await userEvent.click(screen.getByRole("combobox", { name: "Time zone for date-time values" }));
    await userEvent.click(await screen.findByRole("option", { name: /Kolkata/ }));
    await new Promise((resolve) => setTimeout(resolve, 50));
    expect(api.exports.preview.mock.calls.length).toBe(calls);
    expect(screen.getByRole("checkbox", { name: "Given name" })).toBeChecked();
    // The chosen zone is what the submission binds.
    api.exports.create.mockResolvedValueOnce({ result: { exportJobId: "job-3", organizationId: ORG, exportJobState: "Admitted", jobRevision: 1 } });
    await userEvent.click(screen.getByRole("button", { name: "Create export" }));
    await waitFor(() => expect(api.exports.create).toHaveBeenCalledWith(expect.objectContaining({ presentationIanaTimeZoneId: "Asia/Kolkata", selectedFieldDefinitionIds: [F1] }), expect.any(String)));
  });

  it("a field's type, classification and record count are part of its checkbox's accessible description (review finding 9c)", async () => {
    renderPage();
    await screen.findByText("Given name");
    await userEvent.click(screen.getByRole("radio", { name: "Choose fields" }));
    const checkbox = screen.getByRole("checkbox", { name: "Given name" });
    expect(checkbox).toHaveAccessibleDescription(/Text/);
    expect(checkbox).toHaveAccessibleDescription(/Confidential/);
    expect(checkbox).toHaveAccessibleDescription(/readable in 2 records/);
  });

  it("announces a short preview status instead of the whole preview, and a submission refusal is one alert (review findings 9a, 9b)", async () => {
    api.exports.create.mockRejectedValue(refused(429, "EXPORT_LIMIT_REACHED"));
    const { container } = renderPage();
    await screen.findByText("Given name");
    expect(container.querySelector("[aria-live]")).toBeNull();
    expect(screen.getByText("Preview updated: 2 records, 3 documents, 2 readable fields.")).toHaveAttribute("role", "status");
    await userEvent.click(screen.getByRole("checkbox", { name: "Confirm with the development-only step-up" }));
    await userEvent.click(screen.getByRole("button", { name: "Create export" }));
    await screen.findByText(/You already have 3 exports in progress/);
    const alerts = screen.getAllByRole("alert");
    expect(alerts).toHaveLength(1);
    expect(alerts[0]!.parentElement?.closest("[role='alert']")).toBeNull();
  });

  it("a submission refused with IDEMPOTENCY_KEY_REUSED is sent again with a new key (review finding 7)", async () => {
    api.exports.create.mockRejectedValueOnce(refused(422, "IDEMPOTENCY_KEY_REUSED")).mockResolvedValueOnce({ result: { exportJobId: "job-2", organizationId: ORG, exportJobState: "Admitted", jobRevision: 1 } });
    renderPage();
    await screen.findByText("Given name");
    await userEvent.click(screen.getByRole("checkbox", { name: "Confirm with the development-only step-up" }));
    await userEvent.click(screen.getByRole("button", { name: "Create export" }));
    expect(await screen.findByText("This submission was already sent with different details. Submit again.")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Create export" }));
    await waitFor(() => expect(api.exports.create).toHaveBeenCalledTimes(2));
    const [first, second] = api.exports.create.mock.calls;
    expect(second![0]).toEqual(first![0]);
    expect(second![1]).not.toBe(first![1]);
  });

  it("shows an error with retry when the forms cannot be loaded (review finding 11b)", async () => {
    routerState = {};
    api.forms.list.mockRejectedValueOnce(refused(503, "STORE_UNAVAILABLE")).mockResolvedValueOnce({ result: [{ formDefinitionId: FORM, formDefinitionName: "Inspection" }] });
    renderPage();
    const retry = await screen.findByRole("button", { name: "Try again" });
    await userEvent.click(retry);
    expect(await screen.findByRole("combobox", { name: "Form" })).toBeInTheDocument();
    expect(api.forms.list).toHaveBeenCalledTimes(2);
  });
  it("offers only the organization's enabled zones in the server's order (C14b m5)", async () => {
    const option = (key: string, label: string, index: number) => ({ id: `0199a2b3-c4d5-7e6f-8123-${String(index).padStart(12, "0")}`, key, label, databaseSortOrder: index, contextPriority: 0, contextReason: "ORGANIZATION_COUNTRY", effectiveSortOrder: index, isDefault: index === 0, availabilityStatus: "Available" });
    api.regional.timeZones.mockResolvedValueOnce({ result: { catalogVersion: "1", organizationCountryCode: "CA", timeZones: [{ ianaTimeZoneId: "America/Toronto", timeZoneDisplayName: "Toronto", countryCodes: ["CA"], timeZoneSortOrder: 1, contextPriority: 1 }, { ianaTimeZoneId: "Asia/Kolkata", timeZoneDisplayName: "Kolkata", countryCodes: ["IN"], timeZoneSortOrder: 2, contextPriority: 3 }], policyRevision: 4, effectiveOptions: [option("America/Toronto", "Toronto", 0)], nextCursor: null } as never });
    renderPage();
    await userEvent.click(await screen.findByRole("combobox", { name: "Time zone for date-time values" }));
    expect(await screen.findByRole("option", { name: /Toronto/ })).toBeInTheDocument();
    expect(screen.queryByRole("option", { name: /Kolkata/ })).toBeNull();
  });
});
