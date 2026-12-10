import type { ExportJobResponse, ExportSigningKeyResponse } from "@enterpriseforms/api-client";
import { EXPORT_CONTENT_PATH, EXPORT_MANIFEST_SIGNATURE_PATH, OperationError, resolvePath, useApi, useSession } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, Checkbox, Dialog, ProgressBar, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";
import { exportErrorMessage, exportFailureText, exportFormatLabel, exportInvalidationText, exportKeys, exportRunnerStopText, exportStateLabel, exportStateTone, formatBytes, isOpenExport, newerJob, useExportRunner, useExportRunnerEntry, type RunnerEntry } from "../../exports";
import { useText } from "../i18n";
import { startBrowserDownload } from "./browserDownload";

export const exportJobKey = (organizationId: string | null, exportJobId: string) => [...exportKeys.all(organizationId), "job", exportJobId] as const;

/** Runner phases in which this tab (or another tab of this browser) is preparing the export, so it is not paused. */
const ACTIVE_PHASES = new Set<RunnerEntry["phase"]>(["queued", "waiting-for-other-tab", "advancing", "backing-off"]);

/** After a browser-native download starts, the card reads the job again (a refused download can withdraw the export; review finding 1). */
const DOWNLOAD_REFRESH_DELAY_MS = 1500;

/**
 * One export on PG-026 (WP-0 §3.6, §3.8.1, §3.9): its own query and refresh button (ADR-PB-007), state and progress announced politely,
 * the paused notice and "Resume here", cancel and retry with If-Match, a step-up download authorization followed by a browser-native
 * download, the manifest digest with the organization and signing-key fingerprint beside it, and how to verify the signature.
 */
