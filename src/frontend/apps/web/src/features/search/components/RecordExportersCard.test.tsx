import { OperationError } from "@enterpriseforms/app-runtime";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Phase C12 (OD-C12-3 A; AC-C12-17): the Record exporters card changes users only, with step-up, and shows the Authority's self-grant
 * refusal (EXPORT_SELF_GRANT_REFUSED) as a clear sentence. People without Security Administrator see no controls.
 */

const FORM = "0199a2b3-c4d5-7e6f-8123-456789abcf00";
const ME = "0199a2b3-c4d5-7e6f-8123-456789abce01";
const updateRecordExporters = vi.fn();
let capabilities = ["security.administer"];

vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ forms: { updateRecordExporters } }),
  useSession: () => ({ hasCapability: (c: string) => capabilities.includes(c) }),
}));

const { RecordExportersCard } = await import("./RecordExportersCard");

const people = [{ userId: ME, displayName: "Sam Security" }] as never;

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
    expect(screen.getByRole("button", { name: "Grant export permission" })).toBeDisabled();
    await choosePersonAndStepUp();
    await userEvent.click(screen.getByRole("button", { name: "Grant export permission" }));
    expect(await screen.findByText("You cannot grant export permission to yourself")).toBeInTheDocument();
    expect(screen.getByText(/Another security administrator must grant it/)).toBeInTheDocument();
    expect(updateRecordExporters).toHaveBeenCalledWith(FORM, { grantUserIds: [ME], revokeUserIds: [], useDevelopmentStepUp: true });
  });

  it("removes a person's export permission with step-up and confirms it", async () => {
    updateRecordExporters.mockResolvedValue({ result: undefined });
    renderCard();
    await choosePersonAndStepUp();
    await userEvent.click(screen.getByRole("button", { name: "Remove export permission" }));
    expect(await screen.findByText(/Sam Security can no longer export this form/)).toBeInTheDocument();
    expect(updateRecordExporters).toHaveBeenCalledWith(FORM, { grantUserIds: [], revokeUserIds: [ME], useDevelopmentStepUp: true });
  });

  it("offers no controls without Security Administrator", () => {
    capabilities = [];
    renderCard();
    expect(screen.queryByRole("button", { name: "Grant export permission" })).toBeNull();
    expect(screen.getByText(/Only security administrators can change who may export/)).toBeInTheDocument();
  });
});
