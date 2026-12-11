import type { ImportJobResponse } from "@enterpriseforms/api-client";
import { Button, Card, Checkbox, Dialog, ProgressBar, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { useMutation } from "@tanstack/react-query";
import { useRef, useState, type RefObject } from "react";
import type { ImportRunnerEntry } from "../model/importRunner";
import { useText } from "../i18n";
import { importErrorMessage, importPauseStatement, importRunnerStopText } from "../model/importText";
import { useImportRunner } from "./ImportRunnerProvider";
import { PartialSourceNotice } from "./PartialSourceNotice";

/** Runner phases in which this tab (or another tab of this browser) is importing, so the job is not paused here. */
export const ACTIVE_IMPORT_PHASES = new Set<ImportRunnerEntry["phase"]>(["queued", "waiting-for-other-tab", "advancing", "backing-off"]);

/**
 * The execution counts from Authority evidence (§3.6, finding M9). An import that ended while that evidence could not be read says that its
 * counts are provisional until they are corrected (§3.14), or, when that evidence failed a security verification, that they are not corrected
 * automatically (third AI review minor 4).
 */
export function ExecutionCounts({ job }: { job: ImportJobResponse }) {
  const t = useText();
  const formatter = useFormatter();
  const items: [string, number | string][] = [
    [t("imports.execution.committed"), job.committedItemCount],
    [t("imports.execution.registeredOnly"), job.registeredOnlyItemCount],
    [t("imports.execution.notStarted"), job.notStartedItemCount],
    [t("imports.execution.documentsCommitted"), job.committedDocumentVersionCount],
    [t("imports.execution.documentsRejected"), job.rejectedDocumentCount],
  ];
  return (
    <>
      {job.outcomesProvisional ? (
        <StatusMessage announce={false} tone="warning" title={t("imports.provisional.title")}>
          {job.outcomesCorrectionStopped ? t("imports.provisional.correctionStopped") : t("imports.provisional.outage")}
        </StatusMessage>
      ) : null}
      <dl className="grid grid-cols-1 gap-2 text-sm sm:grid-cols-3 lg:grid-cols-5">
        {items.map(([label, value]) => (
          <div key={label}>
            <dt className="text-muted">{label}</dt>
            <dd className="font-semibold">{formatter.number(value)}</dd>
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
  const t = useText();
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
    <Card title={t("imports.run.title")}>
      <StatusMessage announce={false} tone="info" title={t("imports.run.keepTabTitle")}>
        {importPauseStatement()}
      </StatusMessage>
      <ProgressBar label={t("imports.run.progressLabel")} value={Number(job.committedItemCount)} max={valid} />
      <PartialSourceNotice subject="archive" withheldCount={Number(job.sourceWithheldDocumentCount ?? 0)} manifestDigest={job.sourceManifestSha256Hex} />
      <ExecutionCounts job={job} />
      {job.expiresOn ? <p className="text-sm text-muted">{t("imports.run.expires", { time: formatter.instant(job.expiresOn) })}</p> : null}
      {entry?.phase === "waiting-for-other-tab" ? <p className="text-sm">{t("imports.run.otherTab")}</p> : null}
      {entry?.phase === "backing-off" && entry.consecutiveFailures > 0 && entry.nextAttemptAt ? (
        <p className="text-sm">{t("imports.run.backingOff", { time: formatter.instant(entry.nextAttemptAt, "time", { seconds: true }) })}</p>
      ) : null}
      {resumeRequired ? (
        <StatusMessage
          tone="warning"
          title={t("imports.run.otherSessionTitle")}
          actions={
            <Button size="sm" onClick={() => setResumeOpen(true)}>
              {t("imports.run.resumeHere")}
            </Button>
          }
        >
          {t("imports.run.otherSessionText")}
        </StatusMessage>
      ) : null}
      {stoppedHere ? (
        <StatusMessage
          tone="warning"
          title={t("imports.run.stoppedTitle")}
          actions={
            <Button size="sm" onClick={continueHere}>
              {t("imports.run.continueHere")}
            </Button>
          }
        >
          {t("imports.run.stoppedText", { reason: importRunnerStopText(entry?.lastErrorCode) })}
        </StatusMessage>
      ) : null}
      {pausedHere ? (
        <StatusMessage
          tone="info"
          title={t("imports.run.pausedTitle")}
          actions={
            <Button size="sm" onClick={continueHere}>
              {t("imports.run.continueHere")}
            </Button>
          }
        >
          {t("imports.run.pausedText")}
        </StatusMessage>
      ) : null}
      {!entry && !resumeRequired ? <p className="text-sm text-muted">{t("imports.run.notHere")}</p> : null}
      {active ? (
        <div>
          <Button size="sm" variant="secondary" onClick={pauseHere}>
            {t("imports.run.pause")}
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
        title={t("imports.run.resumeTitle")}
        returnFocusTo={() => {
          if (!focusHeadingOnClose.current) return null;
          focusHeadingOnClose.current = false;
          return headingRef?.current ?? null;
        }}
        description={t("imports.run.resumeDescription")}
        locked={resume.isPending}
        footer={
          <>
            <Button variant="secondary" disabled={resume.isPending} onClick={() => setResumeOpen(false)}>
              {t("imports.run.notNow")}
            </Button>
            <Button busy={resume.isPending} disabled={!stepUp || !runner} onClick={() => resume.mutate()}>
              {t("imports.run.resumeHere")}
            </Button>
          </>
        }
      >
        <Checkbox
          label={t("imports.approve.stepUp")}
          checked={stepUp}
          onCheckedChange={setStepUp}
          helpText={t("imports.run.stepUpHelp")}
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