export function ExportJobCard({ initial, focusOnMount = false }: { initial: ExportJobResponse; focusOnMount?: boolean }) {
  const t = useText();
  const formatter = useFormatter();
  const api = useApi();
  const session = useSession();
  const organizationId = session.session?.organizationId ?? null;
  const queryClient = useQueryClient();
  const runner = useExportRunner();
  const entry = useExportRunnerEntry(initial.exportJobId);
  const id = initial.exportJobId;
  const runnerActive = entry !== undefined && ACTIVE_PHASES.has(entry.phase);
  const query = useQuery({
    queryKey: exportJobKey(organizationId, id),
    queryFn: ({ signal }) => api.exports.get(id, signal, "polling").then((r) => r.result),
    initialData: initial,
    // While nothing in this browser prepares it (another device, or paused), re-read it now and then; the runner reports its own steps.
    refetchInterval: (q) => (q.state.data && isOpenExport(q.state.data) && !runnerActive ? 10_000 : false),
  });
  const job = newerJob(newerJob(initial, query.data), entry?.job) ?? initial;
  useEffect(() => {
    if (query.data) {
      runner?.observe(query.data);
    }
  }, [query.data, runner]);
  const store = (next: ExportJobResponse) => {
    queryClient.setQueryData(exportJobKey(organizationId, id), next);
    runner?.observe(next);
  };

  const headingRef = useRef<HTMLSpanElement>(null);
  useEffect(() => {
    if (focusOnMount) {
      headingRef.current?.focus();
    }
  }, [focusOnMount]);
  // After a successful Cancel or Resume the control that opened the dialog is gone, so the dialog returns focus to the card heading once
  // it has closed (review finding 10); dismissing the dialog returns focus to the opener as usual.
  const focusHeadingOnClose = useRef(false);
  const returnFocusTo = () => {
    if (!focusHeadingOnClose.current) {
      return null;
    }
    focusHeadingOnClose.current = false;
    return headingRef.current;
  };

  const [confirmCancel, setConfirmCancel] = useState(false);
  const cancel = useMutation({
    mutationFn: async () => {
      try {
        return (await api.exports.cancel(id, job.jobRevision)).result;
      } catch (error) {
        // The runner advances the job while the dialog is open: on a stale ETag read it once and cancel what is there now.
        if (error instanceof OperationError && error.status === 412) {
          const current = (await api.exports.get(id)).result;
          return (await api.exports.cancel(id, current.jobRevision)).result;
        }
        throw error;
      }
    },
    onSuccess: (next) => {
      store(next);
      focusHeadingOnClose.current = true;
      setConfirmCancel(false);
    },
  });
  const retry = useMutation({
    mutationFn: () => api.exports.retry(id, job.jobRevision).then((r) => r.result),
    onSuccess: (next) => {
      store(next);
      runner?.track(next);
      headingRef.current?.focus();
    },
    onError: () => void query.refetch(),
  });

  const [resumeOpen, setResumeOpen] = useState(false);
  const [resumeStepUp, setResumeStepUp] = useState(false);
  const resume = useMutation({
    mutationFn: () => {
      if (runner) {
        return runner.resumeHere(id, resumeStepUp);
      }
      return api.exports.advance(id, { resumeInThisSession: true, useDevelopmentStepUp: resumeStepUp }).then((r) => r.result);
    },
    onSuccess: (next) => {
      queryClient.setQueryData(exportJobKey(organizationId, id), next);
      focusHeadingOnClose.current = true;
      setResumeOpen(false);
      setResumeStepUp(false);
    },
  });

  const [downloadOpen, setDownloadOpen] = useState(false);
  const [downloadStepUp, setDownloadStepUp] = useState(false);
  // The last download authorization of this tab. It is single use, so it is never offered again as a link; it only names the consumed
  // authorization when another session reads the signature (WP-0 §3.8.1).
  const [lastAuthorization, setLastAuthorization] = useState<{ id: string } | null>(null);
  const refreshTimer = useRef<ReturnType<typeof setTimeout> | null>(null);
  useEffect(
    () => () => {
      if (refreshTimer.current) clearTimeout(refreshTimer.current);
    },
    [],
  );
  const download = useMutation({
    mutationFn: () => api.exports.authorizeDownload(id, downloadStepUp).then((r) => r.result),
    onSuccess: (authorization) => {
      const url = `${resolvePath(EXPORT_CONTENT_PATH, { exportJobId: id })}?downloadAuthorizationId=${encodeURIComponent(authorization.downloadAuthorizationId)}`;
      setLastAuthorization({ id: authorization.downloadAuthorizationId });
      setDownloadOpen(false);
      setDownloadStepUp(false);
      startBrowserDownload(url);
      // A refused download (the export was withdrawn while it was verified, or the service was unavailable) is a failed download in the
      // browser, not a page: read the job shortly after so the card shows what happened.
      if (refreshTimer.current) clearTimeout(refreshTimer.current);
      refreshTimer.current = setTimeout(() => void query.refetch(), DOWNLOAD_REFRESH_DELAY_MS);
    },
    onError: () => void query.refetch(),
  });

  const ready = job.exportJobState === "Ready";
  const open = isOpenExport(job);
  const csv = job.exportFormat === "Csv";
  // "Stopped in this tab" (review finding 2): this tab's loop ended without a terminal state; the export itself goes on and can be
  // continued here. It is distinct from "Paused", where nothing in this browser is preparing the export.
  const stoppedHere = open && entry?.phase === "stopped";
  const paused = open && !stoppedHere && !(entry !== undefined && ACTIVE_PHASES.has(entry.phase));
  const resumeRequired = open && entry?.phase === "resume-required";
  // The session the export is bound to reads the signature directly; another session that downloaded it names its consumed download
  // authorization (WP-0 §3.8.1), so that form is tried only when the direct read is refused and this tab has downloaded.
  const boundSignature = useQuery({
    queryKey: [...exportJobKey(organizationId, id), "signature"],
    queryFn: ({ signal }) => api.exports.manifestSignature(id, undefined, signal).then((r) => r.result),
    enabled: ready,
    retry: false,
    staleTime: Infinity,
  });
  const viaDownloadAuthorization = boundSignature.isError && lastAuthorization !== null;
  const downloadedSignature = useQuery({
    queryKey: [...exportJobKey(organizationId, id), "signature", lastAuthorization?.id ?? ""],
    queryFn: ({ signal }) => api.exports.manifestSignature(id, lastAuthorization!.id, signal).then((r) => r.result),
    enabled: ready && viaDownloadAuthorization,
    retry: false,
    staleTime: Infinity,
  });
  const signature = viaDownloadAuthorization ? downloadedSignature : boundSignature;
  const keys = useQuery({ queryKey: [...exportKeys.all(organizationId), "signing-keys"], queryFn: ({ signal }) => api.exports.signingKeys(signal).then((r) => r.result), enabled: ready, staleTime: 5 * 60_000 });
  const signingKey = signature.data ? keys.data?.keys.find((key) => key.keyName === signature.data!.signingKeyName && Number(key.keyVersion) === Number(signature.data!.signingKeyVersion)) : undefined;

  const total = Number(job.totalRecordCount);
  const title = t("jobs.exportCard.title", { format: exportFormatLabel(job.exportFormat) });
  const created = formatter.instant(job.createdOn);
  const signatureHref = `${resolvePath(EXPORT_MANIFEST_SIGNATURE_PATH, { exportJobId: id })}${viaDownloadAuthorization && lastAuthorization ? `?downloadAuthorizationId=${encodeURIComponent(lastAuthorization.id)}` : ""}`;

  return (
    <Card
      as="article"
      aria-label={t("jobs.card.label", { title, created })}
      title={
        <span ref={headingRef} tabIndex={-1} className="rounded-control focus-visible:outline focus-visible:outline-2 focus-visible:outline-focus">
          {title}
        </span>
      }
      actions={
        <Button size="sm" variant="secondary" aria-label={t("jobs.card.refreshLabel", { title, created })} busy={query.isFetching} onClick={() => void query.refetch()}>
          {t("jobs.card.refresh")}
        </Button>
      }
    >
      <div className="flex flex-wrap items-center gap-2 text-sm">
        <Badge tone={exportStateTone(job.exportJobState)}>{exportStateLabel(job.exportJobState)}</Badge>
        <span className="text-muted">{t("jobs.card.created", { created })}</span>
        <span className="text-muted">· {job.scopeKind === "Form" ? t("jobs.exportCard.scopeForm") : t("jobs.exportCard.scopeRecords", { count: total })}</span>
        {job.documentsIncluded ? <span className="text-muted">· {t("jobs.exportCard.withDocuments")}</span> : null}
        {job.relatedRecordsIncluded ? <span className="text-muted">· {t("jobs.exportCard.withRelated")}</span> : null}
      </div>
      {/* Announced politely when the state or the phase changes; progress numbers are not announced on every step. */}
      <p className="sr-only" role="status" aria-live="polite">
        {t(stoppedHere ? "jobs.card.statusStoppedHere" : paused ? "jobs.card.statusPaused" : "jobs.card.status", { title, state: exportStateLabel(job.exportJobState) })}
      </p>

      {open ? (
        <div className="flex flex-col gap-2">
          {job.exportJobState === "Publishing" ? (
            <ProgressBar label={t("jobs.exportCard.publishingLabel")} value={Number(job.publishedRecordCount)} max={total} />
          ) : (
            <ProgressBar label={t("jobs.exportCard.processedLabel")} value={Number(job.processedRecordCount)} max={total} />
          )}
          <p className="text-sm text-muted">
            {t("jobs.exportCard.processedRecords", { processed: formatter.number(Number(job.processedRecordCount)), count: total })} · {t("jobs.exportCard.documents", { count: Number(job.exportedDocumentCount) })} · {t("jobs.exportCard.parts", { count: Number(job.committedPartCount) })}
          </p>
          {job.generationDeadlineOn ? <p className="text-sm text-muted">{t("jobs.exportCard.deadline", { time: formatter.instant(job.generationDeadlineOn) })}</p> : null}
          {entry?.phase === "waiting-for-other-tab" ? <p className="text-sm">{t("jobs.exportCard.otherTab")}</p> : null}
          {entry?.phase === "backing-off" && entry.consecutiveFailures > 0 && entry.nextAttemptAt ? (
            <p className="text-sm">{t("jobs.exportCard.backingOff", { time: formatter.instant(entry.nextAttemptAt, "time", { seconds: true }) })}</p>
          ) : null}
          {stoppedHere ? (
            <StatusMessage
              tone="warning"
              title={t("jobs.card.stoppedHereTitle")}
              actions={
                <Button size="sm" onClick={() => runner?.track(job)}>
                  {t("jobs.card.continueHere")}
                </Button>
              }
            >
              {t("jobs.exportCard.stoppedHereBody", { reason: exportRunnerStopText(entry?.lastErrorCode) })}
            </StatusMessage>
          ) : null}
          {paused ? (
            <StatusMessage
              tone="warning"
              title={t("jobs.card.pausedTitle")}
              actions={
                resumeRequired ? (
                  <Button size="sm" onClick={() => setResumeOpen(true)}>
                    {t("jobs.card.resumeHere")}
                  </Button>
                ) : null
              }
            >
              {resumeRequired
                ? t("jobs.exportCard.resumeRequiredBody")
                : t("jobs.exportCard.pausedBody")}
            </StatusMessage>
          ) : null}
        </div>
      ) : null}

      {open || ready ? <ExportWithheldNotice job={job} /> : null}

      {ready ? (
        <div className="flex flex-col gap-3">
          <dl className="grid grid-cols-1 gap-x-6 gap-y-2 text-sm sm:grid-cols-[max-content_1fr]">
            <dt className="font-medium text-muted">{t("jobs.exportCard.records")}</dt>
            <dd>
              {formatter.number(total)} · {t("jobs.exportCard.documents", { count: Number(job.exportedDocumentCount) })} · {formatBytes(Number(job.artifactPlaintextBytes))}
            </dd>
            <dt className="font-medium text-muted">{t("jobs.exportCard.availableUntil")}</dt>
            <dd>{job.expiresOn ? formatter.instant(job.expiresOn) : "—"}</dd>
            <dt className="font-medium text-muted">{t("jobs.exportCard.manifestDigest")}</dt>
            <dd className="break-all font-mono text-xs">{job.manifestSha256 ?? "—"}</dd>
            <dt className="font-medium text-muted">{t("jobs.exportCard.organization")}</dt>
            <dd className="break-all font-mono text-xs">{job.organizationId}</dd>
            <dt className="font-medium text-muted">{t("jobs.exportCard.signingKey")}</dt>
            <dd className="break-all text-xs">
              {signingKey ? (
                <>
                  {t("jobs.exportCard.keyVersion", { keyName: signingKey.keyName, version: String(signingKey.keyVersion) })} · {t("jobs.exportCard.fingerprint")} <span className="font-mono">{signingKey.sha256Fingerprint}</span>
                </>
              ) : signature.isError ? (
                t("jobs.exportCard.signingKeyElsewhere")
              ) : (
                t("jobs.exportCard.loading")
              )}
            </dd>
          </dl>
          <div className="flex flex-wrap gap-2">
            <Button onClick={() => setDownloadOpen(true)}>{t("jobs.exportCard.download")}</Button>
            {csv ? (
              <a href={signatureHref} download="manifest.signature.json" className="inline-flex min-h-11 items-center underline underline-offset-4">
                {t("jobs.exportCard.downloadSignature")}
              </a>
            ) : null}
          </div>
          {lastAuthorization ? (
            <StatusMessage tone="info" title={t("jobs.exportCard.downloadStartedTitle")}>
              {t("jobs.exportCard.downloadStartedBody")}
            </StatusMessage>
          ) : null}
          <details className="text-sm">
            <summary className="cursor-pointer underline underline-offset-4">{t("jobs.exportCard.verifySummary")}</summary>
            <ol className="mt-2 list-decimal space-y-1 pl-5">
              <li>
                {t("jobs.exportCard.verifyKey")}
                <SigningKeyList keys={keys.data?.keys} loading={keys.isPending} failed={keys.isError} />
              </li>
              <li>{csv ? t("jobs.exportCard.verifySignatureCsv") : t("jobs.exportCard.verifySignatureArchive")}</li>
              <li>{t("jobs.exportCard.verifyStatement", { organizationId: job.organizationId, exportJobId: job.exportJobId })}</li>
              <li>{csv ? t("jobs.exportCard.verifyContentCsv") : t("jobs.exportCard.verifyContentArchive")}</li>
              <li>{t("jobs.exportCard.verifyRecordSet")}</li>
            </ol>
            <p className="mt-2 text-muted">{t("jobs.exportCard.verifyMeaning")}</p>
          </details>
        </div>
      ) : null}

      {/* Terminal states are static text (review finding 9d): a list of failed exports is not a list of alerts. A change while the page is
          open is announced once by the polite status above. */}
      {job.exportJobState === "Failed" ? (
        <StatusMessage
          announce={false}
          tone="danger"
          title={t("jobs.exportCard.failedTitle")}
          actions={
            job.retryable ? (
              <Button size="sm" busy={retry.isPending} onClick={() => retry.mutate()}>
                {t("jobs.exportCard.retry")}
              </Button>
            ) : null
          }
        >
          {exportFailureText(job.lastErrorCode)}
        </StatusMessage>
      ) : null}
      {job.exportJobState === "Invalidated" ? <StatusMessage announce={false} tone="danger" title={t("jobs.exportCard.invalidatedTitle")}>{exportInvalidationText(job.invalidationReasonCode)}</StatusMessage> : null}
      {job.exportJobState === "Expired" ? <StatusMessage announce={false} tone="info" title={t("jobs.exportCard.expiredTitle")}>{t("jobs.exportCard.expiredBody")}</StatusMessage> : null}
      {job.exportJobState === "Cancelled" ? <StatusMessage announce={false} tone="info" title={t("jobs.exportCard.cancelledTitle")}>{t("jobs.exportCard.cancelledBody")}</StatusMessage> : null}

      {open || ready ? (
        <div>
          <Button size="sm" variant="secondary" onClick={() => setConfirmCancel(true)}>
            {t("jobs.exportCard.cancel")}
          </Button>
        </div>
      ) : null}
      {retry.isError ? <ActionError error={retry.error} /> : null}

      <Dialog
        open={confirmCancel}
        onOpenChange={(next) => !next && setConfirmCancel(false)}
        title={t("jobs.exportCard.cancelTitle")}
        returnFocusTo={returnFocusTo}
        description={t("jobs.exportCard.cancelDescription")}
        locked={cancel.isPending}
        footer={
          <>
            <Button variant="secondary" disabled={cancel.isPending} onClick={() => setConfirmCancel(false)}>
              {t("jobs.card.keepIt")}
            </Button>
            <Button variant="danger" busy={cancel.isPending} onClick={() => cancel.mutate()}>
              {t("jobs.exportCard.cancel")}
            </Button>
          </>
        }
      >
        {cancel.isError ? <ActionError error={cancel.error} /> : <p className="text-sm">{t("jobs.card.dialogSubject", { title, created })}</p>}
      </Dialog>

      <Dialog
        open={resumeOpen}
        onOpenChange={(next) => {
          if (!next) {
            setResumeOpen(false);
            setResumeStepUp(false);
          }
        }}
        title={t("jobs.exportCard.resumeTitle")}
        returnFocusTo={returnFocusTo}
        description={t("jobs.exportCard.resumeDescription")}
        locked={resume.isPending}
        footer={
          <>
            <Button variant="secondary" disabled={resume.isPending} onClick={() => setResumeOpen(false)}>
              {t("jobs.card.notNow")}
            </Button>
            <Button busy={resume.isPending} disabled={!resumeStepUp} onClick={() => resume.mutate()}>
              {t("jobs.card.resumeHere")}
            </Button>
          </>
        }
      >
        <Checkbox
          label={t("jobs.card.stepUpLabel")}
          checked={resumeStepUp}
          onCheckedChange={setResumeStepUp}
          helpText={t("jobs.exportCard.resumeStepUpHelp")}
        />
        {resume.isError ? <ActionError error={resume.error} /> : null}
      </Dialog>

      <Dialog
        open={downloadOpen}
        onOpenChange={(next) => {
          if (!next) {
            setDownloadOpen(false);
            setDownloadStepUp(false);
          }
        }}
        title={t("jobs.exportCard.downloadTitle")}
        description={t("jobs.exportCard.downloadDescription")}
        locked={download.isPending}
        footer={
          <>
            <Button variant="secondary" disabled={download.isPending} onClick={() => setDownloadOpen(false)}>
              {t("jobs.card.notNow")}
            </Button>
            <Button busy={download.isPending} disabled={!downloadStepUp} onClick={() => download.mutate()}>
              {t("jobs.exportCard.download")}
            </Button>
          </>
        }
      >
        <Checkbox
          label={t("jobs.card.stepUpLabel")}
          checked={downloadStepUp}
          onCheckedChange={setDownloadStepUp}
          helpText={t("jobs.exportCard.downloadStepUpHelp")}
        />
        {download.isError ? <ActionError error={download.error} /> : null}
      </Dialog>
    </Card>
  );
}

