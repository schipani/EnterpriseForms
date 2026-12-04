import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { axeViolations, problem, renderWithClient } from "./challengeTestSupport";

/** Phase C15 outstanding: designer "Record security" form settings and the organization record-security policy card. */

vi.setConfig({ testTimeout: 30_000 });

const api = { getFormPolicy: vi.fn(), putFormPolicy: vi.fn(), getOrganizationPolicy: vi.fn(), putOrganizationPolicy: vi.fn() };
vi.mock("../api/recordSecurityPolicyApi", async (importOriginal) => ({ ...(await importOriginal<typeof import("../api/recordSecurityPolicyApi")>()), useRecordSecurityPolicyApi: () => api }));

const { FormRecordSecurityPolicyCard, OrganizationRecordSecurityPolicyCard } = await import("./RecordSecurityPolicyCards");

const FORM_ID = "0199a2b3-c4d5-7e6f-8123-456789abcd01";
const STEP_UP = "Confirm with the development-only step-up";
const formPolicy = (overrides: Record<string, unknown> = {}) => ({
  formDefinitionId: FORM_ID,
  formChallengeRequirement: "Optional",
  formDiscoveryMode: "AuthorizedListing",
  organizationChallengeRequirement: "Optional",
  organizationDiscoveryMode: "AuthorizedListing",
  effectiveChallengeRequirement: "Optional",
  effectiveDiscoveryMode: "AuthorizedListing",
  formPolicyRevision: 2,
  canManagePolicy: true,
  ...overrides,
});

beforeEach(() => vi.clearAllMocks());

describe("FormRecordSecurityPolicyCard", () => {
  it("shows the organization minimum and the effective value, and saves requirement and discovery with step-up and the revision", async () => {
    api.getFormPolicy.mockResolvedValue(formPolicy());
    api.putFormPolicy.mockResolvedValue(formPolicy({ formChallengeRequirement: "Required", effectiveChallengeRequirement: "Required", formPolicyRevision: 3 }));
    const { container } = renderWithClient(<FormRecordSecurityPolicyCard formDefinitionId={FORM_ID} />);
    const card = await screen.findByRole("region", { name: "Record security" });
    expect(within(card).getByText("Organization minimum")).toBeInTheDocument();
    expect(within(card).getAllByText("Optional; locked records: Shown").length).toBe(2);
    expect(await axeViolations(container)).toEqual([]);
    const save = within(card).getByRole("button", { name: "Save policy" });
    expect(save).toBeDisabled();
    await userEvent.click(within(card).getByRole("combobox", { name: /Passphrase challenge/ }));
    await userEvent.click(await screen.findByRole("option", { name: "Required: every record needs a passphrase" }));
    expect(save).toBeDisabled(); // no step-up yet
    await userEvent.click(within(card).getByRole("checkbox", { name: STEP_UP }));
    await userEvent.click(save);
    await waitFor(() => expect(api.putFormPolicy).toHaveBeenCalledWith(FORM_ID, { challengeRequirement: "Required", discoveryMode: "AuthorizedListing", expectedPolicyRevision: 2, useDevelopmentStepUp: true }));
    expect(await within(card).findByText(/The record security policy was saved/)).toBeInTheDocument();
  });

  it("cannot weaken the organization minimum", async () => {
    api.getFormPolicy.mockResolvedValue(formPolicy({ organizationChallengeRequirement: "Required", effectiveChallengeRequirement: "Required", formChallengeRequirement: "Required" }));
    renderWithClient(<FormRecordSecurityPolicyCard formDefinitionId={FORM_ID} />);
    const card = await screen.findByRole("region", { name: "Record security" });
    await userEvent.click(within(card).getByRole("combobox", { name: /Passphrase challenge/ }));
    await userEvent.click(await screen.findByRole("option", { name: "Optional: record owners choose" }));
    expect(await within(card).findByText("The organization requires a passphrase, so this form cannot be set to Optional.")).toBeInTheDocument();
    await userEvent.click(within(card).getByRole("checkbox", { name: STEP_UP }));
    expect(within(card).getByRole("button", { name: "Save policy" })).toBeDisabled();
  });

  it("is read-only without the right to manage, and reloads on a revision conflict", async () => {
    api.getFormPolicy.mockResolvedValue(formPolicy({ canManagePolicy: false }));
    const { unmount } = renderWithClient(<FormRecordSecurityPolicyCard formDefinitionId={FORM_ID} />);
    const card = await screen.findByRole("region", { name: "Record security" });
    expect(within(card).getByText("Only people who manage this setting can change it.")).toBeInTheDocument();
    expect(within(card).queryByRole("button", { name: "Save policy" })).toBeNull();
    unmount();

    api.getFormPolicy.mockResolvedValue(formPolicy());
    api.putFormPolicy.mockRejectedValue(problem(409, "RECORD_SECURITY_POLICY_VERSION_CONFLICT"));
    renderWithClient(<FormRecordSecurityPolicyCard formDefinitionId={FORM_ID} />);
    const again = await screen.findByRole("region", { name: "Record security" });
    await userEvent.click(within(again).getByRole("combobox", { name: /Locked records in lists and search/ }));
    await userEvent.click(await screen.findByRole("option", { name: "Concealed: locked records are hidden until unlocked" }));
    await userEvent.click(within(again).getByRole("checkbox", { name: STEP_UP }));
    const reads = api.getFormPolicy.mock.calls.length;
    await userEvent.click(within(again).getByRole("button", { name: "Save policy" }));
    expect(await within(again).findByText(/changed by someone else/)).toBeInTheDocument();
    await waitFor(() => expect(api.getFormPolicy.mock.calls.length).toBeGreaterThan(reads));
  });
});

describe("OrganizationRecordSecurityPolicyCard", () => {
  it("saves the organization policy", async () => {
    api.getOrganizationPolicy.mockResolvedValue({ challengeRequirement: "Optional", discoveryMode: "AuthorizedListing", policyRevision: 1, canManagePolicy: true });
    api.putOrganizationPolicy.mockResolvedValue({ challengeRequirement: "Required", discoveryMode: "AuthorizedListing", policyRevision: 2, canManagePolicy: true });
    renderWithClient(<OrganizationRecordSecurityPolicyCard />);
    const card = await screen.findByRole("region", { name: "Record security policy" });
    await userEvent.click(within(card).getByRole("combobox", { name: /Passphrase challenge/ }));
    await userEvent.click(await screen.findByRole("option", { name: "Required: every record needs a passphrase" }));
    await userEvent.click(within(card).getByRole("checkbox", { name: STEP_UP }));
    await userEvent.click(within(card).getByRole("button", { name: "Save policy" }));
    await waitFor(() => expect(api.putOrganizationPolicy).toHaveBeenCalledWith({ challengeRequirement: "Required", discoveryMode: "AuthorizedListing", expectedPolicyRevision: 1, useDevelopmentStepUp: true }));
  });
});
