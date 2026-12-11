import { Button, Dialog, Select, StatusMessage, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQueryClient } from "@tanstack/react-query";
import { useState, type FormEvent } from "react";
import { ErrorPanel } from "../../support/errorPanel";
import { DOCUMENT_UNLOCK_LIFETIME_CHOICES, documentPinStateKey, useDocumentPinApi } from "../api/documentPinApi";
import { useText } from "../i18n";
import { DOCUMENT_PIN_CHANGED, DOCUMENT_PIN_FAILED, DOCUMENT_PIN_LOCKED, DOCUMENT_PIN_RESET_REQUIRED, DOCUMENT_PIN_USER_BLOCKED, RATE_LIMITED, errorCodeOf, lockedOutUntilOf, pinShapeValid } from "../model/documentSecurity";
import { PinInput } from "./PinInput";

type Failure = { kind: "failed" } | { kind: "changed" } | { kind: "locked"; until: string | null } | { kind: "blocked" } | { kind: "resetRequired" } | { kind: "rateLimited" } | { kind: "other"; error: unknown };

const DEFAULT_LIFETIME_MINUTES = 15;

/**
 * BL-DOCSEC-01 DS-2b (CLAUDE.md section 4C.5): the Protected document unlock. The PIN lives only in this dialog's state while it is typed;
 * it is cleared the moment it is submitted (before the answer arrives) and on close, and is never put in a URL, browser storage, a query
 * key, query data or a mutation variable (the call is a plain async request). A wrong PIN gets one generic message with no count of the
 * attempts left; a lockout says when the next attempt is possible; a blocked person or a document whose PIN must be set again is told
 * who can fix it. On success the document's queries are refreshed and `onUnlocked` runs (for example to start the download).
 */
export function UnlockDocumentDialog({ formRecordId, fileAttachmentId, fileName, onClose, onUnlocked, returnFocusTo }: { formRecordId: string; fileAttachmentId: string; fileName: string; onClose: () => void; onUnlocked?: (unlockExpiresOn: string) => void; returnFocusTo?: (() => HTMLElement | null) | undefined }) {
  useFormatter();
  const t = useText();
  const pinApi = useDocumentPinApi();
  const queryClient = useQueryClient();
  const [pin, setPin] = useState("");
  const [lifetime, setLifetime] = useState(String(DEFAULT_LIFETIME_MINUTES));
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<Failure | null>(null);
  const terminal = failure?.kind === "blocked" || failure?.kind === "resetRequired";

  const submit = async (event?: FormEvent) => {
    event?.preventDefault();
    if (busy || terminal || !pinShapeValid(pin)) {
      return;
    }
    const documentPin = pin;
    setPin("");
    setBusy(true);
    setFailure(null);
    try {
      const unlocked = await pinApi.verify(formRecordId, fileAttachmentId, documentPin, Number(lifetime));
      await Promise.all([queryClient.invalidateQueries({ queryKey: documentPinStateKey(formRecordId, fileAttachmentId) }), queryClient.invalidateQueries({ queryKey: ["records"] }), queryClient.invalidateQueries({ queryKey: ["documents"] })]);
      onUnlocked?.(unlocked.unlockExpiresOn);
      onClose();
    } catch (error) {
      const code = errorCodeOf(error);
      if (code === DOCUMENT_PIN_FAILED) {
        setFailure({ kind: "failed" });
      } else if (code === DOCUMENT_PIN_CHANGED) {
        setFailure({ kind: "changed" });
      } else if (code === DOCUMENT_PIN_LOCKED) {
        // The Problem may carry the end of the lockout; otherwise the document's PIN state names it (`callerLockedOutUntil`).
        let until = lockedOutUntilOf(error);
        if (until === null) {
          until = await pinApi.state(formRecordId, fileAttachmentId).then((state) => state.callerLockedOutUntil ?? null, () => null);
        }
        setFailure({ kind: "locked", until });
      } else if (code === DOCUMENT_PIN_USER_BLOCKED) {
        setFailure({ kind: "blocked" });
      } else if (code === DOCUMENT_PIN_RESET_REQUIRED) {
        setFailure({ kind: "resetRequired" });
      } else if (code === RATE_LIMITED) {
        setFailure({ kind: "rateLimited" });
      } else {
        setFailure({ kind: "other", error });
      }
    } finally {
      setBusy(false);
    }
  };

  const close = () => {
    setPin("");
    onClose();
  };
  const formId = `unlock-document-${fileAttachmentId}`;
  return (
    <Dialog
      open
      onOpenChange={(next) => (next ? undefined : close())}
      returnFocusTo={returnFocusTo}
      title={t("documents.unlock.title", { fileName })}
      description={t("documents.unlock.description")}
      locked={busy}
      footer={
        <>
          <Button variant="secondary" onClick={close} disabled={busy}>
            {t("documents.unlock.cancel")}
          </Button>
          <Button type="submit" form={formId} busy={busy} disabled={!pinShapeValid(pin) || terminal}>
            {t("documents.unlock.submit")}
          </Button>
        </>
      }
    >
      <form id={formId} className="flex flex-col gap-3" onSubmit={(event) => void submit(event)} autoComplete="off">
        <PinInput label={t("documents.unlock.pinLabel")} value={pin} onValueChange={setPin} disabled={terminal} error={failure?.kind === "failed" ? t("documents.unlock.failed") : failure?.kind === "changed" ? t("documents.unlock.changed") : undefined} />
        <Select label={t("documents.unlock.lifetimeLabel")} required value={lifetime} onValueChange={setLifetime} options={DOCUMENT_UNLOCK_LIFETIME_CHOICES.map((minutes) => ({ value: String(minutes), label: t("documents.unlock.lifetimeMinutes", { count: minutes }) }))} />
        {failure?.kind === "locked" ? <StatusMessage tone="warning" title={failure.until ? t("documents.unlock.lockedOut", { time: getActiveFormatter().instant(failure.until) }) : t("documents.unlock.lockedOutUnknown")} /> : null}
        {failure?.kind === "blocked" ? (
          <StatusMessage tone="warning" title={t("documents.unlock.blockedTitle")}>
            <p>{t("documents.unlock.blockedBody")}</p>
          </StatusMessage>
        ) : null}
        {failure?.kind === "resetRequired" ? (
          <StatusMessage tone="warning" title={t("documents.unlock.resetTitle")}>
            <p>{t("documents.unlock.resetBody")}</p>
          </StatusMessage>
        ) : null}
        {failure?.kind === "rateLimited" ? <StatusMessage tone="warning" title={t("documents.unlock.rateLimited")} /> : null}
        {failure?.kind === "other" ? <ErrorPanel error={failure.error} /> : null}
      </form>
    </Dialog>
  );
}
