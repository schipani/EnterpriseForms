import type { ImportCollisionGroupResponse, ImportJobResponse, ImportRowIssueResponse } from "@enterpriseforms/api-client";
import { IMPORT_REPORT_PATH, resolvePath, useApi } from "@enterpriseforms/app-runtime";
import { Button, Card, Checkbox, DataTable, RadioGroup, StatusMessage } from "@enterpriseforms/ui";
import { useMutation } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";
import { IMPORT_PAUSE_STATEMENT, IMPORT_REPORT_LABELS, importErrorMessage, importIssueText, importOutcomeLabel } from "../model/importText";

const COLLISION_TEXT: Record<string, string> = {
  Ledger: "Already imported earlier (same source record key)",
  WithinSource: "Repeated within this file (same source record key)",
  SourceReupload: "This file was imported before",
};

/** A report link: a browser-native download with the session cookie (no-store, attachment; the server rechecks session and permission). */
export function ImportReportLinks({ job }: { job: ImportJobResponse }) {
  if (job.availableReports.length === 0) return null;
  return (
    <ul className="flex flex-wrap gap-x-4 gap-y-2 text-sm" aria-label="Reports">
      {job.availableReports.map((kind) => (
        <li key={kind}>
          <a href={resolvePath(IMPORT_REPORT_PATH, { importJobId: job.importJobId, reportKind: kind })} download className="inline-flex min-h-11 items-center underline underline-offset-4">
            Download the {(IMPORT_REPORT_LABELS[kind] ?? kind).toLowerCase()}
          </a>
        </li>
      ))}
    </ul>
  );
}

/** The dry-run summary counts (business-derived validation; nothing is created by a dry run). */
export function DryRunSummary({ job }: { job: ImportJobResponse }) {
  const items: [string, number | string][] = [
    ["Records in the file", job.itemCount],
    ["Ready to import", job.validItemCount],
    ["With errors (not imported)", job.errorItemCount],
    ["Left out", job.excludedItemCount],
    ["Document versions", job.documentEntryCount],
  ];
  return (
    <dl className="grid grid-cols-1 gap-2 text-sm sm:grid-cols-3 lg:grid-cols-5">
      {items.map(([label, value]) => (
        <div key={label}>
          <dt className="text-muted">{label}</dt>
          <dd className="font-semibold">{String(value)}</dd>
        </div>
      ))}
    </dl>
  );
}

