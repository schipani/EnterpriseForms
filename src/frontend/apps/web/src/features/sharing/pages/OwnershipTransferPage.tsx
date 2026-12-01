import { useApi } from "@enterpriseforms/app-runtime";
import type { TransferOwnershipRequest } from "@enterpriseforms/api-client";
import { Badge, Button, buttonClass, Card, Checkbox, LoadingBlock, PageHeader, Select, StatusMessage, TextArea, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useParams } from "@tanstack/react-router";
import { useRef, useState } from "react";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";
import { FormName } from "../i18n/formName";
import { newTransferIdempotencyKey, submitUntilEffective } from "./ownershipTransferReplay";

/**
 * PG-053 Ownership transfer workflow (C10 M3, WP-0 Section 3.7): the owner (or a Security Administrator's audited override) moves the
 * record to another person with a reason and a fresh step-up; the authorization authority decides and records it. Shares the former
 * owner granted stay; the former owner keeps only access granted to them separately. The page shows the command's real state: a
 * transfer awaiting projection is pending, not done. The ownership history comes from the authority.
 */
export function OwnershipTransferPage() {
  useFormatter();
  const t = useText();
  const { formRecordId } = useParams({ from: "/app/records/$formRecordId/ownership" });
  const api = useApi();
  const queryClient = useQueryClient();
  const projection = useQuery({ queryKey: ["ownership", "projection", formRecordId], queryFn: ({ signal }) => api.records.projection(formRecordId, signal).then((r) => r.result), refetchOnMount: "always" });
  const users = useQuery({ queryKey: ["users"], queryFn: ({ signal }) => api.organization.users(signal).then((r) => r.result) });
  const history = useQuery({ queryKey: ["ownership", "history", formRecordId], queryFn: ({ signal }) => api.shares.ownershipHistory(formRecordId, signal).then((r) => r.result), enabled: projection.data?.permissions.canTransferOwnership === true });
  const [newOwner, setNewOwner] = useState<string | undefined>(undefined);
  const [reason, setReason] = useState("");
  const [stepUp, setStepUp] = useState(false);
  // C10 review F4: a transfer still pending after the bounded replays keeps its request and idempotency key, so "Check again" replays the
  // same command (never a second one) and the projection is recorded once it is in effect.
  const pendingAttempt = useRef<{ key: string; request: TransferOwnershipRequest } | null>(null);
  const transfer = useMutation({
    mutationFn: async () => {
      const attempt = pendingAttempt.current ?? {
        key: newTransferIdempotencyKey(),
        request: { newOwnerUserId: newOwner ?? null, newOwnerTeamId: null, transferReason: reason.trim(), useDevelopmentStepUp: stepUp },
      };
      const result = await submitUntilEffective((key) => api.shares.transferOwnership(formRecordId, attempt.request, key).then((r) => r.result), attempt.key);
      pendingAttempt.current = result.command.effective ? null : attempt;
      return result;
    },
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ["ownership", "history", formRecordId] });
    },
  });
  const back = (
    <Link to="/app/records/$formRecordId" params={{ formRecordId }} search={{ tab: "sharing" }} className={buttonClass("secondary")}>
      {t("sharing.common.backToRecord")}
    </Link>
  );

  if (projection.isPending) {
    return <LoadingBlock label={t("sharing.transfer.verifying")} />;
  }

  if (projection.isError) {
    return (
      <>
        <PageHeader title={t("sharing.transfer.title")} actions={back} />
        <ErrorPanel error={projection.error} onRetry={() => void projection.refetch()} />
      </>
    );
  }

  if (!projection.data.permissions.canTransferOwnership) {
    return (
      <>
        <PageHeader title={t("sharing.transfer.title")} actions={back} />
        <StatusMessage tone="info" title={t("sharing.transfer.cannotTitle")}>
          {t("sharing.transfer.cannotBody")}
        </StatusMessage>
      </>
    );
  }

  const outcome = transfer.data?.command;
  const formatter = getActiveFormatter();
  return (
    <>
      <PageHeader title={t("sharing.transfer.title")} lead={projection.data.formDefinitionName ? <FormName name={projection.data.formDefinitionName} sourceLanguage={projection.data.formNameSourceLanguage} translations={projection.data.formNameTranslations} /> : undefined} actions={back} />
      <div className="flex flex-col gap-4">
        <Card title={t("sharing.transfer.newOwner")}>
          <div className="flex flex-col gap-3">
            {users.isPending ? <LoadingBlock label={t("sharing.common.loadingPeople")} /> : null}
            {users.isError ? <ErrorPanel error={users.error} onRetry={() => void users.refetch()} /> : null}
            {users.data ? <Select label={t("sharing.common.person")} required value={newOwner} placeholder={t("sharing.common.choosePerson")} options={users.data.map((user) => ({ value: user.userId, label: user.displayName }))} onValueChange={setNewOwner} /> : null}
            <TextArea label={t("sharing.common.reason")} required value={reason} maxLength={1000} helpText={t("sharing.transfer.reasonHelp")} onChange={(event) => setReason(event.target.value)} />
            <Checkbox
              label={t("sharing.stepUp.label")}
              checked={stepUp}
              onCheckedChange={(checked) => setStepUp(checked === true)}
              helpText={t("sharing.stepUp.helpTransfer")}
            />
            <StatusMessage tone="info" title={t("sharing.transfer.whatChangesTitle")}>
              {t("sharing.transfer.whatChangesBody")}
            </StatusMessage>
            <div>
              <Button busy={transfer.isPending} disabled={outcome?.effective === true || (outcome === undefined && (!newOwner || reason.trim().length < 3 || !stepUp))} onClick={() => transfer.mutate()}>
                {outcome && !outcome.effective ? t("sharing.transfer.checkAgain") : t("sharing.transfer.submit")}
              </Button>
            </div>
            {outcome ? (
              outcome.effective ? (
                <StatusMessage tone="success" title={t("sharing.transfer.doneTitle")} />
              ) : (
                <StatusMessage tone="info" title={t("sharing.transfer.recordedTitle")}>
                  {t("sharing.transfer.recordedBody")}
                </StatusMessage>
              )
            ) : null}
            {transfer.isError ? <ErrorPanel error={transfer.error} /> : null}
          </div>
        </Card>
        <Card
          title={t("sharing.transfer.historyTitle")}
          actions={
            <Button size="sm" variant="secondary" busy={history.isFetching} onClick={() => void history.refetch()}>
              {t("sharing.common.refresh")}
            </Button>
          }
        >
          {history.isPending ? <LoadingBlock label={t("sharing.transfer.loadingHistory")} /> : null}
          {history.isError ? <ErrorPanel error={history.error} onRetry={() => void history.refetch()} /> : null}
          {history.data ? (
            history.data.items.length === 0 ? (
              <p className="text-sm text-muted">{t("sharing.transfer.historyEmpty")}</p>
            ) : (
              <ol className="flex flex-col gap-2" aria-label={t("sharing.transfer.historyListLabel")}>
                {history.data.items.map((item) => (
                  <li key={item.securityCommandId} className="flex flex-wrap items-center gap-2 text-sm">
                    <span>{formatter.instant(item.occurredOn)}</span>
                    <Badge tone={item.commandState === "Effective" ? "success" : "warning"}>{item.commandState === "Effective" ? t("sharing.common.inEffect") : t("sharing.common.pending")}</Badge>
                    {item.changes.map((change, index) => {
                      const name = change.subjectDisplayName ?? change.subjectId ?? t("sharing.transfer.unknownSubject");
                      return <span key={index}>{change.changeKind === "OwnerAdded" ? t("sharing.transfer.newOwnerChange", { name }) : t("sharing.transfer.previousOwnerChange", { name })}</span>;
                    })}
                  </li>
                ))}
              </ol>
            )
          ) : null}
        </Card>
      </div>
    </>
  );
}
