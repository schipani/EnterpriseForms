import { Button, Dialog, RadioGroup, SecurityIcons } from "@enterpriseforms/ui";
import { useState, type FormEvent } from "react";
import { useText } from "../i18n";
import { pinShapeValid } from "../model/documentSecurity";
import { PinInput } from "./PinInput";

// UX modernization P0 (A8): the same glyphs from the shared icon sets of @enterpriseforms/ui, unchanged.
const LockKeyhole = SecurityIcons.pin;
const ShieldCheck = SecurityIcons.encrypted;

export type UploadSecurityChoice = { level: "Secured" | "Protected"; documentPin?: string };

/**
 * BL-DOCSEC-01 DS-2b: the document security choice of an upload: the field's permitted levels (default preselected) and, for Protected,
 * the PIN typed twice. The PIN lives only in this dialog's state; it is cleared when the person confirms (it goes into the upload
 * manager's private memory and from there into the begin request body only) and on close. A Protected upload never falls back to Secured.
 */
export function UploadSecurityDialog({ fileNames, permittedLevels, defaultLevel, onConfirm, onCancel }: { fileNames: readonly string[]; permittedLevels: readonly ("Secured" | "Protected")[]; defaultLevel: "Secured" | "Protected"; onConfirm: (choice: UploadSecurityChoice) => void; onCancel: () => void }) {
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
    label: t(`documents.security.level.${value}`),
    icon: value === "Protected" ? LockKeyhole : ShieldCheck,
    description: value === "Protected" ? t("documents.upload.security.levelProtectedHelp") : t("documents.upload.security.levelSecuredHelp"),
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
      description={`${t("documents.upload.security.description")} ${t("documents.upload.security.fileCount", { count: fileNames.length })}`}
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
        <RadioGroup appearance="cards" legend={t("documents.upload.security.levelLabel")} value={level} onValueChange={(next) => setLevel(next === "Protected" ? "Protected" : "Secured")} options={options} />
      </form>
    </Dialog>
  );
}

/** A PIN prompt to retry a Protected upload whose PIN was not kept (the manager clears it when its begin request returns). */
export function RetryPinDialog({ fileName, another = false, onConfirm, onCancel }: { fileName: string; another?: boolean; onConfirm: (documentPin: string) => void; onCancel: () => void }) {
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
      title={another ? t("documents.uploads.anotherPinTitle") : t("documents.uploads.retryPinTitle")}
      description={another ? t("documents.uploads.anotherPinDescription", { fileName }) : t("documents.uploads.retryPinDescription", { fileName })}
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
