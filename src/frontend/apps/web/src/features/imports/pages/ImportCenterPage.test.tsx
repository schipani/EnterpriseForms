import type { ImportJobResponse } from "@enterpriseforms/api-client";
import { OperationError } from "@enterpriseforms/app-runtime";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Phase C13 PG-076 Import Center (WP-0 §3.2, §3.5, §3.6; OD-C13-1, OD-C13-6, OD-C13-7, OD-C13-8; AC-C13-19): the start step (only forms
 * the person can create records in; one Idempotency-Key per submission; the runner sends the file), the source transfer, the explicit CSV
 * mapping (headers read locally, owner columns Do not import only, suggestions never applied, If-Match revision), the dry run and its
 * refusals, review with per-row issues and duplicate choices, approval with step-up, the run step with the pause statement, the outcomes,
 * a job that is not the person's, and focus returning to the step heading after cancel.
 */

const ORG = "0199a2b3-c4d5-7e6f-8123-456789abc000";
const FORM = "0199a2b3-c4d5-7e6f-8123-456789abcf00";
const JOB = "0199a2b3-c4d5-7e6f-8123-456789abc001";
const F_NAME = "0199a2b3-c4d5-7e6f-8123-456789abcd01";
const F_RISK = "0199a2b3-c4d5-7e6f-8123-456789abcd02";

function importJob(state: string, revision: number, overrides: Partial<ImportJobResponse> = {}): ImportJobResponse {
  return {
    importJobId: JOB,
    organizationId: ORG,
    targetFormDefinitionId: FORM,
    targetFormVersionId: null,
    sourceFormat: "Csv",
    importJobState: state,
    importJobRevision: revision,
    eTag: `"${JOB}:${revision}"`,
    sourceBytes: 64,
    receivedChunkNumbers: [1],
    itemCount: 3,
    validItemCount: 2,
    errorItemCount: 1,
    excludedItemCount: 0,
    documentEntryCount: 0,
    committedItemCount: 0,
    registeredOnlyItemCount: 0,
    notStartedItemCount: 2,
    rejectedDocumentCount: 0,
    sourceWithheldDocumentCount: 0,
    partialSource: false,
    committedDocumentVersionCount: 0,
    ownerSubjectKind: "User",
    ownerTeamId: null,
    duplicateDetectionEnabled: false,
    mappingConfigured: false,
    lastErrorCode: null,
    stateReasonCode: null,
    retryable: false,
    createdOn: "2026-11-29T10:00:00Z",
    dryRunCompletedOn: null,
    approvedOn: null,
    expiresOn: null,
    terminalOn: null,
    processingPausesWhenTabsClosed: true,
    availableReports: [],
    collisionGroups: [],
    rowIssues: [],
    outcomesProvisional: false,
    outcomesCorrectionStopped: false,
    ...overrides,
  };
}

const detail = {
  summary: { formDefinitionId: FORM, formDefinitionName: "Inspection" },
  fields: [
    { fieldDefinitionId: F_NAME, fieldKey: "family_name", fieldDisplayName: "Family name", fieldDescription: "", fieldDataType: "String", fieldClassification: "Confidential", lifecycleStatus: "Available", options: [], fieldDefinitionRevision: 1, fieldProtectionMode: "Standard", protectionPolicyRevision: 1, optionSelectionMode: "Single" },
    { fieldDefinitionId: F_RISK, fieldKey: "risk_level", fieldDisplayName: "Risk", fieldDescription: "", fieldDataType: "Option", fieldClassification: "Internal", lifecycleStatus: "Available", options: [{ fieldOptionId: "0199a2b3-c4d5-7e6f-8123-456789abc0a1", optionKey: "high", optionDisplayText: "High", optionSortOrder: 1, isActive: true }], fieldDefinitionRevision: 1, fieldProtectionMode: "Standard", protectionPolicyRevision: 1, optionSelectionMode: "Single" },
  ],
  currentVersion: {
    formVersionId: "0199a2b3-c4d5-7e6f-8123-456789abcf01",
    versionNumber: 2,
    layoutSchemaVersion: 2,
    layoutJson: JSON.stringify({
      layoutSchemaVersion: 2,
      title: "Inspection",
      sections: [
        {
          sectionKey: "main",
          title: "Main",
          gridColumns: 4,
          elements: [
            { kind: "field", fieldDefinitionId: F_NAME, control: "text", label: "Family name", required: true, layout: { columnSpan: 4, startOnNewRow: false }, validation: {} },
            { kind: "field", fieldDefinitionId: F_RISK, control: "select", label: "Risk", required: false, layout: { columnSpan: 4, startOnNewRow: false }, validation: {} },
          ],
        },
      ],
    }),
    changeReason: "",
    restoredFromFormVersionId: null,
    publishedOn: "2026-11-01T00:00:00Z",
    publishedByUserId: "0199a2b3-c4d5-7e6f-8123-456789abc0ff",
  },
  draft: null,
  relationships: [],
  groups: [],
};

