import { Badge, Button, Card, Checkbox, DescriptionList, Dialog, LoadingBlock, Select, StatusMessage, TextArea, TextInput, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState, type FormEvent } from "react";
import { ErrorPanel } from "../../support";
import { UnlockRecordDialog } from "./UnlockRecordDialog";
import { UNLOCK_LIFETIME_CHOICES, recordSecurityQueryKey, useRecordSecurityApi, type ConfigureRecordChallengeRequest, type RecordChallengeAction } from "../api/recordSecurityApi";
import { useRecordSecurityPolicyApi, type RecordSecurityDetail } from "../api/recordSecurityPolicyApi";
import { useText } from "../i18n";
import {
  PASSPHRASE_MAXIMUM_LENGTH,
  PASSPHRASE_MINIMUM_LENGTH,
  RECORD_CHALLENGE_RECOVERY_CONFLICT,
  RECORD_CHALLENGE_RECOVERY_NOT_ALLOWED,
  RECORD_CHALLENGE_SECRET_INVALID,
  RECORD_CHALLENGE_UNLOCK_REQUIRED,
  RECORD_CHALLENGE_VERSION_CONFLICT,
  errorCodeOf,
  passphraseLength,
  passphraseMeetsRule,
  refreshRecordContent,
} from "./recordChallenge";

type SecurityCommand = RecordChallengeAction | "RevokeUnlocks" | "RecoveryRotate";

const DEFAULT_LIFETIME_MINUTES = 15;

/**
 * PG-024 (minimal, Phase C15; CLAUDE.md §4C.5, §4C.8): the record's passphrase challenge in its Access tab. Everyone who can see the
 * record sees whether a passphrase is required, how long an unlock lasts and their own unlock; the record owner (the server's
 * `canManageChallenge`) may enable, change or disable it and end every unlock. Each command needs the step-up, carries a fresh
 * Idempotency-Key and the policy version it was decided on, and ends the record's current unlocks, so the record's cached content is
 * fetched again afterwards (the owner, too, then unlocks with the passphrase). The server decides everything.
 *
 * `managersOnly` (the record's locked state): the card shows only once the server says the caller may manage the challenge, so the
 * owner can change or disable the passphrase, or end every unlock, without unlocking the record first; others see nothing extra.
 *
 * `isProtectedByAncestor`: the record has no passphrase of its own, but a record it belongs to has one; a short line says so (the
 * record is then unlocked with that passphrase, from this record), next to the owner's option to add the record's own passphrase.
 */
