import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { ActionIcons, Badge, Button, DataTable, Dialog, Disclosure, LoadingBlock, Section, StatusMessage, TextInput, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useNavigate } from "@tanstack/react-router";
import { useState } from "react";
import { OrganizationLayout } from "../../organizations";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";

export const teamDirectoryKey = ["organization", "teams"];

/**
 * PG-048 team directory (Phase C8 M1). Rows are the business projection of Authority team commands with member counts;
 * creating a team is the existing RegisterTeam Authority command (organization owner). A command that the Authority
 * committed but has not made Effective is reported as pending, never as done.
 */
export function TeamsPage() {
  useFormatter();
  const t = useText();
  const api = useApi();
  const session = useSession();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const allowed = session.hasCapability("organization.manage") || session.hasCapability("security.administer");
  const directory = useQuery({ queryKey: teamDirectoryKey, queryFn: ({ signal }) => api.teams.directory(signal).then((r) => r.result), enabled: allowed });
  const [creating, setCreating] = useState(false);
  const [teamName, setTeamName] = useState("");
  const [pending, setPending] = useState(false);
  const create = useMutation({
    mutationFn: () => api.teams.create({ teamName: teamName.trim() }),
    onSuccess: async (response) => {
      await queryClient.invalidateQueries({ queryKey: teamDirectoryKey });
      setCreating(false);
      setTeamName("");
      if (response.status === 202 || !response.result?.command?.effective) {
        setPending(true);
        return;
      }
      await navigate({ to: "/app/organization/teams/$teamId", params: { teamId: response.result.teamId } });
    },
  });

  return (
    <OrganizationLayout
      title={t("teams.directory.title")}
      lead={t("teams.directory.lead")}
      actions={
        <div className="flex flex-wrap gap-2">
          <Button size="sm" variant="ghost" icon={ActionIcons.refresh} busy={directory.isFetching} aria-label={t("teams.directory.refresh")} onClick={() => void directory.refetch()}>
            {t("teams.common.refresh")}
          </Button>
          {directory.data?.canManage ? (
            <Button size="sm" icon={ActionIcons.add} onClick={() => setCreating(true)}>
              {t("teams.directory.create")}
            </Button>
          ) : null}
        </div>
      }
    >
      {directory.isPending ? <LoadingBlock label={t("teams.directory.loading")} /> : null}
      {directory.isError ? <ErrorPanel error={directory.error} onRetry={() => void directory.refetch()} /> : null}
      {pending ? (
        <StatusMessage tone="warning" title={t("teams.common.pending")}>
          {t("teams.directory.createdPending")}
        </StatusMessage>
      ) : null}
      {directory.data ? (
        <Section title={t("teams.directory.cardTitle", { count: directory.data.teams.length })}>
          <DataTable
            caption={t("teams.directory.caption")}
            rowKey={(row) => row.teamId}
            rows={directory.data.teams}
            emptyMessage={directory.data.canManage ? t("teams.directory.emptyManage") : t("teams.directory.empty")}
            columns={[
              {
                key: "name",
                header: t("teams.directory.team"),
                isRowHeader: true,
                render: (row) => (
                  <Link to="/app/organization/teams/$teamId" params={{ teamId: row.teamId }} className="underline underline-offset-4">
                    {row.teamName}
                  </Link>
                ),
              },
              { key: "members", header: t("teams.common.members"), render: (row) => getActiveFormatter().number(row.memberCount) },
              { key: "status", header: t("teams.directory.status"), render: (row) => (row.isActive ? <Badge tone="success">{t("teams.common.active")}</Badge> : <Badge tone="neutral">{t("teams.common.inactive")}</Badge>) },
              { key: "created", header: t("teams.common.created"), render: (row) => getActiveFormatter().date(row.createdOn) },
            ]}
          />
          {/* P1 (G0 row 12): the provenance statement is an explanation, so it sits behind a disclosure instead of a permanent paragraph. */}
          <Disclosure summary={t("teams.directory.sourceDisclosure")}>
            <p className="m-0 text-help text-muted">{directory.data.sourceCode === "TEAM_DIRECTORY_BUSINESS_PROJECTION" ? t("teams.directory.source", { source: t("teams.common.sourceStatement") }) : <span lang="en">{directory.data.source}</span>}</p>
          </Disclosure>
        </Section>
      ) : null}

      <Dialog
        open={creating}
        onOpenChange={(open) => (open ? undefined : setCreating(false))}
        title={t("teams.create.title")}
        description={t("teams.create.description")}
        locked={create.isPending}
        footer={
          <>
            <Button variant="secondary" onClick={() => setCreating(false)} disabled={create.isPending}>
              {t("teams.common.cancel")}
            </Button>
            <Button busy={create.isPending} disabled={teamName.trim().length === 0} onClick={() => create.mutate()}>
              {t("teams.create.title")}
            </Button>
          </>
        }
      >
        <TextInput label={t("teams.common.teamName")} value={teamName} required maxLength={200} onChange={(event) => setTeamName(event.target.value)} />
        {create.isError ? <ErrorPanel error={create.error} /> : null}
      </Dialog>
    </OrganizationLayout>
  );
}