const api = {
  forms: { list: vi.fn(), get: vi.fn() },
  imports: { create: vi.fn(), get: vi.fn(), updateMapping: vi.fn(), dryRun: vi.fn(), resolveDuplicates: vi.fn(), approve: vi.fn(), cancel: vi.fn() },
  regional: { timeZones: vi.fn(async () => ({ result: { catalogVersion: "1", organizationCountryCode: "CA", timeZones: [{ ianaTimeZoneId: "America/Toronto", timeZoneDisplayName: "Toronto", countryCodes: ["CA"], timeZoneSortOrder: 1, contextPriority: 1 }] } })) },
  teams: { mine: vi.fn(async () => ({ result: [] as { teamId: string; teamName: string }[] })) },
};
const runner = { upload: vi.fn(() => true), retryUpload: vi.fn(), track: vi.fn(), observe: vi.fn(), pauseHere: vi.fn(), continueHere: vi.fn(), resumeHere: vi.fn(), attachFile: vi.fn(), file: vi.fn() };
let entry: Record<string, unknown> | undefined;
const navigate = vi.fn();
let search: Record<string, string> = {};

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => api,
  useSession: () => ({ status: "authenticated", session: { organizationId: ORG }, hasCapability: () => true }),
}));

vi.mock("../components/ImportRunnerProvider", () => ({
  useImportRunner: () => runner,
  useImportRunnerEntry: () => entry,
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
  useNavigate: () => navigate,
  useSearch: () => search,
}));

const { ImportCenterPage } = await import("./ImportCenterPage");

function renderPage() {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}>
      <ImportCenterPage />
    </QueryClientProvider>,
  );
}

const refused = (status: number, code: string) => new OperationError({ type: "failed", operationId: "op", status, errorCode: code, retryable: status === 503, problem: { title: code, detail: "server detail" } });
const PAUSE = /pauses when every tab is closed and resumes from the last committed record/;

function withJob(job: ImportJobResponse) {
  search = { job: JOB };
  api.imports.get.mockResolvedValue({ result: job });
}

beforeEach(() => {
  vi.clearAllMocks();
  Element.prototype.hasPointerCapture = () => false;
  Element.prototype.setPointerCapture = () => undefined;
  Element.prototype.releasePointerCapture = () => undefined;
  Element.prototype.scrollIntoView = () => undefined;
  search = {};
  entry = undefined;
  runner.file.mockReturnValue(undefined);
  runner.upload.mockReturnValue(true);
  api.forms.get.mockResolvedValue({ result: detail });
  api.forms.list.mockResolvedValue({
    result: [
      { formDefinitionId: FORM, formDefinitionName: "Inspection", canCreateRecord: true, currentFormVersionId: "0199a2b3-c4d5-7e6f-8123-456789abcf01", lifecycleStatus: "Active" },
      { formDefinitionId: "0199a2b3-c4d5-7e6f-8123-456789abcf99", formDefinitionName: "Not mine", canCreateRecord: false, currentFormVersionId: "0199a2b3-c4d5-7e6f-8123-456789abcf98", lifecycleStatus: "Active" },
    ],
  });
});

