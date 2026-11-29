import type { ExportJobResponse } from "@enterpriseforms/api-client";
import { EXPORT_CONTENT_PATH, EXPORT_MANIFEST_SIGNATURE_PATH, EXPORT_SIGNING_KEYS_PATH, OperationError, resolvePath, useApi, useSession } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, Checkbox, Dialog, ProgressBar, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";
import { exportErrorMessage, exportFailureText, exportFormatLabel, exportInvalidationText, exportKeys, exportStateLabel, exportStateTone, formatBytes, isOpenExport, newerJob, useExportRunner, useExportRunnerEntry, type RunnerEntry } from "../../exports";
import { startBrowserDownload } from "./browserDownload";

export const exportJobKey = (organizationId: string | null, exportJobId: string) => [...exportKeys.all(organizationId), "job", exportJobId] as const;

/** Runner phases in which this tab (or another tab of this browser) is preparing the export, so it is not paused. */
const ACTIVE_PHASES = new Set<RunnerEntry["phase"]>(["queued", "waiting-for-other-tab", "advancing", "backing-off"]);

/**
 * One export on PG-026 (WP-0 §3.6, §3.8.1, §3.9): its own query and refresh button (ADR-PB-007), state and progress announced politely,
 * the paused notice and "Resume here", cancel and retry with If-Match, a step-up download authorization followed by a browser-native
 * download, the manifest digest with the organization and signing-key fingerprint beside it, and how to verify the signature.
 */
