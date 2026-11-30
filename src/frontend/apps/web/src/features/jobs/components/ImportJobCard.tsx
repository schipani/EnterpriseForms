import type { ImportJobResponse } from "@enterpriseforms/api-client";
import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, Checkbox, Dialog, ProgressBar, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useEffect, useRef, useState } from "react";
import {
  ACTIVE_IMPORT_PHASES,
  DryRunSummary,
  ExecutionCounts,
  IMPORT_PAUSE_STATEMENT,
  ImportReportLinks,
  importErrorMessage,
  importKeys,
  importRunnerStopText,
  importStateLabel,
  importStateTone,
  importStopText,
  importTitle,
  isExecutableImport,
  isTerminalImport,
  newerImport,
  useImportRunner,
  useImportRunnerEntry,
} from "../../imports";

/**
 * One import on PG-026 (WP-0 §3.2, §3.12; AC-C13-19): its own query and refresh button (ADR-PB-007), the state announced politely, the
 * counts from Authority evidence, the plain statement that processing pauses when every tab is closed, Pause, Continue here and Resume here
 * (rebind with step-up), cancel, the report downloads, and a link back to PG-076 for an import that is not approved yet. Every query is
 * keyed by the organization, so a tenant switch never shows another organization's import.
 */
export function ImportJobCard({ initial }: { initial: ImportJobResponse }) {
  const formatter = useFormatter();
  const api = useApi();
  const session = useSession();
  const organizationId = session.session?.organizationId ?? null;
  const queryClient = useQueryClient();
  const runner = useImportRunner();
  const entry = useImportRunnerEntry(initial.importJobId);
  const id = initial.importJobId;
  const runnerActive = entry !== undefined && ACTIVE_IMPORT_PHASES.has(entry.phase);
  const query = useQuery({
    queryKey: importKeys.job(organizationId, id),
    queryFn: ({ signal }) => api.imports.get(id, signal, "polling").then((r) => r.result),
    initialData: initial,
    // While nothing in this browser advances it (another device, or paused), re-read it now and then; the runner reports its own steps.
    refetchInterval: (q) => (q.state.data && isExecutableImport(q.state.data) && !runnerActive ? 10_000 : false),
  });
  const job = newerImport(newerImport(initial, query.data), entry?.job) ?? initial;
  useEffect(() => {
    if (query.data) runner?.observe(query.data);
  }, [query.data, runner]);
  const store = (next: ImportJobResponse) => {
    queryClient.setQueryData(importKeys.job(organizationId, id), next);
    runner?.observe(next);
  };

  const headingRef = useRef<HTMLSpanElement>(null);
  // After a successful Cancel or Resume the control that opened the dialog is gone, so focus returns to the card heading.
  const focusHeadingOnClose = useRef(false);
  const returnFocusTo = () => {
    if (!focusHeadingOnClose.current) return null;
    focusHeadingOnClose.current = false;
    return headingRef.current;
  };

  const [confirmCancel, setConfirmCancel] = useState(false);
  // A refusal (409 the state moved on, 412 a stale revision) says the card was refreshed, so it is read again (as the mapping step does).
  const cancel = useMutation({
    mutationFn: () => api.imports.cancel(id).then((r) => r.result),
    onSuccess: (next) => {
      store(next);
      focusHeadingOnClose.current = true;
      setConfirmCancel(false);
    },
    onError: () => void query.refetch(),
  });
  const [resumeOpen, setResumeOpen] = useState(false);
  const [resumeStepUp, setResumeStepUp] = useState(false);
  const resume = useMutation({
    mutationFn: () => (runner ? runner.resumeHere(id, resumeStepUp) : api.imports.rebind(id, { useDevelopmentStepUp: resumeStepUp }).then((r) => r.result)),
    onSuccess: (next) => {
      queryClient.setQueryData(importKeys.job(organizationId, id), next);
      focusHeadingOnClose.current = true;
      setResumeOpen(false);
      setResumeStepUp(false);
    },
    onError: () => void query.refetch(),
  });
  // Pause and Continue here replace the control that was pressed, so focus moves to the card heading instead of falling to the page.
  const pauseHere = () => {
    runner?.pauseHere(id);
    headingRef.current?.focus();
  };
  const continueHere = () => {
    runner?.continueHere(id);
    headingRef.current?.focus();
  };

  const executable = isExecutableImport(job);
  const terminal = isTerminalImport(job);
  const preApproval = !executable && !terminal;
  const stoppedHere = executable && entry?.phase === "stopped";
  const pausedHere = executable && entry?.phase === "paused-here";
  const resumeRequired = executable && entry?.phase === "resume-required";
  const paused = executable && !runnerActive && !stoppedHere && !pausedHere;
  const title = importTitle(job.sourceFormat);
  const created = formatter.instant(job.createdOn);
  const reason = job.stateReasonCode ?? job.lastErrorCode;

  return (
    <Card
      as="article"
      aria-label={`${title}, created ${created}`}
      title={
        <span ref={headingRef} tabIndex={-1} className="rounded-control focus-visible:outline focus-visible:outline-2 focus-visible:outline-focus">
          {title}
        </span>
      }
      actions={
        <Button size="sm" variant="secondary" aria-label={`Refresh ${title} created ${created}`} busy={query.isFetching} onClick={() => void query.refetch()}>
          Refresh
        </Button>
      }
    >
      <div className="flex flex-wrap items-center gap-2 text-sm">
        <Badge tone={importStateTone(job.importJobState)}>{importStateLabel(job.importJobState)}</Badge>
        <span className="text-muted">Created {created}</span>
        <span className="text-muted">· {String(job.itemCount)} {Number(job.itemCount) === 1 ? "record" : "records"} in the file</span>
      </div>
      <p className="sr-only" role="status" aria-live="polite">
        {`${title}: ${importStateLabel(job.importJobState)}${stoppedHere ? ", stopped in this tab" : pausedHere ? ", paused in this tab" : paused ? ", paused" : ""}`}
      </p>

      {!terminal ? <p className="text-sm">{IMPORT_PAUSE_STATEMENT}</p> : null}

      {preApproval ? (
        <div className="flex flex-col gap-2">
          {job.dryRunCompletedOn ? <DryRunSummary job={job} /> : null}
          <p className="text-sm">{job.importJobState === "ReviewRequired" ? "Possible duplicates need your choice before you can approve." : "Nothing has been imported yet. Continue in the Import Center to map, run the dry run and approve."}</p>
          <div>
            <Link to="/app/imports/new" search={{ job: id }} className="inline-flex min-h-11 items-center underline underline-offset-4">
              Continue in the Import Center
            </Link>
          </div>
        </div>
      ) : null}

      {executable ? (
        <div className="flex flex-col gap-2">
          <ProgressBar label="Records imported" value={Number(job.committedItemCount)} max={Number(job.validItemCount)} />
          <ExecutionCounts job={job} />
          {job.expiresOn ? <p className="text-sm text-muted">The approval expires {formatter.instant(job.expiresOn)}.</p> : null}
          {entry?.phase === "waiting-for-other-tab" ? <p className="text-sm">Being imported in another tab of this browser.</p> : null}
          {entry?.phase === "backing-off" && entry.consecutiveFailures > 0 && entry.nextAttemptAt ? (
            <p className="text-sm">A service was unavailable, so the import paused. Trying again at {formatter.instant(entry.nextAttemptAt, "time", { seconds: true })}.</p>
          ) : null}
          {stoppedHere ? (
            <StatusMessage
              tone="warning"
              title="Stopped in this tab"
              actions={
                <Button size="sm" onClick={continueHere}>
                  Continue here
                </Button>
              }
            >
              {importRunnerStopText(entry?.lastErrorCode)}
            </StatusMessage>
          ) : null}
          {pausedHere ? (
            <StatusMessage
              tone="info"
              title="Paused in this tab"
              actions={
                <Button size="sm" onClick={continueHere}>
                  Continue here
                </Button>
              }
            >
              Nothing is cancelled. The approval keeps expiring while the import is paused.
            </StatusMessage>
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
              {resumeRequired ? "This import was approved in another session (another browser, device or sign-in). Resume it here to continue; it needs a fresh confirmation." : "Nothing in this browser is importing it right now. It resumes from the last committed record."}
            </StatusMessage>
          ) : null}
          {runnerActive ? (
            <div>
              <Button size="sm" variant="secondary" onClick={pauseHere}>
                Pause
              </Button>
            </div>
          ) : null}
        </div>
      ) : null}

      {terminal ? (
        <div className="flex flex-col gap-2">
          {job.approvedOn ? <ExecutionCounts job={job} /> : null}
          {job.importJobState === "Completed" ? <StatusMessage announce={false} tone="success" title="The import completed">Every approved record was imported as a draft.</StatusMessage> : null}
          {job.importJobState === "PartiallyCompleted" ? <StatusMessage announce={false} tone="warning" title="The import partially completed">Some records or documents were not imported. The report lists every row.</StatusMessage> : null}
          {job.importJobState === "Failed" ? <StatusMessage announce={false} tone="danger" title="The import failed">{importStopText(reason)}</StatusMessage> : null}
          {job.importJobState === "Cancelled" ? <StatusMessage announce={false} tone="info" title="The import was cancelled">{importStopText("CANCELLED")}</StatusMessage> : null}
          {job.importJobState === "Stale" ? <StatusMessage announce={false} tone="warning" title="The form changed">{importStopText("IMPORT_FORM_VERSION_CHANGED")}</StatusMessage> : null}
          {job.importJobState === "Quarantined" ? <StatusMessage announce={false} tone="danger" title="Stopped for an integrity check">{importStopText("INTEGRITY_VERIFICATION_FAILED")}</StatusMessage> : null}
        </div>
      ) : null}

      <ImportReportLinks job={job} />

      {!terminal ? (
        <div>
          <Button size="sm" variant="secondary" onClick={() => setConfirmCancel(true)}>
            Cancel import
          </Button>
        </div>
      ) : null}

      <Dialog
        open={confirmCancel}
        onOpenChange={(next) => !next && setConfirmCancel(false)}
        title="Cancel this import?"
        returnFocusTo={returnFocusTo}
        description="Its approval is withdrawn at once and processing stops at the next record. Records already imported stay; nothing is rolled back."
        locked={cancel.isPending}
        footer={
          <>
            <Button variant="secondary" disabled={cancel.isPending} onClick={() => setConfirmCancel(false)}>
              Keep it
            </Button>
            <Button variant="danger" busy={cancel.isPending} onClick={() => cancel.mutate()}>
              Cancel import
            </Button>
          </>
        }
      >
        {cancel.isError ? (
          <StatusMessage tone="danger" title={importErrorMessage(cancel.error).title}>
            {importErrorMessage(cancel.error).detail}
          </StatusMessage>
        ) : (
          <p className="text-sm">
            {title}, created {created}.
          </p>
        )}
      </Dialog>

      <Dialog
        open={resumeOpen}
        onOpenChange={(next) => {
          if (!next) {
            setResumeOpen(false);
            setResumeStepUp(false);
          }
        }}
        title="Resume this import here?"
        returnFocusTo={returnFocusTo}
        description="The approval moves to this session; the session that approved it can no longer continue it. The records, the mapping and the dry run stay exactly as approved."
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
          helpText="Resuming an import needs a fresh passkey confirmation. This synthetic stand-in exists only in local development and test; elsewhere the authority refuses until passkey step-up is available."
        />
        {resume.isError ? (
          <StatusMessage tone="danger" title={importErrorMessage(resume.error).title}>
            {importErrorMessage(resume.error).detail}
          </StatusMessage>
        ) : null}
      </Dialog>
    </Card>
  );
}