describe("PG-076 start", () => {
  it("lists only forms the person can create records in, keeps one Idempotency-Key per submission, sends the file through the runner and opens the job", async () => {
    api.imports.create.mockRejectedValueOnce(refused(503, "AUTHORITY_UNAVAILABLE")).mockResolvedValueOnce({ result: importJob("Created", 1) });
    renderPage();
    await userEvent.click(await screen.findByRole("combobox", { name: "Target form" }));
    expect(screen.queryByRole("option", { name: "Not mine" })).toBeNull();
    await userEvent.click(await screen.findByRole("option", { name: "Inspection" }));
    const start = screen.getByRole("button", { name: "Start the import" });
    expect(start).toBeDisabled();
    const file = new File(["family_name\nTremblay\n"], "people.csv", { type: "text/csv" });
    await userEvent.upload(screen.getByLabelText("Choose the file to import"), file);
    expect(screen.getByText(/people\.csv/)).toBeInTheDocument();
    expect(screen.getByText(PAUSE)).toBeInTheDocument();
    await userEvent.click(start);
    expect(await screen.findByText(/The authorization service is unavailable right now/)).toBeInTheDocument();
    await userEvent.click(start);
    await waitFor(() => expect(api.imports.create).toHaveBeenCalledTimes(2));
    const [first, second] = api.imports.create.mock.calls;
    expect(first![0]).toEqual({ targetFormDefinitionId: FORM });
    expect(second![1]).toBe(first![1]);
    await waitFor(() => expect(runner.upload).toHaveBeenCalledWith(expect.objectContaining({ importJobId: JOB }), file));
    expect(navigate).toHaveBeenCalledWith({ to: "/app/imports/new", search: { job: JOB }, replace: true });
  });

  it("shows the import permission refusal as one sentence", async () => {
    api.imports.create.mockRejectedValue(refused(403, "IMPORT_PERMISSION_REQUIRED"));
    search = { form: FORM };
    renderPage();
    await screen.findByRole("combobox", { name: "Target form" });
    await userEvent.upload(screen.getByLabelText("Choose the file to import"), new File(["a\n"], "a.csv"));
    await userEvent.click(screen.getByRole("button", { name: "Start the import" }));
    expect(await screen.findByText(/You need import permission on this form/)).toBeInTheDocument();
    expect(screen.getByText(/Being able to create records does not by itself allow importing them\./)).toBeInTheDocument();
  });

  it("says the form list holds forms the person can create records in and that importing also needs the import permission (owner decision 2026-11-29, item 2)", async () => {
    renderPage();
    const select = await screen.findByRole("combobox", { name: "Target form" });
    expect(select).toHaveAccessibleDescription(/This list shows the forms you can create records in\./);
    expect(select).toHaveAccessibleDescription(/Importing also requires the import permission on the form, which a security administrator grants: being able to create records does not by itself allow importing them\./);
    expect(select).toHaveTextContent("Choose a form you can create records in");
  });

  it("explains an empty form list without implying that record creation authorizes importing", async () => {
    api.forms.list.mockResolvedValue({
      result: [{ formDefinitionId: "0199a2b3-c4d5-7e6f-8123-456789abcf99", formDefinitionName: "Not mine", canCreateRecord: false, currentFormVersionId: "0199a2b3-c4d5-7e6f-8123-456789abcf98", lifecycleStatus: "Active" }],
    });
    renderPage();
    expect(await screen.findByText("No form you can create records in")).toBeInTheDocument();
    expect(screen.getByText(/Importing also requires the import permission on the form, which a security administrator grants\./)).toBeInTheDocument();
    expect(screen.queryByRole("combobox", { name: "Target form" })).toBeNull();
  });
});

