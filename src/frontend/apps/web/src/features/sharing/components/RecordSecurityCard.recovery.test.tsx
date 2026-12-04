import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { RECORD_ID, axeViolations, cacheText, problem, renderWithClient } from "./challengeTestSupport";

/** Phase C15 outstanding: Required badge, setup prompt, unlock-before-manage and the lost-passphrase recovery flow of the record security card. */

vi.setConfig({ testTimeout: 30_000 });

const securityApi = { get: vi.fn(), verifyChallenge: vi.fn(), configureChallenge: vi.fn(), revokeUnlocks: vi.fn() };
const policyApi = { decideRecovery: vi.fn(), requestRecovery: vi.fn() };
vi.mock("../api/recordSecurityApi", async (importOriginal) => ({ ...(await importOriginal<typeof import("../api/recordSecurityApi")>()), useRecordSecurityApi: () => securityApi }));
vi.mock("../api/recordSecurityPolicyApi", async (importOriginal) => ({ ...(await importOriginal<typeof import("../api/recordSecurityPolicyApi")>()), useRecordSecurityPolicyApi: () => policyApi }));

const { RecordSecurityCard } = await import("./RecordSecurityCard");
const { clearUnlockExpiryState } = await import("./recordChallenge");

const state = (overrides: Record<string, unknown> = {}) => ({
  organizationId: "org-1",
  formRecordId: RECORD_ID,
  isChallengeEnabled: true,
  challengeTypeName: "Passphrase",
  challengePolicyVersion: 3,
  unlockLifetimeMinutes: 15,
  canManageChallenge: true,
  callerUnlockExpiresOn: null,
  callerLockedOutUntil: null,
  isProtectedByAncestor: false,
  effectiveChallengeRequirement: "Optional",
  effectiveDiscoveryMode: "AuthorizedListing",
  isSetupRequired: false,
  recoveryRequest: null,
  ...overrides,
});
const UNLOCKED = { callerUnlockExpiresOn: "2099-01-01T00:00:00Z" };
const STEP_UP = "Confirm with the development-only step-up";
const SECRET = "a long enough passphrase";

