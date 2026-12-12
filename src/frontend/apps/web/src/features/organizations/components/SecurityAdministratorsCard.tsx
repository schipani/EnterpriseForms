import type { SecurityAdministratorResponse } from "@enterpriseforms/api-client";
import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { ActionIcons, Badge, Button, Checkbox, DataTable, Dialog, LoadingBlock, Section, Select, StatusMessage, TextInput, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";

const rosterKey = ["organization", "security-administrators"];

/**
 * Security Administrators of the organization (owner message 7). A Security Administrator holds the Authority relation
 * system_administrator (permission administer_security): search approvals and search access today — never record content,
 * Form Designer rights or the organization's encryption policy. Only an existing Security Administrator can appoint or
 * remove one, through Authority security commands with step-up; organization owners see the list read-only. The first
 * Security Administrator of an organization comes from the independently authorized operator process.
 */
export function SecurityAdministratorsCard() {
  const formatter = useFormatter();
  const t = useText();
  const api = useApi();
  const session = useSession();
  const queryClient = useQueryClient();
  const roster = useQuery({ queryKey: rosterKey, queryFn: ({ signal }) => api.organization.securityAdministrators(signal).then((r) => r.result) });
  const [adding, setAdding] = useState(false);
  const [removing, setRemoving] = useState<SecurityAdministratorResponse | null>(null);
  const [userId, setUserId] = useState<string | undefined>(undefined);
  const [reason, setReason] = useState("");
  const [stepUp, setStepUp] = useState(false);
  const close = () => {
    setAdding(false);
    setRemoving(null);
    setUserId(undefined);
    setReason("");
    setStepUp(false);
  };
  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: rosterKey });
    await session.refresh();
  };
  const appoint = useMutation({
    mutationFn: () => api.organization.appointSecurityAdministrator({ userId: userId!, reason: reason.trim(), useDevelopmentStepUp: stepUp }).then((r) => r.result),
    onSuccess: async () => {
      close();
      await refresh();
    },
  });
  const remove = useMutation({
    mutationFn: (target: SecurityAdministratorResponse) => api.organization.removeSecurityAdministrator(target.userId, { reason: reason.trim(), useDevelopmentStepUp: stepUp }).then((r) => r.result),
    onSuccess: async () => {
      close();
      await refresh();
    },
  });

  if (roster.isPending) {
    return <LoadingBlock label={t("organizations.securityAdministrators.loading")} />;
  }
  if (roster.isError) {
    return <ErrorPanel error={roster.error} onRetry={() => void roster.refetch()} />;
  }

  const data = roster.data;
  const last = data.administrators.length <= 1;
  const reasonValid = reason.trim().length >= 3;
  const stepUpReady = !data.appointmentOperational || stepUp;
  const stepUpField = data.appointmentOperational ? (
    <Checkbox
      label={t("organizations.common.stepUp")}
      checked={stepUp}
      onCheckedChange={(checked) => setStepUp(checked === true)}
      helpText={t("organizations.common.stepUpHelp")}
    />
  ) : (
    <StatusMessage tone="info" title={t("organizations.securityAdministrators.notAvailableTitle")}>
      {t("organizations.securityAdministrators.notAvailableBody")}
    </StatusMessage>
  );

  return (
    <Section
      id="security-administrators"
      title={t("organizations.securityAdministrators.title", { count: formatter.number(data.administrators.length) })}
      summary={t("organizations.securityAdministrators.intro")}
      actions={
        data.canManage ? (
          <Button size="sm" icon={ActionIcons.add} onClick={() => setAdding(true)} disabled={data.candidates.length === 0}>
            {t("organizations.securityAdministrators.add")}
          </Button>
        ) : null
      }
    >
      {data.administrators.length === 0 ? (
        <StatusMessage tone="warning" title={t("organizations.securityAdministrators.noneTitle")}>
          {t("organizations.securityAdministrators.noneBody")}
        </StatusMessage>
      ) : (
        <DataTable
          caption={t("organizations.securityAdministrators.caption")}
          rowKey={(row) => row.userId}
          rows={[...data.administrators]}
          stickyActions
          columns={[
            { key: "name", header: t("organizations.securityAdministrators.column.name"), isRowHeader: true, render: (row) => (row.isCurrentUser ? t("organizations.securityAdministrators.you", { name: row.displayName }) : <bdi dir="auto">{row.displayName}</bdi>) },
            { key: "identity", header: t("organizations.securityAdministrators.column.identity"), render: (row) => <span className="break-all text-help">{`${row.identitySubject} · ${row.identityIssuer}`}</span> },
            { key: "appointed", header: t("organizations.securityAdministrators.column.appointed"), render: (row) => formatter.date(row.appointedOn) },
            { key: "status", header: t("organizations.securityAdministrators.column.status"), render: () => <Badge tone="success">{t("organizations.securityAdministrators.active")}</Badge> },
            ...(data.canManage
              ? [
                  {
                    key: "actions",
                    header: t("organizations.securityAdministrators.column.actions"),
                    isActions: true,
                    // D8-62a: nobody removes themself (the Authority refuses it too); another Security Administrator must.
                    render: (row: SecurityAdministratorResponse) =>
                      row.isCurrentUser ? (
                        <span className="text-help text-muted">{t("organizations.securityAdministrators.removeSelf")}</span>
                      ) : (
                        <Button size="sm" variant="ghost" icon={ActionIcons.delete} aria-label={t("organizations.securityAdministrators.removeNamed", { name: row.displayName })} disabled={last} onClick={() => setRemoving(row)}>
                          {t("organizations.securityAdministrators.remove")}
                        </Button>
                      ),
                  },
                ]
              : []),
          ]}
        />
      )}
      {data.canManage && last && data.administrators.length === 1 ? <p className="m-0 text-help text-muted">{t("organizations.securityAdministrators.lastCannotBeRemoved")}</p> : null}
      {!data.canManage && data.administrators.length > 0 ? <p className="m-0 text-help text-muted">{t("organizations.securityAdministrators.onlyAdministrators")}</p> : null}

      <Dialog
        open={adding}
        onOpenChange={(open) => (open ? undefined : close())}
        title={t("organizations.securityAdministrators.addTitle")}
        description={t("organizations.securityAdministrators.addDescription")}
        locked={appoint.isPending}
        footer={
          <>
            <Button variant="secondary" onClick={close} disabled={appoint.isPending}>
              {t("organizations.common.cancel")}
            </Button>
            <Button busy={appoint.isPending} disabled={!userId || !reasonValid || !stepUpReady || !data.appointmentOperational} onClick={() => appoint.mutate()}>
              {t("organizations.securityAdministrators.appoint")}
            </Button>
          </>
        }
      >
        <Select label={t("organizations.securityAdministrators.person")} value={userId} placeholder={t("organizations.securityAdministrators.choosePerson")} options={data.candidates.map((c) => ({ value: c.userId, label: `${c.displayName} — ${c.identitySubject}` }))} onValueChange={setUserId} />
        <TextInput label={t("organizations.securityAdministrators.reason")} value={reason} required maxLength={500} helpText={t("organizations.securityAdministrators.appointReasonHelp")} onChange={(event) => setReason(event.target.value)} />
        {stepUpField}
        {appoint.isError ? <ErrorPanel error={appoint.error} /> : null}
      </Dialog>

      <Dialog
        open={removing !== null}
        onOpenChange={(open) => (open ? undefined : close())}
        title={t("organizations.securityAdministrators.removeTitle", { name: removing?.displayName ?? "" })}
        description={t("organizations.securityAdministrators.removeDescription")}
        locked={remove.isPending}
        footer={
          <>
            <Button variant="secondary" onClick={close} disabled={remove.isPending}>
              {t("organizations.securityAdministrators.keep")}
            </Button>
            <Button variant="danger" busy={remove.isPending} disabled={!reasonValid || !stepUpReady || !data.appointmentOperational} onClick={() => removing && remove.mutate(removing)}>
              {t("organizations.securityAdministrators.removeAdministrator")}
            </Button>
          </>
        }
      >
        <TextInput label={t("organizations.securityAdministrators.reason")} value={reason} required maxLength={500} helpText={t("organizations.securityAdministrators.removeReasonHelp")} onChange={(event) => setReason(event.target.value)} />
        {stepUpField}
        {remove.isError ? <ErrorPanel error={remove.error} /> : null}
      </Dialog>
    </Section>
  );
}
