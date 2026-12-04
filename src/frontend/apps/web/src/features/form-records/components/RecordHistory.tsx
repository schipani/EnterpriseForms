import { useApi } from "@enterpriseforms/app-runtime";
import type { RecordVersionItemResponse, RecordVersionListResponse } from "@enterpriseforms/api-client";
import { Badge, Button, Card, DataTable, EmptyState, LoadingBlock, useFormatter } from "@enterpriseforms/ui";
import { useInfiniteQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";
import { actorText, changeText, importedText, type VersionItem } from "./historyModel";
import { formatDateTime } from "./recordList";

/**
 * Phase C6 M2 — History tab of the record workspace (owners and anyone else who can read the whole record). The list of saved
 * versions comes from the Authorization Authority, oldest first; opening a version checks it again before it is shown.
 */
export function RecordHistory({ formRecordId }: { formRecordId: string }) {
  useFormatter();
  const t = useText();
  const api = useApi();
  const history = useInfiniteQuery<RecordVersionListResponse>({
    queryKey: ["records", "versions", formRecordId],
    initialPageParam: undefined as number | undefined,
    queryFn: ({ pageParam, signal }) => api.records.versions(formRecordId, pageParam as number | undefined, signal).then((r) => r.result),
    getNextPageParam: (last) => (last.nextAfterRevision === null || last.nextAfterRevision === undefined ? undefined : Number(last.nextAfterRevision)),
  });
  const rows = (history.data?.pages ?? []).flatMap((page) => page.versions);
  const current = Number(history.data?.pages[0]?.currentContentRevision ?? 0);

  return (
    <Card
      title={t("formRecords.history.title")}
      actions={
        <Button variant="secondary" size="sm" aria-label={t("formRecords.history.refreshLabel")} busy={history.isFetching} onClick={() => void history.refetch()}>
          {t("formRecords.common.refresh")}
        </Button>
      }
    >
      <p className="text-sm text-muted">{t("formRecords.history.intro")}</p>
      {history.isPending ? <LoadingBlock label={t("formRecords.history.loading")} /> : null}
      {history.isError ? <ErrorPanel error={history.error} onRetry={() => void history.refetch()} /> : null}
      {history.data && rows.length === 0 ? <EmptyState title={t("formRecords.history.emptyTitle")}>{t("formRecords.history.emptyBody")}</EmptyState> : null}
      {rows.length > 0 ? (
        <>
          <DataTable
            caption={t("formRecords.history.caption")}
            rowKey={(row: RecordVersionItemResponse) => String(row.contentRevision)}
            rows={rows}
            columns={[
              {
                key: "version",
                header: t("formRecords.history.version"),
                isRowHeader: true,
                render: (row) => (
                  <span className="flex flex-wrap items-center gap-2">
                    <span>{t("formRecords.history.versionNumber", { version: String(row.contentRevision) })}</span>
                    {row.isCurrent ? <Badge tone="success">{t("formRecords.history.current")}</Badge> : null}
                  </span>
                ),
              },
              { key: "saved", header: t("formRecords.history.saved"), render: (row) => formatDateTime(row.acceptedOn) },
              { key: "by", header: t("formRecords.history.by"), render: (row) => (row.actorNameKind === "Directory" ? <bdi dir="auto">{actorText(row)}</bdi> : actorText(row)) },
              {
                key: "change",
                header: t("formRecords.history.change"),
                render: (row) => {
                  const change = changeText(row);
                  const imported = importedText(row as VersionItem, formatDateTime);
                  return (
                    <span className="flex flex-col">
                      <span className={change.notRecorded ? "text-muted" : undefined}>{change.text}</span>
                      {change.note ? <span className="text-xs text-muted">{change.note}</span> : null}
                      {imported ? (
                        <span className="text-xs text-muted">
                          <bdi dir="auto">{imported}</bdi>
                        </span>
                      ) : null}
                    </span>
                  );
                },
              },
              {
                key: "actions",
                header: t("formRecords.history.actions"),
                isActions: true,
                render: (row) =>
                  row.isCurrent ? (
                    <span className="text-sm text-muted">{t("formRecords.history.shownOnRecord")}</span>
                  ) : !row.verifiableNow ? (
                    <span className="text-sm text-muted">{t("formRecords.history.cannotOpen")}</span>
                  ) : (
                    <Link to="/app/records/$formRecordId/versions/$contentRevision" params={{ formRecordId, contentRevision: String(row.contentRevision) }} aria-label={t("formRecords.history.viewLabel", { version: String(row.contentRevision), current: String(current) })}>
                      <Button size="sm" variant="secondary">
                        {t("formRecords.history.view")}
                      </Button>
                    </Link>
                  ),
              },
            ]}
          />
          {rows.length > 1 ? (
            <div className="mt-3">
              {/* Phase C16 FR-C6-06: the previous version against the current one, changeable on the comparison page. */}
              <Link to="/app/records/$formRecordId/compare" params={{ formRecordId }} search={{ from: Number(current) - 1, to: Number(current) }}>
                <Button size="sm" variant="secondary">
                  {t("formRecords.history.compare")}
                </Button>
              </Link>
            </div>
          ) : null}
          {history.hasNextPage ? (
            <div className="mt-3">
              <Button variant="secondary" size="sm" busy={history.isFetchingNextPage} onClick={() => void history.fetchNextPage()}>
                {t("formRecords.history.more")}
              </Button>
            </div>
          ) : null}
        </>
      ) : null}
    </Card>
  );
}
