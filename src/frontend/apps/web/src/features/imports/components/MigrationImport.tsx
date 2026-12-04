import { errorTitle, useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, Card, Checkbox, DataTable, LoadingBlock, ProgressBar, Select, StatusMessage } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useNavigate } from "@tanstack/react-router";
import { useEffect, useMemo, useRef, useState } from "react";
import { ErrorPanel } from "../../support";
import { isTerminalMigration, MIGRATION_CHUNK_BYTES, migrationImportKeys, useMigrationImportApi, type MigrationIdentityClaim, type MigrationImportApi, type MigrationImportJob } from "../api/migrationImportApi";
import { lookup, useText } from "../i18n";
import { importErrorMessage } from "../model/importText";
import { formatBytesShort } from "../model/units";

const IGNORE = "__ignore__";

/** Sends the package in acknowledged 4 MiB chunks (already received chunks are acknowledged again), then completes and verifies it. */
async function sendPackage(api: MigrationImportApi, id: string, file: File, onProgress: (sent: number) => void, signal: AbortSignal): Promise<MigrationImportJob> {
  const count = Math.max(1, Math.ceil(file.size / MIGRATION_CHUNK_BYTES));
  for (let chunk = 1; chunk <= count; chunk++) {
    signal.throwIfAborted();
    const start = (chunk - 1) * MIGRATION_CHUNK_BYTES;
    const bytes = await file.slice(start, Math.min(file.size, start + MIGRATION_CHUNK_BYTES)).arrayBuffer();
    await api.chunk(id, chunk, bytes, signal);
    onProgress(Math.min(file.size, start + bytes.byteLength));
  }

  return api.complete(id, count, file.size);
}

function PackageChooser({ busy, onChosen }: { busy: boolean; onChosen: (file: File) => void }) {
  const t = useText();
  const input = useRef<HTMLInputElement>(null);
  return (
    <div className="flex flex-col gap-2">
      <div className="flex flex-wrap items-center gap-3">
        <Button variant="secondary" disabled={busy} onClick={() => input.current?.click()}>
          {t("imports.migration.choosePackage")}
        </Button>
      </div>
      <input
        ref={input}
        type="file"
        className="sr-only"
        aria-label={t("imports.migration.choosePackageLabel")}
        accept=".zip,application/zip"
        onChange={(event) => {
          const chosen = event.target.files?.[0];
          event.target.value = "";
          if (chosen) onChosen(chosen);
        }}
      />
      <p className="text-sm text-muted">{t("imports.migration.packageHelp")}</p>
    </div>
  );
}

function useUpload() {
  const api = useMigrationImportApi();
  const [sent, setSent] = useState<{ sent: number; total: number } | null>(null);
  const abort = useRef<AbortController | null>(null);
  useEffect(() => () => abort.current?.abort(), []);
  const upload = useMutation({
    mutationFn: async ({ id, file }: { id: string; file: File }) => {
      abort.current = new AbortController();
      setSent({ sent: 0, total: file.size });
      return sendPackage(api, id, file, (value) => setSent({ sent: value, total: file.size }), abort.current.signal);
    },
    onSettled: () => setSent(null),
  });
  return { upload, sent };
}

/** PG-076 (Phase C17): start a migration import of a signed package (designers; the server checks the designer role). */
export function StartMigrationImport() {
  const t = useText();
  const api = useMigrationImportApi();
  const navigate = useNavigate();
  const { upload, sent } = useUpload();
  const create = useMutation({
    mutationFn: async (file: File) => {
      const job = await api.create();
      void navigate({ to: "/app/imports/new", search: { migration: job.migrationImportJobId }, replace: true });
      return upload.mutateAsync({ id: job.migrationImportJobId, file });
    },
  });
  const failure = create.error ?? upload.error;
  return (
    <Card title={t("imports.migration.startTitle")}>
      <div className="flex flex-col gap-3">
        <p className="text-sm">{t("imports.migration.startLead")}</p>
        <ul className="list-disc space-y-1 pl-5 text-sm">
          <li>{t("imports.migration.startNothingGranted")}</li>
          <li>{t("imports.migration.startCrossOrganization")}</li>
          <li>{t("imports.migration.startDocuments")}</li>
        </ul>
        <PackageChooser busy={create.isPending} onChosen={(file) => create.mutate(file)} />
        {sent ? <ProgressBar label={t("imports.migration.sending")} value={sent.sent} max={Math.max(1, sent.total)} /> : null}
        {failure ? (
          <StatusMessage tone="danger" title={importErrorMessage(failure).title}>
            {importErrorMessage(failure).detail}
          </StatusMessage>
        ) : null}
      </div>
    </Card>
  );
}

