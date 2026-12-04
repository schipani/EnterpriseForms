import type { FieldDefinitionResponse } from "@enterpriseforms/api-client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { FieldConceptSection, suggestConceptKey } from "./FieldConceptSection";

const api = { list: vi.fn(), create: vi.fn(), setFieldConcept: vi.fn() };
vi.mock("./fieldConceptsApi", () => ({ useFieldConceptsApi: () => api, fieldConceptsQueryKey: (id: string) => ["forms", id, "field-concepts"] }));

Element.prototype.hasPointerCapture = () => false;
Element.prototype.scrollIntoView = () => undefined;

function field(overrides: Partial<FieldDefinitionResponse>): FieldDefinitionResponse {
  return { fieldDefinitionId: "f-1", fieldDataType: "String", fieldClassification: "Internal", fieldProtectionMode: "Standard", fieldDefinitionRevision: 3, ...overrides } as FieldDefinitionResponse;
}

function renderSection(value: FieldDefinitionResponse) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <FieldConceptSection formDefinitionId="form-1" field={value} canEdit />
    </QueryClientProvider>,
  );
}

describe("FieldConceptSection (Phase C16)", () => {
  beforeEach(() => {
    api.list.mockReset();
    api.list.mockResolvedValue({ concepts: [{ fieldConceptId: "c-1", conceptKey: "email_address", conceptDisplayName: "Email address", conceptDescription: "", conceptDataType: "String", conceptLifecycleStatus: "Active", fieldConceptRevision: 1, mappedFieldCount: 0 }], canManage: true, mappings: [{ fieldDefinitionId: "f-1", fieldConceptId: null, fieldDefinitionRevision: 3 }] });
  });

  it("never offers a concept for a Confidential, Restricted or encrypted field", () => {
    renderSection(field({ fieldClassification: "Confidential", fieldProtectionMode: "ApplicationEncrypted" }));
    expect(screen.getByText("Protected fields cannot be linked to a concept")).toBeTruthy();
    expect(screen.queryByRole("combobox")).toBeNull();
  });

  it("is absent for storage types a concept cannot have", () => {
    const { container } = renderSection(field({ fieldDataType: "Option" }));
    expect(container.textContent).toBe("");
    expect(api.list).not.toHaveBeenCalled();
  });

  it("loads the concepts of the form and offers the picker and a new concept to a designer", async () => {
    renderSection(field({}));
    expect(await screen.findByRole("combobox", { name: /Linked concept/ })).toBeTruthy();
    expect(screen.getByRole("button", { name: "New concept" })).toBeTruthy();
    expect(api.list).toHaveBeenCalledWith("form-1", expect.anything());
  });

  it("suggests a snake_case key from a name", () => {
    expect(suggestConceptKey("Adresse courriel")).toBe("adresse_courriel");
    expect(suggestConceptKey("2nd phone")).toBe("c_2nd_phone");
  });
});
