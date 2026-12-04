import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { RECORD_ID, axeViolations, cacheText, problem, renderWithClient } from "./challengeTestSupport";

/** Phase C15 PG-024 (minimal): the record security section — read-only state, owner commands with step-up, the passphrase rule. */

vi.setConfig({ testTimeout: 30_000 });

const securityApi = { get: vi.fn(), verifyChallenge: vi.fn(), configureChallenge: vi.fn(), revokeUnlocks: vi.fn() };
vi.mock("../api/recordSecurityApi", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../api/recordSecurityApi")>()),
  useRecordSecurityApi: () => securityApi,
}));

const policyApi = { decideRecovery: vi.fn(), requestRecovery: vi.fn() };
vi.mock("../api/recordSecurityPolicyApi", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../api/recordSecurityPolicyApi")>()),
  useRecordSecurityPolicyApi: () => policyApi,
}));

const { RecordSecurityCard } = await import("./RecordSecurityCard");
const { clearUnlockExpiryState } = await import("./recordChallenge");

const state = (overrides: Record<string, unknown> = {}) => ({
  organizationId: "org-1",
  formRecordId: RECORD_ID,
  isChallengeEnabled: false,
  challengeTypeName: null,
  challengePolicyVersion: 3,
  unlockLifetimeMinutes: null,
  canManageChallenge: true,
  callerUnlockExpiresOn: null,
  callerLockedOutUntil: null,
  ...overrides,
});

const UNLOCKED = { callerUnlockExpiresOn: "2099-01-01T00:00:00Z" };
const SECRET = "a long enough passphrase";
const STEP_UP = "Confirm with the development-only step-up";

