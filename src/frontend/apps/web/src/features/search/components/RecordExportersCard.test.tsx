import { OperationError } from "@enterpriseforms/app-runtime";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Phase C12 (OD-C12-3 A; AC-C12-17): the Record exporters card lists the Authority's current exporters (review finding 15), changes users
 * only, with step-up, and shows the Authority's self-grant refusal (EXPORT_SELF_GRANT_REFUSED) as a clear sentence. People without
 * Security Administrator see no controls and no list (nothing is requested).
 */

const FORM = "0199a2b3-c4d5-7e6f-8123-456789abcf00";
const ME = "0199a2b3-c4d5-7e6f-8123-456789abce01";
const OTHER = "0199a2b3-c4d5-7e6f-8123-456789abce02";
const updateRecordExporters = vi.fn();
const recordExporters = vi.fn();
let capabilities = ["security.administer"];

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ forms: { updateRecordExporters, recordExporters } }),
  useSession: () => ({ hasCapability: (c: string) => capabilities.includes(c) }),
}));

const { RecordExportersCard } = await import("./RecordExportersCard");

const people = [{ userId: ME, displayName: "Sam Security" }, { userId: OTHER, displayName: "Erin Exporter" }] as never;

function renderCard() {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { mutations: { retry: false } } })}>
      <RecordExportersCard formDefinitionId={FORM} people={people} />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  vi.clearAllMocks();
  capabilities = ["security.administer"];
  recordExporters.mockResolvedValue({ result: { formDefinitionId: FORM, exporters: [] } });
  // Radix Select opens with pointer events that jsdom does not implement.
  Element.prototype.hasPointerCapture = () => false;
  Element.prototype.setPointerCapture = () => undefined;
  Element.prototype.releasePointerCapture = () => undefined;
  Element.prototype.scrollIntoView = () => undefined;
});

async function choosePersonAndStepUp() {
  await userEvent.click(screen.getByRole("combobox", { name: "Person" }));
  await userEvent.click(await screen.findByRole("option", { name: "Sam Security" }));
  await userEvent.click(screen.getByRole("checkbox", { name: "Confirm with the development-only step-up" }));
}

describe("Record exporters card", () => {
  it("shows the self-grant refusal clearly", async () => {
    updateRecordExporters.mockRejectedValue(new OperationError({ type: "failed", operationId: "op", status: 403, errorCode: "EXPORT_SELF_GRANT_REFUSED", retryable: false, problem: { title: "EXPORT_SELF_GRANT_REFUSED" } }));
    renderCard();
    expect(await screen.findByRole("button", { name: "Grant export permission" })).toBeDisabled();
    await choosePersonAndStepUp();
    await userEvent.click(screen.getByRole("button", { name: "Grant export permission" }));
    expect(await screen.findByText("You cannot grant export permission to yourself")).toBeInTheDocument();
    expect(screen.getByText(/Another security administrator must grant it/)).toBeInTheDocument();
    expect(updateRecordExporters).toHaveBeenCalledWith(FORM, { grantUserIds: [ME], revokeUserIds: [], useDevelopmentStepUp: true });
  });

  it("lists the current exporters and removes one with step-up, then reloads the list", async () => {
    recordExporters.mockResolvedValueOnce({ result: { formDefinitionId: FORM, exporters: [{ subjectKind: "User", subjectId: OTHER, displayName: "Erin Exporter" }] } });
    updateRecordExporters.mockResolvedValue({ result: undefined });
    renderCard();
    expect(await screen.findByRole("rowheader", { name: "Erin Exporter" })).toBeInTheDocument();
    expect(screen.getByText("Who can export records (1)")).toBeInTheDocument();
    const remove = screen.getByRole("button", { name: "Remove export permission for Erin Exporter" });
    expect(remove).toBeDisabled(); // step-up first
    await userEvent.click(screen.getByRole("checkbox", { name: "Confirm with the development-only step-up" }));
    await userEvent.click(remove);
    expect(await screen.findByText(/Erin Exporter can no longer export this form/)).toBeInTheDocument();
    expect(updateRecordExporters).toHaveBeenCalledWith(FORM, { grantUserIds: [], revokeUserIds: [OTHER], useDevelopmentStepUp: true });
    expect(recordExporters).toHaveBeenCalledTimes(2);
    expect(await screen.findByText("Nobody can export this form's records yet.")).toBeInTheDocument();
  });

  it("does not offer people who already hold the permission", async () => {
    recordExporters.mockResolvedValue({ result: { formDefinitionId: FORM, exporters: [{ subjectKind: "User", subjectId: OTHER, displayName: "Erin Exporter" }] } });
    renderCard();
    await screen.findByRole("rowheader", { name: "Erin Exporter" });
    await userEvent.click(screen.getByRole("combobox", { name: "Person" }));
    expect(await screen.findByRole("option", { name: "Sam Security" })).toBeInTheDocument();
    expect(screen.queryByRole("option", { name: "Erin Exporter" })).toBeNull();
  });

  it("offers no controls and requests no list without Security Administrator", () => {
    capabilities = [];
    renderCard();
    expect(screen.queryByRole("button", { name: "Grant export permission" })).toBeNull();
    expect(screen.getByText(/Only security administrators can see or change who may export/)).toBeInTheDocument();
    expect(recordExporters).not.toHaveBeenCalled();
  });
});