describe("RecordSecurityCard: required policy, setup, unlock-before-manage, recovery", () => {
  let setItem: ReturnType<typeof vi.spyOn>;
  beforeEach(() => {
    vi.clearAllMocks();
    setItem = vi.spyOn(Storage.prototype, "setItem");
  });
  afterEach(() => {
    setItem.mockRestore();
    clearUnlockExpiryState();
  });

  it("shows the Required badge and offers no Disable even when unlocked", async () => {
    securityApi.get.mockResolvedValue(state({ effectiveChallengeRequirement: "Required", ...UNLOCKED }));
    const { container } = renderWithClient(<RecordSecurityCard formRecordId={RECORD_ID} />);
    const card = await screen.findByRole("region", { name: "Record security" });
    expect(await within(card).findByText("Passphrase required")).toBeInTheDocument();
    expect(within(card).getByText(/cannot be disabled/)).toBeInTheDocument();
    expect(within(card).queryByRole("button", { name: "Disable passphrase" })).toBeNull();
    expect(within(card).getByRole("button", { name: "Change passphrase" })).toBeInTheDocument();
    expect(await axeViolations(container)).toEqual([]);
  });

  it("prompts a manager to set the required passphrase now, and tells others the owner must", async () => {
    securityApi.get.mockResolvedValue(state({ isChallengeEnabled: false, isSetupRequired: true, effectiveChallengeRequirement: "Required" }));
    const { unmount } = renderWithClient(<RecordSecurityCard formRecordId={RECORD_ID} />);
    await userEvent.click(await screen.findByRole("button", { name: "Set a passphrase now" }));
    expect(await screen.findByRole("dialog", { name: "Enable the passphrase challenge" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Enable passphrase" })).toBeNull();
    unmount();

    securityApi.get.mockResolvedValue(state({ isChallengeEnabled: false, isSetupRequired: true, effectiveChallengeRequirement: "Required", canManageChallenge: false }));
    renderWithClient(<RecordSecurityCard formRecordId={RECORD_ID} />);
    expect(await screen.findByText(/Its owner must set it before the content can be shown/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Set a passphrase now" })).toBeNull();
  });

  it("asks for the unlock before Change/Disable are offered", async () => {
    securityApi.get.mockResolvedValue(state());
    renderWithClient(<RecordSecurityCard formRecordId={RECORD_ID} />);
    const card = await screen.findByRole("region", { name: "Record security" });
    expect(await within(card).findByText(/unlock the record first/)).toBeInTheDocument();
    expect(within(card).queryByRole("button", { name: "Change passphrase" })).toBeNull();
    expect(within(card).queryByRole("button", { name: "Disable passphrase" })).toBeNull();
    await userEvent.click(within(card).getByRole("button", { name: "Unlock to manage" }));
    expect(await screen.findByRole("dialog", { name: "Unlock record" })).toBeInTheDocument();
  });

  it("explains RECORD_CHALLENGE_UNLOCK_REQUIRED from a change and keeps the secret out of the caches", async () => {
    securityApi.get.mockResolvedValue(state(UNLOCKED));
    securityApi.configureChallenge.mockRejectedValue(problem(403, "RECORD_CHALLENGE_UNLOCK_REQUIRED"));
    const { client } = renderWithClient(<RecordSecurityCard formRecordId={RECORD_ID} />);
    await userEvent.click(await screen.findByRole("button", { name: "Change passphrase" }));
    const dialog = await screen.findByRole("dialog", { name: "Change the passphrase" });
    await userEvent.type(within(dialog).getByLabelText(/^New passphrase/), SECRET);
    await userEvent.type(within(dialog).getByLabelText(/^Confirm the passphrase/), SECRET);
    await userEvent.click(within(dialog).getByRole("checkbox", { name: STEP_UP }));
    await userEvent.click(within(dialog).getByRole("button", { name: "Change passphrase" }));
    expect(await within(dialog).findByText("Unlock the record with its current passphrase first, then try again.")).toBeInTheDocument();
    expect(cacheText(client)).not.toContain(SECRET);
    expect(setItem).not.toHaveBeenCalled();
  });

  it("requests recovery with a reason of 10 to 500 characters", async () => {
    securityApi.get.mockResolvedValue(state());
    policyApi.requestRecovery.mockResolvedValue({});
    renderWithClient(<RecordSecurityCard formRecordId={RECORD_ID} />);
    await userEvent.click(await screen.findByRole("button", { name: "Lost the passphrase? Request recovery" }));
    const dialog = await screen.findByRole("dialog", { name: "Request passphrase recovery" });
    const send = within(dialog).getByRole("button", { name: "Send request" });
    await userEvent.type(within(dialog).getByLabelText(/^Why is recovery needed/), "too short");
    expect(send).toBeDisabled();
    await userEvent.type(within(dialog).getByLabelText(/^Why is recovery needed/), " - the owner left the company");
    expect(send).toBeEnabled();
    await userEvent.click(send);
    await waitFor(() => expect(policyApi.requestRecovery).toHaveBeenCalledWith(RECORD_ID, "too short - the owner left the company"));
    expect(await screen.findByText("The recovery request was sent for approval.")).toBeInTheDocument();
  });

  it("shows a pending request with Withdraw, and no second request while one is open", async () => {
    securityApi.get.mockResolvedValue(state({ recoveryRequest: { recordChallengeRecoveryRequestId: "rr-1", recoveryStatusName: "Requested", recoveryRequestExpiresOn: "2099-01-01T00:00:00Z", recoveryCompletionDeadline: null, isCallerRequester: true } }));
    policyApi.decideRecovery.mockResolvedValue({});
    renderWithClient(<RecordSecurityCard formRecordId={RECORD_ID} />);
    expect(await screen.findByText(/Recovery requested: waiting for approval until/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Lost the passphrase? Request recovery" })).toBeNull();
    await userEvent.click(screen.getByRole("button", { name: "Withdraw the request" }));
    await waitFor(() => expect(policyApi.decideRecovery).toHaveBeenCalledWith("rr-1", "withdraw", true));
  });

  it("after approval, rotates with the recovery request id and without any unlock", async () => {
    securityApi.get.mockResolvedValue(state({ recoveryRequest: { recordChallengeRecoveryRequestId: "rr-2", recoveryStatusName: "Approved", recoveryRequestExpiresOn: "2099-01-01T00:00:00Z", recoveryCompletionDeadline: "2099-01-01T00:30:00Z", isCallerRequester: true } }));
    securityApi.configureChallenge.mockResolvedValue(state());
    const { client } = renderWithClient(<RecordSecurityCard formRecordId={RECORD_ID} />);
    expect(await screen.findByText(/Recovery approved\. Set a new passphrase before/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Set a new passphrase" }));
    const dialog = await screen.findByRole("dialog", { name: "Set a new passphrase" });
    await userEvent.type(within(dialog).getByLabelText(/^New passphrase/), SECRET);
    await userEvent.type(within(dialog).getByLabelText(/^Confirm the passphrase/), SECRET);
    await userEvent.click(within(dialog).getByRole("checkbox", { name: STEP_UP }));
    await userEvent.click(within(dialog).getByRole("button", { name: "Change passphrase" }));
    await waitFor(() =>
      expect(securityApi.configureChallenge).toHaveBeenCalledWith(RECORD_ID, expect.objectContaining({ challengeAction: "Rotate", recoveryRequestId: "rr-2", challengeSecret: SECRET })),
    );
    expect(cacheText(client)).not.toContain(SECRET);
  });
});