describe("RecordSecurityCard", () => {
  let setItem: ReturnType<typeof vi.spyOn>;
  beforeEach(() => {
    vi.clearAllMocks();
    setItem = vi.spyOn(Storage.prototype, "setItem");
  });
  afterEach(() => {
    setItem.mockRestore();
    clearUnlockExpiryState();
  });

  it("shows the state read-only to a person who cannot manage it, with the out-of-band explanation; passes axe", async () => {
    securityApi.get.mockResolvedValue(state({ isChallengeEnabled: true, challengeTypeName: "Passphrase", unlockLifetimeMinutes: 15, canManageChallenge: false, callerUnlockExpiresOn: "2026-12-03T15:30:00Z" }));
    const { container } = renderWithClient(<RecordSecurityCard formRecordId={RECORD_ID} />);
    const card = await screen.findByRole("region", { name: "Record security" });
    expect(await within(card).findByText("Enabled: a passphrase is required to see the content")).toBeInTheDocument();
    expect(within(card).getByText("15 minutes")).toBeInTheDocument();
    expect(within(card).getByText(/^Until /)).toBeInTheDocument();
    expect(within(card).getByText(/out of band/)).toBeInTheDocument();
    expect(within(card).getByText("Only the record owner can change the passphrase settings.")).toBeInTheDocument();
    for (const name of ["Enable passphrase", "Change passphrase", "Disable passphrase", "End all unlocks"]) {
      expect(within(card).queryByRole("button", { name })).toBeNull();
    }
    expect(await axeViolations(container)).toEqual([]);
  });

  it("says when a record it belongs to protects the record, shows the caller's unlock, and still offers the owner its own passphrase", async () => {
    securityApi.get.mockResolvedValue(state({ isProtectedByAncestor: true, callerUnlockExpiresOn: "2026-12-03T15:30:00Z" }));
    const { container } = renderWithClient(<RecordSecurityCard formRecordId={RECORD_ID} />);
    const card = await screen.findByRole("region", { name: "Record security" });
    expect(await within(card).findByText("This record is protected by the passphrase of a record it belongs to.")).toBeInTheDocument();
    expect(within(card).getByText("Disabled")).toBeInTheDocument(); // the record's own challenge
    expect(within(card).getByText(/^Until /)).toBeInTheDocument();
    expect(within(card).getByRole("button", { name: "Enable passphrase" })).toBeInTheDocument();
    expect(await axeViolations(container)).toEqual([]);
  });

  it("offers changing the passphrase when the record's own passphrase is unlocked, even while an ancestor still locks the content (review m-12)", async () => {
    securityApi.get.mockResolvedValue(state({ isChallengeEnabled: true, challengeTypeName: "Passphrase", unlockLifetimeMinutes: 15, callerUnlockExpiresOn: null, callerOwnUnlockExpiresOn: "2099-01-01T00:00:00Z" }));
    renderWithClient(<RecordSecurityCard formRecordId={RECORD_ID} />);
    const card = await screen.findByRole("region", { name: "Record security" });
    expect(await within(card).findByRole("button", { name: "Change passphrase" })).toBeInTheDocument();
    expect(within(card).queryByRole("button", { name: "Unlock to manage" })).not.toBeInTheDocument();
  });

  it("asks to unlock first when only an ancestor's passphrase is unlocked", async () => {
    securityApi.get.mockResolvedValue(state({ isChallengeEnabled: true, challengeTypeName: "Passphrase", unlockLifetimeMinutes: 15, callerUnlockExpiresOn: null, callerOwnUnlockExpiresOn: null }));
    renderWithClient(<RecordSecurityCard formRecordId={RECORD_ID} />);
    const card = await screen.findByRole("region", { name: "Record security" });
    expect(await within(card).findByRole("button", { name: "Unlock to manage" })).toBeInTheDocument();
    expect(within(card).queryByRole("button", { name: "Change passphrase" })).not.toBeInTheDocument();
  });

  it("shows no ancestor line for a record without one", async () => {
    securityApi.get.mockResolvedValue(state({ isProtectedByAncestor: false }));
    renderWithClient(<RecordSecurityCard formRecordId={RECORD_ID} />);
    const card = await screen.findByRole("region", { name: "Record security" });
    expect(await within(card).findByText("Disabled")).toBeInTheDocument();
    expect(within(card).queryByText("This record is protected by the passphrase of a record it belongs to.")).toBeNull();
  });

  it("enables only with a valid, confirmed passphrase and the step-up, sends the policy version and lifetime, and keeps the secret out of the caches", async () => {
    securityApi.get.mockResolvedValue(state());
    securityApi.configureChallenge.mockResolvedValue(state({ isChallengeEnabled: true, challengeTypeName: "Passphrase", challengePolicyVersion: 4, unlockLifetimeMinutes: 15 }));
    const { client } = renderWithClient(<RecordSecurityCard formRecordId={RECORD_ID} />);
    await userEvent.click(await screen.findByRole("button", { name: "Enable passphrase" }));
    const dialog = await screen.findByRole("dialog", { name: "Enable the passphrase challenge" });
    expect(await axeViolations(document.body)).toEqual([]);
    const submit = within(dialog).getByRole("button", { name: "Enable" });
    const passphrase = within(dialog).getByLabelText(/^New passphrase/);
    const confirmation = within(dialog).getByLabelText(/^Confirm the passphrase/);

    // Live rule hint, counted after NFC normalization.
    await userEvent.type(passphrase, "short");
    expect(within(dialog).getByText("At least 12 characters (5 characters entered)")).toBeInTheDocument();
    await userEvent.type(confirmation, "short");
    await userEvent.click(within(dialog).getByRole("checkbox", { name: STEP_UP }));
    expect(submit).toBeDisabled();

    await userEvent.clear(passphrase);
    await userEvent.type(passphrase, SECRET);
    expect(within(dialog).getByText("The two passphrases do not match")).toBeInTheDocument();
    expect(submit).toBeDisabled();
    await userEvent.clear(confirmation);
    await userEvent.type(confirmation, SECRET);
    expect(within(dialog).queryByText("The two passphrases do not match")).toBeNull();
    expect(submit).toBeEnabled();

    await userEvent.click(submit);
    await waitFor(() =>
      expect(securityApi.configureChallenge).toHaveBeenCalledWith(RECORD_ID, { challengeAction: "Enable", challengeSecret: SECRET, unlockLifetimeMinutes: 15, expectedChallengePolicyVersion: 3, useDevelopmentStepUp: true }),
    );
    expect(await screen.findByText("The passphrase challenge is enabled. Unlock the record with the passphrase to see its content.")).toBeInTheDocument();
    expect(cacheText(client)).not.toContain(SECRET);
    expect(setItem).not.toHaveBeenCalled();
  });

  it("cannot enable without the step-up", async () => {
    securityApi.get.mockResolvedValue(state());
    renderWithClient(<RecordSecurityCard formRecordId={RECORD_ID} />);
    await userEvent.click(await screen.findByRole("button", { name: "Enable passphrase" }));
    const dialog = await screen.findByRole("dialog", { name: "Enable the passphrase challenge" });
    await userEvent.type(within(dialog).getByLabelText(/^New passphrase/), SECRET);
    await userEvent.type(within(dialog).getByLabelText(/^Confirm the passphrase/), SECRET);
    expect(within(dialog).getByRole("button", { name: "Enable" })).toBeDisabled();
  });

  it("shows the server's rule refusal on the passphrase field and clears both fields", async () => {
    securityApi.get.mockResolvedValue(state({ isChallengeEnabled: true, challengeTypeName: "Passphrase", unlockLifetimeMinutes: 30, ...UNLOCKED }));
    securityApi.configureChallenge.mockRejectedValue(problem(422, "RECORD_CHALLENGE_SECRET_INVALID"));
    renderWithClient(<RecordSecurityCard formRecordId={RECORD_ID} />);
    await userEvent.click(await screen.findByRole("button", { name: "Change passphrase" }));
    const dialog = await screen.findByRole("dialog", { name: "Change the passphrase" });
    await userEvent.type(within(dialog).getByLabelText(/^New passphrase/), SECRET);
    await userEvent.type(within(dialog).getByLabelText(/^Confirm the passphrase/), SECRET);
    await userEvent.click(within(dialog).getByRole("checkbox", { name: STEP_UP }));
    await userEvent.click(within(dialog).getByRole("button", { name: "Change passphrase" }));
    expect(await within(dialog).findByText("The passphrase does not meet the rule: 12 to 256 characters.")).toBeInTheDocument();
    expect(securityApi.configureChallenge).toHaveBeenCalledWith(RECORD_ID, expect.objectContaining({ challengeAction: "Rotate", unlockLifetimeMinutes: 30, expectedChallengePolicyVersion: 3, useDevelopmentStepUp: true }));
    expect(within(dialog).getByLabelText(/^New passphrase/)).toHaveValue("");
    expect(within(dialog).getByLabelText(/^Confirm the passphrase/)).toHaveValue("");
  });

  it("disables and ends unlocks with the step-up and no passphrase; a version conflict reloads the state", async () => {
    securityApi.get.mockResolvedValue(state({ isChallengeEnabled: true, challengeTypeName: "Passphrase", unlockLifetimeMinutes: 5, ...UNLOCKED }));
    securityApi.revokeUnlocks.mockResolvedValue(state({ isChallengeEnabled: true, challengeTypeName: "Passphrase", unlockLifetimeMinutes: 5 }));
    securityApi.configureChallenge.mockRejectedValue(problem(409, "RECORD_CHALLENGE_VERSION_CONFLICT"));
    renderWithClient(<RecordSecurityCard formRecordId={RECORD_ID} />);

    await userEvent.click(await screen.findByRole("button", { name: "End all unlocks" }));
    let dialog = await screen.findByRole("dialog", { name: "End all unlocks" });
    expect(within(dialog).queryByLabelText(/passphrase/i)).toBeNull();
    await userEvent.click(within(dialog).getByRole("checkbox", { name: STEP_UP }));
    await userEvent.click(within(dialog).getByRole("button", { name: "End unlocks" }));
    await waitFor(() => expect(securityApi.revokeUnlocks).toHaveBeenCalledWith(RECORD_ID, true));
    expect(await screen.findByText("All unlocks of this record have ended.")).toBeInTheDocument();

    const reads = securityApi.get.mock.calls.length;
    await userEvent.click(screen.getByRole("button", { name: "Disable passphrase" }));
    dialog = await screen.findByRole("dialog", { name: "Disable the passphrase challenge" });
    await userEvent.click(within(dialog).getByRole("checkbox", { name: STEP_UP }));
    await userEvent.click(within(dialog).getByRole("button", { name: "Disable" }));
    await waitFor(() => expect(securityApi.configureChallenge).toHaveBeenCalledWith(RECORD_ID, { challengeAction: "Disable", expectedChallengePolicyVersion: 3, useDevelopmentStepUp: true }));
    expect(await within(dialog).findByText(/changed by someone else/)).toBeInTheDocument();
    await waitFor(() => expect(securityApi.get.mock.calls.length).toBeGreaterThan(reads));
    expect(within(dialog).getByRole("button", { name: "Disable" })).toBeDisabled();
  });
});
