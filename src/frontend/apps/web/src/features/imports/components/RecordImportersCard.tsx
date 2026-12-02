import type { DirectoryUserResponse } from "@enterpriseforms/api-client";
import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, Card, Checkbox, DataTable, LoadingBlock, Select, StatusMessage } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";
import { importErrorMessage } from "../model/importText";

export const recordImportersKey = (organizationId: string | null, formDefinitionId: string) => ["forms", organizationId ?? "none", formDefinitionId, "record-importers"] as const;

/**
 * Phase C13 (OD-C13-2 A; WP-0 §3.4): who may import records into this form (the Authority's `record_importer` relation), beside the C12
 * "Who can export records" card. Only security administrators can see or change it, people only (never teams), each change with step-up;
 * the Authority refuses a grant to the person making it, directly or through a team (IMPORT_SELF_GRANT_REFUSED). The permission confers no
 * record creation, ownership or field permission: an importer also needs permission to create the form's records, and every value is
 * validated as if entered by hand. The list is the Authority's current answer and refreshes on its own and after every change.
 */
export function RecordImportersCard({ formDefinitionId, people }: { formDefinitionId: string; people: readonly DirectoryUserResponse[] }) {
  const api = useApi();
  const session = useSession();
  const organizationId = session.session?.organizationId ?? null;
  const queryClient = useQueryClient();
  const t = useText();
  const administrator = session.hasCapability("security.administer");
  const importers = useQuery({
    queryKey: recordImportersKey(organizationId, formDefinitionId),
    queryFn: ({ signal }) => api.forms.recordImporters(formDefinitionId, signal).then((r) => r.result),
    enabled: administrator,
  });
  const [personId, setPersonId] = useState<string | undefined>(undefined);
  const [stepUp, setStepUp] = useState(false);
  const [done, setDone] = useState<{ grant: boolean; displayName: string } | null>(null);
  const update = useMutation({
    mutationFn: (change: { grant: boolean; userId: string; displayName: string }) =>
      api.forms.updateRecordImporters(formDefinitionId, { grantUserIds: change.grant ? [change.userId] : [], revokeUserIds: change.grant ? [] : [change.userId], useDevelopmentStepUp: stepUp }).then(() => change),
    onMutate: () => setDone(null),
    onSuccess: async (change) => {
      setDone({ grant: change.grant, displayName: change.displayName });
      setPersonId(undefined);
      setStepUp(false);
      await queryClient.invalidateQueries({ queryKey: recordImportersKey(organizationId, formDefinitionId) });
    },
  });

  if (!administrator) {
    return (
      <Card title={t("imports.importers.title")}>
        <p className="text-sm text-muted">{t("imports.importers.notAdministrator")}</p>
      </Card>
    );
  }
  if (importers.isPending) {
    return <LoadingBlock label={t("imports.importers.loading")} />;
  }
  const failure = update.isError ? importErrorMessage(update.error) : null;
  const current = importers.data?.importers ?? [];
  const holders = new Set(current.map((importer) => importer.subjectId));
  const nameOf = (userId: string) => people.find((person) => person.userId === userId)?.displayName ?? t("imports.importers.unknownPerson");
  return (
    <Card
      title={importers.isError ? t("imports.importers.title") : t("imports.importers.titleCount", { count: current.length })}
      actions={
        <Button size="sm" variant="secondary" aria-label={t("imports.importers.refreshLabel")} busy={importers.isFetching} onClick={() => void importers.refetch()}>
          {t("imports.importers.refresh")}
        </Button>
      }
    >
      <p className="text-sm">{t("imports.importers.explanation")}</p>
      {importers.isError ? (
        <ErrorPanel error={importers.error} onRetry={() => void importers.refetch()} />
      ) : (
        <DataTable
          caption={t("imports.importers.caption")}
          rowKey={(row) => row.subjectId}
          rows={current}
          emptyMessage={t("imports.importers.empty")}
          columns={[
            { key: "name", header: t("imports.importers.name"), isRowHeader: true, render: (row) => row.displayName },
            {
              key: "actions",
              header: t("imports.importers.actions"),
              isActions: true,
              render: (row) => (
                <Button
                  size="sm"
                  variant="ghost"
                  aria-label={t("imports.importers.removeLabel", { name: row.displayName })}
                  disabled={!stepUp || update.isPending}
                  onClick={() => update.mutate({ grant: false, userId: row.subjectId, displayName: row.displayName })}
                >
                  {t("imports.importers.remove")}
                </Button>
              ),
            },
          ]}
        />
      )}
      <Select label={t("imports.importers.person")} value={personId} placeholder={t("imports.importers.personPlaceholder")} options={people.filter((user) => !holders.has(user.userId)).map((user) => ({ value: user.userId, label: user.displayName }))} onValueChange={setPersonId} />
      <Checkbox
        label={t("imports.approve.stepUp")}
        checked={stepUp}
        onCheckedChange={setStepUp}
        helpText={t("imports.importers.stepUpHelp")}
      />
      <div className="flex flex-wrap gap-2">
        <Button size="sm" busy={update.isPending && update.variables?.grant === true} disabled={personId === undefined || !stepUp || update.isPending} onClick={() => personId && update.mutate({ grant: true, userId: personId, displayName: nameOf(personId) })}>
          {t("imports.importers.grant")}
        </Button>
      </div>
      {failure ? (
        <StatusMessage tone="danger" title={failure.code === "IMPORT_SELF_GRANT_REFUSED" ? t("imports.importers.selfGrantTitle") : failure.title}>
          {failure.detail}
        </StatusMessage>
      ) : null}
      {done ? (
        <StatusMessage tone="success" title={t("imports.importers.changedTitle")}>
          {done.grant ? t("imports.importers.granted", { name: done.displayName }) : t("imports.importers.revoked", { name: done.displayName })}
        </StatusMessage>
      ) : null}
      <StatusMessage tone="info" title={t("imports.importers.aboutTitle")}>
        {t("imports.importers.aboutText")}
      </StatusMessage>
    </Card>
  );
}
