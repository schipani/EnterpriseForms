import type { ReassignRecordsResponse } from "@enterpriseforms/api-client";
import { presentError, useApi } from "@enterpriseforms/app-runtime";
import { Badge, Button, buttonClass, Card, Checkbox, DataTable, LoadingBlock, PageHeader, Select, StatusMessage, TextArea } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useParams } from "@tanstack/react-router";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";

/**
 * PG-053 reassignment of a member's records (C10 M3, WP-0 Section 3.7, D8-4): before a member who owns records is disabled, a
 * Security Administrator moves each record the member directly owns. Each record is its own ownership transfer
 * with this reason and step-up, decided by the authorization authority (an administrator can never make themselves or a team they
 * belong to the owner); the page shows every record's own outcome, and pending transfers as pending.
 */
export function MemberReassignPage() {
  const { memberUserId } = useParams({ from: "/app/members/$memberUserId/reassign" });
  const t = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const owned = useQuery({ queryKey: ["member-owned-records", memberUserId], queryFn: ({ signal }) => api.shares.memberOwnedRecords(memberUserId, signal).then((r) => r.result), refetchOnMount: "always" });
  const users = useQuery({ queryKey: ["users"], queryFn: ({ signal }) => api.organization.users(signal).then((r) => r.result) });
  const [newOwner, setNewOwner] = useState<string | undefined>(undefined);
  const [reason, setReason] = useState("");
  const [stepUp, setStepUp] = useState(false);
  const reassign = useMutation({
    mutationFn: () => api.shares.reassignRecords(memberUserId, { newOwnerUserId: newOwner ?? null, newOwnerTeamId: null, transferReason: reason.trim(), useDevelopmentStepUp: stepUp }).then((r) => r.result),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ["member-owned-records", memberUserId] });
    },
  });
  const back = (
    <Link to="/app/organization/users" className={buttonClass("secondary")}>
      {t("sharing.reassign.backToPeople")}
    </Link>
  );
  const member = users.data?.find((user) => user.userId === memberUserId)?.displayName ?? null;

  if (owned.isPending) {
    return <LoadingBlock label={t("sharing.reassign.reading")} />;
  }

  if (owned.isError) {
    return (
      <>
        <PageHeader title={t("sharing.reassign.title")} actions={back} />
        {presentError(owned.error).status === 404 ? (
          <StatusMessage tone="info" title={t("sharing.reassign.notAvailableTitle")}>
            {t("sharing.reassign.notAvailableBody")}
          </StatusMessage>
        ) : (
          <ErrorPanel error={owned.error} onRetry={() => void owned.refetch()} />
        )}
      </>
    );
  }

  const result: ReassignRecordsResponse | undefined = reassign.data;
  return (
    <>
      <PageHeader
        title={t("sharing.reassign.title")}
        lead={member ? t("sharing.reassign.ownedLead", { member, count: owned.data.formRecordIds.length }) : t("sharing.reassign.ownedLeadUnnamed", { count: owned.data.formRecordIds.length })}
        actions={back}
      />
      <div className="flex flex-col gap-4">
        {owned.data.formRecordIds.length === 0 && !result ? (
          <StatusMessage tone="success" title={member ? t("sharing.reassign.ownsNone", { member }) : t("sharing.reassign.ownsNoneUnnamed")}>
            {t("sharing.reassign.ownsNoneBody")}
          </StatusMessage>
        ) : (
          <Card title={t("sharing.reassign.newOwner")}>
            <div className="flex flex-col gap-3">
              {users.data ? (
                <Select label={t("sharing.common.person")} required value={newOwner} placeholder={t("sharing.common.choosePerson")} options={users.data.filter((user) => user.userId !== memberUserId).map((user) => ({ value: user.userId, label: user.displayName }))} onValueChange={setNewOwner} />
              ) : (
                <LoadingBlock label={t("sharing.common.loadingPeople")} />
              )}
              <TextArea label={t("sharing.common.reason")} required value={reason} maxLength={1000} helpText={t("sharing.reassign.reasonHelp")} onChange={(event) => setReason(event.target.value)} />
              <Checkbox
                label={t("sharing.stepUp.label")}
                checked={stepUp}
                onCheckedChange={(checked) => setStepUp(checked === true)}
                helpText={t("sharing.stepUp.helpReassign")}
              />
              <div>
                <Button busy={reassign.isPending} disabled={!newOwner || reason.trim().length < 3 || !stepUp} onClick={() => reassign.mutate()}>
                  {t("sharing.reassign.submit", { count: owned.data.formRecordIds.length })}
                </Button>
              </div>
              {reassign.isError ? <ErrorPanel error={reassign.error} /> : null}
            </div>
          </Card>
        )}
        {result ? (
          <Card title={t("sharing.reassign.outcome")}>
            <DataTable
              caption={t("sharing.reassign.outcomeCaption")}
              rowKey={(row) => row.formRecordId}
              rows={result.records}
              columns={[
                { key: "record", header: t("sharing.reassign.columnRecord"), isRowHeader: true, render: (row) => <Link to="/app/records/$formRecordId" params={{ formRecordId: row.formRecordId }}>{row.formRecordId}</Link> },
                {
                  key: "state",
                  header: t("sharing.reassign.columnResult"),
                  render: (row) =>
                    row.effective ? <Badge tone="success">{t("sharing.reassign.transferred")}</Badge> : row.commandStatus === "Refused" ? <Badge tone="danger">{t("sharing.reassign.refused", { code: row.refusalCode ?? "" })}</Badge> : <Badge tone="warning">{t("sharing.common.pending")}</Badge>,
                },
              ]}
            />
          </Card>
        ) : null}
      </div>
    </>
  );
}
