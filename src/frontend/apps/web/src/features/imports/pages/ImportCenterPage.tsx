import { usePreferenceLanguage } from "@enterpriseforms/form-renderer";
import type { CreateImportRequest, ImportJobResponse } from "@enterpriseforms/api-client";
import { OperationError, presentError, useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, Card, Dialog, LoadingBlock, PageHeader, ProgressBar, Select, StatusMessage } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useNavigate, useSearch } from "@tanstack/react-router";
import { useEffect, useMemo, useRef, useState, type RefObject } from "react";
import { ErrorPanel } from "../../support";
import { ImportMappingStep } from "../components/ImportMappingStep";
import { MigrationImportView, StartMigrationImport } from "../components/MigrationImport";
import { DryRunSummary, ImportReportLinks, ImportReviewStep, RowIssuesTable } from "../components/ImportReviewStep";
import { ExecutionCounts, ImportRunStep } from "../components/ImportRunStep";
import { useImportRunner, useImportRunnerEntry } from "../components/ImportRunnerProvider";
import { importKeys } from "../model/importKeys";
import { isExecutableImport, isTerminalImport, newerImport } from "../model/importRunner";
import { FormName, formNameOption } from "../i18n/formName";
import { useText, type ImportsText } from "../i18n";
import { importCodeText, importErrorMessage, importFormatLabel, importLimitParams, importPauseStatement, importStateLabel, importStep, importRetentionText, importStopText, importTitle, type ImportStep } from "../model/importText";
import { targetCatalog } from "../model/mappingModel";
import { formatBytesShort } from "../model/units";

/**
 * Set by Start the import just before the page opens the new job: the start step (and the control that was pressed) is replaced by the
 * job's view, so its step heading takes the focus once it mounts instead of the focus falling to the document body.
 */
let focusJobHeadingOnMount = false;

function newKey(): string {
  return typeof crypto !== "undefined" && "randomUUID" in crypto ? crypto.randomUUID() : `${Date.now()}-${Math.random().toString(16).slice(2)}`;
}

const STEPS = [
  { step: "source", label: "imports.steps.source" },
  { step: "mapping", label: "imports.steps.mapping" },
  { step: "dry-run", label: "imports.steps.dryRun" },
  { step: "review", label: "imports.steps.review" },
  { step: "run", label: "imports.steps.run" },
] as const satisfies readonly { step: ImportStep | "dry-run"; label: Parameters<ImportsText>[0] }[];

/**
 * PG-076 Import Center (`/app/imports/new`; WP-0 §3.2, OD-C13-6 A; CLAUDE-DESIGN §25): one import per visit, at the step its server state is
 * in. 1 the file and the target form (the form is chosen with the file because the server checks the import permission when the job is
 * created); 2 the explicit mapping, owner and parsing presets; 3 the no-write dry run; 4 review, duplicate choices and approval with
 * step-up; 5 processing in this tab (paused when every tab is closed). `?job=` reopens one of the person's own imports. Every decision is
 * the server's and the Authority's; this page decides nothing about permission, ownership or validity.
 */
export function ImportCenterPage() {
  const search = useSearch({ from: "/app/imports/new" });
  const t = useText();
  const session = useSession();
  // Phase C16: Security Administrators and Organization Owners reach the import operations page from here (the server decides access).
  const operator = session.hasCapability("security.administer") || session.hasCapability("organization.manage");
  return (
    <>
      <PageHeader
        title={t("imports.page.title")}
        lead={t("imports.page.lead")}
        actions={
          <span className="flex flex-wrap gap-2">
            {operator ? (
              <Link to="/app/imports/operations">
                <Button variant="secondary">{t("imports.operations.title")}</Button>
              </Link>
            ) : null}
            <Link to="/app/jobs">
              <Button variant="secondary">{t("imports.page.myJobs")}</Button>
            </Link>
          </span>
        }
      />
      {search.migration ? (
        <MigrationImportView key={search.migration} migrationImportJobId={search.migration} />
      ) : search.job ? (
        <ImportJobView key={search.job} importJobId={search.job} />
      ) : (
        <>
          <StartImport preselectedForm={search.form} />
          <div className="mt-6">
            <StartMigrationImport />
          </div>
        </>
      )}
    </>
  );
}