/**
 * BL-DOCSEC-01 DS-2b: documents the export withheld (Protected, locked at preparation). The count and the list are display hints; the signed
 * manifest is the evidence. The list comes only with the single-export read, at most the server's bound, and says so when truncated.
 */
function withheldReasonText(t: ReturnType<typeof useText>, code: string): string {
  return code === "DOCUMENT_PIN_REQUIRED" ? t("jobs.exportCard.withheldReason.DOCUMENT_PIN_REQUIRED") : t("jobs.exportCard.withheldReason.other");
}

function ExportWithheldNotice({ job }: { job: ExportJobResponse }) {
  const t = useText();
  const count = Number(job.withheldDocumentCount ?? 0);
  const items = job.withheldDocuments ?? [];
  if (count === 0) {
    return null;
  }
  return (
    <StatusMessage announce={false} tone="warning" title={t("jobs.exportCard.withheldTitle", { count })}>
      <p>{t("jobs.exportCard.withheldBody")}</p>
      <p className="mt-1">{job.fullFidelity ? t("jobs.exportCard.fidelityFull") : t("jobs.exportCard.fidelityPartial")}</p>
      {items.length > 0 ? (
        <details className="mt-2">
          <summary className="cursor-pointer underline underline-offset-4">{t("jobs.exportCard.withheldList", { count })}</summary>
          <ul className="mt-1 flex flex-col gap-1" aria-label={t("jobs.exportCard.withheldListLabel")}>
            {items.map((item) => (
              <li key={`${item.fileAttachmentId}:${String(item.versionNumber)}`} className="break-all text-xs">
                {t("jobs.exportCard.withheldItem", { recordId: item.formRecordId, documentId: item.fileAttachmentId, version: String(item.versionNumber), reason: withheldReasonText(t, item.withheldReasonCode) })}
              </li>
            ))}
          </ul>
          {job.withheldDocumentsTruncated ? <p className="mt-1 text-xs">{t("jobs.exportCard.withheldTruncated", { shown: items.length, count })}</p> : null}
        </details>
      ) : null}
    </StatusMessage>
  );
}

