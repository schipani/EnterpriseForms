import type { FieldSearchConfigurationResponse, FieldSearchStatusResponse } from "@enterpriseforms/api-client";
import { presentError, useApi } from "@enterpriseforms/app-runtime";
import { Badge, Button, Checkbox, helpTextClass, legendClass, LoadingBlock, StatusMessage, TextInput, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { lookup, t, useText } from "../i18n";
import { operatorLabel } from "./conditionModel";

/** C14: the sentence shown for an encrypted field (was the `ENCRYPTED_NOT_SEARCHABLE` constant), in the interface language. */
export function encryptedNotSearchableText(): string {
  return t("search.field.encryptedNotSearchable");
}

type Tone = "success" | "neutral" | "warning";

/** Eligibility codes the catalog describes (each has `search.eligibility.<code>.label` and `.detail`). */
const ELIGIBILITY_TONE: Record<string, Tone> = {
  Eligible: "success",
  Encrypted: "neutral",
  ClassificationNotPermitted: "neutral",
  OrganizationSearchDisabled: "warning",
  OrganizationPolicyMissing: "warning",
  ProtectionPending: "warning",
  TypeNotSearchable: "neutral",
};

const APPROVAL_TONE: Record<string, Tone> = { None: "neutral", Active: "success", Withdrawn: "neutral", Invalidated: "warning" };

function isNotFound(error: unknown): boolean {
  return presentError(error).kind === "not-found";
}

export function fieldSearchKey(formDefinitionId: string) {
  return ["forms", formDefinitionId, "field-search"];
}

/**
 * Phase C7 M2 (AC-6): the "Search" section of Configure Field. Everything shown is the Authorization Authority's view of
 * the form's latest registered published version: the field's classification and protection as the Authority holds them,
 * whether it can be approved, which conditions are allowed and the approval state. Viewing is separate from granting:
 * only a security administrator (administer_security) sees the approval controls, and they stay nonfunctional wherever
 * the Authority cannot accept approvals (production and staging until PB-08 step-up exists). There is no control here
 * that changes a field's encryption; an encrypted field is simply not searchable.
 *
 * C-188: a field that earlier published versions placed but the latest one no longer does is shown "No longer in the form".
 * Where the environment enables it, a security administrator can approve searching its latest retained values (a separate,
 * explicit retained-field approval; earlier revisions are never searched). Removing a field still ends its normal approval.
 */
export function FieldSearchSection({ formDefinitionId, fieldDefinitionId }: { formDefinitionId: string; fieldDefinitionId: string }) {
  const t = useText();
  const formatter = useFormatter();
  const api = useApi();
  const configuration = useQuery({ queryKey: fieldSearchKey(formDefinitionId), queryFn: ({ signal }) => api.forms.fieldSearch(formDefinitionId, signal).then((r) => r.result), retry: (count, error) => !isNotFound(error) && count < 2 });

  if (configuration.isPending) {
    return <LoadingBlock label={t("search.field.loading")} />;
  }
  if (configuration.isError) {
    return isNotFound(configuration.error) ? (
      <StatusMessage tone="info" title={t("search.field.notAvailableTitle")}>
        {t("search.field.notAvailableBody")}
      </StatusMessage>
    ) : (
      <ErrorPanel error={configuration.error} onRetry={() => void configuration.refetch()} />
    );
  }

  const data = configuration.data;
  const status = data.fields.find((candidate) => candidate.fieldDefinitionId === fieldDefinitionId);
  return (
    <div className="flex flex-col gap-4">
      <p className="text-sm text-muted">{t("search.field.intro")}</p>
      {data.registeredFormVersionNumber === null ? (
        <StatusMessage tone="info" title={t("search.field.publishFirstTitle")}>
          {t("search.field.publishFirstBody")}
        </StatusMessage>
      ) : status === undefined ? (
        <StatusMessage tone="info" title={t("search.field.notInVersionTitle")}>
          {t("search.field.notInVersionBody", { version: formatter.number(Number(data.registeredFormVersionNumber)) })}
        </StatusMessage>
      ) : (
        <>
          {status.inCurrentVersion === false ? <RetainedFieldNotice status={status} /> : null}
          <FieldSearchFacts status={status} versionNumber={Number(data.registeredFormVersionNumber)} />
          <ApprovalControls formDefinitionId={formDefinitionId} data={data} status={status} />
        </>
      )}
    </div>
  );
}

/** C-188 (D-H9): a field of an earlier published version that the latest version no longer places. */
function RetainedFieldNotice({ status }: { status: FieldSearchStatusResponse }) {
  const t = useText();
  const formatter = useFormatter();
  const lastPlaced = status.lastPlacedVersionNumber === null || status.lastPlacedVersionNumber === undefined ? null : Number(status.lastPlacedVersionNumber);
  return (
    <StatusMessage tone="info" title={t("search.field.noLongerInForm")}>
      {lastPlaced === null ? t("search.field.retainedNotInLatest") : t("search.field.retainedLastPlaced", { version: formatter.number(lastPlaced) })} {t("search.field.retainedKept")}
    </StatusMessage>
  );
}

function FieldSearchFacts({ status, versionNumber }: { status: FieldSearchStatusResponse; versionNumber: number }) {
  const t = useText();
  const formatter = useFormatter();
  const encrypted = status.protectionMode === "ApplicationEncrypted";
  // Codes select the text; an unknown (newer) code is shown as the code itself, never guessed.
  const eligibility = {
    tone: ELIGIBILITY_TONE[status.eligibility] ?? ("neutral" as const),
    label: lookup(`search.eligibility.${status.eligibility}.label`) ?? status.eligibility,
    detail: lookup(`search.eligibility.${status.eligibility}.detail`) ?? t("search.eligibility.other.detail"),
  };
  const approval = { tone: APPROVAL_TONE[status.approvalState] ?? ("neutral" as const), label: lookup(`search.approvalState.${status.approvalState}`) ?? status.approvalState };
  const operatorList = (operators: readonly string[]) => operators.map((operator) => operatorLabel(operator, status.fieldDataType)).join(", ");
  return (
    <dl className="grid grid-cols-1 gap-x-4 gap-y-3 text-sm sm:grid-cols-[max-content_1fr]">
      <dt className="font-medium">{t("search.field.classification")}</dt>
      <dd className="m-0">{lookup(`search.classification.${status.fieldClassification}`) ?? status.fieldClassification}</dd>
      <dt className="font-medium">{t("search.field.protection")}</dt>
      <dd className="m-0">
        <Badge tone={encrypted ? "success" : "warning"}>{encrypted ? t("search.field.encrypted") : t("search.field.plaintext")}</Badge>
        {encrypted ? <p className="m-0 mt-1 font-medium">{t("search.field.encryptedNotSearchable")}</p> : null}
      </dd>
      <dt className="font-medium">{t("search.field.eligibilityTerm")}</dt>
      <dd className="m-0">
        <Badge tone={eligibility.tone}>{eligibility.label}</Badge>
        <p className="m-0 mt-1 text-muted">{eligibility.detail}</p>
      </dd>
      <dt className="font-medium">{t("search.field.conditionsTerm")}</dt>
      <dd className="m-0">{status.permittedOperators.length > 0 ? operatorList(status.permittedOperators) : t("search.field.noConditions")}</dd>
      <dt className="font-medium">{t("search.field.approvalTerm")}</dt>
      <dd className="m-0">
        <Badge tone={approval.tone}>{approval.label}</Badge>
        {status.approvalState === "Active" && status.approvalScope === "RetainedField" ? (
          <p className="m-0 mt-1 text-muted">{t("search.field.approvedRetained", { operators: operatorList(status.approvedOperators) })}</p>
        ) : status.approvalState === "Active" ? (
          <p className="m-0 mt-1 text-muted">{t("search.field.approvedVersion", { version: formatter.number(versionNumber), operators: operatorList(status.approvedOperators) })}</p>
        ) : null}
        {status.approvalState === "Invalidated" ? <p className="m-0 mt-1 text-muted">{t("search.field.invalidatedReview", { reason: lookup(`search.field.invalidation.${status.invalidationReason ?? ""}`) ?? t("search.field.invalidation.other") })}</p> : null}
      </dd>
    </dl>
  );
}

function ApprovalControls({ formDefinitionId, data, status }: { formDefinitionId: string; data: FieldSearchConfigurationResponse; status: FieldSearchStatusResponse }) {
  const t = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const [operators, setOperators] = useState<string[]>(() => [...status.permittedOperators]);
  const [reference, setReference] = useState("");
  const [stepUp, setStepUp] = useState(false);
  const [withdrawReason, setWithdrawReason] = useState("");
  const retained = status.inCurrentVersion === false;
  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: fieldSearchKey(formDefinitionId) });
    await queryClient.invalidateQueries({ queryKey: ["search", "capabilities", formDefinitionId] });
    await queryClient.invalidateQueries({ queryKey: ["organization", "search-approvals"] });
  };
  const approve = useMutation({
    mutationFn: () =>
      api.forms
        .approveFieldSearch(formDefinitionId, status.fieldDefinitionId, { operators, approvalReference: reference.trim(), useDevelopmentStepUp: stepUp, approvalScope: retained ? "RetainedField" : null })
        .then((r) => r.result),
    onSuccess: async () => {
      setReference("");
      setStepUp(false);
      await refresh();
    },
  });
  const withdraw = useMutation({
    mutationFn: () => api.forms.withdrawFieldSearch(formDefinitionId, status.fieldDefinitionId, { reason: withdrawReason.trim() }).then((r) => r.result),
    onSuccess: async () => {
      setWithdrawReason("");
      await refresh();
    },
  });

  if (!data.canApprove) {
    return <p className="text-sm text-muted">{t("search.approval.cannotApprove")}</p>;
  }

  const active = status.approvalState === "Active";
  const eligible = status.eligibility === "Eligible";
  return (
    <div className="flex flex-col gap-4 border-t border-line pt-4">
      {active ? (
        <fieldset className="flex flex-col gap-3 rounded-control border border-line p-3">
          <legend className={`px-1 ${legendClass}`}>{t("search.approval.withdrawLegend")}</legend>
          <p className={`m-0 ${helpTextClass}`}>{t("search.approval.withdrawHelp")}</p>
          <TextInput label={t("search.approval.reason")} value={withdrawReason} required maxLength={500} onChange={(event) => setWithdrawReason(event.target.value)} helpText={t("search.approval.reasonHelp")} />
          {withdraw.error ? <ErrorPanel error={withdraw.error} /> : null}
          <div>
            <Button variant="secondary" size="sm" disabled={withdrawReason.trim() === ""} busy={withdraw.isPending} onClick={() => withdraw.mutate()}>
              {t("search.approval.withdraw")}
            </Button>
          </div>
        </fieldset>
      ) : null}
      {!active && eligible && retained && !data.retainedFieldApprovalsEnabled ? (
        <StatusMessage tone="info" title={t("search.approval.retainedDisabledTitle")}>
          {t("search.approval.retainedDisabledBody")}
        </StatusMessage>
      ) : null}
      {!active && eligible && (!retained || data.retainedFieldApprovalsEnabled) ? (
        <fieldset className="flex flex-col gap-3 rounded-control border border-line p-3" aria-describedby={data.approvalOperational ? undefined : "field-search-approval-unavailable"}>
          <legend className={`px-1 ${legendClass}`}>{retained ? t("search.approval.approveRetainedLegend") : t("search.approval.approveLegend")}</legend>
          {retained ? <p className={`m-0 ${helpTextClass}`}>{t("search.approval.retainedHelp")}</p> : null}
          {!data.approvalOperational ? (
            <div id="field-search-approval-unavailable">
              <StatusMessage tone="info" title={t("search.approval.unavailableTitle")}>
                {t("search.approval.unavailableBody")}
              </StatusMessage>
            </div>
          ) : null}
          <fieldset className="flex flex-col gap-2" disabled={!data.approvalOperational}>
            <legend className={legendClass}>{t("search.approval.allowedConditions")}</legend>
            {status.permittedOperators.map((operator) => (
              <Checkbox
                key={operator}
                label={operatorLabel(operator, status.fieldDataType)}
                checked={operators.includes(operator)}
                disabled={!data.approvalOperational}
                onCheckedChange={(checked) => setOperators((current) => (checked === true ? [...current.filter((value) => value !== operator), operator] : current.filter((value) => value !== operator)))}
              />
            ))}
          </fieldset>
          <TextInput label={t("search.approval.reference")} value={reference} required maxLength={200} disabled={!data.approvalOperational} onChange={(event) => setReference(event.target.value)} helpText={t("search.approval.referenceHelp")} />
          {data.approvalOperational ? (
            <Checkbox
              label={t("search.approval.developmentStepUp")}
              checked={stepUp}
              onCheckedChange={(checked) => setStepUp(checked === true)}
              helpText={t("search.approval.developmentStepUpHelp")}
            />
          ) : null}
          {approve.error ? <ErrorPanel error={approve.error} /> : null}
          <div>
            <Button size="sm" disabled={!data.approvalOperational || operators.length === 0 || reference.trim() === "" || !stepUp} busy={approve.isPending} onClick={() => approve.mutate()}>
              {retained ? t("search.approval.approveRetained") : t("search.approval.approve")}
            </Button>
          </div>
        </fieldset>
      ) : null}
    </div>
  );
}