export function ExportJobCard({ initial, focusOnMount = false }: { initial: ExportJobResponse; focusOnMount?: boolean }) {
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
      setConfirmCancel(false);
      headingRef.current?.focus();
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
      setResumeOpen(false);
      setResumeStepUp(false);
      headingRef.current?.focus();
    },
  });

  const [downloadOpen, setDownloadOpen] = useState(false);
  const [downloadStepUp, setDownloadStepUp] = useState(false);
  const [lastAuthorization, setLastAuthorization] = useState<{ id: string; url: string } | null>(null);
  const download = useMutation({
    mutationFn: () => api.exports.authorizeDownload(id, downloadStepUp).then((r) => r.result),
    onSuccess: (authorization) => {
      const url = `${resolvePath(EXPORT_CONTENT_PATH, { exportJobId: id })}?downloadAuthorizationId=${encodeURIComponent(authorization.downloadAuthorizationId)}`;
      setLastAuthorization({ id: authorization.downloadAuthorizationId, url });
      setDownloadOpen(false);
      setDownloadStepUp(false);
      startBrowserDownload(url);
    },
    onError: () => void query.refetch(),
  });

  const ready = job.exportJobState === "Ready";
  const open = isOpenExport(job);
  const csv = job.exportFormat === "Csv";
  const paused = open && !(entry !== undefined && ACTIVE_PHASES.has(entry.phase));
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
  const title = `${exportFormatLabel(job.exportFormat)} export`;
  const signatureHref = `${resolvePath(EXPORT_MANIFEST_SIGNATURE_PATH, { exportJobId: id })}${viaDownloadAuthorization && lastAuthorization ? `?downloadAuthorizationId=${encodeURIComponent(lastAuthorization.id)}` : ""}`;

  return (
    <Card
      as="article"
      aria-label={`${title}, created ${formatter.instant(job.createdOn)}`}
      title={
        <span ref={headingRef} tabIndex={-1} className="rounded-control focus-visible:outline focus-visible:outline-2 focus-visible:outline-focus">
          {title}
        </span>
      }
      actions={
        <Button size="sm" variant="secondary" aria-label={`Refresh ${title} created ${formatter.instant(job.createdOn)}`} busy={query.isFetching} onClick={() => void query.refetch()}>
          Refresh
        </Button>
      }
    >
      <div className="flex flex-wrap items-center gap-2 text-sm">
        <Badge tone={exportStateTone(job.exportJobState)}>{exportStateLabel(job.exportJobState)}</Badge>
        <span className="text-muted">Created {formatter.instant(job.createdOn)}</span>
        <span className="text-muted">· {job.scopeKind === "Form" ? "a whole form" : `${String(job.totalRecordCount)} selected ${total === 1 ? "record" : "records"}`}</span>
        {job.documentsIncluded ? <span className="text-muted">· with documents</span> : null}
        {job.relatedRecordsIncluded ? <span className="text-muted">· with related records</span> : null}
      </div>
      {/* Announced politely when the state or the phase changes; progress numbers are not announced on every step. */}
      <p className="sr-only" role="status" aria-live="polite">
        {`${title}: ${exportStateLabel(job.exportJobState)}${paused ? ", paused" : ""}`}
      </p>

      {open ? (
        <div className="flex flex-col gap-2">
          {job.exportJobState === "Publishing" ? (
            <ProgressBar label="Records verified for publication" value={Number(job.publishedRecordCount)} max={total} />
          ) : (
            <ProgressBar label="Records processed" value={Number(job.processedRecordCount)} max={total} />
          )}
          <p className="text-sm text-muted">
            {String(job.processedRecordCount)} of {String(job.totalRecordCount)} records · {String(job.exportedDocumentCount)} {Number(job.exportedDocumentCount) === 1 ? "document" : "documents"} · {String(job.committedPartCount)} {Number(job.committedPartCount) === 1 ? "part" : "parts"}
          </p>
          {job.generationDeadlineOn ? <p className="text-sm text-muted">Must finish by {formatter.instant(job.generationDeadlineOn)}.</p> : null}
          {entry?.phase === "waiting-for-other-tab" ? <p className="text-sm">Being prepared in another tab of this browser.</p> : null}
          {entry?.phase === "backing-off" && entry.consecutiveFailures > 0 && entry.nextAttemptAt ? (
            <p className="text-sm">A temporary problem stopped the last step. Trying again at {formatter.instant(entry.nextAttemptAt, "time", { seconds: true })}.</p>
          ) : null}
          {paused ? (
            <StatusMessage
              tone="warning"
              title="Paused — open EnterpriseForms to continue"
              actions={
                resumeRequired ? (
                  <Button size="sm" onClick={() => setResumeOpen(true)}>
                    Resume here
                  </Button>
                ) : null
              }
            >
              {resumeRequired
                ? "This export was started in another session (another browser, device or sign-in). Resume it here to continue; it needs a fresh confirmation."
                : "Exports are prepared only while EnterpriseForms is open in the session that started them. Deadlines keep running while paused."}
            </StatusMessage>
          ) : null}
        </div>
      ) : null}

      {ready ? (
        <div className="flex flex-col gap-3">
          <dl className="grid grid-cols-1 gap-x-6 gap-y-2 text-sm sm:grid-cols-[max-content_1fr]">
            <dt className="font-medium text-muted">Records</dt>
            <dd>
              {String(job.totalRecordCount)} · {String(job.exportedDocumentCount)} {Number(job.exportedDocumentCount) === 1 ? "document" : "documents"} · {formatBytes(Number(job.artifactPlaintextBytes))}
            </dd>
            <dt className="font-medium text-muted">Available until</dt>
            <dd>{job.expiresOn ? formatter.instant(job.expiresOn) : "—"}</dd>
            <dt className="font-medium text-muted">Manifest digest (SHA-256)</dt>
            <dd className="break-all font-mono text-xs">{job.manifestSha256 ?? "—"}</dd>
            <dt className="font-medium text-muted">Organization</dt>
            <dd className="break-all font-mono text-xs">{job.organizationId}</dd>
            <dt className="font-medium text-muted">Signing key</dt>
            <dd className="break-all text-xs">
              {signingKey ? (
                <>
                  {signingKey.keyName} version {String(signingKey.keyVersion)} · fingerprint <span className="font-mono">{signingKey.sha256Fingerprint}</span>
                </>
              ) : signature.isError ? (
                "The signing key is shown in the session that created the export, or after a download."
              ) : (
                "Loading…"
              )}
            </dd>
          </dl>
          <div className="flex flex-wrap gap-2">
            <Button onClick={() => setDownloadOpen(true)}>Download</Button>
            {csv ? (
              <a href={signatureHref} download="manifest.signature.json" className="inline-flex min-h-11 items-center underline underline-offset-4">
                Download the signature file (manifest.signature.json)
              </a>
            ) : null}
          </div>
          {lastAuthorization ? (
            <StatusMessage tone="info" title="Your download started">
              The file is saved by your browser and is not encrypted on your device. If the download did not start, <a href={lastAuthorization.url} className="underline underline-offset-4">use this link</a> once, within five minutes.
            </StatusMessage>
          ) : null}
          <details className="text-sm">
            <summary className="cursor-pointer underline underline-offset-4">How to verify this export</summary>
            <ol className="mt-2 list-decimal space-y-1 pl-5">
              <li>
                Get the trusted public key: compare the fingerprint above with the one published in your organization&apos;s release documentation. The platform&apos;s{" "}
                <a href={EXPORT_SIGNING_KEYS_PATH} className="underline underline-offset-4">
                  list of signing keys
                </a>{" "}
                shows each key, version, fingerprint and validity window.
              </li>
              <li>{csv ? "Open the signature file you downloaded beside the CSV file." : "Open manifest.signature.json inside the archive."} Verify its ES256 signature over the statement bytes with that key; the key&apos;s validity window must include the statement&apos;s publishedOn.</li>
              <li>Check that the statement&apos;s domain is EnterpriseForms/ExportManifestSeal/v1 and that its organizationId and exportJobId are {job.organizationId} and {job.exportJobId}.</li>
              <li>{csv ? "Check that contentSha256 equals the SHA-256 of the CSV file." : "Check that manifestSha256 equals the SHA-256 of manifest.json, and that every entry's SHA-256 matches manifest.json."}</li>
              <li>Recompute recordSetDigest from the listed records (SHA-256 of the sorted formRecordId:formDefinitionId:committedOperationId lines).</li>
            </ol>
            <p className="mt-2 text-muted">A valid signature means the export was authorized and published at publishedOn. It does not mean you are still authorized today.</p>
          </details>
        </div>
      ) : null}

      {job.exportJobState === "Failed" ? (
        <StatusMessage
          tone="danger"
          title="The export failed"
          actions={
            job.retryable ? (
              <Button size="sm" busy={retry.isPending} onClick={() => retry.mutate()}>
                Retry
              </Button>
            ) : null
          }
        >
          {exportFailureText(job.lastErrorCode)}
        </StatusMessage>
      ) : null}
      {job.exportJobState === "Invalidated" ? <StatusMessage tone="danger" title="The export is no longer available">{exportInvalidationText(job.invalidationReasonCode)}</StatusMessage> : null}
      {job.exportJobState === "Expired" ? <StatusMessage tone="info" title="The export has expired">Its encrypted file was deleted. Start a new export if you still need it.</StatusMessage> : null}
      {job.exportJobState === "Cancelled" ? <StatusMessage tone="info" title="The export was cancelled">Its encrypted file is deleted.</StatusMessage> : null}

      {open || ready ? (
        <div>
          <Button size="sm" variant="secondary" onClick={() => setConfirmCancel(true)}>
            Cancel export
          </Button>
        </div>
      ) : null}
      {retry.isError ? <ActionError error={retry.error} /> : null}

      <Dialog
        open={confirmCancel}
        onOpenChange={(next) => !next && setConfirmCancel(false)}
        title="Cancel this export?"
        description="Its authorization is withdrawn at once and its encrypted file is deleted. A step already running stops at its next check."
        locked={cancel.isPending}
        footer={
          <>
            <Button variant="secondary" disabled={cancel.isPending} onClick={() => setConfirmCancel(false)}>
              Keep it
            </Button>
            <Button variant="danger" busy={cancel.isPending} onClick={() => cancel.mutate()}>
              Cancel export
            </Button>
          </>
        }
      >
        {cancel.isError ? <ActionError error={cancel.error} /> : <p className="text-sm">{title}, created {formatter.instant(job.createdOn)}.</p>}
      </Dialog>

      <Dialog
        open={resumeOpen}
        onOpenChange={(next) => {
          if (!next) {
            setResumeOpen(false);
            setResumeStepUp(false);
          }
        }}
        title="Resume this export here?"
        description="The export moves to this session; the session that started it can no longer continue it. The authorization service checks that what you can export has not changed."
        locked={resume.isPending}
        footer={
          <>
            <Button variant="secondary" disabled={resume.isPending} onClick={() => setResumeOpen(false)}>
              Not now
            </Button>
            <Button busy={resume.isPending} disabled={!resumeStepUp} onClick={() => resume.mutate()}>
              Resume here
            </Button>
          </>
        }
      >
        <Checkbox
          label="Confirm with the development-only step-up"
          checked={resumeStepUp}
          onCheckedChange={setResumeStepUp}
          helpText="Resuming an export needs a fresh passkey confirmation. This synthetic stand-in exists only in local development and test; elsewhere the authority refuses until passkey step-up is available."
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
        title="Download this export?"
        description="Every part is verified before the first byte is sent, and access is checked again while it downloads. The downloaded file is not encrypted on your device."
        locked={download.isPending}
        footer={
          <>
            <Button variant="secondary" disabled={download.isPending} onClick={() => setDownloadOpen(false)}>
              Not now
            </Button>
            <Button busy={download.isPending} disabled={!downloadStepUp} onClick={() => download.mutate()}>
              Download
            </Button>
          </>
        }
      >
        <Checkbox
          label="Confirm with the development-only step-up"
          checked={downloadStepUp}
          onCheckedChange={setDownloadStepUp}
          helpText="Each download needs a fresh passkey confirmation. This synthetic stand-in exists only in local development and test; elsewhere the authority refuses the download until passkey step-up is available."
        />
        {download.isError ? <ActionError error={download.error} /> : null}
      </Dialog>
    </Card>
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
