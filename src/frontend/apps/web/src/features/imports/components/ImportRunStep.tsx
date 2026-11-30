import type { ImportJobResponse } from "@enterpriseforms/api-client";
import { Button, Card, Checkbox, Dialog, ProgressBar, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { useMutation } from "@tanstack/react-query";
import { useRef, useState, type RefObject } from "react";
import type { ImportRunnerEntry } from "../model/importRunner";
import { IMPORT_OUTCOMES_CORRECTION_STOPPED, IMPORT_OUTCOMES_PROVISIONAL, IMPORT_PAUSE_STATEMENT, importErrorMessage, importRunnerStopText } from "../model/importText";
import { useImportRunner } from "./ImportRunnerProvider";

/** Runner phases in which this tab (or another tab of this browser) is importing, so the job is not paused here. */
export const ACTIVE_IMPORT_PHASES = new Set<ImportRunnerEntry["phase"]>(["queued", "waiting-for-other-tab", "advancing", "backing-off"]);

/**
 * The execution counts from Authority evidence (§3.6, finding M9). An import that ended while that evidence could not be read says that its
 * counts are provisional until they are corrected (§3.14), or, when that evidence failed a security verification, that they are not corrected
 * automatically (third AI review minor 4).
 */
export function ExecutionCounts({ job }: { job: ImportJobResponse }) {
  const items: [string, number | string][] = [
    ["Imported", job.committedItemCount],
    ["Registered, content not committed", job.registeredOnlyItemCount],
    ["Not started", job.notStartedItemCount],
    ["Document versions committed", job.committedDocumentVersionCount],
    ["Documents rejected", job.rejectedDocumentCount],
  ];
  return (
    <>
      {job.outcomesProvisional ? (
        <StatusMessage announce={false} tone="warning" title="Counts not confirmed yet">
          {job.outcomesCorrectionStopped ? IMPORT_OUTCOMES_CORRECTION_STOPPED : IMPORT_OUTCOMES_PROVISIONAL}
        </StatusMessage>
      ) : null}
      <dl className="grid grid-cols-1 gap-2 text-sm sm:grid-cols-3 lg:grid-cols-5">
        {items.map(([label, value]) => (
          <div key={label}>
            <dt className="text-muted">{label}</dt>
            <dd className="font-semibold">{String(value)}</dd>
          </div>
        ))}
      </dl>
    </>
  );
}

/**
 * PG-076 steps 6 and 7 (WP-0 §3.2, §3.6; OD-C13-1 A): progress from Authority evidence, the plain statement that processing pauses when
 * every tab is closed, Pause and Continue here (this tab only), Resume here (rebind with step-up) when the approval belongs to another
 * session, and the backoff notice while an outage pauses the job. Cancel is the page's (it returns focus to the step heading). Pause,
 * Continue here and a successful Resume here replace the control that was used, so focus moves to `headingRef` (the step heading); a
 * refused Resume here calls `onError` so the page reads the job again.
 */
export function ImportRunStep({
  job,
  entry,
  onChanged,
  onError,
  headingRef,
}: {
  job: ImportJobResponse;
  entry: ImportRunnerEntry | undefined;
  onChanged: (job: ImportJobResponse) => void;
  onError?: () => void;
  headingRef?: RefObject<HTMLElement | null>;
}) {
  const formatter = useFormatter();
  const runner = useImportRunner();
  const id = job.importJobId;
  const valid = Number(job.validItemCount);
  const active = entry !== undefined && ACTIVE_IMPORT_PHASES.has(entry.phase);
  const pausedHere = entry?.phase === "paused-here";
  const stoppedHere = entry?.phase === "stopped";
  const resumeRequired = entry?.phase === "resume-required";
  const [resumeOpen, setResumeOpen] = useState(false);
  const [stepUp, setStepUp] = useState(false);
  const focusHeadingOnClose = useRef(false);
  const focusHeading = () => headingRef?.current?.focus();
  const resume = useMutation({
    mutationFn: () => runner!.resumeHere(id, stepUp),
    onSuccess: (next) => {
      onChanged(next);
      focusHeadingOnClose.current = true;
      setResumeOpen(false);
      setStepUp(false);
    },
    onError: () => onError?.(),
  });
  const pauseHere = () => {
    runner?.pauseHere(id);
    focusHeading();
  };
  const continueHere = () => {
    runner?.continueHere(id);
    focusHeading();
  };
  return (
    <Card title="Import progress">
      <StatusMessage announce={false} tone="info" title="Keep a tab open">
        {IMPORT_PAUSE_STATEMENT}
      </StatusMessage>
      <ProgressBar label="Records imported" value={Number(job.committedItemCount)} max={valid} />
      <ExecutionCounts job={job} />
      {job.expiresOn ? <p className="text-sm text-muted">The approval expires {formatter.instant(job.expiresOn)}.</p> : null}
      {entry?.phase === "waiting-for-other-tab" ? <p className="text-sm">Being imported in another tab of this browser.</p> : null}
      {entry?.phase === "backing-off" && entry.consecutiveFailures > 0 && entry.nextAttemptAt ? (
        <p className="text-sm">A service was unavailable, so the import paused. Trying again at {formatter.instant(entry.nextAttemptAt, "time", { seconds: true })}; it resumes from the last committed record.</p>
      ) : null}
      {resumeRequired ? (
        <StatusMessage
          tone="warning"
          title="Approved in another session"
          actions={
            <Button size="sm" onClick={() => setResumeOpen(true)}>
              Resume here
            </Button>
          }
        >
          This import was approved in another session (another browser, device or sign-in). Resume it here to continue; it needs a fresh confirmation and keeps exactly the approved records.
        </StatusMessage>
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
          {importRunnerStopText(entry?.lastErrorCode)} The approval keeps expiring while it is stopped.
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
      {!entry && !resumeRequired ? <p className="text-sm text-muted">This tab is not importing this job yet.</p> : null}
      {active ? (
        <div>
          <Button size="sm" variant="secondary" onClick={pauseHere}>
            Pause
          </Button>
        </div>
      ) : null}

      <Dialog
        open={resumeOpen}
        onOpenChange={(next) => {
          if (!next) {
            setResumeOpen(false);
            setStepUp(false);
          }
        }}
        title="Resume this import here?"
        returnFocusTo={() => {
          if (!focusHeadingOnClose.current) return null;
          focusHeadingOnClose.current = false;
          return headingRef?.current ?? null;
        }}
        description="The approval moves to this session; the session that approved it can no longer continue it. The records, the mapping and the dry run stay exactly as approved."
        locked={resume.isPending}
        footer={
          <>
            <Button variant="secondary" disabled={resume.isPending} onClick={() => setResumeOpen(false)}>
              Not now
            </Button>
            <Button busy={resume.isPending} disabled={!stepUp || !runner} onClick={() => resume.mutate()}>
              Resume here
            </Button>
          </>
        }
      >
        <Checkbox
          label="Confirm with the development-only step-up"
          checked={stepUp}
          onCheckedChange={setStepUp}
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
