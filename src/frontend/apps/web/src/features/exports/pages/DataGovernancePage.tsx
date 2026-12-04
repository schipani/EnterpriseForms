import { usePreferenceLanguage } from "@enterpriseforms/form-renderer";
import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, Checkbox, EmptyState, LoadingBlock, PageHeader, RadioGroup, Select, StatusMessage, TextArea, TextInput, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import {
  GRANT_REASON_MAXIMUM_LENGTH,
  GRANT_REASON_MINIMUM_LENGTH,
  dataGovernanceGrantsQueryKey,
  useDataGovernanceApi,
  type DataGovernanceGrantResponse,
  type GrantDecision,
  type GovernanceIntent,
  type GrantScopeKind,
} from "../api/governanceApi";
import { useText } from "../i18n";
import { formNameOption } from "../i18n/formName";
import { exportErrorMessage } from "../model/exportText";
import { exportKeys } from "./NewExportPage";

const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

function statusTone(status: DataGovernanceGrantResponse["grantStatus"]): "neutral" | "info" | "warning" | "danger" | "success" {
  switch (status) {
    case "Approved":
      return "success";
    case "Requested":
      return "info";
    case "Rejected":
    case "Revoked":
      return "danger";
    default:
      return "neutral";
  }
}

/**
 * Phase C17 (OD-AI-15): data-governance approvals of the Export Centre. An organization owner requests a grant (step-up); a different
 * owner or security administrator approves or rejects it (step-up); an owner of a target organization approves a cross-organization
 * migration package; the requester withdraws; the requester or an approver revokes (an export it authorized then cannot be published or
 * retrieved). Who may do what is decided by the server; the buttons shown follow its answer.
 */
