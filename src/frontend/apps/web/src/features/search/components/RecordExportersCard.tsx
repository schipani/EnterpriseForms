import type { DirectoryUserResponse } from "@enterpriseforms/api-client";
import { presentError, useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, Card, Checkbox, DataTable, LoadingBlock, Select, StatusMessage } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";

const SELF_GRANT_TEXT = "You cannot grant export permission to yourself. Another security administrator must grant it.";

export const recordExportersKey = (formDefinitionId: string) => ["forms", formDefinitionId, "record-exporters"] as const;

/**
 * Phase C12 (OD-C12-3 A; WP-0 §3.4): who may export this form's records (the Authority's `record_exporter` relation). Only security
 * administrators can see or change it, people only (never teams), each change with step-up; the Authority refuses a grant to the person
 * making it (EXPORT_SELF_GRANT_REFUSED). Exporting never gives read access: an exporter still exports only what they can read. The list
 * is the Authority's current answer (C12 review finding 15) and refreshes after every change.
 */
export function RecordExportersCard({ formDefinitionId, people }: { formDefinitionId: string; people: readonly DirectoryUserResponse[] }) {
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
  const [done, setDone] = useState<string | null>(null);
  const update = useMutation({
    mutationFn: (change: { grant: boolean; userId: string; displayName: string }) =>
      api.forms.updateRecordExporters(formDefinitionId, { grantUserIds: change.grant ? [change.userId] : [], revokeUserIds: change.grant ? [] : [change.userId], useDevelopmentStepUp: stepUp }).then(() => change),
    onMutate: () => setDone(null),
    onSuccess: async (change) => {
      setDone(change.grant ? `${change.displayName} can now export this form's records that they can read.` : `${change.displayName} can no longer export this form's records.`);
      setPersonId(undefined);
      setStepUp(false);
      await queryClient.invalidateQueries({ queryKey: recordExportersKey(formDefinitionId) });
    },
  });

  if (!administrator) {
    return (
      <Card title="Who can export records">
        <p className="text-sm text-muted">Only security administrators can see or change who may export this form&apos;s records.</p>
      </Card>
    );
  }
  if (exporters.isPending) {
    return <LoadingBlock label="Reading export permission from the Authorization Authority" />;
  }
  const failure = update.isError ? presentError(update.error) : null;
  const current = exporters.data?.exporters ?? [];
  const holders = new Set(current.map((exporter) => exporter.subjectId));
  const nameOf = (userId: string) => people.find((person) => person.userId === userId)?.displayName ?? "The person";
  return (
    <Card title={exporters.isError ? "Who can export records" : `Who can export records (${current.length})`}>
      <p className="text-sm">Exporting needs this permission on every exported form, in addition to read access to each exported item. Reading, owning or designing records never allows exporting them.</p>
      {exporters.isError ? (
        <ErrorPanel error={exporters.error} />
      ) : (
        <DataTable
          caption="People who can export this form's records"
          rowKey={(row) => row.subjectId}
          rows={current}
          emptyMessage="Nobody can export this form's records yet."
          columns={[
            { key: "name", header: "Name", isRowHeader: true, render: (row) => row.displayName },
            {
              key: "actions",
              header: "Actions",
              isActions: true,
              render: (row) => (
                <Button
                  size="sm"
                  variant="ghost"
                  aria-label={`Remove export permission for ${row.displayName}`}
                  disabled={!stepUp || update.isPending}
                  onClick={() => update.mutate({ grant: false, userId: row.subjectId, displayName: row.displayName })}
                >
                  Remove
                </Button>
              ),
            },
          ]}
        />
      )}
      <Select label="Person" value={personId} placeholder="Choose a person" options={people.filter((user) => !holders.has(user.userId)).map((user) => ({ value: user.userId, label: user.displayName }))} onValueChange={setPersonId} />
      <Checkbox
        label="Confirm with the development-only step-up"
        checked={stepUp}
        onCheckedChange={setStepUp}
        helpText="Changing export permission needs a fresh passkey confirmation. This synthetic stand-in exists only in local development and test; elsewhere the authority refuses the change until passkey step-up is available."
      />
      <div className="flex flex-wrap gap-2">
        <Button size="sm" busy={update.isPending && update.variables?.grant === true} disabled={personId === undefined || !stepUp || update.isPending} onClick={() => personId && update.mutate({ grant: true, userId: personId, displayName: nameOf(personId) })}>
          Grant export permission
        </Button>
      </div>
      {failure ? (
        <StatusMessage tone="danger" title={failure.code === "EXPORT_SELF_GRANT_REFUSED" ? "You cannot grant export permission to yourself" : failure.title}>
          {failure.code === "EXPORT_SELF_GRANT_REFUSED" ? SELF_GRANT_TEXT : failure.detail}
        </StatusMessage>
      ) : null}
      {done ? <StatusMessage tone="success" title="Export permission changed">{done}</StatusMessage> : null}
      <StatusMessage tone="info" title="About this list">
        Removing someone also needs the step-up confirmation above. Teams cannot be given export permission, so changing team membership never changes who can export.
      </StatusMessage>
    </Card>
  );
}
