import type { OwnerRecoveryNoticeCaseResponse } from "@enterpriseforms/api-client";
import { useApi } from "@enterpriseforms/app-runtime";
import { Button, Card, Checkbox, StatusMessage, TextArea, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";

export const ownerRecoveryNoticeKey = ["organization", "owner-recovery-notice"];

const REASON_MIN = 10;
const REASON_MAX = 500;

const names = (c: OwnerRecoveryNoticeCaseResponse, role: string) => c.subjects.filter((s) => s.role === role).map((s) => s.displayName);

/**
 * Owner recovery notice (C-105). Platform Operators can open a recovery case when an organization has lost its owners; the
 * Authority tells the organization's remaining owners and Security Administrators here, and an owner can object, which blocks
 * the recovery. The page renders nothing unless the server returns a case: callers who may not see it learn nothing. Names only;
 * never evidence summaries or record content. A confirmation appears only after the server has recorded the objection.
 */
export function OwnerRecoveryNotice() {
  const formatter = useFormatter();
  const t = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const notice = useQuery({ queryKey: ownerRecoveryNoticeKey, queryFn: ({ signal }) => api.organization.ownerRecoveryNotice(signal).then((r) => r.result) });
  const [objecting, setObjecting] = useState(false);
  const [reason, setReason] = useState("");
  const [stepUp, setStepUp] = useState(false);
  // The reference of the case this person objected to: the refreshed notice no longer has an open case, but the confirmation stays.
  const [confirmed, setConfirmed] = useState<string | null>(null);
  const objection = useMutation({
    mutationFn: (caseId: string) => api.organization.objectToOwnerRecovery(caseId, { reason: reason.trim(), useDevelopmentStepUp: stepUp }).then((r) => r.result),
    onSuccess: async (result, caseId) => {
      setConfirmed(notice.data?.case?.caseId === caseId ? notice.data.case.incidentReference : result.caseId);
      setObjecting(false);
      setReason("");
      setStepUp(false);
      await queryClient.invalidateQueries({ queryKey: ownerRecoveryNoticeKey });
    },
  });

  const data = notice.data;
  const recoveryCase = data?.case;
  if (confirmed !== null && !recoveryCase) {
    return (
      // A notice panel at the top of the Overview, kept as a bordered card on purpose so the recorded objection stands apart from the page sections (UX P1 G1).
      <Card variant="plain" title={t("organizations.recovery.case")} aria-label={t("organizations.recovery.case")} className="mb-6">
        <StatusMessage tone="success" title={t("organizations.recovery.objectionRecorded")}>
          {t("organizations.recovery.objectionRecordedWithCase", { reference: confirmed })}
        </StatusMessage>
      </Card>
    );
  }

  if (!recoveryCase || !data) {
    // Hidden entirely for everyone the server does not show a case to; a read failure must not reveal that a case exists either.
    return null;
  }

  const trimmed = reason.trim();
  const reasonError = reason.length > 0 && (trimmed.length < REASON_MIN || trimmed.length > REASON_MAX) ? t("organizations.recovery.reasonLength", { minimum: formatter.number(REASON_MIN), maximum: formatter.number(REASON_MAX) }) : undefined;
  const reasonValid = trimmed.length >= REASON_MIN && trimmed.length <= REASON_MAX;
  const replacements = names(recoveryCase, "Replacement");
  const unavailable = names(recoveryCase, "DeclaredUnavailable");
  // People's names are user data: each is bidi-isolated, never translated; only the separator and "None" are interface text.
  const nameList = (list: string[]) =>
    list.length > 0
      ? list.map((name, index) => (
          <span key={`${index}-${name}`}>
            {index > 0 ? ", " : null}
            <bdi dir="auto">{name}</bdi>
          </span>
        ))
      : t("organizations.recovery.none");

  return (
    <Card variant="form" title={t("organizations.recovery.caseInProgress")} aria-label={t("organizations.recovery.caseInProgress")} className="mb-6">
      <p className="m-0 text-body-copy">{t("organizations.recovery.intro")}</p>
      <dl className="m-0 grid grid-cols-[max-content_minmax(0,1fr)] gap-x-4 gap-y-1 text-body-copy">
        <dt className="text-muted">{t("organizations.recovery.reference")}</dt>
        <dd className="m-0 break-words">{recoveryCase.incidentReference}</dd>
        <dt className="text-muted">{t("organizations.recovery.justification")}</dt>
        <dd className="m-0 whitespace-pre-wrap break-words" dir="auto">
          {recoveryCase.justification}
        </dd>
        <dt className="text-muted">{t("organizations.recovery.waitingPeriodEnds")}</dt>
        <dd className="m-0">{formatter.instant(recoveryCase.waitingPeriodEndsOn)}</dd>
        <dt className="text-muted">{t("organizations.recovery.operatorApprovals")}</dt>
        <dd className="m-0">{t("organizations.recovery.approvalsCount", { recorded: formatter.number(Number(recoveryCase.approvalsRecorded)), required: formatter.number(Number(recoveryCase.approvalsRequired)) })}</dd>
        <dt className="text-muted">{t("organizations.recovery.proposedOwners")}</dt>
        <dd className="m-0 break-words">{nameList(replacements)}</dd>
        <dt className="text-muted">{t("organizations.recovery.unavailableOwners")}</dt>
        <dd className="m-0 break-words">{nameList(unavailable)}</dd>
      </dl>
      {confirmed !== null ? (
        <StatusMessage tone="success" title={t("organizations.recovery.objectionRecorded")}>
          {t("organizations.recovery.objectionRecordedBody")}
        </StatusMessage>
      ) : null}
      {confirmed !== null ? null : data.canObject ? (
        objecting ? (
          <form
            className="flex flex-col gap-3"
            noValidate
            onSubmit={(event) => {
              event.preventDefault();
              if (reasonValid && stepUp) {
                objection.mutate(recoveryCase.caseId);
              }
            }}
          >
            <TextArea
              label={t("organizations.recovery.reasonLabel")}
              required
              rows={3}
              value={reason}
              maxLength={REASON_MAX + 100}
              onChange={(event) => setReason(event.target.value)}
              error={reasonError}
              helpText={t("organizations.recovery.reasonHelp", { count: trimmed.length, maximum: formatter.number(REASON_MAX) })}
            />
            <Checkbox
              label={t("organizations.common.stepUp")}
              checked={stepUp}
              onCheckedChange={(checked) => setStepUp(checked === true)}
              helpText={t("organizations.common.stepUpHelp")}
            />
            {objection.isError ? <ErrorPanel error={objection.error} /> : null}
            <div className="flex flex-wrap gap-2">
              <Button type="submit" variant="danger" busy={objection.isPending} disabled={!reasonValid || !stepUp}>
                {t("organizations.recovery.record")}
              </Button>
              <Button
                type="button"
                variant="secondary"
                disabled={objection.isPending}
                onClick={() => {
                  setObjecting(false);
                  objection.reset();
                }}
              >
                {t("organizations.common.cancel")}
              </Button>
            </div>
          </form>
        ) : (
          <Button variant="danger" className="self-start" onClick={() => setObjecting(true)}>
            {t("organizations.recovery.object")}
          </Button>
        )
      ) : (
        <StatusMessage tone="info" title={t("organizations.recovery.unavailableTitle")}>
          {t("organizations.recovery.unavailableBody")}
        </StatusMessage>
      )}
    </Card>
  );
}
