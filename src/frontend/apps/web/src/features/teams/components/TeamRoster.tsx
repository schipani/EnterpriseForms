import type { PresenceState, TeamMemberResponse } from "@enterpriseforms/api-client";
import { ActionIcons, Badge, Button, DataTable, PresenceIndicator, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useText } from "../i18n";

/**
 * Team roster (PG-049, Phase C8 M1) from the membership projection. Each row names the Authority command that made the
 * membership effective; a row without one is shown as "unverified" because a forged projection row confers nothing.
 * Remove is offered only when the server said the caller may manage teams.
 */
export function TeamRoster({
  members,
  canManage,
  onRemove,
  removingUserId,
  presence,
}: {
  members: TeamMemberResponse[];
  canManage: boolean;
  presence?: Record<string, PresenceState> | undefined;
  onRemove?: ((member: TeamMemberResponse) => void) | undefined;
  removingUserId?: string | null | undefined;
}) {
  useFormatter();
  const t = useText();
  return (
    <DataTable
      caption={t("teams.roster.caption")}
      rowKey={(row) => row.userId}
      rows={members}
      emptyMessage={t("teams.roster.empty")}
      stickyActions
      columns={[
        { key: "name", header: t("teams.roster.name"), isRowHeader: true, render: (row) => row.displayName },
        { key: "presence", header: t("teams.roster.presence"), render: (row) => <PresenceIndicator state={presence?.[row.userId] ?? "Unknown"} /> },
        { key: "since", header: t("teams.roster.memberSince"), render: (row) => getActiveFormatter().date(row.memberSince) },
        { key: "command", header: t("teams.roster.command"), render: (row) => (row.authorityCommandId ? <Badge tone="success">{t("teams.roster.effective")}</Badge> : <Badge tone="warning">{t("teams.roster.unverified")}</Badge>) },
        ...(canManage && onRemove
          ? [
              {
                key: "actions",
                header: t("teams.roster.actions"),
                isActions: true,
                render: (row: TeamMemberResponse) => (
                  <Button size="sm" variant="ghost" icon={ActionIcons.delete} aria-label={t("teams.roster.removeMember", { name: row.displayName })} busy={removingUserId === row.userId} onClick={() => onRemove(row)}>
                    {t("teams.roster.remove")}
                  </Button>
                ),
              },
            ]
          : []),
      ]}
    />
  );
}