function stateLabel(state: string): string {
  return lookup(`imports.migration.state.${state}`) ?? state;
}

function usageLabel(usage: string): string {
  return lookup(`imports.migration.usage.${usage}`) ?? usage;
}

/** One migration import (`?migration=`): verification summary, identity mapping review and approval, the run and its results. */
export function MigrationImportView({ migrationImportJobId }: { migrationImportJobId: string }) {
  const t = useText();
  const api = useMigrationImportApi();
  const session = useSession();
  const organizationId = session.session?.organizationId ?? null;
  const queryClient = useQueryClient();
  const job = useQuery({ queryKey: migrationImportKeys.job(organizationId, migrationImportJobId), queryFn: ({ signal }) => api.get(migrationImportJobId, signal) });
  const { upload, sent } = useUpload();
  const setJob = (value: MigrationImportJob) => queryClient.setQueryData(migrationImportKeys.job(organizationId, migrationImportJobId), value);

  if (job.isPending) return <LoadingBlock label={t("imports.migration.loading")} />;
  if (job.isError) return <ErrorPanel error={job.error} onRetry={() => void job.refetch()} />;
  const current = job.data;
  return (
    <div className="flex flex-col gap-4">
      <Card title={t("imports.migration.jobTitle")}>
        <dl className="grid grid-cols-1 gap-x-6 gap-y-1 text-sm sm:grid-cols-2">
          <dt className="font-semibold">{t("imports.migration.stateLabel")}</dt>
          <dd>{stateLabel(current.migrationJobState)}</dd>
          {current.sourceOrganizationId ? (
            <>
              <dt className="font-semibold">{t("imports.migration.origin")}</dt>
              <dd>{current.isCrossOrganization ? t("imports.migration.originOther") : t("imports.migration.originSame")}</dd>
              <dt className="font-semibold">{t("imports.migration.contents")}</dt>
              <dd>{t("imports.migration.contentsValue", { forms: current.formCount, versions: current.versionCount, records: current.recordCount, revisions: current.historyRevisionCount })}</dd>
              <dt className="font-semibold">{t("imports.migration.documents")}</dt>
              <dd>{t("imports.migration.documentsValue", { count: current.documentCount })}</dd>
            </>
          ) : null}
        </dl>
        {current.lastErrorCode ? (
          <StatusMessage tone="danger" title={t("imports.migration.refusedTitle")}>
            {errorTitle(current.lastErrorCode) ?? current.lastErrorCode}
          </StatusMessage>
        ) : null}
      </Card>

      {current.migrationJobState === "Created" ? (
        <Card title={t("imports.migration.resumeTitle")}>
          <p className="text-sm">{t("imports.migration.resumeText")}</p>
          <PackageChooser busy={upload.isPending} onChosen={(file) => upload.mutate({ id: migrationImportJobId, file }, { onSuccess: setJob })} />
          {sent ? <ProgressBar label={t("imports.migration.sending")} value={sent.sent} max={Math.max(1, sent.total)} /> : null}
          {upload.error ? (
            <StatusMessage tone="danger" title={importErrorMessage(upload.error).title}>
              {importErrorMessage(upload.error).detail}
            </StatusMessage>
          ) : null}
        </Card>
      ) : null}

      {current.migrationJobState === "Verified" || current.migrationJobState === "MappingApproved" ? <IdentityMappingStep job={current} onJob={setJob} /> : null}
      {current.migrationJobState === "MappingApproved" || current.migrationJobState === "Running" ? <MigrationRunStep job={current} onJob={setJob} /> : null}
      {isTerminalMigration(current.migrationJobState) && current.migrationJobState !== "Failed" ? <MigrationResults job={current} /> : null}
    </div>
  );
}