export function RowIssuesTable({ issues, total }: { issues: ImportRowIssueResponse[]; total: number }) {
  if (issues.length === 0) {
    return <p className="text-sm text-muted">No row has an issue.</p>;
  }
  return (
    <>
      <DataTable
        caption="Rows with issues (codes only; values are never shown)"
        rowKey={(row) => `${String(row.rowNumber)}:${row.itemPath}`}
        rows={issues}
        columns={[
          { key: "row", header: "Row", isRowHeader: true, render: (row) => `${String(row.rowNumber)}${row.itemPath && row.itemPath !== String(row.rowNumber) ? ` (${row.itemPath})` : ""}` },
          { key: "outcome", header: "Outcome", render: (row) => importOutcomeLabel(row.outcome) },
          {
            key: "issues",
            header: "Issues",
            render: (row) => (
              <ul className="list-disc pl-4">
                {row.codes.map((code) => (
                  <li key={code}>{importIssueText(code)}</li>
                ))}
              </ul>
            ),
          },
          { key: "fields", header: "Fields", render: (row) => (row.fieldKeys.length > 0 ? row.fieldKeys.join(", ") : "—") },
          { key: "columns", header: "Source columns", render: (row) => (row.columnIndexes.length > 0 ? row.columnIndexes.map((index) => `column ${Number(index) + 1}`).join(", ") : "—") },
        ]}
      />
      {total > issues.length ? <p className="text-sm text-muted">The first {issues.length} rows with issues are shown. The dry-run report lists every row.</p> : null}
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
  const [choices, setChoices] = useState<Record<string, string>>(() => Object.fromEntries(job.collisionGroups.filter((group) => group.choice).map((group) => [String(group.collisionGroup), group.choice!])));
  const [stepUp, setStepUp] = useState(false);
  const errorRef = useRef<HTMLDivElement>(null);
  const resolve = useMutation({
    mutationFn: () => api.imports.resolveDuplicates(job.importJobId, { choices: job.collisionGroups.map((group) => ({ collisionGroup: group.collisionGroup, choice: choices[String(group.collisionGroup)]! })) }).then((r) => r.result),
    onSuccess: onChanged,
    onError: () => onError?.(),
  });
  const approve = useMutation({
    mutationFn: () => api.imports.approve(job.importJobId, { useDevelopmentStepUp: stepUp }, job.importJobRevision).then((r) => r.result),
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
  const canApprove = job.importJobState === "Validated" && valid > 0 && stepUp;
  const issueTotal = Number(job.errorItemCount) + Number(job.excludedItemCount);

  return (
    <div className="flex flex-col gap-4">
      <Card
        title="Dry-run results"
        actions={
          <Button size="sm" variant="secondary" onClick={onChangeMapping}>
            Change the mapping
          </Button>
        }
      >
        <p className="text-sm">The dry run checked every record exactly as if it were entered by hand, and created nothing.</p>
        <DryRunSummary job={job} />
        <RowIssuesTable issues={job.rowIssues} total={Math.max(issueTotal, job.rowIssues.length)} />
        <ImportReportLinks job={job} />
      </Card>

      {job.collisionGroups.length > 0 ? (
        <Card title={`Possible duplicates (${job.collisionGroups.length})`}>
          <p className="text-sm">Choose for each group: leave the rows out, or import them as new records. Existing records are never changed or merged.</p>
          <ol className="flex flex-col gap-3">
            {job.collisionGroups.map((group) => (
              <CollisionChoice key={String(group.collisionGroup)} group={group} value={choices[String(group.collisionGroup)]} onChange={(choice) => setChoices((current) => ({ ...current, [String(group.collisionGroup)]: choice }))} />
            ))}
          </ol>
          <div>
            <Button busy={resolve.isPending} disabled={!allChosen || resolve.isPending} onClick={() => resolve.mutate()}>
              Save the duplicate choices
            </Button>
          </div>
          {reviewRequired && unresolved.length > 0 ? <p className="text-sm text-muted">{unresolved.length} {unresolved.length === 1 ? "group needs" : "groups need"} a saved choice before you can approve.</p> : null}
        </Card>
      ) : null}

      <Card title="Approve the import">
        <div className="flex flex-col gap-3">
          <ul className="list-disc space-y-1 pl-5 text-sm">
            <li>
              {valid} {valid === 1 ? "record" : "records"} will be created as drafts in the form&apos;s current version, owned by {job.ownerSubjectKind === "Team" ? "the team you chose" : "you"}. Rows with errors are not imported.
            </li>
            <li>The approval is bound to this file, this mapping and this dry run. If the form is published again, the import stops and needs a new dry run.</li>
            <li>The approval lasts 24 hours. Records already committed stay committed if the import stops or is cancelled; nothing is rolled back.</li>
            <li>{IMPORT_PAUSE_STATEMENT}</li>
          </ul>
          <Checkbox
            label="Confirm with the development-only step-up"
            checked={stepUp}
            onCheckedChange={setStepUp}
            helpText="Approving an import needs a fresh passkey confirmation. This synthetic stand-in exists only in local development and test; elsewhere the authority refuses the approval until passkey step-up is available."
          />
          {valid === 0 ? <p className="text-sm text-muted">No record is ready to import. Change the mapping or the file.</p> : null}
          {reviewRequired ? <p className="text-sm text-muted">Save a choice for every possible duplicate first.</p> : null}
          <div>
            <Button busy={approve.isPending} disabled={!canApprove || approve.isPending} onClick={() => approve.mutate()}>
              Approve and start the import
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
  const rows = group.rowNumbers.map(String).join(", ");
  return (
    <li className="rounded-control border border-line p-3">
      <RadioGroup
        legend={`Group ${String(group.collisionGroup)}: ${COLLISION_TEXT[group.collisionKind] ?? group.collisionKind}; rows ${rows}`}
        value={value}
        onValueChange={onChange}
        options={[
          { value: "Exclude", label: "Leave these rows out" },
          { value: "ImportAsNew", label: "Import them as new records" },
        ]}
      />
    </li>
  );
}
