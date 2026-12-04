import type { CreateExportRequest, ExportJobResponse } from "@enterpriseforms/api-client";
import { OperationError, useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, Card, Checkbox, LoadingBlock, RadioGroup, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery } from "@tanstack/react-query";
import { Link, useNavigate } from "@tanstack/react-router";
import { useEffect, useRef, useState } from "react";
import { ErrorPanel } from "../../support";
import { dataGovernanceGrantsQueryKey, isUsableGrant, useDataGovernanceApi, type GovernanceExportFields, type GovernanceIntent } from "../api/governanceApi";
import { useText } from "../i18n";
import { exportErrorMessage } from "../model/exportText";
import { useExportRunner } from "./ExportRunnerProvider";

function newKey(): string {
  return typeof crypto !== "undefined" && "randomUUID" in crypto ? crypto.randomUUID() : `${Date.now()}-${Math.random().toString(16).slice(2)}`;
}

/**
 * Phase C17 (OD-AI-15): PG-068 for the FullTenantAuthorized and MigrationPackage intents. The scope, history option and target come from
 * the chosen approved grant (never edited here); the export is always a JSON archive with documents and related records. The Authority
 * decides whether the grant is usable and executes it once; every refusal is the server's, shown as one fixed sentence.
 */
export function GovernanceExportBuilder({ intent }: { intent: GovernanceIntent }) {
  const t = useText();
  const api = useApi();
  const governance = useDataGovernanceApi();
  const formatter = useFormatter();
  const session = useSession();
  const organizationId = session.session?.organizationId ?? null;
  const runner = useExportRunner();
  const navigate = useNavigate();
  const grants = useQuery({ queryKey: dataGovernanceGrantsQueryKey(organizationId), queryFn: ({ signal }) => governance.list(signal), enabled: organizationId !== null });
  const usable = (grants.data?.items ?? []).filter((grant) => grant.exportIntent === intent && grant.organizationId === organizationId && isUsableGrant(grant));
  const [chosen, setChosen] = useState<string | undefined>(undefined);
  const grant = usable.find((candidate) => candidate.dataGovernanceGrantId === chosen) ?? (usable.length === 1 ? usable[0] : undefined);
  const [stepUp, setStepUp] = useState(false);
  const submission = useRef<{ key: string; grantId: string } | null>(null);
  const errorRef = useRef<HTMLDivElement>(null);
  const create = useMutation({
    mutationFn: () => {
      if (!grant) throw new Error("no grant");
      if (!submission.current || submission.current.grantId !== grant.dataGovernanceGrantId) {
        submission.current = { key: newKey(), grantId: grant.dataGovernanceGrantId };
      }
      const request: CreateExportRequest & GovernanceExportFields = {
        exportIntent: intent,
        exportFormat: "JsonArchive",
        scopeKind: grant.grantScopeKind,
        formDefinitionId: grant.grantScopeKind === "Form" ? (grant.formDefinitionId ?? null) : null,
        formRecordIds: null,
        documentsIncluded: true,
        relatedRecordsIncluded: true,
        selectedFieldDefinitionIds: null,
        presentationIanaTimeZoneId: formatter.settings.timeZone,
        useDevelopmentStepUp: stepUp,
        dataGovernanceGrantId: grant.dataGovernanceGrantId,
        recordHistoryIncluded: grant.recordHistoryIncluded,
      } as CreateExportRequest & GovernanceExportFields;
      return api.exports.create(request as CreateExportRequest, submission.current.key).then((r) => r.result);
    },
    onSuccess: (job: ExportJobResponse) => {
      submission.current = null;
      runner?.track(job);
      void navigate({ to: "/app/jobs", state: { createdExportJobId: job.exportJobId } });
    },
    onError: (error) => {
      if (error instanceof OperationError && error.errorCode === "IDEMPOTENCY_KEY_REUSED") submission.current = null;
      void grants.refetch();
    },
  });
  useEffect(() => {
    if (create.isError) errorRef.current?.focus();
  }, [create.isError, create.failureCount]);

  return (
    <Card title={t("exports.governance.builderTitle")}>
      <div className="flex flex-col gap-3">
        <p className="text-sm">{t("exports.governance.builderIntro")}</p>
        {grants.isPending ? <LoadingBlock label={t("exports.governance.loading")} /> : null}
        {grants.isError ? <ErrorPanel error={grants.error} onRetry={() => void grants.refetch()} /> : null}
        {grants.data && usable.length === 0 ? <StatusMessage tone="info">{t("exports.governance.noUsableGrant")}</StatusMessage> : null}
        {usable.length > 0 ? (
          <RadioGroup
            legend={t("exports.governance.grantLegend")}
            value={grant?.dataGovernanceGrantId}
            onValueChange={setChosen}
            options={usable.map((candidate) => ({
              value: candidate.dataGovernanceGrantId,
              label: t("exports.governance.grantOption", { scope: t(`exports.grantScope.${candidate.grantScopeKind}`), requestedOn: formatter.instant(candidate.grantRequestedOn), expiresOn: formatter.instant(candidate.grantExpiresOn) }),
            }))}
          />
        ) : null}
        {grant?.recordHistoryIncluded ? <p className="text-sm">{t("exports.governance.historyIncluded")}</p> : null}
        {grant?.targetOrganizationId ? <p className="text-sm">{t("exports.governance.forTarget")}</p> : null}
        <p className="text-sm text-muted">{t("exports.governance.timeZone", { zoneId: formatter.settings.timeZone })}</p>
        <div>
          <Link to="/app/exports/governance" className="text-sm underline">
            {t("exports.governance.manageLink")}
          </Link>
        </div>
        <Checkbox label={t("exports.create.stepUp")} checked={stepUp} onCheckedChange={setStepUp} helpText={t("exports.create.stepUpHelp")} />
        <div>
          <Button busy={create.isPending} disabled={!grant || !stepUp || create.isPending} onClick={() => create.mutate()}>
            {t("exports.governance.submit")}
          </Button>
        </div>
        {create.isError ? (
          <div ref={errorRef} tabIndex={-1}>
            <StatusMessage tone="danger" title={exportErrorMessage(create.error).title}>
              {exportErrorMessage(create.error).detail}
            </StatusMessage>
          </div>
        ) : null}
      </div>
    </Card>
  );
}
