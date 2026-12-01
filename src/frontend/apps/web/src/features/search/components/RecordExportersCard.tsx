import type { DirectoryUserResponse } from "@enterpriseforms/api-client";
import { presentError, useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, Card, Checkbox, DataTable, LoadingBlock, Select, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";

export const recordExportersKey = (formDefinitionId: string) => ["forms", formDefinitionId, "record-exporters"] as const;

/** What the person changed, kept as data so the confirmation renders in the current interface language. */
type ExporterChange = { grant: boolean; userId: string; displayName: string | null };

/**
 * Phase C12 (OD-C12-3 A; WP-0 §3.4): who may export this form's records (the Authority's `record_exporter` relation). Only security
 * administrators can see or change it, people only (never teams), each change with step-up; the Authority refuses a grant to the person
 * making it (EXPORT_SELF_GRANT_REFUSED). Exporting never gives read access: an exporter still exports only what they can read. The list
 * is the Authority's current answer (C12 review finding 15) and refreshes after every change.
 * C14: a refusal is explained by its code from the catalogs (the self-grant refusal here, any other through the shared error
 * panel); the server's English `detail` is never shown.
 */
export function RecordExportersCard({ formDefinitionId, people }: { formDefinitionId: string; people: readonly DirectoryUserResponse[] }) {
  const t = useText();
  const formatter = useFormatter();
  const api = useApi();
  const session = useSession();
  const queryClient = useQueryClient();
  const administrator = session.hasCapability("security.administer");
  const exporters = useQuery({
    queryKey: recordExportersKey(formDefinitionId),
    queryFn: ({ signal }) => api.forms.recordExporters(formDefinitionId, signal).then((r) => r.result),
    enabled: administrator,
  });
  const [personId, setPersonId] = useState<string | undefined>(undefined);
  const [stepUp, setStepUp] = useState(false);
  const [done, setDone] = useState<ExporterChange | null>(null);
  const update = useMutation({
    mutationFn: (change: ExporterChange) =>
      api.forms.updateRecordExporters(formDefinitionId, { grantUserIds: change.grant ? [change.userId] : [], revokeUserIds: change.grant ? [] : [change.userId], useDevelopmentStepUp: stepUp }).then(() => change),
    onMutate: () => setDone(null),
    onSuccess: async (change) => {
      setDone(change);
      setPersonId(undefined);
      setStepUp(false);
      await queryClient.invalidateQueries({ queryKey: recordExportersKey(formDefinitionId) });
    },
  });

  if (!administrator) {
    return (
      <Card title={t("search.exporters.title")}>
        <p className="text-sm text-muted">{t("search.exporters.hidden")}</p>
      </Card>
    );
  }
  if (exporters.isPending) {
    return <LoadingBlock label={t("search.exporters.loading")} />;
  }
  const selfGrantRefused = update.isError && presentError(update.error).code === "EXPORT_SELF_GRANT_REFUSED";
  const current = exporters.data?.exporters ?? [];
  const holders = new Set(current.map((exporter) => exporter.subjectId));
  const nameOf = (userId: string) => people.find((person) => person.userId === userId)?.displayName ?? null;
  const doneName = done?.displayName ?? t("search.exporters.unknownPerson");
  return (
    <Card title={exporters.isError ? t("search.exporters.title") : t("search.exporters.titleCount", { count: formatter.number(current.length) })}>
      <p className="text-sm">{t("search.exporters.intro")}</p>
      {exporters.isError ? (
        <ErrorPanel error={exporters.error} />
      ) : (
        <DataTable
          caption={t("search.exporters.caption")}
          rowKey={(row) => row.subjectId}
          rows={current}
          emptyMessage={t("search.exporters.empty")}
          columns={[
            { key: "name", header: t("search.exporters.name"), isRowHeader: true, render: (row) => <bdi dir="auto">{row.displayName}</bdi> },
            {
              key: "actions",
              header: t("search.exporters.actions"),
              isActions: true,
              render: (row) => (
                <Button
                  size="sm"
                  variant="ghost"
                  aria-label={t("search.exporters.removeLabel", { name: row.displayName })}
                  disabled={!stepUp || update.isPending}
                  onClick={() => update.mutate({ grant: false, userId: row.subjectId, displayName: row.displayName })}
                >
                  {t("search.exporters.remove")}
                </Button>
              ),
            },
          ]}
        />
      )}
      <Select label={t("search.exporters.person")} value={personId} placeholder={t("search.exporters.choosePerson")} options={people.filter((user) => !holders.has(user.userId)).map((user) => ({ value: user.userId, label: user.displayName }))} onValueChange={setPersonId} />
      <Checkbox label={t("search.exporters.developmentStepUp")} checked={stepUp} onCheckedChange={setStepUp} helpText={t("search.exporters.developmentStepUpHelp")} />
      <div className="flex flex-wrap gap-2">
        <Button size="sm" busy={update.isPending && update.variables?.grant === true} disabled={personId === undefined || !stepUp || update.isPending} onClick={() => personId && update.mutate({ grant: true, userId: personId, displayName: nameOf(personId) })}>
          {t("search.exporters.grant")}
        </Button>
      </div>
      {selfGrantRefused ? (
        <StatusMessage tone="danger" title={t("search.error.EXPORT_SELF_GRANT_REFUSED.title")}>
          {t("search.error.EXPORT_SELF_GRANT_REFUSED.body")}
        </StatusMessage>
      ) : update.isError ? (
        <ErrorPanel error={update.error} />
      ) : null}
      {done ? (
        <StatusMessage tone="success" title={t("search.exporters.changedTitle")}>
          {done.grant ? t("search.exporters.granted", { name: doneName }) : t("search.exporters.revoked", { name: doneName })}
        </StatusMessage>
      ) : null}
      <StatusMessage tone="info" title={t("search.exporters.aboutTitle")}>
        {t("search.exporters.aboutBody")}
      </StatusMessage>
    </Card>
  );
}
