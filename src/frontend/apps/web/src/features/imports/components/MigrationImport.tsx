import { errorTitle, useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, Card, Checkbox, DataTable, LoadingBlock, ProgressBar, Select, StatusMessage } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useNavigate } from "@tanstack/react-router";
import { useMemo, useState } from "react";
import { ErrorPanel } from "../../support";
import { isTerminalMigration, migrationImportKeys, useMigrationImportApi, type MigrationIdentityClaim, type MigrationImportJob } from "../api/migrationImportApi";
import { migrationOf, toRunnerJob } from "../api/migrationRunnerAdapter";
import { lookup, useText } from "../i18n";
import { importErrorMessage } from "../model/importText";
import { formatBytesShort } from "../model/units";
import { PartialSourceNotice } from "./PartialSourceNotice";
import { useMigrationRunner, useMigrationRunnerEntry } from "./MigrationRunnerContext";
import type { ImportRunnerEntry } from "../model/importRunner";

const IGNORE = "__ignore__";

function PackageChooser({ busy, onChosen }: { busy: boolean; onChosen: (file: File) => void }) {
  const t = useText();
  const [input, setInput] = useState<HTMLInputElement | null>(null);
  return (
    <div className="flex flex-col gap-2">
      <div className="flex flex-wrap items-center gap-3">
        <Button variant="secondary" disabled={busy} onClick={() => input?.click()}>
          {t("imports.migration.choosePackage")}
        </Button>
      </div>
      <input
        ref={setInput}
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

/** The package transfer of this tab's runner (ADR-PB-007: the app shell owns it, so moving around the application does not stop it). */
function TransferProgress({ entry }: { entry: ImportRunnerEntry | undefined }) {
  const t = useText();
  const transfer = entry?.transfer;
  if (!transfer || transfer.phase === "done") return null;
  if (transfer.phase === "failed") {
    return (
      <StatusMessage tone="danger" title={t("imports.migration.transferFailedTitle")}>
        {errorTitle(transfer.errorCode ?? "") ?? t("imports.migration.transferFailedText")}
      </StatusMessage>
    );
  }

  return <ProgressBar label={t("imports.migration.sending")} value={transfer.sentBytes} max={Math.max(1, transfer.totalBytes)} />;
}

/** PG-076 (Phase C17): start a migration import of a signed package (designers; the server checks the designer role). */
export function StartMigrationImport() {
  const t = useText();
  const api = useMigrationImportApi();
  const runner = useMigrationRunner();
  const session = useSession();
  const organizationId = session.session?.organizationId ?? null;
  const navigate = useNavigate();
  const create = useMutation({
    mutationFn: async (file: File) => {
      const job = await api.create();
      // The app-shell runner sends the package (acknowledged chunks, then completion and verification) and keeps going across pages.
      runner?.upload(toRunnerJob(job, organizationId), file);
      void navigate({ to: "/app/imports/new", search: { migration: job.migrationImportJobId }, replace: true });
      return job;
    },
  });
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
        {create.error ? (
          <StatusMessage tone="danger" title={importErrorMessage(create.error).title}>
            {importErrorMessage(create.error).detail}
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

function newer(a: MigrationImportJob | null | undefined, b: MigrationImportJob | null | undefined): MigrationImportJob | null {
  if (!a) return b ?? null;
  if (!b) return a;
  return Number(b.migrationJobRevision) > Number(a.migrationJobRevision) ? b : a;
}

/** One migration import (`?migration=`): verification summary, identity mapping review and approval, the run and its results. */
export function MigrationImportView({ migrationImportJobId }: { migrationImportJobId: string }) {
  const t = useText();
  const api = useMigrationImportApi();
  const runner = useMigrationRunner();
  const entry = useMigrationRunnerEntry(migrationImportJobId);
  const session = useSession();
  const organizationId = session.session?.organizationId ?? null;
  const queryClient = useQueryClient();
  const job = useQuery({ queryKey: migrationImportKeys.job(organizationId, migrationImportJobId), queryFn: ({ signal }) => api.get(migrationImportJobId, signal) });
  const setJob = (value: MigrationImportJob) => {
    queryClient.setQueryData(migrationImportKeys.job(organizationId, migrationImportJobId), value);
    runner?.observe(toRunnerJob(value, organizationId));
  };

  if (job.isPending) return <LoadingBlock label={t("imports.migration.loading")} />;
  if (job.isError) return <ErrorPanel error={job.error} onRetry={() => void job.refetch()} />;
  const current = newer(job.data, migrationOf(entry?.job)) ?? job.data;
  const transferring = entry?.transfer && entry.transfer.phase !== "done" && entry.transfer.phase !== "failed";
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
              {current.excludedChallengedRecordCount > 0 ? (
                <>
                  <dt className="font-semibold">{t("imports.migration.excluded")}</dt>
                  <dd>{t("imports.migration.excludedValue", { count: current.excludedChallengedRecordCount })}</dd>
                </>
              ) : null}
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
          <PackageChooser busy={Boolean(transferring)} onChosen={(file) => runner?.upload(toRunnerJob(current, organizationId), file)} />
          <TransferProgress entry={entry} />
        </Card>
      ) : null}

      {current.migrationJobState === "Verified" || current.migrationJobState === "MappingApproved" ? (
        <IdentityMappingStep job={current} onJob={(value) => { setJob(value); if (value.migrationJobState === "MappingApproved") runner?.track(toRunnerJob(value, organizationId)); }} />
      ) : null}
      {current.migrationJobState === "MappingApproved" || current.migrationJobState === "Running" ? <MigrationRunStep job={current} entry={entry} /> : null}
      {current.migrationJobState === "MappingApproved" || current.migrationJobState === "Running" || isTerminalMigration(current.migrationJobState) ? (
        <PartialSourceNotice subject="package" withheldCount={Number(current.withheldDocumentCount)} manifestDigest={current.packageManifestSha256Hex} />
      ) : null}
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
  const [partialAcknowledged, setPartialAcknowledged] = useState(false);
  const partialRequired = (job.partialPackage || Number(job.withheldDocumentCount) > 0) && Boolean(job.packageManifestSha256Hex);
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
  const approve = useMutation({ mutationFn: () => api.approve(job.migrationImportJobId, job.eTag, stepUp, partialRequired ? job.packageManifestSha256Hex : null), onSuccess: (value) => { setStepUp(false); onJob(value); } });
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
                  {row.subjectIdentifierClaim ? <span className="block break-all text-muted">{t("imports.migration.subjectClaim", { subject: row.subjectIdentifierClaim })}</span> : null}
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
            <PartialSourceNotice subject="package" withheldCount={Number(job.withheldDocumentCount)} manifestDigest={job.packageManifestSha256Hex} acknowledged={partialAcknowledged} onAcknowledgedChange={partialRequired ? setPartialAcknowledged : undefined} />
            <Checkbox label={t("imports.approve.stepUp")} checked={stepUp} onCheckedChange={setStepUp} helpText={t("imports.migration.stepUpHelp")} />
            <div>
              <Button busy={approve.isPending} disabled={dirty || !stepUp || (partialRequired && !partialAcknowledged) || approve.isPending} onClick={() => approve.mutate()}>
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

/** Processing runs in the app-shell runner (it continues while the person moves around the application and pauses when every tab is closed). */
function MigrationRunStep({ job, entry }: { job: MigrationImportJob; entry: ImportRunnerEntry | undefined }) {
  const t = useText();
  const runner = useMigrationRunner();
  const session = useSession();
  const organizationId = session.session?.organizationId ?? null;
  const phase = entry?.phase ?? "idle";
  const active = phase === "queued" || phase === "advancing" || phase === "backing-off" || phase === "waiting-for-other-tab";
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
          {active ? (
            <Button variant="secondary" onClick={() => runner?.pauseHere(job.migrationImportJobId)}>
              {t("imports.migration.pause")}
            </Button>
          ) : (
            <Button
              onClick={() => (phase === "paused-here" || phase === "stopped" ? runner?.continueHere(job.migrationImportJobId) : runner?.track(toRunnerJob(job, organizationId)))}
            >
              {job.migrationJobState === "Running" ? t("imports.migration.continue") : t("imports.migration.run")}
            </Button>
          )}
        </div>
        {entry?.lastErrorCode ? (
          <StatusMessage tone="warning" title={t("imports.migration.runStoppedTitle")}>
            {errorTitle(entry.lastErrorCode) ?? entry.lastErrorCode}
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
