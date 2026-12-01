import type { FormAccessSubjectResponse } from "@enterpriseforms/api-client";
import { useApi } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, DataTable, Dialog, LoadingBlock, Select, StatusMessage, TextInput } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { RecordImportersCard } from "../../imports";
import { FieldSearchersCard, RecordExportersCard } from "../../search";
import { ErrorPanel } from "../../support";
import { presentationText } from "@enterpriseforms/i18n";
import { lookup, useText, type DesignerPageText } from "../i18n";
import { codeLabel, type PlainTextKey } from "./AddFieldDialog";

/** Catalog keys of the Authority subject kinds; an unknown kind is shown as its code. */
const SUBJECT_KIND_KEY: Readonly<Record<string, PlainTextKey>> = { User: "designer.access.subjectKind.User", Team: "designer.access.subjectKind.Team" };

function subjectKindLabel(t: DesignerPageText, kind: string): string {
  return codeLabel(t, SUBJECT_KIND_KEY, kind);
}

/**
 * Form permissions: who may create records for this form. Everything shown is read from the independent Authorization
 * Authority (never a business-table copy) and every change is an authorized, journaled authority command that takes
 * effect immediately, needs no new form version, and grants no access to any existing record.
 */
export function FormAccessPanel({ formDefinitionId, canManage }: { formDefinitionId: string; canManage: boolean }) {
  const t = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  // Read for everyone who opens the form: the Authority answers organization administrators too (who may not design this
  // form), and the search-access card below shows itself only to security administrators.
  const access = useQuery({ queryKey: ["forms", formDefinitionId, "access"], queryFn: () => api.forms.access(formDefinitionId).then((r) => r.result), retry: false });
  const users = useQuery({ queryKey: ["users"], queryFn: () => api.organization.users().then((r) => r.result) });
  const [grantOpen, setGrantOpen] = useState(false);
  const [revokeTarget, setRevokeTarget] = useState<FormAccessSubjectResponse | null>(null);
  const [personId, setPersonId] = useState<string | undefined>(undefined);
  const [teamId, setTeamId] = useState<string | undefined>(undefined);
  const [reason, setReason] = useState("");
  const close = () => {
    setGrantOpen(false);
    setRevokeTarget(null);
    setPersonId(undefined);
    setTeamId(undefined);
    setReason("");
  };
  const update = useMutation({
    mutationFn: (change: { grantUserIds: string[]; grantTeamIds: string[]; revokeUserIds: string[]; revokeTeamIds: string[] }) => api.forms.updateAccess(formDefinitionId, { ...change, changeReason: reason.trim() }).then((r) => r.result),
    onSuccess: async (state) => {
      queryClient.setQueryData(["forms", formDefinitionId, "access"], state);
      await queryClient.invalidateQueries({ queryKey: ["forms"] });
      close();
    },
  });

  if (!canManage) {
    return (
      <div className="flex flex-col gap-4">
        <StatusMessage tone="info" title={t("designer.access.permissionsTitle")}>{t("designer.access.notManageBody")}</StatusMessage>
        <FieldSearchersCard formDefinitionId={formDefinitionId} people={users.data ?? []} teams={access.data?.availableTeams ?? []} />
        <RecordExportersCard formDefinitionId={formDefinitionId} people={users.data ?? []} />
        <RecordImportersCard formDefinitionId={formDefinitionId} people={users.data ?? []} />
      </div>
    );
  }
  if (access.isPending) {
    return <LoadingBlock label={t("designer.access.loading")} />;
  }
  if (access.isError) {
    return <ErrorPanel error={access.error} onRetry={() => void access.refetch()} />;
  }
  const data = access.data;
  const permittedUsers = new Set(data.formUsers.filter((s) => s.subjectKind === "User").map((s) => s.subjectId));
  const permittedTeams = new Set(data.formUsers.filter((s) => s.subjectKind === "Team").map((s) => s.subjectId));
  const candidatePeople = (users.data ?? []).filter((user) => !permittedUsers.has(user.userId));
  const candidateTeams = data.availableTeams.filter((team) => !permittedTeams.has(team.teamId));
  const grantReady = (personId !== undefined || teamId !== undefined) && reason.trim().length >= 3;

  return (
    <div className="flex flex-col gap-4">
      <Card
        title={t("designer.access.creatorsTitle", { count: String(data.formUsers.length) })}
        actions={
          <>
            <Button size="sm" variant="secondary" busy={access.isFetching} onClick={() => void access.refetch()}>
              {t("designer.access.refresh")}
            </Button>
            <Button size="sm" onClick={() => setGrantOpen(true)}>
              {t("designer.access.grant")}
            </Button>
          </>
        }
      >
        <div className="flex flex-wrap gap-2">
          {/* Phase C14: the source by its code (`sourceCode`); the server's English only for an unknown code, marked as English. */}
          <Badge tone="info">
            {t("designer.access.sourceLabel")} {presentationText.lookup(`presentation.formAccess.${data.sourceCode}`) ?? lookup(`designer.access.source.${data.sourceCode}`) ?? <span lang="en">{data.source}</span>}
          </Badge>
          <Badge tone="neutral">{t("designer.access.authorizationRevision", { revision: String(data.authorizationRevision) })}</Badge>
        </div>
        <DataTable
          caption={t("designer.access.creatorsCaption")}
          rowKey={(row) => `${row.subjectKind}:${row.subjectId}`}
          rows={data.formUsers}
          emptyMessage={t("designer.access.creatorsEmpty")}
          columns={[
            { key: "name", header: t("designer.access.colName"), isRowHeader: true, render: (row) => row.displayName },
            { key: "kind", header: t("designer.access.colType"), render: (row) => subjectKindLabel(t, row.subjectKind) },
            { key: "effective", header: t("designer.access.colEffective"), render: () => t("designer.access.effectiveCreate") },
            { key: "actions", header: t("designer.access.colActions"), isActions: true, render: (row) => <Button size="sm" variant="ghost" aria-label={t("designer.access.revokeName", { name: row.displayName })} onClick={() => setRevokeTarget(row)}>{t("designer.access.revoke")}</Button> },
          ]}
        />
        <StatusMessage tone="info" title={t("designer.access.whatChangesTitle")}>
          {t("designer.access.whatChangesBody")}
        </StatusMessage>
      </Card>
      <Card title={t("designer.access.designersTitle", { count: String(data.designers.length) })}>
        <DataTable
          caption={t("designer.access.designersCaption")}
          rowKey={(row) => `${row.subjectKind}:${row.subjectId}`}
          rows={data.designers}
          emptyMessage={t("designer.access.designersEmpty")}
          columns={[
            { key: "name", header: t("designer.access.colName"), isRowHeader: true, render: (row) => row.displayName },
            { key: "kind", header: t("designer.access.colType"), render: (row) => subjectKindLabel(t, row.subjectKind) },
            { key: "effective", header: t("designer.access.colEffective"), render: () => t("designer.access.effectiveDesign") },
          ]}
        />
      </Card>
      <FieldSearchersCard formDefinitionId={formDefinitionId} people={users.data ?? []} teams={data.availableTeams} />
      <RecordExportersCard formDefinitionId={formDefinitionId} people={users.data ?? []} />
      <RecordImportersCard formDefinitionId={formDefinitionId} people={users.data ?? []} />

      <Dialog
        open={grantOpen}
        onOpenChange={(open) => (open ? undefined : close())}
        title={t("designer.access.grantTitle")}
        description={t("designer.access.grantDescription")}
        locked={update.isPending}
        footer={
          <>
            <Button variant="secondary" onClick={close} disabled={update.isPending}>
              {t("designer.access.cancel")}
            </Button>
            <Button busy={update.isPending} disabled={!grantReady} onClick={() => update.mutate({ grantUserIds: personId ? [personId] : [], grantTeamIds: teamId ? [teamId] : [], revokeUserIds: [], revokeTeamIds: [] })}>
              {t("designer.access.grantConfirm")}
            </Button>
          </>
        }
      >
        <Select label={t("designer.access.person")} value={personId} placeholder={candidatePeople.length === 0 ? t("designer.access.everyoneHas") : t("designer.access.choosePerson")} options={candidatePeople.map((user) => ({ value: user.userId, label: user.displayName }))} onValueChange={setPersonId} />
        <Select label={t("designer.access.team")} value={teamId} placeholder={candidateTeams.length === 0 ? t("designer.access.noTeams") : t("designer.access.chooseTeam")} options={candidateTeams.map((team) => ({ value: team.teamId, label: team.teamName }))} onValueChange={setTeamId} />
        <TextInput label={t("designer.access.reason")} value={reason} required maxLength={500} helpText={t("designer.access.reasonHelp")} onChange={(event) => setReason(event.target.value)} />
        {update.isError ? <ErrorPanel error={update.error} /> : null}
      </Dialog>

      <Dialog
        open={revokeTarget !== null}
        onOpenChange={(open) => (open ? undefined : close())}
        title={t("designer.access.revokeName", { name: revokeTarget?.displayName ?? "" })}
        description={t("designer.access.revokeDescription")}
        locked={update.isPending}
        footer={
          <>
            <Button variant="secondary" onClick={close} disabled={update.isPending}>
              {t("designer.access.keep")}
            </Button>
            <Button
              variant="danger"
              busy={update.isPending}
              disabled={reason.trim().length < 3}
              onClick={() => revokeTarget && update.mutate({ grantUserIds: [], grantTeamIds: [], revokeUserIds: revokeTarget.subjectKind === "User" ? [revokeTarget.subjectId] : [], revokeTeamIds: revokeTarget.subjectKind === "Team" ? [revokeTarget.subjectId] : [] })}
            >
              {t("designer.access.revokeConfirm")}
            </Button>
          </>
        }
      >
        <TextInput label={t("designer.access.reason")} value={reason} required maxLength={500} helpText={t("designer.access.reasonHelp")} onChange={(event) => setReason(event.target.value)} />
        {update.isError ? <ErrorPanel error={update.error} /> : null}
      </Dialog>
    </div>
  );
}
