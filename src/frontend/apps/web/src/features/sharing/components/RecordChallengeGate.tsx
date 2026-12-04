import { Badge, Button, StatusMessage, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useParams } from "@tanstack/react-router";
import { useEffect, useState, type ReactNode } from "react";
import { recordSecurityQueryKey, useRecordSecurityApi } from "../api/recordSecurityApi";
import { useText } from "../i18n";
import { isRecordChallengeRequired, isRecordSetupRequired, scheduleUnlockExpiry, wasUnlockExpired } from "./recordChallenge";
import { RecordSecurityCard } from "./RecordSecurityCard";
import { UnlockRecordDialog } from "./UnlockRecordDialog";

/**
 * Phase C15 (CLAUDE.md §4C.5): the locked state of a record whose content the server refused with RECORD_CHALLENGE_REQUIRED. The record
 * is discoverable (the caller may know it exists), but its content stays withheld until the caller unlocks it with the passphrase. The
 * record's owner also gets the record security section here, to change or disable the passphrase or end every unlock while locked.
 */
export function RecordLockedPanel({ formRecordId }: { formRecordId: string }) {
  const t = useText();
  const [open, setOpen] = useState(false);
  const expired = wasUnlockExpired(formRecordId);
  return (
    <>
      <StatusMessage
        tone="info"
        title={expired ? t("sharing.challenge.expiredTitle") : t("sharing.challenge.lockedTitle")}
        actions={
          <Button size="sm" onClick={() => setOpen(true)}>
            {t("sharing.challenge.unlockAction")}
          </Button>
        }
      >
        <p>{expired ? t("sharing.challenge.expiredBody") : t("sharing.challenge.lockedBody")}</p>
      </StatusMessage>
      {open ? <UnlockRecordDialog formRecordId={formRecordId} onClose={() => setOpen(false)} /> : null}
      <RecordSecurityCard formRecordId={formRecordId} managersOnly />
    </>
  );
}

/**
 * The one interception point of the challenge (installed by the app shell around the router, used by the shared `ErrorPanel`): every
 * record workspace view (record page, editor, versions, history, activity, documents, sharing) shows its failures through `ErrorPanel`,
 * and the record is the route's `formRecordId`. A RECORD_CHALLENGE_REQUIRED failure there becomes the locked state with the unlock
 * action; anything else keeps the ordinary error presentation (`fallback`).
 */
export function RecordChallengeErrorInterceptor({ error, fallback }: { error: unknown; onRetry?: (() => void) | undefined; fallback: ReactNode }) {
  const params = useParams({ strict: false }) as { formRecordId?: string };
  if (!params.formRecordId) {
    return <>{fallback}</>;
  }
  if (isRecordSetupRequired(error)) {
    return <RecordSetupRequiredPanel formRecordId={params.formRecordId} />;
  }
  if (!isRecordChallengeRequired(error)) {
    return <>{fallback}</>;
  }
  return <RecordLockedPanel formRecordId={params.formRecordId} />;
}

/**
 * RECORD_CHALLENGE_SETUP_REQUIRED: the form or organization requires a passphrase and none is set. The explanation is for everyone; the
 * record security card (shown only to a person who may manage the challenge) carries the "Set a passphrase now" action.
 */
export function RecordSetupRequiredPanel({ formRecordId }: { formRecordId: string }) {
  const t = useText();
  return (
    <>
      <StatusMessage tone="info" title={t("sharing.challenge.setupRequiredTitle")}>
        <p>{t("sharing.challenge.setupRequiredBody")}</p>
      </StatusMessage>
      <RecordSecurityCard formRecordId={formRecordId} managersOnly />
    </>
  );
}

/**
 * The record's passphrase protection as a summary badge (shown when the record's own challenge is enabled, or a record it belongs to
 * protects it). Reading the security state also
 * schedules the purge of the record's cached content at the caller's unlock expiry, so an unlock that outlives a page reload still ends
 * on time in this tab. A failure (for example an older server) shows nothing: the server's content gate decides regardless.
 */
export function RecordChallengeStatus({ formRecordId }: { formRecordId: string }) {
  useFormatter();
  const t = useText();
  const securityApi = useRecordSecurityApi();
  const queryClient = useQueryClient();
  const security = useQuery({ queryKey: recordSecurityQueryKey(formRecordId), queryFn: ({ signal }) => securityApi.get(formRecordId, signal), retry: false });
  const unlockExpiresOn = security.data?.callerUnlockExpiresOn ?? null;
  useEffect(() => {
    if (unlockExpiresOn) {
      scheduleUnlockExpiry(queryClient, formRecordId, unlockExpiresOn);
    }
  }, [queryClient, formRecordId, unlockExpiresOn]);
  if (!security.data?.isChallengeEnabled && !security.data?.isProtectedByAncestor) {
    return null;
  }
  return (
    <>
      <Badge tone="info">{t("sharing.challenge.badgeProtected")}</Badge>
      {unlockExpiresOn ? <Badge tone="neutral">{t("sharing.challenge.badgeUnlockedUntil", { time: getActiveFormatter().instant(unlockExpiresOn) })}</Badge> : null}
    </>
  );
}