function IdentityMappingStep({ job, onJob }: { job: MigrationImportJob; onJob: (job: MigrationImportJob) => void }) {
  const t = useText();
  const api = useMigrationImportApi();
  const directory = useApi();
  const session = useSession();
  const organizationId = session.session?.organizationId ?? null;
  const mapping = useQuery({ queryKey: [...migrationImportKeys.mapping(organizationId, job.migrationImportJobId), job.migrationJobRevision], queryFn: ({ signal }) => api.mapping(job.migrationImportJobId, signal) });
  const users = useQuery({ queryKey: ["imports", organizationId, "migration", "users"], queryFn: ({ signal }) => directory.organization.users(signal).then((r) => r.result) });
  const teams = useQuery({ queryKey: ["imports", organizationId, "migration", "teams"], queryFn: ({ signal }) => directory.teams.names(signal).then((r) => r.result) });
  const [choices, setChoices] = useState<Record<string, string>>({});
  const [stepUp, setStepUp] = useState(false);
  const claims = useMemo(() => mapping.data?.claims ?? [], [mapping.data]);
  const keyOf = (claim: MigrationIdentityClaim) => `${claim.principalKind}:${claim.sourcePrincipalId}`;
  const choiceOf = (claim: MigrationIdentityClaim) => choices[keyOf(claim)] ?? claim.targetPrincipalId ?? IGNORE;
  const save = useMutation({
    mutationFn: () =>
      api.updateMapping(
        job.migrationImportJobId,
        claims.map((claim) => ({ principalKind: claim.principalKind, sourcePrincipalId: claim.sourcePrincipalId, targetPrincipalId: choiceOf(claim) === IGNORE ? null : choiceOf(claim) })),
        mapping.data?.eTag ?? job.eTag,
      ),
    onSuccess: (value) => {
      setChoices({});
      onJob(value);
    },
  });
  const approve = useMutation({ mutationFn: () => api.approve(job.migrationImportJobId, job.eTag, stepUp), onSuccess: (value) => { setStepUp(false); onJob(value); } });
  const ownerMapped = claims.some((claim) => claim.usages.includes("Owner") && choiceOf(claim) !== IGNORE);
  const dirty = Object.keys(choices).length > 0 || !job.mappingSaved;
  const failure = save.error ?? approve.error;

  if (mapping.isPending) return <LoadingBlock label={t("imports.migration.loadingMapping")} />;
  if (mapping.isError) return <ErrorPanel error={mapping.error} onRetry={() => void mapping.refetch()} />;
  const userOptions = (users.data ?? []).map((user) => ({ value: user.userId, label: user.displayName }));
  const teamOptions = (teams.data ?? []).map((team) => ({ value: team.teamId, label: team.teamName }));
  return (
    <Card title={t("imports.migration.mappingTitle")}>
      <div className="flex flex-col gap-3">
        <p className="text-sm">{t("imports.migration.mappingLead")}</p>
        {claims.length === 0 ? <p className="text-sm text-muted">{t("imports.migration.noClaims")}</p> : (
          <DataTable
            caption={t("imports.migration.mappingCaption")}
            rowKey={(row) => keyOf(row)}
            rows={claims}
            columns={[
              { key: "claim", header: t("imports.migration.columnClaim"), render: (row) => (
                <span>
                  {row.displayNameClaim ?? t("imports.migration.unnamedClaim")}
                  {row.emailAddressClaim ? <span className="block text-muted">{row.emailAddressClaim}</span> : null}
                  <span className="block text-muted">{row.principalKind === "Team" ? t("imports.migration.kindTeam") : t("imports.migration.kindUser")}</span>
                </span>
              ) },
              { key: "usage", header: t("imports.migration.columnUsage"), render: (row) => (row.usages.length === 0 ? t("imports.migration.usage.None") : row.usages.map(usageLabel).join(", ")) },
              { key: "records", header: t("imports.migration.columnRecords"), render: (row) => String(row.recordCount) },
              { key: "target", header: t("imports.migration.columnTarget"), render: (row) => (
                <div className="flex flex-col gap-1">
                  <Select
                    label={<span className="sr-only">{t("imports.migration.targetLabel", { claim: row.displayNameClaim ?? t("imports.migration.unnamedClaim") })}</span>}
                    value={choiceOf(row)}
                    options={[{ value: IGNORE, label: t("imports.migration.ignore") }, ...(row.principalKind === "Team" ? teamOptions : userOptions)]}
                    onValueChange={(value) => setChoices((previous) => ({ ...previous, [keyOf(row)]: value }))}
                  />
                  {row.targetAvailable === false ? <span className="text-sm text-danger">{t("imports.migration.targetUnavailable")}</span> : null}
                </div>
              ) },
            ]}
          />
        )}
        <ul className="list-disc space-y-1 pl-5 text-sm">
          <li>{t("imports.migration.ruleOwner")}</li>
          <li>{t("imports.migration.ruleProvenance")}</li>
          <li>{t("imports.migration.ruleIgnored")}</li>
        </ul>
        <div>
          <Button variant="secondary" busy={save.isPending} disabled={save.isPending} onClick={() => save.mutate()}>
            {t("imports.migration.saveMapping")}
          </Button>
        </div>
        {ownerMapped && mapping.data && !mapping.data.callerMayApproveOwnerMappings ? (
          <StatusMessage tone="warning" title={t("imports.migration.ownerApprovalTitle")}>
            {t("imports.migration.ownerApprovalText")}
          </StatusMessage>
        ) : null}
        {job.migrationJobState === "Verified" ? (
          <>
            <Checkbox label={t("imports.approve.stepUp")} checked={stepUp} onCheckedChange={setStepUp} helpText={t("imports.migration.stepUpHelp")} />
            <div>
              <Button busy={approve.isPending} disabled={dirty || !stepUp || approve.isPending} onClick={() => approve.mutate()}>
                {t("imports.migration.approve")}
              </Button>
            </div>
            {dirty ? <p className="text-sm text-muted">{t("imports.migration.saveFirst")}</p> : null}
          </>
        ) : (
          <StatusMessage tone="success" title={t("imports.migration.approvedTitle")}>
            {t("imports.migration.approvedText")}
          </StatusMessage>
        )}
        {failure ? (
          <StatusMessage tone="danger" title={importErrorMessage(failure).title}>
            {importErrorMessage(failure).detail}
          </StatusMessage>
        ) : null}
      </div>
    </Card>
  );
}

