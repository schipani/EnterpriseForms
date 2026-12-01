import type { RecordSecurityHistoryItemResponse } from "@enterpriseforms/api-client";
import { useApi } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, LoadingBlock, StatusMessage, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { ErrorPanel } from "../../support";
import { codeText, lookup, useText, type SharingText } from "../i18n";

/** Only an Effective command is in force; every other state is shown as such (A11). */
function StateBadge({ state }: { state: string }) {
  const t = useText();
  if (state === "Effective") {
    return <Badge tone="success">{t("sharing.common.inEffect")}</Badge>;
  }
  if (state === "CommittedAwaitingProjection" || state === "Pending") {
    return <Badge tone="warning">{t("sharing.common.pending")}</Badge>;
  }
  return <Badge tone="neutral">{state}</Badge>;
}

function describe(item: RecordSecurityHistoryItemResponse, t: SharingText): string[] {
  return item.changes.map((change) => {
    const name = change.subjectDisplayName ?? change.subjectId ?? t("sharing.history.unknownSubject");
    const id = change.recordShareId ?? "";
    switch (change.changeKind) {
      case "OwnerAdded":
        return change.subjectKind === "Team" ? t("sharing.history.newOwnerTeam", { name }) : t("sharing.history.newOwner", { name });
      case "OwnerRemoved":
        return change.subjectKind === "Team" ? t("sharing.history.previousOwnerTeam", { name }) : t("sharing.history.previousOwner", { name });
      case "ShareCreated":
        return t("sharing.history.shareCreated", { id });
      case "ShareScopeChanged":
        return change.shareExpiresOn ? t("sharing.history.shareChangedExpires", { id, expires: getActiveFormatter().instant(change.shareExpiresOn) }) : t("sharing.history.shareChanged", { id });
      case "ShareEnded":
        if (change.shareEndState === "Invalidated") {
          return lookup(`sharing.history.ended.${change.invalidationReasonCode ?? ""}`, { id }) ?? t("sharing.history.endedOther", { id });
        }
        return change.shareEndState === "Expired" ? t("sharing.history.shareExpired", { id }) : t("sharing.history.shareRevoked", { id });
      default:
        return change.changeKind;
    }
  });
}

/**
 * C10 M3 (WP-0 Section 3.5, D10-11): the record's sharing and ownership changes as the authorization authority committed them,
 * newest first. A change awaiting projection is labelled Pending and never presented as in effect.
 */
export function RecordSecurityHistoryCard({ formRecordId }: { formRecordId: string }) {
  useFormatter();
  const t = useText();
  const api = useApi();
  const history = useQuery({
    queryKey: ["shares", formRecordId, "authority-history"],
    queryFn: ({ signal }) => api.shares.history(formRecordId, signal).then((r) => r.result),
  });
  return (
    <Card
      title={t("sharing.history.title")}
      aria-label={t("sharing.history.title")}
      actions={
        <Button size="sm" variant="secondary" busy={history.isFetching} onClick={() => void history.refetch()}>
          {t("sharing.common.refresh")}
        </Button>
      }
    >
      {history.isPending ? <LoadingBlock label={t("sharing.history.loading")} /> : null}
      {history.isError ? <ErrorPanel error={history.error} onRetry={() => void history.refetch()} /> : null}
      {history.data ? (
        history.data.items.length === 0 ? (
          <p className="text-sm text-muted">{t("sharing.history.empty")}</p>
        ) : (
          <ol className="flex flex-col gap-3" aria-label={t("sharing.history.listLabel")}>
            {history.data.items.map((item) => (
              <li key={item.securityCommandId} className="rounded-control border border-line p-3">
                <div className="flex flex-wrap items-center gap-2">
                  <span className="font-medium">{codeText("sharing.history.command", item.commandKind)}</span>
                  <StateBadge state={item.commandState} />
                  <span className="text-sm text-muted">{getActiveFormatter().instant(item.occurredOn)}</span>
                  {item.actorDisplayName ? <span className="text-sm text-muted">{t("sharing.history.by", { name: item.actorDisplayName })}</span> : null}
                </div>
                <ul className="mt-1 list-disc pl-5 text-sm">
                  {describe(item, t).map((line, index) => (
                    <li key={index}>{line}</li>
                  ))}
                </ul>
              </li>
            ))}
          </ol>
        )
      ) : null}
      {history.data?.truncated ? <StatusMessage tone="info" title={t("sharing.history.truncated")} /> : null}
      <p className="mt-2 text-sm text-muted">{t("sharing.history.note")}</p>
    </Card>
  );
}