export function RecordSecurityCard({ formRecordId, managersOnly = false }: { formRecordId: string; managersOnly?: boolean }) {
  useFormatter();
  const t = useText();
  const securityApi = useRecordSecurityApi();
  const security = useQuery({ queryKey: recordSecurityQueryKey(formRecordId), queryFn: ({ signal }) => securityApi.get(formRecordId, signal), retry: false });
  const policyApi = useRecordSecurityPolicyApi();
  const queryClient = useQueryClient();
  const [command, setCommand] = useState<SecurityCommand | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [recoveryOpen, setRecoveryOpen] = useState(false);
  const [unlockOpen, setUnlockOpen] = useState(false);
  const [withdrawError, setWithdrawError] = useState<unknown>(null);
  const [withdrawing, setWithdrawing] = useState(false);
  const state = security.data as RecordSecurityDetail | undefined; // narrows the generated string enumerations
  const required = state?.effectiveChallengeRequirement === "Required";
  // Review m-12: changing or removing the passphrase needs the caller's unlock of THIS record's own passphrase (OD-AI-4), which the server
  // reports as callerOwnUnlockExpiresOn; a server without it reports only the whole-chain unlock, used as before.
  const ownUnlockExpiresOn = state?.callerOwnUnlockExpiresOn !== undefined ? state.callerOwnUnlockExpiresOn : state?.callerUnlockExpiresOn;
  const unlocked = Boolean(ownUnlockExpiresOn && Date.parse(ownUnlockExpiresOn) > Date.now());
  const recovery = state?.recoveryRequest ?? null;
  const recoveryOpenState = recovery?.recoveryStatusName === "Requested" || recovery?.recoveryStatusName === "Approved";
  const approvedRecovery = recovery?.recoveryStatusName === "Approved" && recovery.isCallerRequester ? recovery : null;
  const withdraw = async () => {
    if (!recovery) {
      return;
    }
    setWithdrawing(true);
    setWithdrawError(null);
    try {
      await policyApi.decideRecovery(recovery.recordChallengeRecoveryRequestId, "withdraw", true);
      setNotice(t("sharing.security.recoveryWithdrawn"));
      await queryClient.invalidateQueries({ queryKey: recordSecurityQueryKey(formRecordId) });
    } catch (failure) {
      setWithdrawError(failure);
    } finally {
      setWithdrawing(false);
    }
  };
  const instant = (value: string) => getActiveFormatter().instant(value);
  const lockedOutUntil = state?.callerLockedOutUntil && Date.parse(state.callerLockedOutUntil) > Date.now() ? state.callerLockedOutUntil : null;
  if (managersOnly && !state?.canManageChallenge) {
    return null;
  }

  return (
    <Card
      title={t("sharing.security.title")}
      aria-label={t("sharing.security.title")}
      actions={
        <Button size="sm" variant="secondary" busy={security.isFetching} onClick={() => void security.refetch()}>
          {t("sharing.common.refresh")}
        </Button>
      }
    >
      {notice ? (
        <StatusMessage tone="success" title={notice} actions={<Button size="sm" variant="ghost" onClick={() => setNotice(null)}>{t("sharing.common.dismiss")}</Button>} />
      ) : null}
      {security.isPending ? <LoadingBlock label={t("sharing.security.loading")} /> : null}
      {security.isError ? <ErrorPanel error={security.error} onRetry={() => void security.refetch()} /> : null}
      {state ? (
        <>
          <DescriptionList
            items={[
              { term: t("sharing.security.termChallenge"), detail: <>{state.isChallengeEnabled ? t("sharing.security.challengeOn") : t("sharing.security.challengeOff")}{required ? <> <Badge tone="warning">{t("sharing.security.badgeRequired")}</Badge></> : null}</> },
              ...(state.isChallengeEnabled && state.unlockLifetimeMinutes ? [{ term: t("sharing.security.termLifetime"), detail: t("sharing.security.lifetimeMinutes", { count: Number(state.unlockLifetimeMinutes) }) }] : []),
              ...(state.isChallengeEnabled || state.isProtectedByAncestor
                ? [{ term: t("sharing.security.termYourUnlock"), detail: state.callerUnlockExpiresOn ? t("sharing.security.yourUnlockUntil", { time: instant(state.callerUnlockExpiresOn) }) : t("sharing.security.yourUnlockNone") }]
                : []),
            ]}
          />
          {state.isProtectedByAncestor ? <StatusMessage tone="info" title={t("sharing.security.protectedByAncestor")} /> : null}
          {lockedOutUntil ? <StatusMessage tone="warning" title={t("sharing.security.lockedOutUntil", { time: instant(lockedOutUntil) })} /> : null}
          <p className="text-sm text-muted">{t("sharing.security.explanation")}</p>
          {state.isSetupRequired && state.canManageChallenge ? (
            <StatusMessage tone="warning" title={t("sharing.security.setupRequiredTitle")} actions={<Button size="sm" onClick={() => setCommand("Enable")}>{t("sharing.security.setupNow")}</Button>}>
              <p>{t("sharing.security.setupRequiredBody")}</p>
            </StatusMessage>
          ) : null}
          {state.isSetupRequired && !state.canManageChallenge ? <StatusMessage tone="info" title={t("sharing.security.setupOthers")} /> : null}
          {required && state.isChallengeEnabled ? <p className="text-sm text-muted">{t("sharing.security.requiredNote")}</p> : null}
          {state.isChallengeEnabled && state.canManageChallenge && !unlocked && !approvedRecovery ? <p className="text-sm text-muted">{t("sharing.security.unlockToManage")}</p> : null}
          {recovery ? <StatusMessage tone={recovery.recoveryStatusName === "Approved" ? "success" : "info"} title={t(`sharing.security.recoveryStatus.${recovery.recoveryStatusName}`, { time: instant(recovery.recoveryCompletionDeadline ?? recovery.recoveryRequestExpiresOn) })} /> : null}
          {withdrawError ? <ErrorPanel error={withdrawError} /> : null}
          {state.canManageChallenge ? (
            <div className="flex flex-wrap gap-2">
              {state.isChallengeEnabled ? (
                <>
                  {unlocked ? <Button size="sm" variant="secondary" onClick={() => setCommand("Rotate")}>{t("sharing.security.rotate")}</Button> : <Button size="sm" variant="secondary" onClick={() => setUnlockOpen(true)}>{t("sharing.security.unlockToManageAction")}</Button>}
                  <Button size="sm" variant="secondary" onClick={() => setCommand("RevokeUnlocks")}>{t("sharing.security.revokeUnlocks")}</Button>
                  {unlocked && !required ? <Button size="sm" variant="danger" onClick={() => setCommand("Disable")}>{t("sharing.security.disable")}</Button> : null}
                  {approvedRecovery ? <Button size="sm" onClick={() => setCommand("RecoveryRotate")}>{t("sharing.security.recoveryRotate")}</Button> : null}
                  {recovery?.recoveryStatusName === "Requested" && recovery.isCallerRequester ? (
                    <Button size="sm" variant="secondary" busy={withdrawing} onClick={() => void withdraw()}>{t("sharing.security.recoveryWithdraw")}</Button>
                  ) : null}
                  {!recoveryOpenState ? <Button size="sm" variant="ghost" onClick={() => setRecoveryOpen(true)}>{t("sharing.security.recoveryAction")}</Button> : null}
                </>
              ) : state.isSetupRequired ? null : (
                <Button size="sm" onClick={() => setCommand("Enable")}>{t("sharing.security.enable")}</Button>
              )}
            </div>
          ) : (
            <p className="text-sm text-muted">{t("sharing.security.readOnlyNote")}</p>
          )}
        </>
      ) : null}
      {unlockOpen ? <UnlockRecordDialog formRecordId={formRecordId} onClose={() => setUnlockOpen(false)} onUnlocked={() => void security.refetch()} /> : null}
      {recoveryOpen ? (
        <RecoveryRequestDialog
          formRecordId={formRecordId}
          onClose={() => setRecoveryOpen(false)}
          onDone={() => {
            setRecoveryOpen(false);
            setNotice(t("sharing.security.recoverySent"));
            void security.refetch();
          }}
        />
      ) : null}
      {command && state ? (
        <ChallengeCommandDialog
          formRecordId={formRecordId}
          command={command}
          state={state}
          onClose={() => setCommand(null)}
          onDone={(message) => {
            setCommand(null);
            setNotice(message);
          }}
        />
      ) : null}
    </Card>
  );
}

