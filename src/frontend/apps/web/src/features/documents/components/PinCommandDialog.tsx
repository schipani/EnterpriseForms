import { presentError, useApi } from "@enterpriseforms/app-runtime";
import { Button, Checkbox, Dialog, Select, StatusMessage, TextInput } from "@enterpriseforms/ui";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type FormEvent } from "react";
import { ErrorPanel } from "../../support/errorPanel";
import { documentPinStateKey, useDocumentPinApi, type DocumentPinStateResponse } from "../api/documentPinApi";
import { useText } from "../i18n";
import { DOCUMENT_PIN_RULE_CODES, DOCUMENT_REGISTRATION_REVISION_STALE, errorCodeOf, pinShapeValid } from "../model/documentSecurity";
import { PinInput } from "./PinInput";

export type PinCommand = "protect" | "change" | "remove" | "readmit";

/**
 * BL-DOCSEC-01 DS-2b: one PIN-management command (protect, change or set a new PIN, remove protection, readmit a blocked person).
 * The new PIN and its confirmation live only in this dialog's state and are cleared when the command is sent (before the answer) and on
 * close. The command is a plain async request carrying the document's registration revision as its precondition, not a TanStack
 * mutation, so no PIN is kept as a mutation variable. A stale revision re-reads the document's PIN state and says so.
 */
export function PinCommandDialog({ command, formRecordId, fileAttachmentId, state, onClose, onDone }: { command: PinCommand; formRecordId: string; fileAttachmentId: string; state: DocumentPinStateResponse; onClose: () => void; onDone: (message: string) => void }) {
  const t = useText();
  const api = useApi();
  const pinApi = useDocumentPinApi();
  const queryClient = useQueryClient();
  const needsPin = command === "protect" || command === "change";
  const [pin, setPin] = useState("");
  const [confirmation, setConfirmation] = useState("");
  const [reason, setReason] = useState("");
  const [stepUp, setStepUp] = useState(false);
  const [acknowledged, setAcknowledged] = useState(false);
  const [userId, setUserId] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [ruleMessage, setRuleMessage] = useState<string | null>(null);
  const [conflict, setConflict] = useState(false);
  const people = useQuery({ queryKey: ["document-pin-people"], queryFn: () => api.organization.users().then((r) => r.result), enabled: command === "readmit" });

  const mismatch = confirmation.length > 0 && confirmation !== pin;
  const valid = (!needsPin || (pinShapeValid(pin) && confirmation === pin)) && stepUp && (command !== "remove" || acknowledged) && (command !== "readmit" || userId !== "");
  const texts = {
    protect: { title: t("documents.security.protectTitle"), description: t("documents.security.protectDescription"), confirm: t("documents.security.confirmProtect"), done: t("documents.security.doneProtected") },
    change: { title: state.pinProtectionState === "PinResetRequired" ? t("documents.security.setNew") : t("documents.security.changeTitle"), description: t("documents.security.changeDescription"), confirm: t("documents.security.confirmChange"), done: t("documents.security.doneChanged") },
    remove: { title: t("documents.security.removeTitle"), description: t("documents.security.removeDescription"), confirm: t("documents.security.confirmRemove"), done: t("documents.security.doneRemoved") },
    readmit: { title: t("documents.security.readmitTitle"), description: t("documents.security.readmitDescription"), confirm: t("documents.security.confirmReadmit"), done: t("documents.security.doneReadmitted") },
  }[command];

  const close = () => {
    setPin("");
    setConfirmation("");
    onClose();
  };

  const submit = async (event?: FormEvent) => {
    event?.preventDefault();
    if (busy || !valid) {
      return;
    }
    const documentPin = pin;
    setPin("");
    setConfirmation("");
    setBusy(true);
    setError(null);
    setRuleMessage(null);
    setConflict(false);
    const options = { useDevelopmentStepUp: true, ...(reason.trim() ? { changeReason: reason.trim() } : {}) };
    try {
      const next =
        command === "protect"
          ? await pinApi.protect(formRecordId, fileAttachmentId, state.registrationRevision, documentPin, options)
          : command === "change"
            ? await pinApi.change(formRecordId, fileAttachmentId, state.registrationRevision, documentPin, options)
            : command === "remove"
              ? await pinApi.remove(formRecordId, fileAttachmentId, state.registrationRevision, options)
              : await pinApi.readmit(formRecordId, fileAttachmentId, state.registrationRevision, userId, options);
      queryClient.setQueryData(documentPinStateKey(formRecordId, fileAttachmentId), next);
      await Promise.all([queryClient.invalidateQueries({ queryKey: ["records"] }), queryClient.invalidateQueries({ queryKey: ["documents"] })]);
      onDone(texts.done);
    } catch (failure) {
      const code = errorCodeOf(failure);
      if (code === DOCUMENT_REGISTRATION_REVISION_STALE) {
        setConflict(true);
        await queryClient.invalidateQueries({ queryKey: documentPinStateKey(formRecordId, fileAttachmentId) });
      } else if (code !== undefined && (DOCUMENT_PIN_RULE_CODES as readonly string[]).includes(code)) {
        setRuleMessage(presentError(failure).title);
      } else {
        setError(failure);
      }
    } finally {
      setBusy(false);
    }
  };

  const formId = `document-pin-${command}-${fileAttachmentId}`;
  return (
    <Dialog
      open
      onOpenChange={(next) => (next ? undefined : close())}
      title={texts.title}
      description={texts.description}
      locked={busy}
      footer={
        <>
          <Button variant="secondary" onClick={close} disabled={busy}>
            {t("documents.security.cancel")}
          </Button>
          <Button type="submit" form={formId} variant={command === "remove" ? "danger" : "primary"} busy={busy} disabled={!valid || conflict}>
            {texts.confirm}
          </Button>
        </>
      }
    >
      <form id={formId} className="flex flex-col gap-3" onSubmit={(event) => void submit(event)} autoComplete="off">
        {needsPin ? (
          <>
            <PinInput label={t("documents.security.pinLabel")} value={pin} onValueChange={setPin} helpText={t("documents.security.pinHelp")} error={ruleMessage ?? undefined} />
            <PinInput label={t("documents.security.confirmLabel")} value={confirmation} onValueChange={setConfirmation} error={mismatch ? t("documents.security.mismatch") : undefined} />
          </>
        ) : null}
        {command === "readmit" ? (
          people.isError ? (
            <ErrorPanel error={people.error} onRetry={() => void people.refetch()} />
          ) : (
            <Select label={t("documents.security.readmitPerson")} required value={userId} onValueChange={setUserId} placeholder={people.isPending ? "…" : (people.data ?? []).length === 0 ? t("documents.security.readmitNobody") : undefined} options={(people.data ?? []).map((person) => ({ value: person.userId, label: person.displayName }))} />
          )
        ) : null}
        {command === "remove" ? <Checkbox label={t("documents.security.removeConfirmation")} checked={acknowledged} onCheckedChange={(checked) => setAcknowledged(checked === true)} /> : null}
        <TextInput label={t("documents.security.reasonLabel")} value={reason} maxLength={500} onChange={(event) => setReason(event.target.value)} />
        <Checkbox label={t("documents.security.stepUpLabel")} checked={stepUp} onCheckedChange={(checked) => setStepUp(checked === true)} helpText={t("documents.security.stepUpHelp")} />
        {conflict ? <StatusMessage tone="warning" title={t("documents.security.conflict")} /> : null}
        {error ? <ErrorPanel error={error} /> : null}
      </form>
    </Dialog>
  );
}
