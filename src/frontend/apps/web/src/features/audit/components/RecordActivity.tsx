import { presentError, useApi } from "@enterpriseforms/app-runtime";
import { Button, LoadingBlock, StatusMessage } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";
import { AuditStatement } from "../i18n/auditCodes";
import { ActivityTimeline } from "./ActivityTimeline";

export function RecordActivity({ formRecordId }: { formRecordId: string }) {
  const api = useApi();
  const t = useText();
  const activity = useQuery({ queryKey: ["audit", "record", formRecordId], queryFn: () => api.audit.record(formRecordId).then((r) => r.result) });
  if (activity.isPending) {
    return <LoadingBlock label={t("audit.activity.loading")} />;
  }
  if (activity.isError) {
    // Expected refusal (the person can't read the whole record, e.g. a field-share recipient who opened the address directly,
    // or access was just removed): a plain unavailable state, not a technical error. Real failures keep the error panel.
    const refusal = presentError(activity.error);
    if (refusal.status === 404 || refusal.status === 403) {
      return (
        <StatusMessage tone="info" title={t("audit.activity.unavailableTitle")}>
          {t("audit.activity.unavailableBody")}
        </StatusMessage>
      );
    }
    return <ErrorPanel error={activity.error} onRetry={() => void activity.refetch()} />;
  }
  return (
    <div className="flex flex-col gap-3">
      <div className="flex items-center justify-between gap-2">
        <StatusMessage tone="info" title={t("audit.activity.trustNoteTitle")}>
          <AuditStatement code={activity.data.trustNoteCode} text={activity.data.trustNote} />
        </StatusMessage>
        <Button size="sm" variant="secondary" busy={activity.isFetching} onClick={() => void activity.refetch()}>
          {t("audit.common.refresh")}
        </Button>
      </div>
      <ActivityTimeline events={activity.data.events} />
    </div>
  );
}