/**
 * One owner command. The passphrase and its confirmation live only in this dialog's state; both are cleared when the command is sent
 * (before the answer) and on close. The call is a plain async request, not a TanStack mutation, so no secret is kept as a variable.
 */
function ChallengeCommandDialog({ formRecordId, command, state, onClose, onDone }: { formRecordId: string; command: SecurityCommand; state: RecordSecurityDetail; onClose: () => void; onDone: (message: string) => void }) {
  const t = useText();
  const securityApi = useRecordSecurityApi();
  const queryClient = useQueryClient();
  const needsSecret = command === "Enable" || command === "Rotate" || command === "RecoveryRotate";
  const [secret, setSecret] = useState("");
  const [confirmation, setConfirmation] = useState("");
  const [lifetime, setLifetime] = useState(String(state.unlockLifetimeMinutes && UNLOCK_LIFETIME_CHOICES.some((minutes) => minutes === state.unlockLifetimeMinutes) ? state.unlockLifetimeMinutes : DEFAULT_LIFETIME_MINUTES));
  const [stepUp, setStepUp] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [secretRejected, setSecretRejected] = useState(false);
  const [conflict, setConflict] = useState(false);
  const [unlockNeeded, setUnlockNeeded] = useState(false);
  const [recoveryRejected, setRecoveryRejected] = useState(false);

  const length = passphraseLength(secret);
  const tooLong = length > PASSPHRASE_MAXIMUM_LENGTH;
  const mismatch = confirmation.length > 0 && confirmation !== secret;
  const secretValid = !needsSecret || (passphraseMeetsRule(secret) && confirmation === secret);
  const texts = {
    Enable: { title: t("sharing.security.enableTitle"), description: t("sharing.security.enableDescription"), confirm: t("sharing.security.confirmEnable"), done: t("sharing.security.doneEnabled") },
    RecoveryRotate: { title: t("sharing.security.recoveryRotate"), description: t("sharing.security.rotateRecoveryDescription"), confirm: t("sharing.security.confirmRotate"), done: t("sharing.security.doneRotated") },
    Rotate: { title: t("sharing.security.rotateTitle"), description: t("sharing.security.rotateDescription"), confirm: t("sharing.security.confirmRotate"), done: t("sharing.security.doneRotated") },
    Disable: { title: t("sharing.security.disableTitle"), description: t("sharing.security.disableDescription"), confirm: t("sharing.security.confirmDisable"), done: t("sharing.security.doneDisabled") },
    RevokeUnlocks: { title: t("sharing.security.revokeTitle"), description: t("sharing.security.revokeDescription"), confirm: t("sharing.security.confirmRevoke"), done: t("sharing.security.doneRevoked") },
  }[command];

  const close = () => {
    setSecret("");
    setConfirmation("");
    onClose();
  };

  const submit = async (event?: FormEvent) => {
    event?.preventDefault();
    if (busy || !stepUp || !secretValid) {
      return;
    }
    const challengeSecret = secret;
    setSecret("");
    setConfirmation("");
    setBusy(true);
    setError(null);
    setSecretRejected(false);
    setConflict(false);
    setUnlockNeeded(false);
    setRecoveryRejected(false);
    try {
      const next =
        command === "RevokeUnlocks"
          ? await securityApi.revokeUnlocks(formRecordId, true)
          : await securityApi.configureChallenge(formRecordId, {
              challengeAction: command === "RecoveryRotate" ? "Rotate" : command,
              ...(command === "RecoveryRotate" && state.recoveryRequest ? { recoveryRequestId: state.recoveryRequest.recordChallengeRecoveryRequestId } : {}),
              ...(needsSecret ? { challengeSecret, unlockLifetimeMinutes: Number(lifetime) } : {}),
              expectedChallengePolicyVersion: state.challengePolicyVersion,
              useDevelopmentStepUp: true,
            } as ConfigureRecordChallengeRequest);
      queryClient.setQueryData(recordSecurityQueryKey(formRecordId), next);
      onDone(texts.done);
      // Every command ends the record's unlocks: drop what this tab shows of the record and fetch it again through the gate.
      await refreshRecordContent(queryClient, formRecordId);
    } catch (failure) {
      const code = errorCodeOf(failure);
      if (code === RECORD_CHALLENGE_SECRET_INVALID) {
        setSecretRejected(true);
      } else if (code === RECORD_CHALLENGE_UNLOCK_REQUIRED) {
        setUnlockNeeded(true);
        await queryClient.invalidateQueries({ queryKey: recordSecurityQueryKey(formRecordId) });
      } else if (code === RECORD_CHALLENGE_RECOVERY_CONFLICT || code === RECORD_CHALLENGE_RECOVERY_NOT_ALLOWED) {
        setRecoveryRejected(true);
        await queryClient.invalidateQueries({ queryKey: recordSecurityQueryKey(formRecordId) });
      } else if (code === RECORD_CHALLENGE_VERSION_CONFLICT) {
        setConflict(true);
        await queryClient.invalidateQueries({ queryKey: recordSecurityQueryKey(formRecordId) });
      } else {
        setError(failure);
      }
    } finally {
      setBusy(false);
    }
  };

  const formId = `record-security-${command}-${formRecordId}`;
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
            {t("sharing.common.cancel")}
          </Button>
          <Button type="submit" form={formId} variant={command === "Disable" ? "danger" : "primary"} busy={busy} disabled={!stepUp || !secretValid || conflict}>
            {texts.confirm}
          </Button>
        </>
      }
    >
      <form id={formId} className="flex flex-col gap-3" onSubmit={(event) => void submit(event)} autoComplete="off">
        {needsSecret ? (
          <>
            <TextInput
              label={t("sharing.security.newPassphraseLabel")}
              type="password"
              autoComplete="off"
              autoCapitalize="off"
              autoCorrect="off"
              spellCheck={false}
              required
              value={secret}
              onChange={(event) => setSecret(event.target.value)}
              helpText={tooLong ? t("sharing.security.ruleTooLong", { maximum: PASSPHRASE_MAXIMUM_LENGTH }) : t("sharing.security.ruleHint", { count: length, minimum: PASSPHRASE_MINIMUM_LENGTH })}
              error={secretRejected ? t("sharing.security.secretInvalid") : undefined}
            />
            <TextInput
              label={t("sharing.security.confirmPassphraseLabel")}
              type="password"
              autoComplete="off"
              autoCapitalize="off"
              autoCorrect="off"
              spellCheck={false}
              required
              value={confirmation}
              onChange={(event) => setConfirmation(event.target.value)}
              error={mismatch ? t("sharing.security.mismatch") : undefined}
            />
            <Select
              label={t("sharing.security.lifetimeLabel")}
              required
              value={lifetime}
              onValueChange={setLifetime}
              options={UNLOCK_LIFETIME_CHOICES.map((minutes) => ({ value: String(minutes), label: t("sharing.security.lifetimeMinutes", { count: minutes }) }))}
            />
          </>
        ) : null}
        <Checkbox label={t("sharing.stepUp.label")} checked={stepUp} onCheckedChange={(checked) => setStepUp(checked === true)} helpText={t("sharing.stepUp.helpChallenge")} />
        {conflict ? <StatusMessage tone="warning" title={t("sharing.security.conflict")} /> : null}
        {unlockNeeded ? <StatusMessage tone="warning" title={t("sharing.security.unlockRequired")} /> : null}
        {recoveryRejected ? <StatusMessage tone="warning" title={t("sharing.security.recoveryConflict")} /> : null}
        {error ? <ErrorPanel error={error} /> : null}
      </form>
    </Dialog>
  );
}

