import { Button, Dialog, StatusMessage, TextInput, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQueryClient } from "@tanstack/react-query";
import { useState, type FormEvent } from "react";
import { ErrorPanel } from "../../support/errorPanel";
import { useRecordSecurityApi } from "../api/recordSecurityApi";
import { useText } from "../i18n";
import { RECORD_CHALLENGE_FAILED, RECORD_CHALLENGE_LOCKED, errorCodeOf, lockedOutUntilOf, refreshRecordContent, scheduleUnlockExpiry } from "./recordChallenge";

type Failure = { kind: "failed" } | { kind: "locked"; until: string | null } | { kind: "other"; error: unknown };

/**
 * Phase C15 (CLAUDE.md §4C.5): the record unlock dialog. The passphrase lives only in this component's state while it is typed; it is
 * cleared as soon as it is submitted (before the answer arrives) and is never put in a URL, browser storage, a query key, query data
 * or a mutation variable (the call is a plain async request, not a TanStack mutation, whose variables would be kept in the mutation
 * cache). A wrong passphrase gets one generic message; a lockout says when the next attempt is possible. On success the record's
 * cached content is fetched again and its purge is scheduled for the unlock's expiry.
 */
export function UnlockRecordDialog({ formRecordId, onClose, onUnlocked }: { formRecordId: string; onClose: () => void; onUnlocked?: (unlockExpiresOn: string) => void }) {
  useFormatter();
  const t = useText();
  const securityApi = useRecordSecurityApi();
  const queryClient = useQueryClient();
  const [secret, setSecret] = useState("");
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<Failure | null>(null);

  const submit = async (event?: FormEvent) => {
    event?.preventDefault();
    if (busy || secret.length === 0) {
      return;
    }
    const challengeSecret = secret;
    setSecret("");
    setBusy(true);
    setFailure(null);
    try {
      const unlocked = await securityApi.verifyChallenge(formRecordId, challengeSecret);
      scheduleUnlockExpiry(queryClient, formRecordId, unlocked.unlockExpiresOn);
      onUnlocked?.(unlocked.unlockExpiresOn);
      onClose();
      await refreshRecordContent(queryClient, formRecordId);
    } catch (error) {
      const code = errorCodeOf(error);
      if (code === RECORD_CHALLENGE_FAILED) {
        setFailure({ kind: "failed" });
      } else if (code === RECORD_CHALLENGE_LOCKED) {
        // The Problem may carry the end of the lockout; otherwise the record's security state names it (`callerLockedOutUntil`).
        let until = lockedOutUntilOf(error);
        if (until === null) {
          until = await securityApi.get(formRecordId).then((state) => state.callerLockedOutUntil ?? null, () => null);
        }
        setFailure({ kind: "locked", until });
      } else {
        setFailure({ kind: "other", error });
      }
    } finally {
      setBusy(false);
    }
  };

  const close = () => {
    setSecret("");
    onClose();
  };

  return (
    <Dialog
      open
      onOpenChange={(next) => (next ? undefined : close())}
      title={t("sharing.challenge.unlockTitle")}
      description={t("sharing.challenge.unlockDescription")}
      locked={busy}
      footer={
        <>
          <Button variant="secondary" onClick={close} disabled={busy}>
            {t("sharing.common.cancel")}
          </Button>
          <Button type="submit" form={`unlock-${formRecordId}`} busy={busy} disabled={secret.length === 0}>
            {t("sharing.challenge.unlockSubmit")}
          </Button>
        </>
      }
    >
      <form id={`unlock-${formRecordId}`} className="flex flex-col gap-3" onSubmit={(event) => void submit(event)} autoComplete="off">
        <TextInput
          label={t("sharing.challenge.passphraseLabel")}
          type="password"
          autoComplete="off"
          autoCapitalize="off"
          autoCorrect="off"
          spellCheck={false}
          required
          value={secret}
          onChange={(event) => setSecret(event.target.value)}
          error={failure?.kind === "failed" ? t("sharing.challenge.failed") : undefined}
        />
        {failure?.kind === "locked" ? (
          <StatusMessage tone="warning" title={failure.until ? t("sharing.challenge.lockedOut", { time: getActiveFormatter().instant(failure.until) }) : t("sharing.challenge.lockedOutUnknown")} />
        ) : null}
        {failure?.kind === "other" ? <ErrorPanel error={failure.error} /> : null}
      </form>
    </Dialog>
  );
}
