import { act, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ErrorPanel, ErrorPanelInterceptorContext } from "../../support/errorPanel";
import { RECORD_ID, axeViolations, problem, renderWithClient } from "./challengeTestSupport";

/**
 * Phase C15: the one interception point. A record content failure RECORD_CHALLENGE_REQUIRED shown through the shared ErrorPanel on a
 * record route becomes the locked state with the unlock action; other failures keep the ordinary presentation. An unlock's expiry purges
 * the record's cached content and the next refusal says the unlock expired.
 */

vi.setConfig({ testTimeout: 30_000 });

let params: Record<string, string> = { formRecordId: RECORD_ID };
vi.mock("@tanstack/react-router", () => ({
  useParams: () => params,
  Link: ({ children }: { children: ReactNode }) => <a href="#">{children}</a>,
}));

const securityApi = { get: vi.fn(), verifyChallenge: vi.fn(), configureChallenge: vi.fn(), revokeUnlocks: vi.fn() };
vi.mock("../api/recordSecurityApi", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../api/recordSecurityApi")>()),
  useRecordSecurityApi: () => securityApi,
}));

vi.mock("../api/recordSecurityPolicyApi", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../api/recordSecurityPolicyApi")>()),
  useRecordSecurityPolicyApi: () => ({ decideRecovery: vi.fn(), requestRecovery: vi.fn() }),
}));

const { RecordChallengeErrorInterceptor, RecordChallengeStatus } = await import("./RecordChallengeGate");
const { clearUnlockExpiryState, queryKeyMentionsRecord, scheduleUnlockExpiry } = await import("./recordChallenge");

function renderPanel(error: unknown) {
  return renderWithClient(
    <ErrorPanelInterceptorContext.Provider value={RecordChallengeErrorInterceptor}>
      <ErrorPanel error={error} onRetry={() => undefined} />
    </ErrorPanelInterceptorContext.Provider>,
  );
}

