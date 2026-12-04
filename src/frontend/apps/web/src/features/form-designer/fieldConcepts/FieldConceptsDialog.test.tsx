import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { FieldConceptsDialog } from "./FieldConceptsDialog";

const api = { listAll: vi.fn(), update: vi.fn() };
vi.mock("./fieldConceptsApi", () => ({ useFieldConceptsApi: () => api, organizationFieldConceptsQueryKey: ["field-concepts"] }));

Element.prototype.hasPointerCapture = () => false;
Element.prototype.scrollIntoView = () => undefined;

const email = { fieldConceptId: "c-1", conceptKey: "email_address", conceptDisplayName: "Email address", conceptDescription: "", conceptDataType: "String", conceptLifecycleStatus: "Active", fieldConceptRevision: 4, mappedFieldCount: 2 };
const born = { ...email, fieldConceptId: "c-2", conceptKey: "date_of_birth", conceptDisplayName: "Date of birth", conceptDataType: "Date", conceptLifecycleStatus: "Retired", fieldConceptRevision: 1, mappedFieldCount: 0 };

function renderDialog() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <FieldConceptsDialog open onOpenChange={() => undefined} />
    </QueryClientProvider>,
  );
}

describe("FieldConceptsDialog (Phase C16)", () => {
  beforeEach(() => {
    api.listAll.mockReset().mockResolvedValue({ concepts: [email, born], canManage: true, mappings: null });
    api.update.mockReset().mockResolvedValue({ ...email, fieldConceptRevision: 5 });
  });

  it("lists the concepts with key, type, link count and status", async () => {
    renderDialog();
    expect(await screen.findByText("Key email_address · Text · 2 linked fields")).toBeTruthy();
    expect(screen.getByText("Key date_of_birth · Date · 0 linked fields")).toBeTruthy();
    expect(screen.getByText("Retired")).toBeTruthy();
  });

  it("renames, retires and reactivates with the concept revision", async () => {
    renderDialog();
    const input = await screen.findByLabelText("Name of concept email_address");
    fireEvent.change(input, { target: { value: "Courriel" } });
    fireEvent.click(screen.getAllByRole("button", { name: "Rename" })[0]!);
    await waitFor(() => expect(api.update).toHaveBeenCalledWith("c-1", { expectedFieldConceptRevision: 4, conceptDisplayName: "Courriel" }));
    fireEvent.click(screen.getByRole("button", { name: "Retire" }));
    await waitFor(() => expect(api.update).toHaveBeenCalledWith("c-1", { expectedFieldConceptRevision: 4, conceptLifecycleStatus: "Retired" }));
    fireEvent.click(screen.getByRole("button", { name: "Reactivate" }));
    await waitFor(() => expect(api.update).toHaveBeenCalledWith("c-2", { expectedFieldConceptRevision: 1, conceptLifecycleStatus: "Active" }));
  });

  it("is read only for a caller without the organization design permission", async () => {
    api.listAll.mockResolvedValue({ concepts: [email], canManage: false, mappings: null });
    renderDialog();
    expect(await screen.findByText("Only organization designers can change search concepts.")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Retire" })).toBeNull();
  });
});