function StepList({ current }: { current: ImportStep | "dry-run" }) {
  const t = useText();
  const index = current === "done" ? STEPS.length : STEPS.findIndex((item) => item.step === current);
  return (
    <nav aria-label={t("imports.steps.navigation")} className="mb-4">
      <ol className="flex flex-wrap gap-x-4 gap-y-1 text-sm">
        {STEPS.map((item, at) => (
          <li key={item.step} aria-current={at === index ? "step" : undefined} className={at === index ? "font-semibold underline underline-offset-4" : at < index ? "text-body" : "text-muted"}>
            {t("imports.steps.item", { number: at + 1, label: t(item.label) })}
            {at < index ? <span className="sr-only"> {t("imports.steps.done")}</span> : null}
          </li>
        ))}
      </ol>
    </nav>
  );
}

function StartImport({ preselectedForm }: { preselectedForm: string | undefined }) {
  // Phase C14: subscribes to the language preference so form-name options follow a change.
  const preference = usePreferenceLanguage();
  const api = useApi();
  const session = useSession();
  const organizationId = session.session?.organizationId ?? null;
  const runner = useImportRunner();
  const navigate = useNavigate();
  const t = useText();
  const forms = useQuery({ queryKey: [...importKeys.all(organizationId), "forms"], queryFn: ({ signal }) => api.forms.list(signal).then((r) => r.result) });
  const [formId, setFormId] = useState<string | undefined>(preselectedForm);
  const [file, setFile] = useState<File | null>(null);
  const input = useRef<HTMLInputElement>(null);
  const errorRef = useRef<HTMLDivElement>(null);
  const importable = (forms.data ?? []).filter((form) => form.canCreateRecord && form.currentFormVersionId && form.lifecycleStatus !== "Archived");
  // One Idempotency-Key per submission: the same request retried reuses it; a different form or file gets a new one.
  const submission = useRef<{ key: string; digest: string } | null>(null);
  const create = useMutation({
    mutationFn: (request: CreateImportRequest) => {
      const digest = `${request.targetFormDefinitionId}:${file?.name ?? ""}:${file?.size ?? 0}:${file?.lastModified ?? 0}`;
      if (!submission.current || submission.current.digest !== digest) {
        submission.current = { key: newKey(), digest };
      }
      return api.imports.create(request, submission.current.key).then((r) => r.result);
    },
    onSuccess: (job) => {
      submission.current = null;
      if (file) runner?.upload(job, file);
      focusJobHeadingOnMount = true;
      void navigate({ to: "/app/imports/new", search: { job: job.importJobId }, replace: true });
    },
    onError: (error) => {
      if (error instanceof OperationError && error.errorCode === "IDEMPOTENCY_KEY_REUSED") submission.current = null;
    },
  });
  useEffect(() => {
    if (create.isError) errorRef.current?.focus();
  }, [create.isError, create.failureCount]);
  return (
    <>
      <StepList current="source" />
      <div className="flex flex-col gap-4">
        <Card title={t("imports.start.cardTitle")}>
          <div className="flex flex-col gap-4">
            {forms.isPending ? <LoadingBlock label={t("imports.start.loadingForms")} /> : null}
            {forms.isError ? <ErrorPanel error={forms.error} onRetry={() => void forms.refetch()} /> : null}
            {forms.data ? (
              importable.length === 0 ? (
                <StatusMessage tone="info" title={t("imports.start.noFormTitle")}>
                  {t("imports.start.noFormText")}
                </StatusMessage>
              ) : (
                <Select
                  label={t("imports.start.targetForm")}
                  value={formId}
                  placeholder={t("imports.start.targetFormPlaceholder")}
                  options={importable.map((form) => (form.formDefinitionName ? { value: form.formDefinitionId, ...formNameOption(form.formDefinitionName, form.formNameSourceLanguage, form.formNameTranslations, preference) } : { value: form.formDefinitionId, label: t("imports.start.unnamedForm") }))}
                  onValueChange={setFormId}
                  helpText={t("imports.start.targetFormHelp")}
                />
              )
            ) : null}
            <div className="flex flex-col gap-2">
              <span className="text-label font-semibold">{t("imports.start.file")}</span>
              <div className="flex flex-wrap items-center gap-3">
                <Button variant="secondary" onClick={() => input.current?.click()}>
                  {t("imports.start.chooseFile")}
                </Button>
                <span className="break-all text-sm" aria-live="polite">
                  {file ? t("imports.start.fileChosen", { name: file.name, size: formatBytesShort(file.size) }) : t("imports.start.noFile")}
                </span>
              </div>
              <input
                ref={input}
                type="file"
                className="sr-only"
                aria-label={t("imports.start.chooseFileLabel")}
                accept=".csv,.json,.zip,text/csv,application/json,application/zip"
                onChange={(event) => {
                  const chosen = event.target.files?.[0];
                  event.target.value = "";
                  if (chosen) setFile(chosen);
                }}
              />
              <p className="text-sm text-muted">{t("imports.start.fileHelp", importLimitParams())}</p>
            </div>
          </div>
        </Card>
        <Card title={t("imports.start.beforeTitle")}>
          <ul className="list-disc space-y-1 pl-5 text-sm">
            <li>{t("imports.start.beforeTransfer")}</li>
            <li>{t("imports.start.beforeOwnership")}</li>
            <li>{importPauseStatement()}</li>
          </ul>
          <div>
            <Button busy={create.isPending} disabled={!formId || !file || create.isPending} onClick={() => formId && create.mutate({ targetFormDefinitionId: formId })}>
              {t("imports.start.start")}
            </Button>
          </div>
          {create.isError ? (
            <div ref={errorRef} tabIndex={-1}>
              <StatusMessage tone="danger" title={importErrorMessage(create.error).title}>
                {importErrorMessage(create.error).detail}
              </StatusMessage>
            </div>
          ) : null}
        </Card>
      </div>
    </>
  );
}