describe("record challenge interception", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    params = { formRecordId: RECORD_ID };
  });
  afterEach(() => {
    vi.useRealTimers();
    clearUnlockExpiryState();
  });

  it("turns a 403 RECORD_CHALLENGE_REQUIRED on a record route into the locked state with an unlock action; passes axe", async () => {
    const { container } = renderPanel(problem(403, "RECORD_CHALLENGE_REQUIRED"));
    expect(screen.getByText("This record is protected by a passphrase")).toBeInTheDocument();
    expect(screen.queryByText(/RECORD_CHALLENGE_REQUIRED/)).toBeNull();
    expect(await axeViolations(container)).toEqual([]);

    await userEvent.click(screen.getByRole("button", { name: "Unlock record" }));
    const dialog = await screen.findByRole("dialog", { name: "Unlock record" });
    expect(within(dialog).getByLabelText(/^Passphrase/)).toHaveAttribute("type", "password");
  });

  it("turns RECORD_CHALLENGE_SETUP_REQUIRED into an explanation, with the set-up action only for a person who may manage the passphrase", async () => {
    const securityState = { organizationId: "org-1", formRecordId: RECORD_ID, isChallengeEnabled: false, challengeTypeName: null, challengePolicyVersion: 1, unlockLifetimeMinutes: null, callerUnlockExpiresOn: null, callerLockedOutUntil: null, isSetupRequired: true, effectiveChallengeRequirement: "Required" };
    securityApi.get.mockResolvedValue({ ...securityState, canManageChallenge: false });
    const { container, unmount } = renderPanel(problem(403, "RECORD_CHALLENGE_SETUP_REQUIRED"));
    expect(screen.getByText("A passphrase must be set before this record can be shown")).toBeInTheDocument();
    expect(screen.queryByText(/RECORD_CHALLENGE_SETUP_REQUIRED/)).toBeNull();
    await waitFor(() => expect(securityApi.get).toHaveBeenCalled());
    expect(screen.queryByRole("button", { name: "Set a passphrase now" })).toBeNull();
    expect(await axeViolations(container)).toEqual([]);
    unmount();

    securityApi.get.mockResolvedValue({ ...securityState, canManageChallenge: true });
    renderPanel(problem(403, "RECORD_CHALLENGE_SETUP_REQUIRED"));
    expect(await screen.findByRole("button", { name: "Set a passphrase now" })).toBeInTheDocument();
  });

  it("gives the record's owner the record security section in the locked state, so the passphrase is managed without unlocking", async () => {
    const securityState = { organizationId: "org-1", formRecordId: RECORD_ID, isChallengeEnabled: true, challengeTypeName: "Passphrase", challengePolicyVersion: 4, unlockLifetimeMinutes: 15, callerUnlockExpiresOn: null, callerLockedOutUntil: null };
    securityApi.get.mockResolvedValue({ ...securityState, canManageChallenge: true });
    securityApi.revokeUnlocks.mockResolvedValue({ ...securityState, canManageChallenge: true, challengePolicyVersion: 5 });
    const { container } = renderPanel(problem(403, "RECORD_CHALLENGE_REQUIRED"));
    const card = await screen.findByRole("region", { name: "Record security" });
    // Changing or disabling the passphrase needs the owner's own unlock first; ending every unlock does not.
    for (const name of ["Unlock to manage", "End all unlocks"]) {
      expect(within(card).getByRole("button", { name })).toBeInTheDocument();
    }
    for (const name of ["Change passphrase", "Disable passphrase"]) {
      expect(within(card).queryByRole("button", { name })).toBeNull();
    }
    expect(await axeViolations(container)).toEqual([]);

    await userEvent.click(within(card).getByRole("button", { name: "End all unlocks" }));
    const dialog = await screen.findByRole("dialog");
    await userEvent.click(within(dialog).getByRole("checkbox"));
    await userEvent.click(within(dialog).getByRole("button", { name: "End unlocks" }));
    expect(securityApi.revokeUnlocks).toHaveBeenCalledWith(RECORD_ID, true);
  });

  it("shows nothing more than the unlock action to a person who cannot manage the challenge", async () => {
    securityApi.get.mockResolvedValue({ organizationId: "org-1", formRecordId: RECORD_ID, isChallengeEnabled: true, challengeTypeName: "Passphrase", challengePolicyVersion: 4, unlockLifetimeMinutes: 15, canManageChallenge: false, callerUnlockExpiresOn: null, callerLockedOutUntil: null });
    renderPanel(problem(403, "RECORD_CHALLENGE_REQUIRED"));
    expect(screen.getByRole("button", { name: "Unlock record" })).toBeInTheDocument();
    await act(async () => {
      await Promise.resolve();
    });
    expect(securityApi.get).toHaveBeenCalled();
    expect(screen.queryByRole("region", { name: "Record security" })).toBeNull();
  });

  it("keeps the ordinary presentation for other failures, and off a record route", () => {
    renderPanel(problem(403, "ACCESS_DENIED"));
    expect(screen.queryByText("This record is protected by a passphrase")).toBeNull();
    expect(screen.getAllByText(/ACCESS_DENIED/).length).toBeGreaterThan(0);

    params = {};
    renderPanel(problem(403, "RECORD_CHALLENGE_REQUIRED"));
    expect(screen.queryByRole("button", { name: "Unlock record" })).toBeNull();
  });

  it("an ErrorPanel without the app shell's interceptor is unchanged", () => {
    renderWithClient(<ErrorPanel error={problem(403, "RECORD_CHALLENGE_REQUIRED")} />);
    expect(screen.queryByRole("button", { name: "Unlock record" })).toBeNull();
    expect(screen.getByText("This record is protected by a passphrase; unlock it to see its content")).toBeInTheDocument();
  });

  it("purges the record's cached content at the unlock's expiry, and the next refusal says the unlock expired", async () => {
    vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout", "Date"] });
    const now = Date.now();
    const { client, unmount } = renderPanel(problem(500, "SERVICE_UNAVAILABLE"));
    client.setQueryData(["records", "projection", RECORD_ID], { secret: "content" });
    client.setQueryData(["audit", "record", RECORD_ID], { events: [] });
    client.setQueryData(["records", "projection", "another-record"], { other: true });

    expect(scheduleUnlockExpiry(client, RECORD_ID, new Date(now + 60_000).toISOString(), now)).toBe(true);
    await act(async () => {
      vi.advanceTimersByTime(59_000);
    });
    expect(client.getQueryData(["records", "projection", RECORD_ID])).toEqual({ secret: "content" });
    await act(async () => {
      vi.advanceTimersByTime(1_500);
    });
    expect(client.getQueryData(["records", "projection", RECORD_ID])).toBeUndefined();
    expect(client.getQueryData(["audit", "record", RECORD_ID])).toBeUndefined();
    expect(client.getQueryData(["records", "projection", "another-record"])).toEqual({ other: true });
    unmount();
    vi.useRealTimers();

    renderPanel(problem(403, "RECORD_CHALLENGE_REQUIRED"));
    expect(screen.getByText("Your unlock of this record has expired")).toBeInTheDocument();
  });

  it("the status badge shows the protection and schedules the purge from the caller's unlock", async () => {
    const expires = new Date(Date.now() + 30 * 60_000).toISOString();
    securityApi.get.mockResolvedValue({ organizationId: "org-1", formRecordId: RECORD_ID, isChallengeEnabled: true, challengeTypeName: "Passphrase", challengePolicyVersion: 2, unlockLifetimeMinutes: 30, canManageChallenge: false, callerUnlockExpiresOn: expires, callerLockedOutUntil: null });
    renderWithClient(<RecordChallengeStatus formRecordId={RECORD_ID} />);
    expect(await screen.findByText("Passphrase protected")).toBeInTheDocument();
    expect(screen.getByText(/^Unlocked until /)).toBeInTheDocument();
  });

  it("matches a record's queries by id anywhere in the key", () => {
    expect(queryKeyMentionsRecord(["records", "projection", RECORD_ID, "edit"], RECORD_ID)).toBe(true);
    expect(queryKeyMentionsRecord(["documents", { formRecordId: RECORD_ID }], RECORD_ID)).toBe(true);
    expect(queryKeyMentionsRecord(["record-sharing", "shares", "org", "user", RECORD_ID, 5], RECORD_ID)).toBe(true);
    expect(queryKeyMentionsRecord(["records", "list", { formDefinitionId: "f" }], RECORD_ID)).toBe(false);
  });

  it("an unlock that a refetch still reports after its purge is not purged again", async () => {
    vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout", "Date"] });
    const { client } = renderWithClient(<div />);
    const reset = vi.spyOn(client, "resetQueries");
    const past = new Date(Date.now() - 1_000).toISOString();
    scheduleUnlockExpiry(client, RECORD_ID, past);
    await act(async () => {
      vi.advanceTimersByTime(10);
    });
    expect(reset).toHaveBeenCalledTimes(1);
    scheduleUnlockExpiry(client, RECORD_ID, past);
    await act(async () => {
      vi.advanceTimersByTime(10);
    });
    expect(reset).toHaveBeenCalledTimes(1);
  });
});
