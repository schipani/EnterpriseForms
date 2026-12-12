import { Button, Dialog, LoadingBlock, SecurityIcons, StatusMessage, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { useId, useState, type ReactNode } from "react";
import { ErrorPanel } from "../../support/errorPanel";
import { documentPinStateKey, useDocumentPinApi, type DocumentPinStateResponse } from "../api/documentPinApi";
import { useText } from "../i18n";
import { PinCommandDialog, type PinCommand } from "./PinCommandDialog";
import { UnlockDocumentDialog } from "./UnlockDocumentDialog";

// UX modernization P0 (A8): the same glyphs from the shared icon sets of @enterpriseforms/ui, unchanged.
const KeyRound = SecurityIcons.key;
const LockKeyhole = SecurityIcons.pin;
const LockKeyholeOpen = SecurityIcons.unlocked;
const ShieldCheck = SecurityIcons.encrypted;
const UserRoundCheck = SecurityIcons.person;

/**
 * BL-DOCSEC-01 DS-2b: the security panel of one document: its level, whether a PIN is required, what the caller's own access is (open,
 * locked, unlocked until, blocked, locked out), and, for the people who manage the PIN, the commands (protect, change, remove, readmit).
 * The state is read through the document's PIN-state endpoint; every command carries its registration revision. Remaining attempts are
 * never shown: the server never discloses them.
 */
export function DocumentSecurityDialog({ formRecordId, fileAttachmentId, fileName, onClose, returnFocusTo }: { formRecordId: string; fileAttachmentId: string; fileName: string; onClose: () => void; returnFocusTo?: (() => HTMLElement | null) | undefined }) {
  useFormatter();
  const t = useText();
  const pinApi = useDocumentPinApi();
  const [command, setCommand] = useState<PinCommand | null>(null);
  const [unlocking, setUnlocking] = useState(false);
  const [done, setDone] = useState<string | null>(null);
  const state = useQuery({ queryKey: documentPinStateKey(formRecordId, fileAttachmentId), queryFn: ({ signal }) => pinApi.state(formRecordId, fileAttachmentId, signal) });
  const data = state.data;
  const headingId = useId();
  const isProtected = data?.documentSecurityLevel === "Protected";
  const unlocked = data ? isUnlocked(data) : false;
  const lockedOut = Boolean(data?.callerLockedOutUntil && Date.parse(data.callerLockedOutUntil) > Date.now());
  const canUnlock = Boolean(data && isProtected && !data.callerBlocked && !lockedOut && data.pinProtectionState === "Active" && !unlocked);
  const statusTitle = !data
    ? ""
    : !isProtected
      ? t("documents.security.statusSecured")
      : data.pinProtectionState === "PinResetRequired"
        ? t("documents.security.statusReset")
        : data.callerBlocked
          ? t("documents.security.statusBlocked")
          : lockedOut
            ? t("documents.security.statusLockedOut")
            : unlocked
              ? t("documents.security.statusUnlocked", { time: getActiveFormatter().instant(data.callerUnlockExpiresOn as string) })
              : t("documents.security.statusLocked");
  const StatusIcon = !isProtected ? ShieldCheck : unlocked ? LockKeyholeOpen : LockKeyhole;
  const row = (title: string, help: string, button: ReactNode) => (
    <li className="flex flex-wrap items-center justify-between gap-2 py-3">
      <span className="min-w-0 flex-1 basis-56">
        <span className="block font-medium">{title}</span>
        <span className="block text-sm text-muted">{help}</span>
      </span>
      {button}
    </li>
  );
  return (
    <Dialog open onOpenChange={(open) => (open ? undefined : onClose())} returnFocusTo={returnFocusTo} title={data && !isProtected ? t("documents.security.dialogTitleSecured") : t("documents.security.dialogTitle")} description={fileName} footer={<Button variant="secondary" onClick={onClose}>{t("documents.security.close")}</Button>}>
      {state.isPending ? <LoadingBlock label={t("documents.security.loading")} /> : null}
      {state.isError ? <ErrorPanel error={state.error} onRetry={() => void state.refetch()} /> : null}
      {done ? <StatusMessage tone="success" title={done} /> : null}
      {data ? (
        <div className="flex flex-col gap-5">
          <div className="flex items-start gap-3 rounded-control border border-line bg-page p-4">
            <StatusIcon aria-hidden="true" focusable="false" strokeWidth={1.75} className="mt-0.5 h-6 w-6 shrink-0" />
            <div className="min-w-0 flex-1">
              <p className="font-semibold">{statusTitle}</p>
              <p className="mt-0.5 text-sm text-muted">{isProtected ? t("documents.security.statusProtectedBody") : t("documents.security.statusSecuredBody")}</p>
              {isProtected && (data.callerBlocked || lockedOut || data.pinProtectionState === "PinResetRequired") ? <p className="mt-2 text-sm">{data.pinProtectionState === "PinResetRequired" ? pinText(t, data) : accessText(t, data)}</p> : null}
              {canUnlock ? (
                <div className="mt-3">
                  <Button icon={LockKeyholeOpen} onClick={() => setUnlocking(true)}>
                    {t("documents.security.unlockNow")}
                  </Button>
                </div>
              ) : null}
            </div>
          </div>
          {data.canManagePin ? (
            <section aria-labelledby={`${headingId}-manage`} className="flex flex-col gap-1">
              <h3 id={`${headingId}-manage`} className="text-sm font-semibold">
                {t("documents.security.manageHeading")}
              </h3>
              <ul className="flex flex-col divide-y divide-line">
                {isProtected ? (
                  <>
                    {row(
                      data.pinProtectionState === "PinResetRequired" ? t("documents.security.setNew") : t("documents.security.change"),
                      t("documents.security.changeHelp"),
                      <Button variant="secondary" size="sm" icon={KeyRound} onClick={() => setCommand("change")}>
                        {data.pinProtectionState === "PinResetRequired" ? t("documents.security.setNew") : t("documents.security.change")}
                      </Button>,
                    )}
                    {row(
                      t("documents.security.readmit"),
                      t("documents.security.readmitHelp"),
                      <Button variant="secondary" size="sm" icon={UserRoundCheck} onClick={() => setCommand("readmit")}>
                        {t("documents.security.readmit")}
                      </Button>,
                    )}
                  </>
                ) : (
                  row(
                    t("documents.security.protect"),
                    t("documents.security.protectHelp"),
                    <Button variant="secondary" size="sm" icon={LockKeyhole} onClick={() => setCommand("protect")}>
                      {t("documents.security.protect")}
                    </Button>,
                  )
                )}
              </ul>
            </section>
          ) : isProtected ? (
            <p className="text-sm text-muted">{t("documents.security.readOnlyNote")}</p>
          ) : null}
          {data.canManagePin && isProtected ? (
            <section aria-labelledby={`${headingId}-remove`} className="flex flex-col gap-2 rounded-control border border-[var(--ui-danger-border)] p-4">
              <h3 id={`${headingId}-remove`} className="text-sm font-semibold text-danger">
                {t("documents.security.removeHeading")}
              </h3>
              <p className="text-sm">{t("documents.security.removeHelp")}</p>
              <div>
                <Button variant="danger" size="sm" onClick={() => setCommand("remove")}>
                  {t("documents.security.remove")}
                </Button>
              </div>
            </section>
          ) : null}
        </div>
      ) : null}
      {command && data ? (
        <PinCommandDialog
          command={command}
          formRecordId={formRecordId}
          fileAttachmentId={fileAttachmentId}
          state={data}
          onClose={() => setCommand(null)}
          onDone={(message) => {
            setCommand(null);
            setDone(message);
          }}
        />
      ) : null}
      {unlocking ? <UnlockDocumentDialog formRecordId={formRecordId} fileAttachmentId={fileAttachmentId} fileName={fileName} onClose={() => setUnlocking(false)} /> : null}
    </Dialog>
  );
}

type Translate = ReturnType<typeof useText>;

const isUnlocked = (state: DocumentPinStateResponse) => Boolean(state.callerUnlockExpiresOn) && Date.parse(state.callerUnlockExpiresOn as string) > Date.now();

function pinText(t: Translate, state: DocumentPinStateResponse): string {
  if (state.documentSecurityLevel !== "Protected") {
    return t("documents.security.pinNone");
  }
  return state.pinProtectionState === "PinResetRequired" ? t("documents.security.pinResetRequired") : state.pinProtectionState === "Removed" ? t("documents.security.pinRemoved") : t("documents.security.pinActive");
}

function accessText(t: Translate, state: DocumentPinStateResponse): string {
  if (state.documentSecurityLevel !== "Protected") {
    return t("documents.security.accessOpen");
  }
  if (state.callerBlocked) {
    return t("documents.security.accessBlocked");
  }
  if (state.callerLockedOutUntil && Date.parse(state.callerLockedOutUntil) > Date.now()) {
    return t("documents.security.accessLockedOut", { time: getActiveFormatter().instant(state.callerLockedOutUntil) });
  }
  return isUnlocked(state) ? t("documents.security.accessUnlocked", { time: getActiveFormatter().instant(state.callerUnlockExpiresOn as string) }) : t("documents.security.accessLocked");
}
