import { OperationError } from "@enterpriseforms/app-runtime";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Phase C13 (OD-C13-2 A; AC-C13-13): the Record importers card lists the Authority's current importers, grants and revokes users only with
 * step-up, shows the Authority's self-grant refusal (IMPORT_SELF_GRANT_REFUSED) as a clear sentence and refreshes on its own. People without
 * Security Administrator see no controls and no list (nothing is requested).
 */

const ORG = "0199a2b3-c4d5-7e6f-8123-456789abc000";
const FORM = "0199a2b3-c4d5-7e6f-8123-456789abcf00";
const ME = "0199a2b3-c4d5-7e6f-8123-456789abce01";
const OTHER = "0199a2b3-c4d5-7e6f-8123-456789abce02";
const updateRecordImporters = vi.fn();
const recordImporters = vi.fn();
let capabilities = ["security.administer"];

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ forms: { updateRecordImporters, recordImporters } }),
  useSession: () => ({ session: { organizationId: ORG }, hasCapability: (c: string) => capabilities.includes(c) }),
}));

const { RecordImportersCard } = await import("./RecordImportersCard");

const people = [{ userId: ME, displayName: "Sam Security" }, { userId: OTHER, displayName: "Ivy Importer" }] as never;

function renderCard() {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })}>
      <RecordImportersCard formDefinitionId={FORM} people={people} />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  vi.clearAllMocks();
  capabilities = ["security.administer"];
  recordImporters.mockResolvedValue({ result: { formDefinitionId: FORM, importers: [] } });
  Element.prototype.hasPointerCapture = () => false;
  Element.prototype.setPointerCapture = () => undefined;
  Element.prototype.releasePointerCapture = () => undefined;
  Element.prototype.scrollIntoView = () => undefined;
});

async function choose(person: string) {
  await userEvent.click(screen.getByRole("combobox", { name: "Person" }));
  await userEvent.click(await screen.findByRole("option", { name: person }));
  await userEvent.click(screen.getByRole("checkbox", { name: "Confirm with the development-only step-up" }));
}

describe("Record importers card", () => {
  it("is invisible to people without Security Administrator: no list is requested", () => {
    capabilities = [];
    renderCard();
    expect(screen.getByText(/Only security administrators can see or change who may import records/)).toBeInTheDocument();
    expect(recordImporters).not.toHaveBeenCalled();
  });

  it("grants a user with step-up only, and refreshes the Authority's list", async () => {
    updateRecordImporters.mockResolvedValue({ result: undefined });
    renderCard();
    const grant = await screen.findByRole("button", { name: "Grant import permission" });
    expect(grant).toBeDisabled();
    await choose("Ivy Importer");
    await userEvent.click(grant);
    await waitFor(() => expect(updateRecordImporters).toHaveBeenCalledWith(FORM, { grantUserIds: [OTHER], revokeUserIds: [], useDevelopmentStepUp: true }));
    expect(await screen.findByText(/Ivy Importer can now import records into this form/)).toBeInTheDocument();
    await waitFor(() => expect(recordImporters).toHaveBeenCalledTimes(2));
  });

  it("shows the self-grant refusal clearly", async () => {
    updateRecordImporters.mockRejectedValue(new OperationError({ type: "failed", operationId: "op", status: 403, errorCode: "IMPORT_SELF_GRANT_REFUSED", retryable: false, problem: { title: "IMPORT_SELF_GRANT_REFUSED" } }));
    renderCard();
    await screen.findByRole("button", { name: "Grant import permission" });
    await choose("Sam Security");
    await userEvent.click(screen.getByRole("button", { name: "Grant import permission" }));
    expect(await screen.findByText("You cannot grant import permission to yourself")).toBeInTheDocument();
    expect(screen.getByText(/Another security administrator must grant it/)).toBeInTheDocument();
  });

  it("revokes with step-up from the row, and refreshes on its own", async () => {
    recordImporters.mockResolvedValue({ result: { formDefinitionId: FORM, importers: [{ subjectKind: "User", subjectId: OTHER, displayName: "Ivy Importer" }] } });
    updateRecordImporters.mockResolvedValue({ result: undefined });
    renderCard();
    const remove = await screen.findByRole("button", { name: "Remove import permission for Ivy Importer" });
    expect(remove).toBeDisabled();
    await userEvent.click(screen.getByRole("checkbox", { name: "Confirm with the development-only step-up" }));
    await userEvent.click(remove);
    await waitFor(() => expect(updateRecordImporters).toHaveBeenCalledWith(FORM, { grantUserIds: [], revokeUserIds: [OTHER], useDevelopmentStepUp: true }));
    recordImporters.mockClear();
    await userEvent.click(screen.getByRole("button", { name: "Refresh who can import records" }));
    await waitFor(() => expect(recordImporters).toHaveBeenCalledTimes(1));
  });
});