function MigrationRunStep({ job, onJob }: { job: MigrationImportJob; onJob: (job: MigrationImportJob) => void }) {
  const t = useText();
  const api = useMigrationImportApi();
  const abort = useRef<AbortController | null>(null);
  const [running, setRunning] = useState(false);
  const [error, setError] = useState<unknown>(null);
  useEffect(() => () => abort.current?.abort(), []);
  const run = async () => {
    abort.current = new AbortController();
    setRunning(true);
    setError(null);
    try {
      for (;;) {
        const next = await api.advance(job.migrationImportJobId, abort.current.signal);
        onJob(next);
        if (isTerminalMigration(next.migrationJobState)) break;
      }
    } catch (failure) {
      if (!abort.current.signal.aborted) setError(failure);
    } finally {
      setRunning(false);
    }
  };
  const total = job.formCount + job.versionCount + job.recordCount + job.historyRevisionCount;
  const done = job.importedFormCount + job.publishedVersionCount + job.importedRevisionCount;
  return (
    <Card title={t("imports.migration.runTitle")}>
      <div className="flex flex-col gap-3">
        <p className="text-sm">{t("imports.migration.runLead")}</p>
        <ProgressBar label={t("imports.migration.progress")} value={Math.min(done, total)} max={Math.max(1, total)} />
        <p className="text-sm" aria-live="polite">
          {t("imports.migration.progressValue", { forms: job.importedFormCount, versions: job.publishedVersionCount, records: job.importedRecordCount, revisions: job.importedRevisionCount })}
        </p>
        <div className="flex flex-wrap gap-3">
          <Button busy={running} disabled={running} onClick={() => void run()}>
            {job.migrationJobState === "Running" ? t("imports.migration.continue") : t("imports.migration.run")}
          </Button>
          {running ? (
            <Button variant="secondary" onClick={() => abort.current?.abort()}>
              {t("imports.migration.pause")}
            </Button>
          ) : null}
        </div>
        {error ? (
          <StatusMessage tone="danger" title={importErrorMessage(error).title}>
            {importErrorMessage(error).detail}
          </StatusMessage>
        ) : null}
      </div>
    </Card>
  );
}

function MigrationResults({ job }: { job: MigrationImportJob }) {
  const t = useText();
  return (
    <Card title={t("imports.migration.resultsTitle")}>
      <div className="flex flex-col gap-3">
        <ul className="list-disc space-y-1 pl-5 text-sm">
          <li>{t("imports.migration.resultForms", { forms: job.importedFormCount, versions: job.publishedVersionCount })}</li>
          <li>{t("imports.migration.resultRecords", { records: job.importedRecordCount, revisions: job.importedRevisionCount })}</li>
          <li>{t("imports.migration.resultOwners", { owners: job.appliedOwnerCount, ignored: job.ignoredClaimCount })}</li>
          {job.skippedDocumentCount > 0 ? <li>{t("imports.migration.resultDocuments", { count: job.skippedDocumentCount })}</li> : null}
          {job.skippedValueCount > 0 ? <li>{t("imports.migration.resultValues", { count: job.skippedValueCount })}</li> : null}
        </ul>
        {job.issues.length > 0 ? (
          <DataTable
            caption={t("imports.migration.issuesCaption")}
            rowKey={(row) => row.sourceEntityId}
            rows={job.issues}
            columns={[
              { key: "source", header: t("imports.migration.columnSource"), render: (row) => row.sourceEntityId },
              { key: "code", header: t("imports.migration.columnReason"), render: (row) => errorTitle(row.code) ?? row.code },
            ]}
          />
        ) : null}
        <p className="text-sm text-muted">{t("imports.migration.resultSize", { size: formatBytesShort(Number(job.packageBytes)) })}</p>
      </div>
    </Card>
  );
}
