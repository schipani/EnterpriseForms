import { ACCESS_REQUEST_REASONS, type AccessRequestResponse } from "@enterpriseforms/api-client";
import { useApi } from "@enterpriseforms/app-runtime";
import { Button, Dialog, LoadingBlock, Select, StatusMessage } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { CreateShareDialog } from "./RecordAccessPanel";

const ROLE_OPTIONS = [
  { value: "Reader", label: "Reader — view more of this record" },
  { value: "Contributor", label: "Contributor — view and change shared values" },
  { value: "Manager", label: "Manager — view and share with others" },
];

const NO_REASON = "none";

/** Fixed description of a reason code (C-204): the API carries only the code. */
export function reasonDescription(code: string | null | undefined): string {
  return ACCESS_REQUEST_REASONS.find((reason) => reason.code === code)?.description ?? "No reason given";
}

/**
 * C11 WP1 (PG-065): ask for more access to a record you can already see. The reason is chosen from a fixed list (C-204); there is no free text.
 * The owner or a manager of the record decides; nothing changes until they approve.
 */
export function RequestAccessDialog({ formRecordId, onClose }: { formRecordId: string; onClose: () => void }) {
  const api = useApi();
  const queryClient = useQueryClient();
  const [role, setRole] = useState("Reader");
  const [reason, setReason] = useState(NO_REASON);
  const submit = useMutation({
    mutationFn: () => api.accessRequests.submit(formRecordId, { requestedAccessRole: role, ...(reason === NO_REASON ? {} : { requestReasonCode: reason }) }).then((r) => r.result),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ["access-requests"] });
    },
  });
  return (
    <Dialog
      open
      onOpenChange={(next) => (next ? undefined : onClose())}
      title="Request more access"
      description="Your request goes to the record's owner and access managers. Nothing changes until one of them approves it."
      locked={submit.isPending}
      footer={
        submit.isSuccess ? (
          <Button onClick={onClose}>Close</Button>
        ) : (
          <>
            <Button variant="secondary" onClick={onClose} disabled={submit.isPending}>
              Cancel
            </Button>
            <Button busy={submit.isPending} onClick={() => submit.mutate()}>
              Send request
            </Button>
          </>
        )
      }
    >
      {submit.isSuccess ? (
        <StatusMessage tone="success" title="Request sent">You can follow it under Access requests.</StatusMessage>
      ) : (
        <div className="flex flex-col gap-3">
          <Select label="Access you need" required value={role} options={ROLE_OPTIONS} onValueChange={setRole} />
          <Select
            label="Reason"
            value={reason}
            options={[{ value: NO_REASON, label: "No reason given" }, ...ACCESS_REQUEST_REASONS.map((r) => ({ value: r.code, label: r.description }))]}
            helpText="Choose the closest reason. There is no free-text field, so no confidential information is sent with a request."
            onValueChange={setReason}
          />
          {submit.isError ? <ErrorPanel error={submit.error} /> : null}
        </div>
      )}
    </Dialog>
  );
}

/**
 * C11 WP1 (WP-0 Section 3.1, R-1): approve by choosing the scope in the C10 share dialog with the recipient fixed to the requester. The approval
 * endpoint runs the C10 CreateShare command, so step-up, delegation limits and revisions are C10's; a pending command is reported, not hidden.
 */
export function ApproveAccessRequestDialog({ request, onClose }: { request: AccessRequestResponse; onClose: () => void }) {
  const api = useApi();
  const queryClient = useQueryClient();
  const formRecordId = request.formRecordId ?? "";
  // One key for every attempt of this approval: a retry after a network failure replays it (review C11-R2 #2).
  const [approvalKey] = useState(() => (typeof crypto !== "undefined" && "randomUUID" in crypto ? crypto.randomUUID() : `${Date.now()}-${Math.random().toString(16).slice(2)}`));
  const projection = useQuery({ queryKey: ["records", "projection", formRecordId], queryFn: ({ signal }) => api.records.projection(formRecordId, signal).then((r) => r.result), enabled: formRecordId !== "" });
  if (projection.isPending || projection.isError) {
    return (
      <Dialog open onOpenChange={(next) => (next ? undefined : onClose())} title="Approve access request" description="Loading the record you are sharing.">
        {projection.isPending ? <LoadingBlock label="Loading the record" /> : <ErrorPanel error={projection.error} onRetry={() => void projection.refetch()} />}
      </Dialog>
    );
  }
  return (
    <CreateShareDialog
      formRecordId={formRecordId}
      projection={projection.data}
      contributorWritesEnabled={projection.data.permissions.contributorWritesEnabled}
      onClose={onClose}
      title="Approve access request"
      initialRole={request.requestedAccessRole}
      fixedRecipient={{ userId: request.requesterUserId ?? "", displayName: request.requesterDisplayName ?? "The requester" }}
      submit={async (scope) => {
        const result = await api.accessRequests.approve(request.recordAccessRequestId, {
          recipientRole: scope.role,
          fieldKeys: scope.fieldKeys,
          useDevelopmentStepUp: scope.useDevelopmentStepUp,
          ...(scope.documents ? { documents: scope.documents } : {}),
        }, approvalKey);
        await queryClient.invalidateQueries({ queryKey: ["access-requests"] });
        await queryClient.invalidateQueries({ queryKey: ["shares", formRecordId] });
        return result.result;
      }}
    />
  );
}