function ImportJobView({ importJobId }: { importJobId: string }) {
  const api = useApi();
  const session = useSession();
  const organizationId = session.session?.organizationId ?? null;
  const queryClient = useQueryClient();
  const runner = useImportRunner();
  const t = useText();
  const entry = useImportRunnerEntry(importJobId);
  const runnerActive = entry !== undefined && ["queued", "waiting-for-other-tab", "advancing", "backing-off"].includes(entry.phase);
  const query = useQuery({
    queryKey: importKeys.job(organizationId, importJobId),
    queryFn: ({ signal }) => api.imports.get(importJobId, signal, "polling").then((r) => r.result),
    // While nothing in this browser advances it (another device, paused, or the scanner), re-read it now and then.
    refetchInterval: (q) => (q.state.data && !isTerminalImport(q.state.data) && !runnerActive && (isExecutableImport(q.state.data) || q.state.data.importJobState === "ScanPending") ? 10_000 : false),
  });
  const fromRunner = entry?.job && entry.job.organizationId === organizationId ? entry.job : null;
  const job = newerImport(query.data, fromRunner);
  const form = useQuery({
    queryKey: [...importKeys.all(organizationId), "form", job?.targetFormDefinitionId ?? ""],
    queryFn: ({ signal }) => api.forms.get(job!.targetFormDefinitionId, signal).then((r) => r.result),
    enabled: job !== null && !isTerminalImport(job),
  });
  const catalog = useMemo(() => (form.data ? targetCatalog(form.data) : null), [form.data]);
  const store = (next: ImportJobResponse) => {
    queryClient.setQueryData(importKeys.job(organizationId, importJobId), next);
    runner?.observe(next);
  };
  // A page that shows an approved import also advances it (or waits for the tab that does), as PG-026 does.
  useEffect(() => {
    if (job && isExecutableImport(job)) runner?.track(job);
    if (query.data) runner?.observe(query.data);
  }, [job, query.data, runner]);

  const [editingMapping, setEditingMapping] = useState(false);
  const step: ImportStep = job ? (editingMapping && (job.importJobState === "Validated" || job.importJobState === "ReviewRequired") ? "mapping" : importStep(job.importJobState)) : "source";
  const shown: ImportStep | "dry-run" = step === "mapping" && job?.mappingConfigured && !editingMapping ? "dry-run" : step;

  // Focus moves to the new step's heading when the step changes (not on the first render).
  const headingRef = useRef<HTMLHeadingElement>(null);
  const previous = useRef<string | null>(null);
  useEffect(() => {
    if (previous.current !== null && previous.current !== shown) headingRef.current?.focus();
    previous.current = shown;
  }, [shown]);
  // Right after Start the import (the start step and its button are gone), the heading takes the focus once it is rendered.
  const hasJob = job !== null;
  useEffect(() => {
    if (hasJob && focusJobHeadingOnMount && headingRef.current) {
      focusJobHeadingOnMount = false;
      headingRef.current.focus();
    }
  }, [hasJob]);
  const refresh = () => void query.refetch();

  const [confirmCancel, setConfirmCancel] = useState(false);
  const focusHeadingOnClose = useRef(false);
  const cancel = useMutation({
    mutationFn: () => api.imports.cancel(importJobId).then((r) => r.result),
    onSuccess: (next) => {
      store(next);
      focusHeadingOnClose.current = true;
      setConfirmCancel(false);
    },
    // A refusal (409 the import moved on, 412 a stale revision) says the import was refreshed: read it again.
    onError: refresh,
  });

  if (query.isPending && !job) {
    return <LoadingBlock label={t("imports.job.loading")} />;
  }
  if (!job) {
    return (
      <div className="flex flex-col gap-3">
        <ErrorPanel error={query.error} onRetry={() => void query.refetch()} />
        <div>
          <Link to="/app/imports/new">
            <Button variant="secondary">{t("imports.job.startNew")}</Button>
          </Link>
        </div>
      </div>
    );
  }

  const heading = t(
    ({ source: "imports.job.headingSource", mapping: "imports.job.headingMapping", "dry-run": "imports.job.headingDryRun", review: "imports.job.headingReview", run: "imports.job.headingRun", done: "imports.job.headingDone" } as const)[shown],
  );
  const formName = form.data?.summary.formDefinitionName;
  const terminal = isTerminalImport(job);
  return (
    <>
      <StepList current={shown} />
      <p className="sr-only" role="status" aria-live="polite">
        {t("imports.job.status", { state: importStateLabel(job.importJobState) })}
      </p>
      <div className="flex flex-col gap-4">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h2 ref={headingRef} tabIndex={-1} className="rounded-control text-xl font-semibold focus-visible:outline focus-visible:outline-2 focus-visible:outline-focus">
            {heading}
          </h2>
          <div className="flex flex-wrap gap-2">
            <Button size="sm" variant="secondary" aria-label={t("imports.job.refreshLabel")} busy={query.isFetching} onClick={() => void query.refetch()}>
              {t("imports.job.refresh")}
            </Button>
            {!terminal ? (
              <Button size="sm" variant="secondary" onClick={() => setConfirmCancel(true)}>
                {t("imports.job.cancel")}
              </Button>
            ) : null}
          </div>
        </div>
        <p className="text-sm text-muted">
          {t("imports.job.meta", { format: importFormatLabel(job.sourceFormat), state: importStateLabel(job.importJobState) })}
          {formName ? (
            <>
              {" · "}
              {t("imports.job.targetForm")} <FormName name={formName} sourceLanguage={form.data?.summary.formNameSourceLanguage} translations={form.data?.summary.formNameTranslations} />
            </>
          ) : null}
        </p>

        {shown === "source" ? <SourceProgress job={job} headingRef={headingRef} /> : null}
        {(shown === "mapping" || shown === "dry-run") && form.isError ? <ErrorPanel error={form.error} onRetry={() => void form.refetch()} /> : null}
        {(shown === "mapping" || shown === "dry-run") && form.isPending ? <LoadingBlock label={t("imports.job.loadingFields")} /> : null}
        {shown === "mapping" && catalog ? (
          <ImportMappingStep
            job={job}
            catalog={catalog}
            onSaved={(next) => {
              store(next);
              setEditingMapping(false);
            }}
            onError={refresh}
          />
        ) : null}
        {shown === "dry-run" ? <DryRunCard job={job} onChanged={store} onError={refresh} onChangeMapping={() => setEditingMapping(true)} /> : null}
        {shown === "review" ? (
          <ImportReviewStep
            job={job}
            onChanged={store}
            onApproved={(next) => {
              store(next);
              runner?.track(next);
            }}
            onChangeMapping={() => setEditingMapping(true)}
            onError={refresh}
          />
        ) : null}
        {shown === "run" ? <ImportRunStep job={job} entry={entry} onChanged={store} onError={refresh} headingRef={headingRef} /> : null}
        {shown === "done" ? <ImportOutcome job={job} /> : null}
      </div>

      <Dialog
        open={confirmCancel}
        onOpenChange={(next) => !next && setConfirmCancel(false)}
        title={t("imports.job.cancelTitle")}
        description={t("imports.job.cancelDescription")}
        locked={cancel.isPending}
        returnFocusTo={() => {
          if (!focusHeadingOnClose.current) return null;
          focusHeadingOnClose.current = false;
          return headingRef.current;
        }}
        footer={
          <>
            <Button variant="secondary" disabled={cancel.isPending} onClick={() => setConfirmCancel(false)}>
              {t("imports.job.keep")}
            </Button>
            <Button variant="danger" busy={cancel.isPending} onClick={() => cancel.mutate()}>
              {t("imports.job.cancel")}
            </Button>
          </>
        }
      >
        {cancel.isError ? (
          <StatusMessage tone="danger" title={importErrorMessage(cancel.error).title}>
            {importErrorMessage(cancel.error).detail}
          </StatusMessage>
        ) : (
          <p className="text-sm">{t("imports.job.cancelSummary", { title: importTitle(job.sourceFormat), state: importStateLabel(job.importJobState).toLocaleLowerCase() })}</p>
        )}
      </Dialog>
    </>
  );
}

