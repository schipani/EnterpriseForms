import type { ExportJobResponse, ImportJobResponse } from "@enterpriseforms/api-client";
import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, EmptyState, LoadingBlock, PageHeader, ProgressBar, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Link, useRouterState } from "@tanstack/react-router";
import { useCallback, useEffect, useState } from "react";
import { exportKeys, isOpenExport, useExportRunner } from "../../exports";
import { importKeys, isExecutableImport, useImportRunner } from "../../imports";
import { ErrorPanel } from "../../support";
import { ExportJobCard } from "../components/ExportJobCard";
import { ImportJobCard } from "../components/ImportJobCard";
import { useText } from "../i18n";
import { uploadFailureText, uploadSessionStateText, uploadSessionStateTone } from "../model/uploadText";

/**
 * PG-026 personal exports, imports and background jobs (`/app/jobs`; WP-0 §3.6, §5 "Pages"). One independently refreshable card per export
 * (ADR-PB-007), one independently refreshable card per import (Phase C13 WP-0 §3.12), the open upload sessions from `/api/v1/my-upload-jobs` and a link to the Upload Center (PG-010, unchanged). Every
 * query is keyed by the organization and the cache is cleared on a tenant switch, so another organization's jobs are never shown.
 */
export function JobsPage() {
  const t = useText();
  const api = useApi();
  const session = useSession();
  const organizationId = session.session?.organizationId ?? null;
  const runner = useExportRunner();
  const created = useRouterState({ select: (state) => state.location.state.createdExportJobId });
  // The pages shown are bound to the organization: a tenant switch starts again from the first page (review finding 11a), so no cursor of
  // another organization is ever sent.
  const [paging, setPaging] = useState<{ organizationId: string | null; pages: string[] }>({ organizationId, pages: [""] });
  const pages = paging.organizationId === organizationId ? paging.pages : [""];
  const addPage = (next: string) => setPaging((current) => ({ organizationId, pages: [...(current.organizationId === organizationId ? current.pages : [""]), next] }));
  // A tab that lists an open export also advances it (or waits for the tab that does), so closing that tab does not pause it.
  const track = useCallback((jobs: ExportJobResponse[]) => jobs.filter(isOpenExport).forEach((job) => runner?.track(job)), [runner]);
  return (
    <>
      <PageHeader
        title={t("jobs.page.title")}
        lead={t("jobs.page.lead")}
        actions={
          <>
            <Link to="/app/exports/new">
              <Button>{t("jobs.page.newExport")}</Button>
            </Link>
            <Link to="/app/imports/new">
              <Button variant="secondary">{t("jobs.page.newImport")}</Button>
            </Link>
          </>
        }
      />
      <div className="flex flex-col gap-6">
        <section aria-labelledby="exports-heading" className="flex flex-col gap-3">
          <h2 id="exports-heading" className="text-xl font-semibold">
            {t("jobs.exports.heading")}
          </h2>
          {pages.map((cursor, index) => (
            <ExportPage
              key={`${organizationId ?? "none"}:${cursor || "first"}`}
              organizationId={organizationId}
              cursor={cursor}
              createdExportJobId={created}
              onTrack={track}
              onMore={index === pages.length - 1 ? addPage : undefined}
              load={(signal) => api.exports.mine(cursor || undefined, signal).then((r) => r.result)}
            />
          ))}
        </section>
        <ImportJobs />
        <UploadJobs />
      </div>
    </>
  );
}

function ExportPage({
  organizationId,
  cursor,
  createdExportJobId,
  onTrack,
  onMore,
  load,
}: {
  organizationId: string | null;
  cursor: string;
  createdExportJobId: string | undefined;
  onTrack: (jobs: ExportJobResponse[]) => void;
  onMore: ((cursor: string) => void) | undefined;
  load: (signal: AbortSignal) => Promise<{ items: ExportJobResponse[]; nextCursor: string | null }>;
}) {
  const t = useText();
  const list = useQuery({ queryKey: [...exportKeys.all(organizationId), "mine", cursor], queryFn: ({ signal }) => load(signal) });
  useEffect(() => {
    if (list.data) {
      onTrack(list.data.items);
    }
    // Tracking is idempotent (one loop per job per tab) and only needed when the list changes.
  }, [list.data, onTrack]);
  if (list.isPending) {
    return <LoadingBlock label={t("jobs.exports.loading")} />;
  }
  if (list.isError) {
    return <ErrorPanel error={list.error} onRetry={() => void list.refetch()} />;
  }
  const items = list.data.items;
  if (items.length === 0 && cursor === "") {
    return (
      <EmptyState
        title={t("jobs.exports.emptyTitle")}
        actions={
          <Link to="/app/exports/new">
            <Button variant="secondary">{t("jobs.page.newExport")}</Button>
          </Link>
        }
      >
        {t("jobs.exports.emptyBody")}
      </EmptyState>
    );
  }
  return (
    <>
      <ul className="flex flex-col gap-3" aria-label={cursor ? t("jobs.exports.listOlder") : t("jobs.exports.listNewest")}>
        {items.map((job) => (
          <li key={job.exportJobId}>
            <ExportJobCard initial={job} focusOnMount={job.exportJobId === createdExportJobId} />
          </li>
        ))}
      </ul>
      {list.data.nextCursor && onMore ? (
        <div>
          <Button variant="secondary" onClick={() => onMore(list.data.nextCursor!)}>
            {t("jobs.exports.showOlder")}
          </Button>
        </div>
      ) : null}
    </>
  );
}

/**
 * The person's imports (Phase C13 WP-0 §3.12): one independently refreshable card each, paged like the exports and keyed by the
 * organization. A tab that lists an approved import also advances it (or waits for the tab that does).
 */