/** The Authority's pinned export manifest seal keys, shown as text (review finding 5) rather than as a link to the raw JSON. */
function SigningKeyList({ keys, loading, failed }: { keys: ExportSigningKeyResponse[] | undefined; loading: boolean; failed: boolean }) {
  const t = useText();
  const formatter = useFormatter();
  if (loading) {
    return <p className="mt-1 text-muted">{t("jobs.signingKeys.loading")}</p>;
  }
  if (failed || !keys) {
    return <p className="mt-1 text-muted">{t("jobs.signingKeys.failed")}</p>;
  }
  if (keys.length === 0) {
    return <p className="mt-1 text-muted">{t("jobs.signingKeys.none")}</p>;
  }
  const validity = (key: ExportSigningKeyResponse) => {
    const from = key.notBefore ? formatter.instant(key.notBefore) : null;
    const until = key.notAfter ? formatter.instant(key.notAfter) : null;
    if (from !== null) {
      return until !== null ? t("jobs.signingKeys.validFromUntil", { from, until }) : t("jobs.signingKeys.validFromOpen", { from });
    }
    return until !== null ? t("jobs.signingKeys.validStartUntil", { until }) : t("jobs.signingKeys.validStartOpen");
  };
  return (
    <ul className="mt-1 flex flex-col gap-1" aria-label={t("jobs.signingKeys.list")}>
      {keys.map((key) => (
        <li key={`${key.keyName}:${String(key.keyVersion)}`} className="break-all">
          {t("jobs.exportCard.keyVersion", { keyName: key.keyName, version: String(key.keyVersion) })}
          {key.currentSigningKey ? ` ${t("jobs.signingKeys.current")}` : ""} · {t("jobs.exportCard.fingerprint")} <span className="font-mono">{key.sha256Fingerprint}</span> · {validity(key)}
        </li>
      ))}
    </ul>
  );
}

function ActionError({ error }: { error: unknown }) {
  const message = exportErrorMessage(error);
  return (
    <StatusMessage tone="danger" title={message.title}>
      {message.detail}
    </StatusMessage>
  );
}