/**
 * Step 1 while the source is sent (WP-0 §3.3): progress from the tab's runner, retry after a failure, or the file chosen again after a
 * reload. A file chosen again is refused when it cannot be the one being sent (fewer chunks than the server already holds); the server
 * keeps no file name or digest of a source still being sent, so that is the only check before the dry run (WP-0 §3.14).
 */
function SourceProgress({ job, headingRef }: { job: ImportJobResponse; headingRef: RefObject<HTMLHeadingElement | null> }) {
  const runner = useImportRunner();
  const t = useText();
  const entry = useImportRunnerEntry(job.importJobId);
  const transfer = entry?.transfer ?? null;
  const input = useRef<HTMLInputElement>(null);
  const [wrongFile, setWrongFile] = useState(false);
  if (!transfer) {
    return (
      <Card title={t("imports.source.notHereTitle")}>
        <p className="text-sm">{t("imports.source.notHereText")}</p>
        {wrongFile ? (
          <StatusMessage tone="danger" title={t("imports.source.wrongFileTitle")}>
            {t("imports.source.wrongFileText")}
          </StatusMessage>
        ) : null}
        <div>
          <Button variant="secondary" onClick={() => input.current?.click()}>
            {t("imports.source.chooseAgain")}
          </Button>
          <input
            ref={input}
            type="file"
            className="sr-only"
            aria-label={t("imports.source.chooseSameLabel")}
            onChange={(event) => {
              const chosen = event.target.files?.[0];
              event.target.value = "";
              if (chosen && runner) setWrongFile(!runner.upload(job, chosen));
            }}
          />
        </div>
      </Card>
    );
  }
  return (
    <Card title={t("imports.source.sending", { name: transfer.localFileName })}>
      <ProgressBar label={t("imports.source.progressLabel")} value={transfer.sentBytes} max={transfer.totalBytes} />
      <p className="text-sm text-muted">
        {t(transfer.phase === "completing" ? "imports.source.progressChecking" : "imports.source.progress", { sent: formatBytesShort(transfer.sentBytes), total: formatBytesShort(transfer.totalBytes) })}
      </p>
      {transfer.phase === "failed" ? (
        <StatusMessage
          tone="danger"
          title={t("imports.source.failedTitle")}
          actions={
            <Button
              size="sm"
              onClick={() => {
                // The message and this button are replaced by the progress, so the step heading takes the focus.
                runner?.retryUpload(job.importJobId);
                headingRef.current?.focus();
              }}
            >
              {t("imports.source.tryAgain")}
            </Button>
          }
        >
          {importCodeText(transfer.errorCode)}
        </StatusMessage>
      ) : null}
    </Card>
  );
}