/**
 * The lost-passphrase recovery request (dual control, CLAUDE.md §4C.5): a reason of 10 to 500 characters. No passphrase is involved; an
 * organization owner or security administrator other than the requester decides, and never sees record content.
 */
function RecoveryRequestDialog({ formRecordId, onClose, onDone }: { formRecordId: string; onClose: () => void; onDone: () => void }) {
  const t = useText();
  const policyApi = useRecordSecurityPolicyApi();
  const queryClient = useQueryClient();
  const [reason, setReason] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [conflict, setConflict] = useState(false);
  const length = [...reason.trim()].length;
  const valid = length >= 10 && length <= 500;
  const formId = `record-recovery-${formRecordId}`;
  const submit = async (event?: FormEvent) => {
    event?.preventDefault();
    if (busy || !valid) {
      return;
    }
    setBusy(true);
    setError(null);
    setConflict(false);
    try {
      await policyApi.requestRecovery(formRecordId, reason.trim());
      onDone();
    } catch (failure) {
      if (errorCodeOf(failure) === RECORD_CHALLENGE_RECOVERY_CONFLICT) {
        setConflict(true);
        await queryClient.invalidateQueries({ queryKey: recordSecurityQueryKey(formRecordId) });
      } else {
        setError(failure);
      }
    } finally {
      setBusy(false);
    }
  };
  return (
    <Dialog
      open
      onOpenChange={(next) => (next ? undefined : onClose())}
      title={t("sharing.security.recoveryTitle")}
      description={t("sharing.security.recoveryDescription")}
      locked={busy}
      footer={
        <>
          <Button variant="secondary" onClick={onClose} disabled={busy}>
            {t("sharing.common.cancel")}
          </Button>
          <Button type="submit" form={formId} busy={busy} disabled={!valid || conflict}>
            {t("sharing.security.recoveryConfirm")}
          </Button>
        </>
      }
    >
      <form id={formId} className="flex flex-col gap-3" onSubmit={(event) => void submit(event)}>
        <TextArea label={t("sharing.security.recoveryReasonLabel")} required rows={4} maxLength={500} value={reason} onChange={(event) => setReason(event.target.value)} helpText={t("sharing.security.recoveryReasonHelp", { count: length })} />
        {conflict ? <StatusMessage tone="warning" title={t("sharing.security.recoveryConflict")} /> : null}
        {error ? <ErrorPanel error={error} /> : null}
      </form>
    </Dialog>
  );
}
