import { Button, DescriptionList, Dialog, LoadingBlock, StatusMessage, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support/errorPanel";
import { documentPinStateKey, useDocumentPinApi, type DocumentPinStateResponse } from "../api/documentPinApi";
import { useText } from "../i18n";
import { PinCommandDialog, type PinCommand } from "./PinCommandDialog";
import { UnlockDocumentDialog } from "./UnlockDocumentDialog";

/**
 * BL-DOCSEC-01 DS-2b: the security panel of one document: its level, whether a PIN is required, what the caller's own access is (open,
 * locked, unlocked until, blocked, locked out), and, for the people who manage the PIN, the commands (protect, change, remove, readmit).
 * The state is read through the document's PIN-state endpoint; every command carries its registration revision. Remaining attempts are
 * never shown: the server never discloses them.
 */
export function DocumentSecurityDialog({ formRecordId, fileAttachmentId, fileName, onClose }: { formRecordId: string; fileAttachmentId: string; fileName: string; onClose: () => void }) {
  useFormatter();
  const t = useText();
  const pinApi = useDocumentPinApi();
  const [command, setCommand] = useState<PinCommand | null>(null);
  const [unlocking, setUnlocking] = useState(false);
  const [done, setDone] = useState<string | null>(null);
  const state = useQuery({ queryKey: documentPinStateKey(formRecordId, fileAttachmentId), queryFn: ({ signal }) => pinApi.state(formRecordId, fileAttachmentId, signal) });
  const data = state.data;
  return (
    <Dialog open onOpenChange={(open) => (open ? undefined : onClose())} title={t("documents.security.title", { fileName })} footer={<Button variant="secondary" onClick={onClose}>{t("documents.security.close")}</Button>}>
      {state.isPending ? <LoadingBlock label={t("documents.security.loading")} /> : null}
      {state.isError ? <ErrorPanel error={state.error} onRetry={() => void state.refetch()} /> : null}
      {done ? <StatusMessage tone="success" title={done} /> : null}
      {data ? (
        <div className="flex flex-col gap-3">
          <DescriptionList
            items={[
              { term: t("documents.security.termLevel"), detail: t(`documents.security.level.${data.documentSecurityLevel}`) },
              { term: t("documents.security.termPin"), detail: pinText(t, data) },
              { term: t("documents.security.termYourAccess"), detail: accessText(t, data) },
            ]}
          />
          {data.documentSecurityLevel === "Protected" && !data.canManagePin ? <p className="text-sm text-muted">{t("documents.security.readOnlyNote")}</p> : null}
          <div className="flex flex-wrap gap-2">
            {data.documentSecurityLevel === "Protected" && !data.callerBlocked && !data.callerLockedOutUntil && data.pinProtectionState === "Active" && !isUnlocked(data) ? (
              <Button size="sm" variant="secondary" onClick={() => setUnlocking(true)}>
                {t("documents.security.unlockNow")}
              </Button>
            ) : null}
            {data.canManagePin && data.documentSecurityLevel === "Secured" ? (
              <Button size="sm" variant="secondary" onClick={() => setCommand("protect")}>
                {t("documents.security.protect")}
              </Button>
            ) : null}
            {data.canManagePin && data.documentSecurityLevel === "Protected" ? (
              <>
                <Button size="sm" variant="secondary" onClick={() => setCommand("change")}>
                  {data.pinProtectionState === "PinResetRequired" ? t("documents.security.setNew") : t("documents.security.change")}
                </Button>
                <Button size="sm" variant="secondary" onClick={() => setCommand("readmit")}>
                  {t("documents.security.readmit")}
                </Button>
                <Button size="sm" variant="danger" onClick={() => setCommand("remove")}>
                  {t("documents.security.remove")}
                </Button>
              </>
            ) : null}
          </div>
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
