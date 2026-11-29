import type { DirectoryUserResponse } from "@enterpriseforms/api-client";
import { presentError, useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, Card, Checkbox, Select, StatusMessage } from "@enterpriseforms/ui";
import { useMutation } from "@tanstack/react-query";
import { useState } from "react";

const SELF_GRANT_TEXT = "You cannot grant export permission to yourself. Another security administrator must grant it.";

/**
 * Phase C12 (OD-C12-3 A; WP-0 §3.4): who may export this form's records (the Authority's `record_exporter` relation). Only security
 * administrators can change it, people only (never teams), each change with step-up; the Authority refuses a grant to the person making
 * it (EXPORT_SELF_GRANT_REFUSED). Exporting never gives read access: an exporter still exports only what they can read. The business API
 * has no read endpoint for the current list, so this card changes the relation and says so instead of showing an incomplete list.
 */
export function RecordExportersCard({ formDefinitionId, people }: { formDefinitionId: string; people: readonly DirectoryUserResponse[] }) {
  const api = useApi();
  const session = useSession();
  const [personId, setPersonId] = useState<string | undefined>(undefined);
  const [stepUp, setStepUp] = useState(false);
  const [done, setDone] = useState<string | null>(null);
  const update = useMutation({
    mutationFn: (change: { grant: boolean; userId: string }) =>
      api.forms.updateRecordExporters(formDefinitionId, { grantUserIds: change.grant ? [change.userId] : [], revokeUserIds: change.grant ? [] : [change.userId], useDevelopmentStepUp: stepUp }).then(() => change),
    onMutate: () => setDone(null),
    onSuccess: (change) => {
      const name = people.find((person) => person.userId === change.userId)?.displayName ?? "The person";
      setDone(change.grant ? `${name} can now export this form's records that they can read.` : `${name} can no longer export this form's records.`);
      setPersonId(undefined);
      setStepUp(false);
    },
  });

  if (!session.hasCapability("security.administer")) {
    return (
      <Card title="Who can export records">
        <p className="text-sm text-muted">Only security administrators can change who may export this form&apos;s records.</p>
      </Card>
    );
  }
  const failure = update.isError ? presentError(update.error) : null;
  return (
    <Card title="Who can export records">
      <p className="text-sm">Exporting needs this permission on every exported form, in addition to read access to each exported item. Reading, owning or designing records never allows exporting them.</p>
      <Select label="Person" value={personId} placeholder="Choose a person" options={people.map((user) => ({ value: user.userId, label: user.displayName }))} onValueChange={setPersonId} />
      <Checkbox
        label="Confirm with the development-only step-up"
        checked={stepUp}
        onCheckedChange={setStepUp}
        helpText="Changing export permission needs a fresh passkey confirmation. This synthetic stand-in exists only in local development and test; elsewhere the authority refuses the change until passkey step-up is available."
      />
      <div className="flex flex-wrap gap-2">
        <Button size="sm" busy={update.isPending && update.variables?.grant === true} disabled={personId === undefined || !stepUp || update.isPending} onClick={() => personId && update.mutate({ grant: true, userId: personId })}>
          Grant export permission
        </Button>
        <Button size="sm" variant="secondary" busy={update.isPending && update.variables?.grant === false} disabled={personId === undefined || !stepUp || update.isPending} onClick={() => personId && update.mutate({ grant: false, userId: personId })}>
          Remove export permission
        </Button>
      </div>
      {failure ? (
        <StatusMessage tone="danger" title={failure.code === "EXPORT_SELF_GRANT_REFUSED" ? "You cannot grant export permission to yourself" : failure.title}>
          {failure.code === "EXPORT_SELF_GRANT_REFUSED" ? SELF_GRANT_TEXT : failure.detail}
        </StatusMessage>
      ) : null}
      {done ? <StatusMessage tone="success" title="Export permission changed">{done}</StatusMessage> : null}
      <StatusMessage tone="info" title="About this list">
        The current Record exporters are not listed here yet. Teams cannot be given export permission, so changing team membership never changes who can export.
      </StatusMessage>
    </Card>
  );
}
