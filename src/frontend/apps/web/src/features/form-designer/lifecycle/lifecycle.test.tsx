import type { FieldDefinitionResponse } from "@enterpriseforms/api-client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";

/**
 * Phase C16 (OD-AI-7, OD-AI-8): the archive dialog needs a reason and the step-up confirmation and sends the revision it was opened
 * with; the field lifecycle section warns before every change and sends the field revision.
 */

const lifecycle = { list: vi.fn(), changeArchiveState: vi.fn(), changeFieldLifecycle: vi.fn() };

vi.mock("./formLifecycleApi", async (importOriginal) => ({
  ...(await importOriginal<typeof import("./formLifecycleApi")>()),
  useFormLifecycleApi: () => lifecycle,
}));

vi.mock("@tanstack/react-router", () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={to}>{children}</a>,
}));

const { ArchiveFormDialog } = await import("./ArchiveFormDialog");
const { FieldLifecycleSection } = await import("./FieldLifecycleSection");

function wrap(node: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(<QueryClientProvider client={client}>{node}</QueryClientProvider>);
}

const field = { fieldDefinitionId: "fd1", fieldKey: "phone", fieldDisplayName: "Phone", fieldDescription: "", fieldDataType: "String", fieldClassification: "Internal", lifecycleStatus: "Available", options: [], fieldDefinitionRevision: 3 } as unknown as FieldDefinitionResponse;

beforeEach(() => {
  vi.clearAllMocks();
});

describe("ArchiveFormDialog", () => {
  it("archives only with a reason and the step-up, using the opened revision", async () => {
    lifecycle.changeArchiveState.mockResolvedValue({});
    const onDone = vi.fn();
    wrap(<ArchiveFormDialog target={{ formDefinitionId: "f1", formDefinitionName: "Case intake", formDefinitionRevision: 4, archived: false }} onClose={vi.fn()} onDone={onDone} />);
    const confirm = screen.getByRole("button", { name: "Archive form" });
    expect(confirm).toBeDisabled(); // no step-up yet
    expect(screen.getByText(/Existing records stay readable, editable and shareable/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole("checkbox", { name: /development-only step-up/ }));
    fireEvent.click(confirm);
    expect(screen.getByText(/Enter a reason of 3 to 500 characters/)).toBeInTheDocument();
    expect(lifecycle.changeArchiveState).not.toHaveBeenCalled();
    fireEvent.change(screen.getByLabelText(/^Reason/), { target: { value: "  retired intake  " } });
    fireEvent.click(confirm);
    await waitFor(() => expect(onDone).toHaveBeenCalledWith(true));
    expect(lifecycle.changeArchiveState).toHaveBeenCalledWith("f1", true, { expectedFormDefinitionRevision: 4, changeReason: "retired intake", useDevelopmentStepUp: true });
  });

  it("offers unarchive for an archived form", async () => {
    lifecycle.changeArchiveState.mockResolvedValue({});
    const onDone = vi.fn();
    wrap(<ArchiveFormDialog target={{ formDefinitionId: "f1", formDefinitionName: "Case intake", formDefinitionRevision: 5, archived: true }} onClose={vi.fn()} onDone={onDone} />);
    fireEvent.change(screen.getByLabelText(/^Reason/), { target: { value: "back in use" } });
    fireEvent.click(screen.getByRole("checkbox", { name: /development-only step-up/ }));
    fireEvent.click(screen.getByRole("button", { name: "Unarchive form" }));
    await waitFor(() => expect(onDone).toHaveBeenCalledWith(false));
    expect(lifecycle.changeArchiveState).toHaveBeenCalledWith("f1", false, expect.objectContaining({ expectedFormDefinitionRevision: 5 }));
  });
});

describe("FieldLifecycleSection", () => {
  it("warns before retiring and sends the field revision", async () => {
    lifecycle.changeFieldLifecycle.mockResolvedValue({});
    wrap(<FieldLifecycleSection formDefinitionId="f1" field={field} canDesign placed />);
    fireEvent.click(screen.getByRole("button", { name: "Retire" }));
    expect(screen.getByText(/publishing a draft that still contains it is refused/)).toBeInTheDocument();
    expect(lifecycle.changeFieldLifecycle).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Confirm: Retire" }));
    await waitFor(() => expect(lifecycle.changeFieldLifecycle).toHaveBeenCalledWith("f1", "fd1", { lifecycleStatus: "Retired", expectedFieldRevision: 3, changeReason: null }));
  });

  it("tells the designer a placed retired field blocks publishing and offers reinstate", () => {
    wrap(<FieldLifecycleSection formDefinitionId="f1" field={{ ...field, lifecycleStatus: "Retired" }} canDesign placed />);
    expect(screen.getByText(/Publishing will be refused/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Reinstate" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Retire" })).toBeNull();
  });

  it("offers no change to a caller who cannot design", () => {
    wrap(<FieldLifecycleSection formDefinitionId="f1" field={field} canDesign={false} placed={false} />);
    expect(screen.queryByRole("button", { name: "Retire" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Deprecate" })).toBeNull();
  });
});