/** Step 3 (WP-0 §3.5): the no-write dry run of the saved mapping. A scanner outage keeps the file and asks to run it again. */
function DryRunCard({ job, onChanged, onError, onChangeMapping }: { job: ImportJobResponse; onChanged: (job: ImportJobResponse) => void; onError: () => void; onChangeMapping: () => void }) {
  const api = useApi();
  const t = useText();
  const errorRef = useRef<HTMLDivElement>(null);
  const run = useMutation({ mutationFn: () => api.imports.dryRun(job.importJobId).then((r) => r.result), onSuccess: onChanged, onError });
  useEffect(() => {
    if (run.isError) errorRef.current?.focus();
  }, [run.isError, run.failureCount]);
  const failure = run.isError ? importErrorMessage(run.error) : null;
  const mappingRefused = failure !== null && ["MAPPING_INCOMPLETE", "IMPORT_MAPPING_INVALID", "IMPORT_OWNER_CLAIM_MAPPING_REFUSED", "IMPORT_CSV_SHAPE_UNSUPPORTED", "IMPORT_MAPPING_REQUIRED"].includes(failure.code);
  return (
    <Card
      title={t("imports.dryRun.title")}
      actions={
        <Button size="sm" variant="secondary" onClick={onChangeMapping}>
          {t("imports.dryRun.changeMapping")}
        </Button>
      }
    >
      <p className="text-sm">{t("imports.dryRun.explanation")}</p>
      {job.importJobState === "ScanPending" ? (
        <StatusMessage tone="warning" title={t("imports.dryRun.scanPendingTitle")}>
          {t("imports.dryRun.scanPendingText")}
        </StatusMessage>
      ) : null}
      <div>
        <Button busy={run.isPending} disabled={run.isPending} onClick={() => run.mutate()}>
          {job.importJobState === "ScanPending" ? t("imports.dryRun.runAgain") : t("imports.dryRun.run")}
        </Button>
      </div>
      {run.isPending ? <LoadingBlock label={t("imports.dryRun.running")} /> : null}
      {failure ? (
        <div ref={errorRef} tabIndex={-1}>
          <StatusMessage
            tone="danger"
            title={failure.title}
            actions={
              mappingRefused ? (
                <Button size="sm" variant="secondary" onClick={onChangeMapping}>
                  {t("imports.dryRun.changeMapping")}
                </Button>
              ) : null
            }
          >
            {presentError(run.error).kind === "unavailable" ? `${failure.detail} ${t("imports.dryRun.kept")}` : failure.detail}
          </StatusMessage>
        </div>
      ) : null}
    </Card>
  );
}