export function DataGovernancePage() {
  const preference = usePreferenceLanguage();
  const t = useText();
  const formatter = useFormatter();
  const api = useApi();
  const governance = useDataGovernanceApi();
  const queryClient = useQueryClient();
  const session = useSession();
  const organizationId = session.session?.organizationId ?? null;
  const grants = useQuery({ queryKey: dataGovernanceGrantsQueryKey(organizationId), queryFn: ({ signal }) => governance.list(signal), enabled: organizationId !== null });
  const forms = useQuery({ queryKey: [...exportKeys.all(organizationId), "forms"], queryFn: ({ signal }) => api.forms.list(signal).then((r) => r.result) });

  const [intent, setIntent] = useState<GovernanceIntent>("FullTenantAuthorized");
  const [scopeKind, setScopeKind] = useState<GrantScopeKind>("Organization");
  const [form, setForm] = useState<string | undefined>(undefined);
  const [target, setTarget] = useState("");
  const [history, setHistory] = useState(false);
  const [reason, setReason] = useState("");
  const [stepUp, setStepUp] = useState(false);
  const [decisionStepUp, setDecisionStepUp] = useState(false);
  const migration = intent === "MigrationPackage";
  const targetValid = target.trim() === "" || UUID.test(target.trim());
  const reasonLength = reason.trim().length;
  const canRequest = stepUp && targetValid && reasonLength >= GRANT_REASON_MINIMUM_LENGTH && reasonLength <= GRANT_REASON_MAXIMUM_LENGTH && (scopeKind === "Organization" || form !== undefined);

  const refresh = () => queryClient.invalidateQueries({ queryKey: dataGovernanceGrantsQueryKey(organizationId) });
  const request = useMutation({
    mutationFn: () =>
      governance.request({
        exportIntent: intent,
        grantScopeKind: scopeKind,
        formDefinitionId: scopeKind === "Form" ? (form ?? null) : null,
        targetOrganizationId: migration && target.trim() !== "" ? target.trim() : null,
        recordHistoryIncluded: migration && history,
        grantRequestReason: reason.trim(),
        useDevelopmentStepUp: stepUp,
      }),
    onSuccess: () => {
      setReason("");
      void refresh();
    },
  });
  const decide = useMutation({
    mutationFn: ({ grantId, decision }: { grantId: string; decision: GrantDecision }) => governance.decide(grantId, decision, decisionStepUp),
    onSettled: () => void refresh(),
  });

  const items = grants.data?.items ?? [];
  return (
    <>
      <PageHeader
        title={t("exports.governancePage.title")}
        lead={t("exports.governancePage.lead")}
        actions={
          <Link to="/app/exports/new">
            <Button variant="secondary">{t("exports.governancePage.newExport")}</Button>
          </Link>
        }
      />
      <div className="flex flex-col gap-4">
        <Card title={t("exports.governancePage.requestTitle")}>
          <div className="flex flex-col gap-3">
            <RadioGroup
              legend={t("exports.governancePage.intentLegend")}
              value={intent}
              onValueChange={(value) => setIntent(value === "MigrationPackage" ? "MigrationPackage" : "FullTenantAuthorized")}
              options={[
                { value: "FullTenantAuthorized", label: t("exports.intentName.FullTenantAuthorized") },
                { value: "MigrationPackage", label: t("exports.intentName.MigrationPackage") },
              ]}
            />
            <RadioGroup
              legend={t("exports.governancePage.scopeLegend")}
              value={scopeKind}
              onValueChange={(value) => setScopeKind(value === "Form" ? "Form" : "Organization")}
              options={[
                { value: "Organization", label: t("exports.grantScope.Organization") },
                { value: "Form", label: t("exports.grantScope.Form") },
              ]}
            />
            {scopeKind === "Form" && forms.data ? (
              <Select
                label={t("exports.governancePage.formLabel")}
                value={form}
                placeholder={t("exports.governancePage.formPlaceholder")}
                options={forms.data.map((candidate) => ({ value: candidate.formDefinitionId, ...formNameOption(candidate.formDefinitionName, candidate.formNameSourceLanguage, candidate.formNameTranslations, preference) }))}
                onValueChange={setForm}
              />
            ) : null}
            {migration ? (
              <>
                <TextInput label={t("exports.governancePage.targetLabel")} value={target} onChange={(event) => setTarget(event.target.value)} helpText={t("exports.governancePage.targetHelp")} error={targetValid ? undefined : t("exports.governancePage.targetInvalid")} />
                <Checkbox label={t("exports.governancePage.history")} checked={history} onCheckedChange={setHistory} />
              </>
            ) : null}
            <TextArea
              label={t("exports.governancePage.reasonLabel")}
              value={reason}
              maxLength={GRANT_REASON_MAXIMUM_LENGTH}
              onChange={(event) => setReason(event.target.value)}
              helpText={t("exports.governancePage.reasonHelp", { minimum: formatter.number(GRANT_REASON_MINIMUM_LENGTH), maximum: formatter.number(GRANT_REASON_MAXIMUM_LENGTH) })}
            />
            <Checkbox label={t("exports.create.stepUp")} checked={stepUp} onCheckedChange={setStepUp} helpText={t("exports.create.stepUpHelp")} />
            <div>
              <Button busy={request.isPending} disabled={!canRequest || request.isPending} onClick={() => request.mutate()}>
                {t("exports.governancePage.submitRequest")}
              </Button>
            </div>
            {request.isSuccess ? <StatusMessage tone="success">{t("exports.governancePage.requested")}</StatusMessage> : null}
            {request.isError ? (
              <StatusMessage tone="danger" title={exportErrorMessage(request.error).title}>
                {exportErrorMessage(request.error).detail}
              </StatusMessage>
            ) : null}
          </div>
        </Card>

        <Card title={t("exports.governancePage.listTitle")}>
          <div className="flex flex-col gap-3">
            {grants.isPending ? <LoadingBlock label={t("exports.governancePage.loading")} /> : null}
            {grants.isError ? <ErrorPanel error={grants.error} onRetry={() => void grants.refetch()} /> : null}
            {grants.data && items.length === 0 ? <EmptyState title={t("exports.governancePage.empty")} /> : null}
            {items.length > 0 ? <Checkbox label={t("exports.governancePage.decisionStepUp")} checked={decisionStepUp} onCheckedChange={setDecisionStepUp} helpText={t("exports.create.stepUpHelp")} /> : null}
            {decide.isSuccess ? <StatusMessage tone="success">{t("exports.governancePage.decided")}</StatusMessage> : null}
            {decide.isError ? (
              <StatusMessage tone="danger" title={exportErrorMessage(decide.error).title}>
                {exportErrorMessage(decide.error).detail}
              </StatusMessage>
            ) : null}
            <ul className="flex flex-col gap-3">
              {items.map((grant) => {
                const incoming = grant.organizationId !== organizationId;
                const actions: { decision: GrantDecision; label: string; needsStepUp: boolean }[] = [
                  ...(grant.canDecide ? [{ decision: "approve" as const, label: t("exports.governancePage.approve"), needsStepUp: true }, { decision: "reject" as const, label: t("exports.governancePage.reject"), needsStepUp: true }] : []),
                  ...(grant.canApproveAsTarget ? [{ decision: "approve-target" as const, label: t("exports.governancePage.approveTarget"), needsStepUp: true }] : []),
                  ...(grant.canWithdraw ? [{ decision: "withdraw" as const, label: t("exports.governancePage.withdraw"), needsStepUp: false }] : []),
                  ...(grant.canRevoke ? [{ decision: "revoke" as const, label: t("exports.governancePage.revoke"), needsStepUp: false }] : []),
                ];
                return (
                  <li key={grant.dataGovernanceGrantId} className="rounded border border-default p-3">
                    <div className="flex flex-wrap items-center gap-2">
                      <strong>{t(`exports.intentName.${grant.exportIntent}`)}</strong>
                      <Badge tone={statusTone(grant.grantStatus)}>{t(`exports.grantStatus.${grant.grantStatus}`)}</Badge>
                    </div>
                    <p className="text-sm">{incoming ? t("exports.governancePage.incoming") : t(`exports.grantScope.${grant.grantScopeKind}`)}</p>
                    {grant.grantRequestReason ? <p className="text-sm whitespace-pre-wrap">{grant.grantRequestReason}</p> : null}
                    <p className="text-sm text-muted">
                      {grant.requestedByDisplayName
                        ? t("exports.governancePage.requestedBy", { name: grant.requestedByDisplayName, when: formatter.instant(grant.grantRequestedOn) })
                        : t("exports.governancePage.requestedOn", { when: formatter.instant(grant.grantRequestedOn) })}
                    </p>
                    {grant.approvedByDisplayName ? <p className="text-sm text-muted">{t("exports.governancePage.approvedBy", { name: grant.approvedByDisplayName })}</p> : null}
                    {grant.grantStatus === "Requested" || grant.grantStatus === "Approved" ? <p className="text-sm text-muted">{t("exports.governancePage.usableUntil", { when: formatter.instant(grant.grantExpiresOn) })}</p> : null}
                    {grant.targetOrganizationId ? <p className="text-sm text-muted">{grant.targetApproved ? t("exports.governancePage.targetApproved") : t("exports.governancePage.targetPending")}</p> : null}
                    {grant.grantExecutedOn ? <p className="text-sm text-muted">{t("exports.governancePage.usedBy", { when: formatter.instant(grant.grantExecutedOn) })}</p> : null}
                    {grant.recordHistoryIncluded ? <p className="text-sm text-muted">{t("exports.governance.historyIncluded")}</p> : null}
                    {actions.length > 0 ? (
                      <div className="mt-2 flex flex-wrap gap-2">
                        {actions.map((action) => (
                          <Button
                            key={action.decision}
                            variant={action.decision === "approve" || action.decision === "approve-target" ? "primary" : "secondary"}
                            disabled={decide.isPending || (action.needsStepUp && !decisionStepUp)}
                            onClick={() => decide.mutate({ grantId: grant.dataGovernanceGrantId, decision: action.decision })}
                          >
                            {action.label}
                          </Button>
                        ))}
                      </div>
                    ) : null}
                  </li>
                );
              })}
            </ul>
          </div>
        </Card>
      </div>
    </>
  );
}
