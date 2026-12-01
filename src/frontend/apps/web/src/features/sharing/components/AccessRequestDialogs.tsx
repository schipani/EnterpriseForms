import { ACCESS_REQUEST_REASONS, type AccessRequestResponse } from "@enterpriseforms/api-client";
import { useApi } from "@enterpriseforms/app-runtime";
import { Button, Dialog, LoadingBlock, Select, StatusMessage } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { lookup, t, useText } from "../i18n";
import { CreateShareDialog } from "./RecordAccessPanel";

const NO_REASON = "none";

/**
 * Fixed description of a reason code (C-204): the API carries only the code, rendered from the catalog in the interface language.
 * A code this client does not know (version skew) is shown as "Reason not available", never as the code's English description.
 */
export function reasonDescription(code: string | null | undefined): string {
  if (!code) {
    return t("sharing.request.noReason");
  }
  return lookup(`sharing.requestReason.${code}`) ?? t("sharing.requestReason.unknown");
}

/**
 * C11 WP1 (PG-065): ask for more access to a record you can already see. The reason is chosen from a fixed list (C-204); there is no free text.
 * The owner or a manager of the record decides; nothing changes until they approve.
 */
export function RequestAccessDialog({ formRecordId, onClose }: { formRecordId: string; onClose: () => void }) {
  const t = useText();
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
      title={t("sharing.request.title")}
      description={t("sharing.request.description")}
      locked={submit.isPending}
      footer={
        submit.isSuccess ? (
          <Button onClick={onClose}>{t("sharing.common.close")}</Button>
        ) : (
          <>
            <Button variant="secondary" onClick={onClose} disabled={submit.isPending}>
              {t("sharing.common.cancel")}
            </Button>
            <Button busy={submit.isPending} onClick={() => submit.mutate()}>
              {t("sharing.request.send")}
            </Button>
          </>
        )
      }
    >
      {submit.isSuccess ? (
        <StatusMessage tone="success" title={t("sharing.request.sentTitle")}>{t("sharing.request.sentBody")}</StatusMessage>
      ) : (
        <div className="flex flex-col gap-3">
          <Select
            label={t("sharing.request.accessNeeded")}
            required
            value={role}
            options={[
              { value: "Reader", label: t("sharing.request.roleReader") },
              { value: "Contributor", label: t("sharing.request.roleContributor") },
              { value: "Manager", label: t("sharing.request.roleManager") },
            ]}
            onValueChange={setRole}
          />
          <Select
            label={t("sharing.common.reason")}
            value={reason}
            options={[{ value: NO_REASON, label: t("sharing.request.noReason") }, ...ACCESS_REQUEST_REASONS.map((r) => ({ value: r.code, label: reasonDescription(r.code) }))]}
            helpText={t("sharing.request.reasonHelp")}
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
  const t = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const formRecordId = request.formRecordId ?? "";
  // One key for every attempt of this approval: a retry after a network failure replays it (review C11-R2 #2).
  const [approvalKey] = useState(() => (typeof crypto !== "undefined" && "randomUUID" in crypto ? crypto.randomUUID() : `${Date.now()}-${Math.random().toString(16).slice(2)}`));
  const projection = useQuery({ queryKey: ["records", "projection", formRecordId], queryFn: ({ signal }) => api.records.projection(formRecordId, signal).then((r) => r.result), enabled: formRecordId !== "" });
  if (projection.isPending || projection.isError) {
    return (
      <Dialog open onOpenChange={(next) => (next ? undefined : onClose())} title={t("sharing.request.approveTitle")} description={t("sharing.request.approveLoadingDescription")}>
        {projection.isPending ? <LoadingBlock label={t("sharing.request.loadingRecord")} /> : <ErrorPanel error={projection.error} onRetry={() => void projection.refetch()} />}
      </Dialog>
    );
  }
  return (
    <CreateShareDialog
      formRecordId={formRecordId}
      projection={projection.data}
      contributorWritesEnabled={projection.data.permissions.contributorWritesEnabled}
      onClose={onClose}
      title={t("sharing.request.approveTitle")}
      initialRole={request.requestedAccessRole}
      fixedRecipient={{ userId: request.requesterUserId ?? "", displayName: request.requesterDisplayName ?? t("sharing.request.theRequester") }}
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
