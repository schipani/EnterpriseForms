import { useApi, useRuntime } from "@enterpriseforms/app-runtime";
import type { UploadItem } from "@enterpriseforms/upload-manager";
import { Badge, Button, Card, DataTable, LoadingBlock, PageHeader, ProgressBar, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useEffect, useRef, useState } from "react";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";
import { uploadFailureText, uploadPhaseText, uploadSessionStateText } from "../model/uploadText";

export function useUploadItems(): readonly UploadItem[] {
  const { uploads } = useRuntime();
  const [items, setItems] = useState<readonly UploadItem[]>(() => uploads.snapshot());
  useEffect(() => uploads.subscribe(setItems), [uploads]);
  return items;
}

export function phaseTone(phase: UploadItem["phase"]): "info" | "success" | "warning" | "danger" | "neutral" {
  switch (phase) {
    case "Ready":
      return "success";
    case "Rejected":
    case "Failed":
      return "danger";
    case "Cancelled":
    case "Paused":
      return "neutral";
    case "Processing":
    case "Committing":
      return "warning";
    default:
      return "info";
  }
}

/** PG-010 Upload Center: in-tab uploads (durable across SPA navigation) plus server sessions that need a re-selected file. */
export function UploadCenterPage() {
  const formatter = useFormatter();
  const t = useText();
  const { uploads } = useRuntime();
  const api = useApi();
  const items = useUploadItems();
  const serverSessions = useQuery({ queryKey: ["uploads", "mine"], queryFn: () => api.uploads.mine().then((r) => r.result), refetchInterval: 5000 });
  const fileInput = useRef<HTMLInputElement>(null);
  const [resumeTarget, setResumeTarget] = useState<string | null>(null);
  const knownSessions = new Set(items.map((item) => item.uploadSessionId));

  return (
    <>
      <PageHeader title={t("jobs.uploadCenter.title")} lead={t("jobs.uploadCenter.lead")} />
      <Card title={t("jobs.uploadCenter.tabTitle")}>
        {items.length === 0 ? <p className="text-muted">{t("jobs.uploadCenter.tabEmpty")}</p> : null}
        <ul className="flex flex-col gap-3">
          {items.map((item) => (
            <li key={item.clientUploadId} className="rounded-control border border-line p-3">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <p className="font-medium">
                  <Link to="/app/records/$formRecordId" params={{ formRecordId: item.formRecordId }} search={{ tab: "documents" }} className="underline-offset-4 hover:underline">
                    {item.fileName}
                  </Link>
                </p>
                <Badge tone={phaseTone(item.phase)}>{uploadPhaseText(item.phase, item.processingStage)}</Badge>
              </div>
              <ProgressBar label={t("jobs.uploadCenter.transferLabel", { fileName: item.fileName })} value={item.transferredBytes} max={item.sizeBytes} />
              {item.errorCode ? (
                <p className="mt-1 text-sm text-danger">{uploadFailureText(item.errorCode)}</p>
              ) : null}
              <div className="mt-2 flex gap-2">
                {item.phase === "Failed" && item.hasBytes ? (
                  <Button size="sm" variant="secondary" onClick={() => uploads.retry(item.clientUploadId)}>
                    {t("jobs.uploadCenter.retry")}
                  </Button>
                ) : null}
                {item.phase === "Paused" && item.hasBytes ? (
                  <Button size="sm" variant="secondary" onClick={() => uploads.retry(item.clientUploadId)}>
                    {t("jobs.uploadCenter.resume")}
                  </Button>
                ) : null}
                {item.phase === "Queued" || item.phase === "Starting" || item.phase === "Transferring" ? (
                  <Button size="sm" variant="secondary" onClick={() => uploads.pause(item.clientUploadId)}>
                    {t("jobs.uploadCenter.pause")}
                  </Button>
                ) : null}
                {item.phase === "Queued" || item.phase === "Starting" || item.phase === "Transferring" || item.phase === "Paused" ? (
                  <Button size="sm" variant="secondary" onClick={() => uploads.cancel(item.clientUploadId)}>
                    {t("jobs.uploadCenter.cancel")}
                  </Button>
                ) : null}
                {item.phase === "Ready" || item.phase === "Rejected" || item.phase === "Failed" || item.phase === "Cancelled" ? (
                  <Button size="sm" variant="ghost" onClick={() => uploads.dismiss(item.clientUploadId)}>
                    {t("jobs.uploadCenter.dismiss")}
                  </Button>
                ) : null}
              </div>
            </li>
          ))}
        </ul>
      </Card>
      <div className="mt-6">
        <Card title={t("jobs.uploadCenter.serverTitle")} actions={<Button size="sm" variant="secondary" busy={serverSessions.isFetching} onClick={() => void serverSessions.refetch()}>{t("jobs.uploadCenter.refresh")}</Button>}>
          {serverSessions.isPending ? <LoadingBlock label={t("jobs.uploadCenter.loadingSessions")} /> : null}
          {serverSessions.isError ? <ErrorPanel error={serverSessions.error} onRetry={() => void serverSessions.refetch()} /> : null}
          {serverSessions.data ? (
            <DataTable
              caption={t("jobs.uploadCenter.serverCaption")}
              rowKey={(row) => row.uploadSessionId}
              rows={serverSessions.data.filter((session) => !knownSessions.has(session.uploadSessionId))}
              emptyMessage={t("jobs.uploadCenter.serverEmpty")}
              columns={[
                { key: "file", header: t("jobs.uploadCenter.columnFile"), isRowHeader: true, render: (row) => row.originalFileName },
                { key: "state", header: t("jobs.uploadCenter.columnState"), render: (row) => <Badge tone="neutral">{uploadSessionStateText(row.sessionState)}</Badge> },
                { key: "progress", header: t("jobs.uploadCenter.columnReceived"), render: (row) => t("jobs.uploadCenter.chunks", { received: formatter.number(row.receivedChunkIndexes.length), count: Number(row.expectedChunkCount) }) },
                { key: "expires", header: t("jobs.uploadCenter.columnExpires"), render: (row) => formatter.instant(row.sessionExpiresOn) },
                {
                  key: "actions",
                  header: t("jobs.uploadCenter.columnActions"),
                  isActions: true,
                  render: (row) =>
                    row.sessionState === "Open" ? (
                      <Button
                        size="sm"
                        variant="secondary"
                        onClick={() => {
                          setResumeTarget(row.uploadSessionId);
                          fileInput.current?.click();
                        }}
                      >
                        {t("jobs.uploadCenter.reselect")}
                      </Button>
                    ) : null,
                },
              ]}
            />
          ) : null}
          <input
            ref={fileInput}
            type="file"
            className="sr-only"
            aria-label={t("jobs.uploadCenter.reselectLabel")}
            onChange={(event) => {
              const file = event.target.files?.[0];
              const session = serverSessions.data?.find((candidate) => candidate.uploadSessionId === resumeTarget);
              event.target.value = "";
              if (!file || !session) {
                return;
              }
              const id = uploads.resume(session, file);
              if (!id) {
                window.alert(t("jobs.uploadCenter.mismatch"));
              }
            }}
          />
          <StatusMessage tone="info" title={t("jobs.uploadCenter.aboutTitle")}>
            {t("jobs.uploadCenter.aboutBody")}
          </StatusMessage>
        </Card>
      </div>
    </>
  );
}