describe("PG-076 source and mapping", () => {
  it("shows the transfer progress from the runner and retries a failed transfer", async () => {
    withJob(importJob("Created", 1));
    entry = { importJobId: JOB, job: null, phase: "idle", transfer: { phase: "failed", sentBytes: 10, totalBytes: 40, localFileName: "people.csv", errorCode: "STORAGE_UNAVAILABLE" } };
    renderPage();
    expect(await screen.findByRole("heading", { name: "1. Sending the file" })).toBeInTheDocument();
    expect(screen.getByRole("progressbar", { name: "File sent" })).toHaveAttribute("aria-valuenow", "25");
    expect(screen.getByText(/Encrypted storage is unavailable right now/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(runner.retryUpload).toHaveBeenCalledWith(JOB);
  });

  it("after a reload the file is chosen again to read the CSV headers locally", async () => {
    withJob(importJob("Uploaded", 2));
    renderPage();
    expect(await screen.findByText("Choose the file again")).toBeInTheDocument();
    const file = new File(["family_name\n"], "people.csv");
    await userEvent.upload(screen.getByLabelText("Choose the same file again"), file);
    expect(runner.attachFile).toHaveBeenCalledWith(expect.objectContaining({ importJobId: JOB }), file);
  });

  it("maps CSV columns explicitly: owner columns are left out, suggestions are applied only when chosen, and the mapping is saved with If-Match", async () => {
    withJob(importJob("Uploaded", 2));
    runner.file.mockReturnValue(new File(["Owner,Family Name,risk_level\r\nx,Tremblay,high\r\n"], "people.csv"));
    api.imports.updateMapping.mockResolvedValue({ result: importJob("Uploaded", 3, { mappingConfigured: true }) });
    renderPage();
    expect(await screen.findByRole("heading", { name: "2. Map the source" })).toBeInTheDocument();
    expect(await screen.findByRole("combobox", { name: /Column 1, .Owner./ })).toBeInTheDocument();
    expect(screen.getByText(/Owner, team, share, role and identifier columns can only be left out/)).toBeInTheDocument();
    const save = screen.getByRole("button", { name: "Save mapping" });
    expect(save).toBeDisabled();
    expect(screen.getByText("Choose a field, Do not import or the source record key for every column.")).toBeInTheDocument();
    // The target fields list type, classification, the required flag and option keys.
    const reference = screen.getByRole("list", { name: "Target fields" });
    expect(within(reference).getByText("Required")).toBeInTheDocument();
    expect(within(reference).getByText(/Option keys: high/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Use the suggested field Family name for column 2" }));
    await userEvent.click(screen.getByRole("button", { name: "Use the suggested field Risk for column 3" }));
    expect(save).toBeEnabled();
    await userEvent.click(save);
    await waitFor(() => expect(api.imports.updateMapping).toHaveBeenCalled());
    const [id, request, revision] = api.imports.updateMapping.mock.calls[0]!;
    expect(id).toBe(JOB);
    expect(revision).toBe(2);
    expect(request).toMatchObject({
      columns: [
        { columnIndex: 0, target: "DoNotImport", fieldKey: null },
        { columnIndex: 1, target: "Field", fieldKey: "family_name" },
        { columnIndex: 2, target: "Field", fieldKey: "risk_level" },
      ],
      excludedSourceKeys: null,
      presets: { dateFormat: "yyyy-MM-dd", numberFormat: "Invariant" },
      ownerSubjectKind: "User",
      ownerTeamId: null,
      duplicateDetection: false,
    });
  });

  it("offers as owner only the teams the person is an active member of (owner decision 2026-11-29, item 3)", async () => {
    withJob(importJob("Uploaded", 2));
    runner.file.mockReturnValue(new File(["family_name\r\nTremblay\r\n"], "people.csv"));
    api.teams.mine.mockResolvedValue({ result: [{ teamId: "0199a2b3-c4d5-7e6f-8123-456789abc0b1", teamName: "Investigations" }] });
    renderPage();
    expect(await screen.findByRole("heading", { name: "2. Map the source" })).toBeInTheDocument();
    await userEvent.click(await screen.findByRole("radio", { name: "One of my teams" }));
    const team = await screen.findByRole("combobox", { name: "Team" });
    expect(api.teams.mine).toHaveBeenCalled();
    expect(team).toHaveAccessibleDescription(/The list shows the teams you are an active member of\./);
    await userEvent.click(team);
    expect(await screen.findByRole("option", { name: "Investigations" })).toBeInTheDocument();
    expect(screen.getAllByRole("option")).toHaveLength(1);
  });

  it("explains that a person in no team can only own the imported records themself", async () => {
    withJob(importJob("Uploaded", 2));
    api.teams.mine.mockResolvedValue({ result: [] });
    runner.file.mockReturnValue(new File(["family_name\r\nTremblay\r\n"], "people.csv"));
    renderPage();
    expect(await screen.findByRole("heading", { name: "2. Map the source" })).toBeInTheDocument();
    await userEvent.click(await screen.findByRole("radio", { name: "One of my teams" }));
    expect(await screen.findByText("You are not a member of any team")).toBeInTheDocument();
    expect(screen.queryByRole("combobox", { name: "Team" })).toBeNull();
  });

  it("reopens the mapping step with the saved mapping (C-218): column targets by index, presets and duplicate detection, headers read locally", async () => {
    const savedMapping = {
      columns: [
        { columnIndex: 0, target: "DoNotImport", fieldKey: null },
        { columnIndex: 1, target: "Field", fieldKey: "family_name" },
        { columnIndex: 2, target: "SourceRecordKey", fieldKey: null },
      ],
      excludedFieldIds: [],
      excludedSourceKeyCount: 0,
      excludeFieldsNotInTargetVersion: false,
      presets: { dateFormat: "dd/MM/yyyy", numberFormat: "fr-CA", timeZone: "America/Toronto" },
      ownerSubjectKind: "User",
      ownerTeamId: null,
      duplicateDetection: true,
    };
    withJob(importJob("Uploaded", 3, { mappingConfigured: true, duplicateDetectionEnabled: true, savedMapping }));
    runner.file.mockReturnValue(new File(["Owner,Family Name,Legacy Id\r\nx,Tremblay,L1\r\n"], "people.csv"));
    api.imports.updateMapping.mockResolvedValue({ result: importJob("Uploaded", 4, { mappingConfigured: true, duplicateDetectionEnabled: true, savedMapping }) });
    renderPage();
    await userEvent.click((await screen.findAllByRole("button", { name: "Change the mapping" }))[0]!);
    expect(await screen.findByRole("heading", { name: "2. Map the source" })).toBeInTheDocument();
    expect(screen.getByText("The saved mapping of this import")).toBeInTheDocument();
    const save = await screen.findByRole("button", { name: "Save mapping" });
    await waitFor(() => expect(save).toBeEnabled());
    await userEvent.click(save);
    await waitFor(() => expect(api.imports.updateMapping).toHaveBeenCalled());
    const [, request, revision] = api.imports.updateMapping.mock.calls[0]!;
    expect(revision).toBe(3);
    expect(request).toMatchObject({
      columns: savedMapping.columns,
      excludedSourceKeys: null,
      presets: savedMapping.presets,
      ownerSubjectKind: "User",
      duplicateDetection: true,
    });
  });

  it("does not reuse a saved CSV mapping that does not fit the file, and keeps an owner column Do not import", async () => {
    const savedMapping = {
      columns: [
        { columnIndex: 0, target: "Field", fieldKey: "family_name" },
        { columnIndex: 1, target: "Field", fieldKey: "risk_level" },
      ],
      excludedFieldIds: [],
      excludedSourceKeyCount: 0,
      excludeFieldsNotInTargetVersion: false,
      presets: { dateFormat: "yyyy-MM-dd", numberFormat: "Invariant", timeZone: "Etc/UTC" },
      ownerSubjectKind: "User",
      ownerTeamId: null,
      duplicateDetection: false,
    };
    withJob(importJob("Uploaded", 3, { mappingConfigured: true, savedMapping }));
    runner.file.mockReturnValue(new File(["Owner,Family Name,risk_level\r\nx,Tremblay,high\r\n"], "people.csv"));
    renderPage();
    await userEvent.click((await screen.findAllByRole("button", { name: "Change the mapping" }))[0]!);
    expect(await screen.findByRole("combobox", { name: /Column 3, .risk_level./ })).toBeInTheDocument();
    // Two saved columns for a three-column file: the step starts from scratch, so a column is unset and the mapping cannot be saved yet.
    expect(screen.getByRole("button", { name: "Save mapping" })).toBeDisabled();
    expect(screen.getByText("Choose a field, Do not import or the source record key for every column.")).toBeInTheDocument();
  });

  it("a JSON import's saved mapping states how many keys must be marked Do not import again", async () => {
    const savedMapping = {
      columns: null,
      excludedFieldIds: [],
      excludedSourceKeyCount: 2,
      excludeFieldsNotInTargetVersion: false,
      presets: { dateFormat: "yyyy-MM-dd", numberFormat: "Invariant", timeZone: "Etc/UTC" },
      ownerSubjectKind: "User",
      ownerTeamId: null,
      duplicateDetection: false,
    };
    withJob(importJob("Uploaded", 3, { sourceFormat: "Json", mappingConfigured: true, savedMapping }));
    runner.file.mockReturnValue(new File(['{"format":"enterpriseforms.import.records.v1","records":[{"values":{"family_name":"a"}}]}'], "people.json"));
    renderPage();
    await userEvent.click((await screen.findAllByRole("button", { name: "Change the mapping" }))[0]!);
    expect(await screen.findByText(/The 2 keys you marked Do not import are not sent back to the browser/)).toBeInTheDocument();
  });

  it("runs the dry run of a saved mapping and explains a mapping refusal", async () => {
    withJob(importJob("Uploaded", 3, { mappingConfigured: true }));
    api.imports.dryRun.mockRejectedValue(refused(422, "MAPPING_INCOMPLETE"));
    renderPage();
    await userEvent.click(await screen.findByRole("button", { name: "Run the dry run" }));
    expect(await screen.findByText(/Every source column or key that holds data must be mapped/)).toBeInTheDocument();
    expect(screen.getAllByRole("button", { name: "Change the mapping" }).length).toBeGreaterThan(1);
  });
});

describe("PG-076 review, approval and run", () => {
  it("shows the dry-run summary and per-row issues as codes, and approves only with the step-up, sending the revision", async () => {
    const validated = importJob("Validated", 7, {
      dryRunCompletedOn: "2026-11-29T10:05:00Z",
      availableReports: ["DryRun"],
      rowIssues: [{ rowNumber: 3, itemPath: "3", outcome: "Invalid", codes: ["IMPORT_VALUE_AMBIGUOUS"], fieldKeys: ["family_name"], columnIndexes: [1] }],
    });
    withJob(validated);
    api.imports.approve.mockResolvedValue({ result: importJob("Approved", 8, { approvedOn: "2026-11-29T10:06:00Z" }) });
    renderPage();
    expect(await screen.findByRole("heading", { name: "4. Review and approve" })).toBeInTheDocument();
    expect(screen.getByText("With errors (not imported)")).toBeInTheDocument();
    const issues = screen.getByRole("table");
    expect(within(issues).getByText(/can be read more than one way/)).toBeInTheDocument();
    expect(within(issues).getByText("column 2")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /dry-run report/ })).toHaveAttribute("href", `/api/v1/imports/${JOB}/reports/DryRun`);
    expect(screen.getByText(PAUSE)).toBeInTheDocument();
    const approve = screen.getByRole("button", { name: "Approve and start the import" });
    expect(approve).toBeDisabled();
    await userEvent.click(screen.getByRole("checkbox", { name: "Confirm with the development-only step-up" }));
    await userEvent.click(approve);
    await waitFor(() => expect(api.imports.approve).toHaveBeenCalledWith(JOB, { useDevelopmentStepUp: true }, 7));
    expect(runner.track).toHaveBeenCalledWith(expect.objectContaining({ importJobState: "Approved" }));
  });

  it("a partial archive is approved only after the explicit acknowledgement, which sends the manifest digest (DS-2b)", async () => {
    const digest = "ab".repeat(32);
    withJob(importJob("Validated", 7, { dryRunCompletedOn: "2026-11-29T10:05:00Z", sourceWithheldDocumentCount: 3, partialSource: true, sourceManifestSha256Hex: digest }));
    api.imports.approve.mockResolvedValue({ result: importJob("Approved", 8, { approvedOn: "2026-11-29T10:06:00Z" }) });
    renderPage();
    expect(await screen.findByText("This source is partial: 3 documents were withheld")).toBeInTheDocument();
    expect(screen.getByText(digest)).toBeInTheDocument();
    const approve = screen.getByRole("button", { name: "Approve and start the import" });
    await userEvent.click(screen.getByRole("checkbox", { name: "Confirm with the development-only step-up" }));
    expect(approve).toBeDisabled();
    await userEvent.click(screen.getByRole("checkbox", { name: "I accept this partial import" }));
    await userEvent.click(approve);
    await waitFor(() => expect(api.imports.approve).toHaveBeenCalledWith(JOB, { useDevelopmentStepUp: true, acknowledgedPartialSourceManifestSha256Hex: digest }, 7));
  });

  it("asks for an explicit choice for every possible duplicate", async () => {
    withJob(importJob("ReviewRequired", 7, { dryRunCompletedOn: "2026-11-29T10:05:00Z", collisionGroups: [{ collisionGroup: 1, collisionKind: "WithinSource", rowNumbers: [2, 3], choice: null }] }));
    api.imports.resolveDuplicates.mockResolvedValue({ result: importJob("Validated", 8) });
    renderPage();
    const save = await screen.findByRole("button", { name: "Save the duplicate choices" });
    expect(save).toBeDisabled();
    expect(screen.getByRole("button", { name: "Approve and start the import" })).toBeDisabled();
    const group = screen.getByRole("group", { name: /Group 1: Repeated within this file/ });
    await userEvent.click(within(group).getByRole("radio", { name: "Leave these rows out" }));
    await userEvent.click(save);
    await waitFor(() => expect(api.imports.resolveDuplicates).toHaveBeenCalledWith(JOB, { choices: [{ collisionGroup: 1, choice: "Exclude" }] }));
  });

  it("the run step states that processing pauses when every tab is closed, and pauses in this tab", async () => {
    withJob(importJob("Processing", 9, { approvedOn: "2026-11-29T10:06:00Z", committedItemCount: 1 }));
    entry = { importJobId: JOB, job: null, phase: "advancing", consecutiveFailures: 0, nextAttemptAt: null, lastErrorCode: null, transfer: null };
    renderPage();
    expect(await screen.findByRole("heading", { name: "5. Importing" })).toBeInTheDocument();
    expect(screen.getByText(PAUSE)).toBeInTheDocument();
    expect(screen.getByRole("progressbar", { name: "Records imported" })).toHaveAttribute("aria-valuenow", "50");
    await userEvent.click(screen.getByRole("button", { name: "Pause" }));
    expect(runner.pauseHere).toHaveBeenCalledWith(JOB);
    expect(runner.track).toHaveBeenCalled();
  });

  it("shows the outcome of an import that expired and of one that completed", async () => {
    withJob(importJob("Failed", 30, { approvedOn: "2026-11-29T10:06:00Z", stateReasonCode: "IMPORT_EXPIRED", lastErrorCode: "IMPORT_EXPIRED", terminalOn: "2026-11-30T10:06:00Z", availableReports: ["DryRun", "Execution"] }));
    const { unmount } = renderPage();
    expect(await screen.findByText(/The approval expired before the import finished/)).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /import report/ })).toHaveAttribute("href", `/api/v1/imports/${JOB}/reports/Execution`);
    expect(screen.queryByRole("button", { name: "Cancel import" })).toBeNull();
    unmount();
    withJob(importJob("Completed", 31, { approvedOn: "2026-11-29T10:06:00Z", committedItemCount: 2 }));
    renderPage();
    expect(await screen.findByText("The import completed")).toBeInTheDocument();
  });

  it("an import that ended without the authorization service's evidence says its counts are provisional instead of evidence-derived (WP-0 §3.14)", async () => {
    withJob(importJob("Failed", 32, { approvedOn: "2026-11-29T10:06:00Z", lastErrorCode: "AUTHORITY_UNAVAILABLE", terminalOn: "2026-11-29T11:00:00Z", outcomesProvisional: true }));
    const { unmount } = renderPage();
    expect(await screen.findByText("Counts not confirmed yet")).toBeInTheDocument();
    expect(screen.getByText(/these counts and the report are provisional/)).toBeInTheDocument();
    expect(screen.getByText(/corrected automatically from the authorization service/)).toBeInTheDocument();
    expect(screen.queryByText(/Counts come from the authorization service/)).toBeNull();
    unmount();
    // Third AI review minor 4: evidence that failed a security verification is not an outage; the page does not promise a correction.
    withJob(importJob("Failed", 34, { approvedOn: "2026-11-29T10:06:00Z", lastErrorCode: "IMPORT_AUTHORIZATION_REPOINTED", terminalOn: "2026-11-29T11:00:00Z", outcomesProvisional: true, outcomesCorrectionStopped: true }));
    const stopped = renderPage();
    expect(await screen.findByText(/will not be corrected automatically/)).toBeInTheDocument();
    expect(screen.queryByText(/corrected automatically from the authorization service/)).toBeNull();
    stopped.unmount();
    withJob(importJob("Failed", 33, { approvedOn: "2026-11-29T10:06:00Z", lastErrorCode: "AUTHORITY_UNAVAILABLE", terminalOn: "2026-11-29T11:00:00Z", outcomesProvisional: false }));
    renderPage();
    expect(await screen.findByText(/Counts come from the authorization service/)).toBeInTheDocument();
    expect(screen.queryByText("Counts not confirmed yet")).toBeNull();
  });

  it("another person's import (or another organization's) is a plain not-found with a way to start again", async () => {
    search = { job: JOB };
    api.imports.get.mockRejectedValue(refused(404, "IMPORT_NOT_FOUND"));
    renderPage();
    expect(await screen.findByRole("link", { name: "Start a new import" })).toBeInTheDocument();
    expect(api.forms.get).not.toHaveBeenCalled();
  });

  it("cancel returns focus to the step heading", async () => {
    withJob(importJob("Validated", 7, { dryRunCompletedOn: "2026-11-29T10:05:00Z" }));
    api.imports.cancel.mockResolvedValue({ result: importJob("Cancelled", 8) });
    renderPage();
    await screen.findByRole("heading", { name: "4. Review and approve" });
    await userEvent.click(screen.getByRole("button", { name: "Cancel import" }));
    const dialog = await screen.findByRole("dialog", { name: "Cancel this import?" });
    await userEvent.click(within(dialog).getByRole("button", { name: "Cancel import" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    await waitFor(() => expect(screen.getByRole("heading", { name: "Import finished" })).toHaveFocus());
    expect(screen.getByText("The import was cancelled")).toBeInTheDocument();
  });
});

describe("PG-076 second AI review (f1, f2, f3, f6)", () => {
  it("after Start the import, the job's step heading takes the focus (the start step and its button are gone)", async () => {
    api.imports.create.mockResolvedValue({ result: importJob("Created", 1) });
    const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
    const tree = () => (
      <QueryClientProvider client={client}>
        <ImportCenterPage />
      </QueryClientProvider>
    );
    const { rerender } = render(tree());
    await userEvent.click(await screen.findByRole("combobox", { name: "Target form" }));
    await userEvent.click(await screen.findByRole("option", { name: "Inspection" }));
    await userEvent.upload(screen.getByLabelText("Choose the file to import"), new File(["family_name\n"], "people.csv"));
    await userEvent.click(screen.getByRole("button", { name: "Start the import" }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    withJob(importJob("Created", 1));
    entry = { importJobId: JOB, job: null, phase: "idle", transfer: { phase: "transferring", sentBytes: 0, totalBytes: 12, localFileName: "people.csv", errorCode: null } };
    rerender(tree());
    await waitFor(() => expect(screen.getByRole("heading", { name: "1. Sending the file" })).toHaveFocus());
  });

  it("Try again after a failed transfer moves the focus to the step heading", async () => {
    withJob(importJob("Created", 1));
    entry = { importJobId: JOB, job: null, phase: "idle", transfer: { phase: "failed", sentBytes: 10, totalBytes: 40, localFileName: "people.csv", errorCode: "STORAGE_UNAVAILABLE" } };
    renderPage();
    await userEvent.click(await screen.findByRole("button", { name: "Try again" }));
    expect(runner.retryUpload).toHaveBeenCalledWith(JOB);
    expect(screen.getByRole("heading", { name: "1. Sending the file" })).toHaveFocus();
  });

  it("a file chosen again that cannot be the one being sent is refused with a sentence", async () => {
    withJob(importJob("Created", 1, { receivedChunkNumbers: [1, 2] }));
    runner.upload.mockReturnValue(false);
    renderPage();
    await screen.findByRole("heading", { name: "1. Sending the file" });
    await userEvent.upload(screen.getByLabelText("Choose the same file again"), new File(["x"], "other.csv"));
    expect(runner.upload).toHaveBeenCalled();
    expect(await screen.findByText("That is not the file being sent")).toBeInTheDocument();
  });

  it("Pause and Continue here in the run step move the focus to the step heading", async () => {
    withJob(importJob("Processing", 9, { approvedOn: "2026-11-29T10:06:00Z", committedItemCount: 1 }));
    entry = { importJobId: JOB, job: null, phase: "advancing", consecutiveFailures: 0, nextAttemptAt: null, lastErrorCode: null, transfer: null };
    const { unmount } = renderPage();
    await userEvent.click(await screen.findByRole("button", { name: "Pause" }));
    expect(screen.getByRole("heading", { name: "5. Importing" })).toHaveFocus();
    unmount();
    entry = { importJobId: JOB, job: null, phase: "paused-here", consecutiveFailures: 0, nextAttemptAt: null, lastErrorCode: null, transfer: null };
    renderPage();
    await userEvent.click(await screen.findByRole("button", { name: "Continue here" }));
    expect(runner.continueHere).toHaveBeenCalledWith(JOB);
    expect(screen.getByRole("heading", { name: "5. Importing" })).toHaveFocus();
  });

  it("a successful Resume here returns the focus to the step heading", async () => {
    withJob(importJob("Paused", 9, { approvedOn: "2026-11-29T10:06:00Z" }));
    entry = { importJobId: JOB, job: null, phase: "resume-required", consecutiveFailures: 0, nextAttemptAt: null, lastErrorCode: "IMPORT_RESUME_REQUIRED", transfer: null };
    runner.resumeHere.mockResolvedValue(importJob("Processing", 10, { approvedOn: "2026-11-29T10:06:00Z" }));
    renderPage();
    await userEvent.click(await screen.findByRole("button", { name: "Resume here" }));
    const dialog = await screen.findByRole("dialog", { name: "Resume this import here?" });
    await userEvent.click(within(dialog).getByRole("checkbox", { name: "Confirm with the development-only step-up" }));
    await userEvent.click(within(dialog).getByRole("button", { name: "Resume here" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    await waitFor(() => expect(screen.getByRole("heading", { name: "5. Importing" })).toHaveFocus());
  });

  it("a refused approval (412) or duplicate save, and a refused cancel, read the import again as their sentences say", async () => {
    withJob(importJob("Validated", 7, { dryRunCompletedOn: "2026-11-29T10:05:00Z" }));
    api.imports.approve.mockRejectedValue(refused(412, "PRECONDITION_FAILED"));
    api.imports.cancel.mockRejectedValue(refused(409, "IMPORT_STATE_INVALID"));
    renderPage();
    await screen.findByRole("heading", { name: "4. Review and approve" });
    const reads = () => api.imports.get.mock.calls.length;
    const initial = reads();
    await userEvent.click(screen.getByRole("checkbox", { name: "Confirm with the development-only step-up" }));
    await userEvent.click(screen.getByRole("button", { name: "Approve and start the import" }));
    expect(await screen.findByText(/It has been refreshed; try again/)).toBeInTheDocument();
    await waitFor(() => expect(reads()).toBeGreaterThan(initial));
    const afterApprove = reads();
    await userEvent.click(screen.getByRole("button", { name: "Cancel import" }));
    const dialog = await screen.findByRole("dialog", { name: "Cancel this import?" });
    await userEvent.click(within(dialog).getByRole("button", { name: "Cancel import" }));
    expect(await within(dialog).findByText(/It has been refreshed/)).toBeInTheDocument();
    await waitFor(() => expect(reads()).toBeGreaterThan(afterApprove));
  });

  it("the cancel dialog of an import whose format is not known yet says Import, not Import import", async () => {
    withJob(importJob("Created", 1, { sourceFormat: null }));
    renderPage();
    await screen.findByRole("heading", { name: "1. Sending the file" });
    await userEvent.click(screen.getByRole("button", { name: "Cancel import" }));
    const dialog = await screen.findByRole("dialog", { name: "Cancel this import?" });
    expect(within(dialog).getByText(/^Import, waiting for the file\.$/)).toBeInTheDocument();
  });
});
