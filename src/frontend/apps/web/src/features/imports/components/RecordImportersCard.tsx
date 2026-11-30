import type { DirectoryUserResponse } from "@enterpriseforms/api-client";
import { presentError, useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, Card, Checkbox, DataTable, LoadingBlock, Select, StatusMessage } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";

const SELF_GRANT_TEXT = "You cannot grant import permission to yourself. Another security administrator must grant it.";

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
  const administrator = session.hasCapability("security.administer");
  const importers = useQuery({
    queryKey: recordImportersKey(organizationId, formDefinitionId),
    queryFn: ({ signal }) => api.forms.recordImporters(formDefinitionId, signal).then((r) => r.result),
    enabled: administrator,
  });
  const [personId, setPersonId] = useState<string | undefined>(undefined);
  const [stepUp, setStepUp] = useState(false);
  const [done, setDone] = useState<string | null>(null);
  const update = useMutation({
    mutationFn: (change: { grant: boolean; userId: string; displayName: string }) =>
      api.forms.updateRecordImporters(formDefinitionId, { grantUserIds: change.grant ? [change.userId] : [], revokeUserIds: change.grant ? [] : [change.userId], useDevelopmentStepUp: stepUp }).then(() => change),
    onMutate: () => setDone(null),
    onSuccess: async (change) => {
      setDone(change.grant ? `${change.displayName} can now import records into this form (they also need permission to create its records).` : `${change.displayName} can no longer import records into this form.`);
      setPersonId(undefined);
      setStepUp(false);
      await queryClient.invalidateQueries({ queryKey: recordImportersKey(organizationId, formDefinitionId) });
    },
  });

  if (!administrator) {
    return (
      <Card title="Who can import records">
        <p className="text-sm text-muted">Only security administrators can see or change who may import records into this form.</p>
      </Card>
    );
  }
  if (importers.isPending) {
    return <LoadingBlock label="Reading import permission from the Authorization Authority" />;
  }
  const failure = update.isError ? presentError(update.error) : null;
  const current = importers.data?.importers ?? [];
  const holders = new Set(current.map((importer) => importer.subjectId));
  const nameOf = (userId: string) => people.find((person) => person.userId === userId)?.displayName ?? "The person";
  return (
    <Card
      title={importers.isError ? "Who can import records" : `Who can import records (${current.length})`}
      actions={
        <Button size="sm" variant="secondary" aria-label="Refresh who can import records" busy={importers.isFetching} onClick={() => void importers.refetch()}>
          Refresh
        </Button>
      }
    >
      <p className="text-sm">Importing needs this permission on the form and on every form of imported related records, in addition to permission to create their records. Creating, owning or designing records never allows importing them.</p>
      {importers.isError ? (
        <ErrorPanel error={importers.error} onRetry={() => void importers.refetch()} />
      ) : (
        <DataTable
          caption="People who can import records into this form"
          rowKey={(row) => row.subjectId}
          rows={current}
          emptyMessage="Nobody can import records into this form yet."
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
                  aria-label={`Remove import permission for ${row.displayName}`}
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
        helpText="Changing import permission needs a fresh passkey confirmation. This synthetic stand-in exists only in local development and test; elsewhere the authority refuses the change until passkey step-up is available."
      />
      <div className="flex flex-wrap gap-2">
        <Button size="sm" busy={update.isPending && update.variables?.grant === true} disabled={personId === undefined || !stepUp || update.isPending} onClick={() => personId && update.mutate({ grant: true, userId: personId, displayName: nameOf(personId) })}>
          Grant import permission
        </Button>
      </div>
      {failure ? (
        <StatusMessage tone="danger" title={failure.code === "IMPORT_SELF_GRANT_REFUSED" ? "You cannot grant import permission to yourself" : failure.title}>
          {failure.code === "IMPORT_SELF_GRANT_REFUSED" ? SELF_GRANT_TEXT : failure.detail}
        </StatusMessage>
      ) : null}
      {done ? <StatusMessage tone="success" title="Import permission changed">{done}</StatusMessage> : null}
      <StatusMessage tone="info" title="About this list">
        Removing someone also needs the step-up confirmation above, and stops their imports before the next record. Teams cannot be given import permission, so changing team membership never changes who can import.
      </StatusMessage>
    </Card>
  );
}
