import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import axe from "axe-core";
import { beforeEach, describe, expect, it, vi } from "vitest";

/** BL-DOCSEC-01 DS-2b: the organization's document security policy card. */

Element.prototype.hasPointerCapture = () => false;
Element.prototype.setPointerCapture = () => undefined;
Element.prototype.releasePointerCapture = () => undefined;
Element.prototype.scrollIntoView = () => undefined;
globalThis.ResizeObserver ??= class { observe() {} unobserve() {} disconnect() {} } as unknown as typeof ResizeObserver;

const organization = { documentSecurityPolicy: vi.fn(), updateDocumentSecurityPolicy: vi.fn(), previewDocumentSecurityPolicyImpact: vi.fn() };
let capabilities = ["organization.manage"];
vi.mock("@enterpriseforms/app-runtime", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@enterpriseforms/app-runtime")>()),
  useApi: () => ({ organization }),
  useSession: () => ({ hasCapability: (c: string) => capabilities.includes(c) }),
}));
const { DocumentSecurityPolicyCard } = await import("./DocumentSecurityPolicyCard");

const policy = (available: string[], permitted = ["Secured"]) => ({ permittedDocumentSecurityLevels: permitted, minimumDocumentSecurityLevel: "Secured", documentSecurityPolicyRevision: 3, enforcementPhaseName: "Enforced", availableDocumentSecurityLevels: available, isDefaultPolicy: false });
function renderCard() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(<QueryClientProvider client={client}><DocumentSecurityPolicyCard /></QueryClientProvider>);
}

beforeEach(() => {
  vi.clearAllMocks();
  capabilities = ["organization.manage"];
});

describe("DocumentSecurityPolicyCard", () => {
  it("explains honestly that Protected is unavailable and offers only Secured", async () => {
    organization.documentSecurityPolicy.mockResolvedValue({ result: policy(["Secured"]) });
    const { container } = renderCard();
    expect(await screen.findByText("Protected documents are not available")).toBeInTheDocument();
    expect(screen.getByRole("checkbox", { name: /Protected/ })).toBeDisabled();
    expect(screen.getByRole("checkbox", { name: /Secured/ })).toBeEnabled();
    const result = await axe.run(container, { rules: { "color-contrast": { enabled: false }, region: { enabled: false } } });
    expect(result.violations.map((v) => v.id)).toEqual([]);
  });

  it("previews the impact, then saves with the policy revision and the step-up", async () => {
    organization.documentSecurityPolicy.mockResolvedValue({ result: policy(["Secured", "Protected"]) });
    organization.previewDocumentSecurityPolicyImpact.mockResolvedValue({ result: { fieldsWithChangedEffectiveSettings: 2, fieldsAcceptingNoNewDocuments: 0, documentsBelowNewMinimum: 1, documentSecurityPolicyRevision: 3, proposalRefusalReasonCode: null } });
    organization.updateDocumentSecurityPolicy.mockResolvedValue({ result: policy(["Secured", "Protected"], ["Secured", "Protected"]) });
    renderCard();
    await userEvent.click(await screen.findByRole("checkbox", { name: /Protected/ }));
    await userEvent.click(screen.getByRole("button", { name: "Preview the impact" }));
    expect(await screen.findByText("2 fields would have different effective settings.")).toBeInTheDocument();
    const save = screen.getByRole("button", { name: "Save policy" });
    expect(save).toBeDisabled();
    await userEvent.type(screen.getByLabelText(/Reason for the change/), "Allow PIN protection");
    await userEvent.click(screen.getByRole("checkbox", { name: /development-only step-up/ }));
    await userEvent.click(save);
    await waitFor(() => expect(organization.updateDocumentSecurityPolicy).toHaveBeenCalled());
    expect(organization.updateDocumentSecurityPolicy).toHaveBeenCalledWith({ permittedDocumentSecurityLevels: ["Secured", "Protected"], minimumDocumentSecurityLevel: "Secured", changeReason: "Allow PIN protection", useDevelopmentStepUp: true }, 3);
    expect(await screen.findByText("Policy saved")).toBeInTheDocument();
  });

  it("is read-only without the organization permission", async () => {
    capabilities = [];
    organization.documentSecurityPolicy.mockResolvedValue({ result: policy(["Secured", "Protected"]) });
    renderCard();
    await screen.findByText("Document security");
    expect(screen.queryByRole("button", { name: "Save policy" })).toBeNull();
    expect(screen.getByRole("checkbox", { name: /Secured/ })).toBeDisabled();
  });
});
