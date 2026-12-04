import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { RECORD_ID, axeViolations, cacheText, problem, renderWithClient } from "./challengeTestSupport";

/** Phase C15 (CLAUDE.md §4C.5): the unlock dialog — generic failure, lockout time, success refetch, and no trace of the passphrase. */

vi.setConfig({ testTimeout: 30_000 });

const securityApi = { get: vi.fn(), verifyChallenge: vi.fn(), configureChallenge: vi.fn(), revokeUnlocks: vi.fn() };
vi.mock("../api/recordSecurityApi", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../api/recordSecurityApi")>()),
  useRecordSecurityApi: () => securityApi,
}));

const { UnlockRecordDialog } = await import("./UnlockRecordDialog");
const { clearUnlockExpiryState } = await import("./recordChallenge");

const SECRET = "correct horse battery staple";

function renderDialog(onClose = vi.fn()) {
  const rendered = renderWithClient(<UnlockRecordDialog formRecordId={RECORD_ID} onClose={onClose} />);
  return { ...rendered, onClose };
}

describe("UnlockRecordDialog", () => {
  let setItem: ReturnType<typeof vi.spyOn>;
  beforeEach(() => {
    vi.clearAllMocks();
    setItem = vi.spyOn(Storage.prototype, "setItem");
  });
  afterEach(() => {
    setItem.mockRestore();
    clearUnlockExpiryState();
  });

  it("sends the passphrase once, clears the field, refetches the record's queries and closes; nothing reaches storage or the caches; passes axe", async () => {
    const expires = new Date(Date.now() + 15 * 60_000).toISOString();
    let resolve: (value: { unlockExpiresOn: string }) => void = () => undefined;
    securityApi.verifyChallenge.mockImplementation(() => new Promise((r) => (resolve = r)));
    const { client, onClose } = renderDialog();
    client.setQueryData(["records", "projection", RECORD_ID], { stale: true });
    const dialog = await screen.findByRole("dialog", { name: "Unlock record" });
    expect(await axeViolations(document.body)).toEqual([]);
    const input = within(dialog).getByLabelText(/^Passphrase/);
    expect(input).toHaveAttribute("type", "password");
    expect(input).toHaveAttribute("autocomplete", "off");

    await userEvent.type(input, SECRET);
    await userEvent.click(within(dialog).getByRole("button", { name: "Unlock" }));

    expect(securityApi.verifyChallenge).toHaveBeenCalledTimes(1);
    expect(securityApi.verifyChallenge).toHaveBeenCalledWith(RECORD_ID, SECRET);
    // Cleared at submission, before the server answers.
    expect(input).toHaveValue("");
    resolve({ unlockExpiresOn: expires });

    await waitFor(() => expect(onClose).toHaveBeenCalled());
    await waitFor(() => expect(client.getQueryState(["records", "projection", RECORD_ID])?.isInvalidated).toBe(true));
    expect(cacheText(client)).not.toContain(SECRET);
    expect(setItem).not.toHaveBeenCalled();
    expect(window.location.href).not.toContain(encodeURIComponent(SECRET));
  });

  it("shows one generic message for a wrong passphrase and keeps the dialog open with an empty field", async () => {
    securityApi.verifyChallenge.mockRejectedValue(problem(403, "RECORD_CHALLENGE_FAILED"));
    const { onClose } = renderDialog();
    const dialog = await screen.findByRole("dialog", { name: "Unlock record" });
    const input = within(dialog).getByLabelText(/^Passphrase/);
    await userEvent.type(input, "wrong passphrase here");
    await userEvent.click(within(dialog).getByRole("button", { name: "Unlock" }));

    expect(await within(dialog).findByText("The passphrase could not be verified. Check it and try again.")).toBeInTheDocument();
    expect(input).toHaveValue("");
    expect(input).toHaveAttribute("aria-invalid", "true");
    expect(onClose).not.toHaveBeenCalled();
    expect(within(dialog).getByRole("button", { name: "Unlock" })).toBeDisabled();
  });

  it("names the end of a lockout from the Problem, and otherwise from the record's security state", async () => {
    const until = "2026-12-03T15:30:00Z";
    securityApi.verifyChallenge.mockRejectedValueOnce(problem(429, "RECORD_CHALLENGE_LOCKED", { reason_parameters: { lockedOutUntil: until } }));
    renderDialog();
    const dialog = await screen.findByRole("dialog", { name: "Unlock record" });
    await userEvent.type(within(dialog).getByLabelText(/^Passphrase/), "another attempt");
    await userEvent.click(within(dialog).getByRole("button", { name: "Unlock" }));
    expect(await within(dialog).findByText(/^Too many attempts\. You can try again after .+\.$/)).toBeInTheDocument();
    expect(securityApi.get).not.toHaveBeenCalled();

    securityApi.verifyChallenge.mockRejectedValueOnce(problem(429, "RECORD_CHALLENGE_LOCKED"));
    securityApi.get.mockResolvedValueOnce({ isChallengeEnabled: true, callerLockedOutUntil: until });
    await userEvent.type(within(dialog).getByLabelText(/^Passphrase/), "another attempt");
    await userEvent.click(within(dialog).getByRole("button", { name: "Unlock" }));
    await waitFor(() => expect(securityApi.get).toHaveBeenCalledWith(RECORD_ID));
    expect(await within(dialog).findByText(/^Too many attempts\. You can try again after .+\.$/)).toBeInTheDocument();

    securityApi.verifyChallenge.mockRejectedValueOnce(problem(429, "RECORD_CHALLENGE_LOCKED"));
    securityApi.get.mockRejectedValueOnce(problem(503, "STORE_UNAVAILABLE"));
    await userEvent.type(within(dialog).getByLabelText(/^Passphrase/), "another attempt");
    await userEvent.click(within(dialog).getByRole("button", { name: "Unlock" }));
    expect(await within(dialog).findByText("Too many attempts. Try again later.")).toBeInTheDocument();
  });

  it("asks to try again in a moment when the server refuses the attempt for its rate (429 or 503 RATE_LIMITED)", async () => {
    const { onClose } = renderDialog();
    const dialog = await screen.findByRole("dialog", { name: "Unlock record" });
    for (const status of [429, 503]) {
      securityApi.verifyChallenge.mockRejectedValueOnce(problem(status, "RATE_LIMITED"));
      await userEvent.type(within(dialog).getByLabelText(/^Passphrase/), SECRET);
      await userEvent.click(within(dialog).getByRole("button", { name: "Unlock" }));
      expect(await within(dialog).findByText("Too many attempts right now; try again in a moment.")).toBeInTheDocument();
      expect(within(dialog).queryByText("The passphrase could not be verified. Check it and try again.")).toBeNull();
      expect(within(dialog).getByLabelText(/^Passphrase/)).toHaveValue("");
    }
    expect(onClose).not.toHaveBeenCalled();
  });

  it("cancel closes without sending anything", async () => {
    const { onClose } = renderDialog();
    const dialog = await screen.findByRole("dialog", { name: "Unlock record" });
    await userEvent.type(within(dialog).getByLabelText(/^Passphrase/), SECRET);
    await userEvent.click(within(dialog).getByRole("button", { name: "Cancel" }));
    expect(onClose).toHaveBeenCalled();
    expect(securityApi.verifyChallenge).not.toHaveBeenCalled();
  });
});