function ImportJobs() {
  const t = useText();
  const api = useApi();
  const session = useSession();
  const organizationId = session.session?.organizationId ?? null;
  const runner = useImportRunner();
  const [paging, setPaging] = useState<{ organizationId: string | null; pages: string[] }>({ organizationId, pages: [""] });
  const pages = paging.organizationId === organizationId ? paging.pages : [""];
  const addPage = (next: string) => setPaging((current) => ({ organizationId, pages: [...(current.organizationId === organizationId ? current.pages : [""]), next] }));
  const track = useCallback((jobs: ImportJobResponse[]) => jobs.filter(isExecutableImport).forEach((job) => runner?.track(job)), [runner]);
  return (
    <section aria-labelledby="imports-heading" className="flex flex-col gap-3">
      <h2 id="imports-heading" className="text-xl font-semibold">
        {t("jobs.imports.heading")}
      </h2>
      {pages.map((cursor, index) => (
        <ImportPage key={`${organizationId ?? "none"}:${cursor || "first"}`} organizationId={organizationId} cursor={cursor} onTrack={track} onMore={index === pages.length - 1 ? addPage : undefined} load={(signal) => api.imports.mine(cursor || undefined, signal).then((r) => r.result)} />
      ))}
    </section>
  );
}

function ImportPage({
  organizationId,
  cursor,
  onTrack,
  onMore,
  load,
}: {
  organizationId: string | null;
  cursor: string;
  onTrack: (jobs: ImportJobResponse[]) => void;
  onMore: ((cursor: string) => void) | undefined;
  load: (signal: AbortSignal) => Promise<{ jobs: ImportJobResponse[]; nextCursor: string | null }>;
}) {
  const t = useText();
  const list = useQuery({ queryKey: importKeys.mine(organizationId, cursor), queryFn: ({ signal }) => load(signal) });
  useEffect(() => {
    if (list.data) onTrack(list.data.jobs);
  }, [list.data, onTrack]);
  if (list.isPending) {
    return <LoadingBlock label={t("jobs.imports.loading")} />;
  }
  if (list.isError) {
    return <ErrorPanel error={list.error} onRetry={() => void list.refetch()} />;
  }
  const items = list.data.jobs;
  if (items.length === 0 && cursor === "") {
    return (
      <EmptyState
        title={t("jobs.imports.emptyTitle")}
        actions={
          <Link to="/app/imports/new">
            <Button variant="secondary">{t("jobs.page.newImport")}</Button>
          </Link>
        }
      >
        {t("jobs.imports.emptyBody")}
      </EmptyState>
    );
  }
  return (
    <>
      <ul className="flex flex-col gap-3" aria-label={cursor ? t("jobs.imports.listOlder") : t("jobs.imports.listNewest")}>
        {items.map((job) => (
          <li key={job.importJobId}>
            <ImportJobCard initial={job} />
          </li>
        ))}
      </ul>
      {list.data.nextCursor && onMore ? (
        <div>
          <Button variant="secondary" onClick={() => onMore(list.data.nextCursor!)}>
            {t("jobs.imports.showOlder")}
          </Button>
        </div>
      ) : null}
    </>
  );
}

/** The person's upload sessions on the server (the `/api/v1/my-upload-jobs` cards); transfers and resumption stay in the Upload Center. */
function UploadJobs() {
  const t = useText();
  const formatter = useFormatter();
  const api = useApi();
  const session = useSession();
  const sessions = useQuery({ queryKey: ["uploads", "mine", session.session?.organizationId ?? "none"], queryFn: ({ signal }) => api.uploads.mine(undefined, signal).then((r) => r.result) });
  return (
    <section aria-labelledby="uploads-heading" className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 id="uploads-heading" className="text-xl font-semibold">
          {t("jobs.uploads.heading")}
        </h2>
        <div className="flex flex-wrap gap-2">
          <Button size="sm" variant="secondary" aria-label={t("jobs.uploads.refreshLabel")} busy={sessions.isFetching} onClick={() => void sessions.refetch()}>
            {t("jobs.uploads.refresh")}
          </Button>
          <Link to="/app/uploads">
            <Button size="sm" variant="secondary">
              {t("jobs.uploads.uploadCenter")}
            </Button>
          </Link>
        </div>
      </div>
      {sessions.isPending ? <LoadingBlock label={t("jobs.uploads.loading")} /> : null}
      {sessions.isError ? <ErrorPanel error={sessions.error} onRetry={() => void sessions.refetch()} /> : null}
      {sessions.data && sessions.data.length === 0 ? <p className="text-sm text-muted">{t("jobs.uploads.empty")}</p> : null}
      {sessions.data && sessions.data.length > 0 ? (
        <ul className="flex flex-col gap-3" aria-label={t("jobs.uploads.list")}>
          {sessions.data.map((upload) => (
            <li key={upload.uploadSessionId}>
              <Card as="article" title={upload.originalFileName}>
                <div className="flex flex-wrap items-center gap-2 text-sm">
                  <Badge tone={uploadSessionStateTone(upload.sessionState)}>{uploadSessionStateText(upload.sessionState)}</Badge>
                  <span className="text-muted">{t("jobs.uploads.expires", { time: formatter.instant(upload.sessionExpiresOn) })}</span>
                </div>
                <ProgressBar label={t("jobs.uploads.receivedLabel", { fileName: upload.originalFileName })} value={upload.receivedChunkIndexes.length} max={Number(upload.expectedChunkCount)} />
                {upload.failureReasonCode ? (
                  <StatusMessage announce={false} tone="danger" title={t("jobs.uploads.stopped")}>
                    {uploadFailureText(upload.failureReasonCode)}
                  </StatusMessage>
                ) : null}
              </Card>
            </li>
          ))}
        </ul>
      ) : null}
    </section>
  );
}
