import { Button, Dialog, RadioGroup } from "@enterpriseforms/ui";
import { useState, type FormEvent } from "react";
import { useText } from "../i18n";
import { pinShapeValid } from "../model/documentSecurity";
import { PinInput } from "./PinInput";

export type UploadSecurityChoice = { level: "Secured" | "Protected"; documentPin?: string };

/**
 * BL-DOCSEC-01 DS-2b: the document security choice of an upload: the field's permitted levels (default preselected) and, for Protected,
 * the PIN typed twice. The PIN lives only in this dialog's state; it is cleared when the person confirms (it goes into the upload
 * manager's private memory and from there into the begin request body only) and on close. A Protected upload never falls back to Secured.
 */
export function UploadSecurityDialog({ fileCount, permittedLevels, defaultLevel, onConfirm, onCancel }: { fileCount: number; permittedLevels: readonly ("Secured" | "Protected")[]; defaultLevel: "Secured" | "Protected"; onConfirm: (choice: UploadSecurityChoice) => void; onCancel: () => void }) {
  const t = useText();
  const [level, setLevel] = useState<"Secured" | "Protected">(permittedLevels.includes(defaultLevel) ? defaultLevel : (permittedLevels[0] ?? "Secured"));
  const [pin, setPin] = useState("");
  const [confirmation, setConfirmation] = useState("");
  const mismatch = confirmation.length > 0 && confirmation !== pin;
  const valid = level === "Secured" || (pinShapeValid(pin) && confirmation === pin);

  const close = () => {
    setPin("");
    setConfirmation("");
    onCancel();
  };
  const submit = (event?: FormEvent) => {
    event?.preventDefault();
    if (!valid) {
      return;
    }
    const documentPin = pin;
    setPin("");
    setConfirmation("");
    onConfirm(level === "Protected" ? { level, documentPin } : { level });
  };
  const options = permittedLevels.map((value) => ({
    value,
    label: (
      <span className="flex flex-col">
        <span>{t(`documents.security.level.${value}`)}</span>
        <span className="text-sm text-muted">{value === "Protected" ? t("documents.upload.security.levelProtectedHelp") : t("documents.upload.security.levelSecuredHelp")}</span>
      </span>
    ),
    ...(value === "Protected"
      ? {
          details: (
            <div className="flex flex-col gap-3">
              <PinInput label={t("documents.upload.security.pinLabel")} value={pin} onValueChange={setPin} helpText={t("documents.upload.security.pinHelp")} />
              <PinInput label={t("documents.upload.security.confirmLabel")} value={confirmation} onValueChange={setConfirmation} error={mismatch ? t("documents.upload.security.mismatch") : undefined} />
              <p className="text-sm text-muted">{t("documents.upload.security.notStored")}</p>
            </div>
          ),
        }
      : {}),
  }));
  return (
    <Dialog
      open
      onOpenChange={(next) => (next ? undefined : close())}
      title={t("documents.upload.security.title")}
      description={`${t("documents.upload.security.description")} ${t("documents.upload.security.fileCount", { count: fileCount })}`}
      footer={
        <>
          <Button variant="secondary" onClick={close}>
            {t("documents.upload.security.cancel")}
          </Button>
          <Button type="submit" form="upload-security-form" disabled={!valid}>
            {t("documents.upload.security.confirm")}
          </Button>
        </>
      }
    >
      <form id="upload-security-form" className="flex flex-col gap-3" onSubmit={submit} autoComplete="off">
        <RadioGroup legend={t("documents.upload.security.levelLabel")} value={level} onValueChange={(next) => setLevel(next === "Protected" ? "Protected" : "Secured")} options={options} />
      </form>
    </Dialog>
  );
}

/** A PIN prompt to retry a Protected upload whose PIN was not kept (the manager clears it when its begin request returns). */
export function RetryPinDialog({ fileName, onConfirm, onCancel }: { fileName: string; onConfirm: (documentPin: string) => void; onCancel: () => void }) {
  const t = useText();
  const [pin, setPin] = useState("");
  const close = () => {
    setPin("");
    onCancel();
  };
  const submit = (event?: FormEvent) => {
    event?.preventDefault();
    if (!pinShapeValid(pin)) {
      return;
    }
    const documentPin = pin;
    setPin("");
    onConfirm(documentPin);
  };
  return (
    <Dialog
      open
      onOpenChange={(next) => (next ? undefined : close())}
      title={t("documents.uploads.retryPinTitle")}
      description={t("documents.uploads.retryPinDescription", { fileName })}
      footer={
        <>
          <Button variant="secondary" onClick={close}>
            {t("documents.upload.security.cancel")}
          </Button>
          <Button type="submit" form="retry-pin-form" disabled={!pinShapeValid(pin)}>
            {t("documents.uploads.retry")}
          </Button>
        </>
      }
    >
      <form id="retry-pin-form" className="flex flex-col gap-3" onSubmit={submit} autoComplete="off">
        <PinInput label={t("documents.upload.security.pinLabel")} value={pin} onValueChange={setPin} helpText={t("documents.upload.security.pinHelp")} />
      </form>
    </Dialog>
  );
}
