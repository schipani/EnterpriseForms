import type { ImportCollisionGroupResponse, ImportJobResponse, ImportRowIssueResponse } from "@enterpriseforms/api-client";
import { IMPORT_REPORT_PATH, resolvePath, useApi } from "@enterpriseforms/app-runtime";
import { Button, Card, Checkbox, DataTable, RadioGroup, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { useMutation } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";
import { useText } from "../i18n";
import { PartialSourceNotice } from "./PartialSourceNotice";
import { importCollisionText, importErrorMessage, importIssueText, importOutcomeLabel, importPauseStatement } from "../model/importText";

/** An approval lasts 24 hours (WP-0 §3.9). */
const APPROVAL_HOURS = 24;

/** A report link: a browser-native download with the session cookie (no-store, attachment; the server rechecks session and permission). */
export function ImportReportLinks({ job }: { job: ImportJobResponse }) {
  const t = useText();
  if (job.availableReports.length === 0) return null;
  return (
    <ul className="flex flex-wrap gap-x-4 gap-y-2 text-sm" aria-label={t("imports.report.list")}>
      {job.availableReports.map((kind) => (
        <li key={kind}>
          <a href={resolvePath(IMPORT_REPORT_PATH, { importJobId: job.importJobId, reportKind: kind })} download className="inline-flex min-h-11 items-center underline underline-offset-4">
            {kind === "DryRun" ? t("imports.report.downloadDryRun") : kind === "Execution" ? t("imports.report.downloadExecution") : t("imports.report.downloadOther", { kind })}
          </a>
        </li>
      ))}
    </ul>
  );
}

/** The dry-run summary counts (business-derived validation; nothing is created by a dry run). */
export function DryRunSummary({ job }: { job: ImportJobResponse }) {
  const t = useText();
  const formatter = useFormatter();
  const items: [string, number | string][] = [
    [t("imports.summary.items"), job.itemCount],
    [t("imports.summary.valid"), job.validItemCount],
    [t("imports.summary.errors"), job.errorItemCount],
    [t("imports.summary.excluded"), job.excludedItemCount],
    [t("imports.summary.documents"), job.documentEntryCount],
  ];
  return (
    <dl className="grid grid-cols-1 gap-2 text-sm sm:grid-cols-3 lg:grid-cols-5">
      {items.map(([label, value]) => (
        <div key={label}>
          <dt className="text-muted">{label}</dt>
          <dd className="font-semibold">{formatter.number(value)}</dd>
        </div>
      ))}
    </dl>
  );
}

export function RowIssuesTable({ issues, total }: { issues: ImportRowIssueResponse[]; total: number }) {
  const t = useText();
  if (issues.length === 0) {
    return <p className="text-sm text-muted">{t("imports.issues.none")}</p>;
  }
  return (
    <>
      <DataTable
        caption={t("imports.issues.caption")}
        rowKey={(row) => `${String(row.rowNumber)}:${row.itemPath}`}
        rows={issues}
        columns={[
          { key: "row", header: t("imports.issues.row"), isRowHeader: true, render: (row) => (row.itemPath && row.itemPath !== String(row.rowNumber) ? t("imports.issues.rowWithPath", { row: String(row.rowNumber), path: row.itemPath }) : String(row.rowNumber)) },
          { key: "outcome", header: t("imports.issues.outcome"), render: (row) => importOutcomeLabel(row.outcome) },
          {
            key: "issues",
            header: t("imports.issues.issues"),
            render: (row) => (
              <ul className="list-disc pl-4">
                {row.codes.map((code) => (
                  <li key={code}>{importIssueText(code)}</li>
                ))}
              </ul>
            ),
          },
          { key: "fields", header: t("imports.issues.fields"), render: (row) => (row.fieldKeys.length > 0 ? row.fieldKeys.join(", ") : "—") },
          { key: "columns", header: t("imports.issues.columns"), render: (row) => (row.columnIndexes.length > 0 ? row.columnIndexes.map((index) => t("imports.issues.column", { number: Number(index) + 1 })).join(", ") : "—") },
        ]}
      />
      {total > issues.length ? <p className="text-sm text-muted">{t("imports.issues.firstShown", { count: issues.length })}</p> : null}
    </>
  );
}

/**
 * PG-076 steps 4 and 5 (WP-0 §3.2, §3.5, §3.9; OD-C13-7 A): the dry-run summary and per-row issues, the explicit choice for every possible
 * duplicate (never a silent merge), and the approval with step-up. The approval binds the exact source, mapping, dry run, form version,
 * owner and approved records at the Authority; afterwards the tab's runner starts the import. A refused save or approval calls `onError`
 * so the page reads the job again (the refusal sentences for 409/412 say the import was refreshed).
 */
export function ImportReviewStep({
  job,
  onChanged,
  onApproved,
  onChangeMapping,
  onError,
}: {
  job: ImportJobResponse;
  onChanged: (job: ImportJobResponse) => void;
  onApproved: (job: ImportJobResponse) => void;
  onChangeMapping: () => void;
  onError?: () => void;
}) {
  const api = useApi();
  const t = useText();
  const [choices, setChoices] = useState<Record<string, string>>(() => Object.fromEntries(job.collisionGroups.filter((group) => group.choice).map((group) => [String(group.collisionGroup), group.choice!])));
  const [stepUp, setStepUp] = useState(false);
  const [partialAcknowledged, setPartialAcknowledged] = useState(false);
  const withheld = Number(job.sourceWithheldDocumentCount ?? 0);
  // A partial source is approved only with its manifest digest acknowledged (422 IMPORT_PARTIAL_SOURCE_NOT_ACKNOWLEDGED otherwise).
  const partialRequired = (job.partialSource || withheld > 0) && Boolean(job.sourceManifestSha256Hex);
  const errorRef = useRef<HTMLDivElement>(null);
  const resolve = useMutation({
    mutationFn: () => api.imports.resolveDuplicates(job.importJobId, { choices: job.collisionGroups.map((group) => ({ collisionGroup: group.collisionGroup, choice: choices[String(group.collisionGroup)]! })) }).then((r) => r.result),
    onSuccess: onChanged,
    onError: () => onError?.(),
  });
  const approve = useMutation({
    mutationFn: () => api.imports.approve(job.importJobId, { useDevelopmentStepUp: stepUp, ...(partialRequired ? { acknowledgedPartialSourceManifestSha256Hex: job.sourceManifestSha256Hex } : {}) }, job.importJobRevision).then((r) => r.result),
    onSuccess: (next) => {
      setStepUp(false);
      onApproved(next);
    },
    onError: () => onError?.(),
  });
  const failure = approve.isError ? approve.error : resolve.isError ? resolve.error : null;
  useEffect(() => {
    if (failure) errorRef.current?.focus();
  }, [failure]);

  const unresolved = job.collisionGroups.filter((group) => !group.choice);
  const allChosen = job.collisionGroups.every((group) => choices[String(group.collisionGroup)]);
  const reviewRequired = job.importJobState === "ReviewRequired";
  const valid = Number(job.validItemCount);
  const canApprove = job.importJobState === "Validated" && valid > 0 && stepUp && (!partialRequired || partialAcknowledged);
  const issueTotal = Number(job.errorItemCount) + Number(job.excludedItemCount);

  return (
    <div className="flex flex-col gap-4">
      <Card
        title={t("imports.review.resultsTitle")}
        actions={
          <Button size="sm" variant="secondary" onClick={onChangeMapping}>
            {t("imports.dryRun.changeMapping")}
          </Button>
        }
      >
        <p className="text-sm">{t("imports.review.resultsText")}</p>
        <DryRunSummary job={job} />
        <RowIssuesTable issues={job.rowIssues} total={Math.max(issueTotal, job.rowIssues.length)} />
        <ImportReportLinks job={job} />
      </Card>

      {job.collisionGroups.length > 0 ? (
        <Card title={t("imports.duplicates.title", { count: job.collisionGroups.length })}>
          <p className="text-sm">{t("imports.duplicates.text")}</p>
          <ol className="flex flex-col gap-3">
            {job.collisionGroups.map((group) => (
              <CollisionChoice key={String(group.collisionGroup)} group={group} value={choices[String(group.collisionGroup)]} onChange={(choice) => setChoices((current) => ({ ...current, [String(group.collisionGroup)]: choice }))} />
            ))}
          </ol>
          <div>
            <Button busy={resolve.isPending} disabled={!allChosen || resolve.isPending} onClick={() => resolve.mutate()}>
              {t("imports.duplicates.save")}
            </Button>
          </div>
          {reviewRequired && unresolved.length > 0 ? <p className="text-sm text-muted">{t("imports.duplicates.unresolved", { count: unresolved.length })}</p> : null}
        </Card>
      ) : null}

      <Card title={t("imports.approve.title")}>
        <div className="flex flex-col gap-3">
          <ul className="list-disc space-y-1 pl-5 text-sm">
            <li>{job.ownerSubjectKind === "Team" ? t("imports.approve.willCreateTeam", { count: valid }) : t("imports.approve.willCreateUser", { count: valid })}</li>
            <li>{t("imports.approve.bound")}</li>
            <li>{t("imports.approve.lasts", { count: APPROVAL_HOURS })}</li>
            <li>{importPauseStatement()}</li>
          </ul>
          <PartialSourceNotice subject="archive" withheldCount={withheld} manifestDigest={job.sourceManifestSha256Hex} acknowledged={partialAcknowledged} onAcknowledgedChange={partialRequired ? setPartialAcknowledged : undefined} />
          <Checkbox
            label={t("imports.approve.stepUp")}
            checked={stepUp}
            onCheckedChange={setStepUp}
            helpText={t("imports.approve.stepUpHelp")}
          />
          {valid === 0 ? <p className="text-sm text-muted">{t("imports.approve.nothingReady")}</p> : null}
          {reviewRequired ? <p className="text-sm text-muted">{t("imports.approve.saveChoicesFirst")}</p> : null}
          <div>
            <Button busy={approve.isPending} disabled={!canApprove || approve.isPending} onClick={() => approve.mutate()}>
              {t("imports.approve.approve")}
            </Button>
          </div>
          {failure ? (
            <div ref={errorRef} tabIndex={-1}>
              <StatusMessage tone="danger" title={importErrorMessage(failure).title}>
                {importErrorMessage(failure).detail}
              </StatusMessage>
            </div>
          ) : null}
        </div>
      </Card>
    </div>
  );
}

function CollisionChoice({ group, value, onChange }: { group: ImportCollisionGroupResponse; value: string | undefined; onChange: (choice: string) => void }) {
  const t = useText();
  const rows = group.rowNumbers.map(String).join(", ");
  return (
    <li className="rounded-control border border-line p-3">
      <RadioGroup
        legend={t("imports.duplicates.groupLegend", { group: String(group.collisionGroup), kind: importCollisionText(group.collisionKind), rows })}
        value={value}
        onValueChange={onChange}
        options={[
          { value: "Exclude", label: t("imports.duplicates.exclude") },
          { value: "ImportAsNew", label: t("imports.duplicates.importAsNew") },
        ]}
      />
    </li>
  );
}