/** The end of an import (WP-0 §3.12): the outcome from Authority evidence, the reports and what to do next. */
function ImportOutcome({ job }: { job: ImportJobResponse }) {
  const t = useText();
  const state = job.importJobState;
  const reason = job.stateReasonCode ?? job.lastErrorCode;
  const message =
    state === "Completed"
      ? { tone: "success" as const, title: t("imports.outcome.completedTitle"), text: t("imports.outcome.completedText") }
      : state === "PartiallyCompleted"
        ? { tone: "warning" as const, title: t("imports.outcome.partialTitle"), text: t("imports.outcome.partialText") }
        : state === "Cancelled"
          ? { tone: "info" as const, title: t("imports.outcome.cancelledTitle"), text: importStopText("CANCELLED") }
          : state === "Stale"
            ? { tone: "warning" as const, title: t("imports.outcome.staleTitle"), text: importStopText("IMPORT_FORM_VERSION_CHANGED") }
            : state === "Quarantined"
              ? { tone: "danger" as const, title: t("imports.outcome.quarantinedTitle"), text: importStopText("INTEGRITY_VERIFICATION_FAILED") }
              : { tone: "danger" as const, title: t("imports.outcome.failedTitle"), text: importStopText(reason) };
  const executed = job.approvedOn !== null;
  return (
    <div className="flex flex-col gap-4">
      <StatusMessage announce={false} tone={message.tone} title={message.title}>
        {message.text}
      </StatusMessage>
      <Card title={executed ? t("imports.outcome.whatWasImported") : t("imports.outcome.dryRunResults")}>
        {executed ? <ExecutionCounts job={job} /> : <DryRunSummary job={job} />}
        {executed && !job.outcomesProvisional ? <p className="text-sm text-muted">{t("imports.outcome.evidence")}</p> : null}
        {job.rowIssues.length > 0 ? <RowIssuesTable issues={job.rowIssues} total={job.rowIssues.length} /> : null}
        <ImportReportLinks job={job} />
        {job.terminalOn ? <p className="text-sm text-muted">{importRetentionText(job)}</p> : null}
      </Card>
      <div className="flex flex-wrap gap-2">
        <Link to="/app/imports/new">
          <Button>{t("imports.outcome.startAnother")}</Button>
        </Link>
        <Link to="/app/records">
          <Button variant="secondary">{t("imports.outcome.myRecords")}</Button>
        </Link>
      </div>
    </div>
  );
}
