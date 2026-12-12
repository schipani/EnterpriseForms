import { useSession } from "@enterpriseforms/app-runtime";
import { Button, Checkbox, DataTable, Dialog, EmptyState, LoadingBlock, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { RECORD_CHALLENGE_RECOVERY_CONFLICT, RECORD_CHALLENGE_RECOVERY_NOT_ALLOWED, recordChallengeErrorCode, recoveryRequestsQueryKey, useRecordSecurityPolicyApi, type RecoveryRequestListItem } from "../../sharing";
import { OrganizationLayout } from "../components/OrganizationLayout";
import { useText } from "../i18n";

/**
 * Passphrase recovery requests (C15 outstanding, CLAUDE.md §4C.5 dual control): the open requests of the organization, decided by an
 * organization owner or Security Administrator other than the requester, with step-up. The page shows the record id, the requester,
 * the reason and the times only: never record content. Every request and decision is authorized again by the server.
 */
export function PassphraseRecoveryPage() {
  const t = useText();
  const formatter = useFormatter();
  const session = useSession();
  const api = useRecordSecurityPolicyApi();
  const queryClient = useQueryClient();
  const allowed = session.hasCapability("organization.manage") || session.hasCapability("security.administer");
  const requests = useQuery({ queryKey: recoveryRequestsQueryKey, queryFn: ({ signal }) => api.listRecoveryRequests(signal), enabled: allowed, retry: false });
  const [decision, setDecision] = useState<{ item: RecoveryRequestListItem; kind: "approve" | "reject" } | null>(null);
  const [stepUp, setStepUp] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [problemText, setProblemText] = useState<string | null>(null);

  const close = () => {
    setDecision(null);
    setStepUp(false);
    setError(null);
    setProblemText(null);
  };
  const decide = async () => {
    if (!decision || !stepUp || busy) {
      return;
    }
    setBusy(true);
    setError(null);
    setProblemText(null);
    try {
      await api.decideRecovery(decision.item.recordChallengeRecoveryRequestId, decision.kind, true);
      setNotice(decision.kind === "approve" ? t("organizations.recovery.approved") : t("organizations.recovery.rejected"));
      close();
      await queryClient.invalidateQueries({ queryKey: recoveryRequestsQueryKey });
    } catch (failure) {
      const code = recordChallengeErrorCode(failure);
      if (code === RECORD_CHALLENGE_RECOVERY_NOT_ALLOWED) {
        setProblemText(t("organizations.recovery.notAllowed"));
      } else if (code === RECORD_CHALLENGE_RECOVERY_CONFLICT) {
        setProblemText(t("organizations.recovery.conflict"));
        await queryClient.invalidateQueries({ queryKey: recoveryRequestsQueryKey });
      } else {
        setError(failure);
      }
    } finally {
      setBusy(false);
    }
  };

  return (
    <OrganizationLayout title={t("organizations.pages.passphraseRecovery.title")} lead={t("organizations.pages.passphraseRecovery.lead")}>
      {notice ? <StatusMessage tone="success" title={notice} actions={<Button size="sm" variant="ghost" onClick={() => setNotice(null)}>{t("organizations.recovery.cancel")}</Button>} /> : null}
      {requests.isPending && allowed ? <LoadingBlock label={t("organizations.recovery.loading")} /> : null}
      {requests.isError ? <ErrorPanel error={requests.error} onRetry={() => void requests.refetch()} /> : null}
      {/* G1 (G0 row 13): the table stands on the open frame (the page header names it); an empty list is the shared empty state. */}
      {requests.data && requests.data.items.length === 0 ? <EmptyState title={t("organizations.recovery.empty")} /> : null}
      {requests.data && requests.data.items.length > 0 ? (
          <DataTable
            caption={t("organizations.recovery.listCaption")}
            rowKey={(row) => row.recordChallengeRecoveryRequestId}
            rows={requests.data.items}
            emptyMessage={t("organizations.recovery.empty")}
            stickyActions
            columns={[
              { key: "record", header: t("organizations.recovery.columnRecord"), isRowHeader: true, render: (row) => <code className="font-mono text-label">{row.formRecordId}</code> },
              { key: "requester", header: t("organizations.recovery.columnRequester"), render: (row) => row.requestedByDisplayName },
              { key: "reason", header: t("organizations.recovery.columnReason"), render: (row) => row.recoveryRequestReason },
              { key: "requested", header: t("organizations.recovery.columnRequestedOn"), render: (row) => formatter.instant(row.recoveryRequestedOn) },
              { key: "expires", header: t("organizations.recovery.columnExpires"), render: (row) => formatter.instant(row.recoveryRequestExpiresOn) },
              {
                key: "actions",
                header: t("organizations.recovery.columnActions"),
                isActions: true,
                // Review m-11: nobody decides their own request (the server refuses it too); the row says so instead of offering actions.
                render: (row) => row.isCallerRequester ? (
                  <span className="text-help">{t("organizations.recovery.ownRequest")}</span>
                ) : (
                  <div className="flex gap-2">
                    <Button size="sm" aria-label={t("organizations.recovery.approveLabel", { requester: row.requestedByDisplayName ?? "" })} onClick={() => setDecision({ item: row, kind: "approve" })}>
                      {t("organizations.recovery.approve")}
                    </Button>
                    <Button size="sm" variant="secondary" aria-label={t("organizations.recovery.rejectLabel", { requester: row.requestedByDisplayName ?? "" })} onClick={() => setDecision({ item: row, kind: "reject" })}>
                      {t("organizations.recovery.reject")}
                    </Button>
                  </div>
                ),
              },
            ]}
          />
      ) : null}
      {decision ? (
        <Dialog
          open
          onOpenChange={(next) => (next ? undefined : close())}
          title={decision.kind === "approve" ? t("organizations.recovery.approveTitle") : t("organizations.recovery.rejectTitle")}
          description={decision.kind === "approve" ? t("organizations.recovery.approveDescription") : t("organizations.recovery.rejectDescription")}
          locked={busy}
          footer={
            <>
              <Button variant="secondary" onClick={close} disabled={busy}>
                {t("organizations.recovery.cancel")}
              </Button>
              <Button variant={decision.kind === "approve" ? "primary" : "danger"} busy={busy} disabled={!stepUp} onClick={() => void decide()}>
                {decision.kind === "approve" ? t("organizations.recovery.approve") : t("organizations.recovery.reject")}
              </Button>
            </>
          }
        >
          <div className="flex flex-col gap-3">
            <Checkbox label={t("organizations.recovery.stepUp")} checked={stepUp} onCheckedChange={(checked) => setStepUp(checked === true)} helpText={t("organizations.recovery.stepUpHelp")} />
            {problemText ? <StatusMessage tone="warning" title={problemText} /> : null}
            {error ? <ErrorPanel error={error} /> : null}
          </div>
        </Dialog>
      ) : null}
    </OrganizationLayout>
  );
}
