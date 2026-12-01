import type { FieldDefinitionResponse, FieldProtectionMigrationResponse, FieldProtectionReconciliationResponse, FieldProtectionVerificationResponse, OrganizationSecurityPolicyResponse, StrengthenFieldProtectionRequest } from "@enterpriseforms/api-client";
import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Badge, Button, Checkbox, legendClass, Select, StatusMessage, TextInput, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { authorityText, publishStatementText } from "@enterpriseforms/i18n";
import { ErrorPanel } from "../../support";
import { t as textNow, useText, type DesignerPageText } from "../i18n";
import { codeLabel, type PlainTextKey } from "./AddFieldDialog";

export const CLASSIFICATIONS = ["Public", "Internal", "Confidential", "Restricted"] as const;
const RANK: Record<string, number> = { Public: 0, Internal: 1, Confidential: 2, Restricted: 3 };

/** Catalog keys of the classification labels, keyed by the stable `FieldClassification` code. */
const CLASSIFICATION_LABEL_KEY: Readonly<Record<string, PlainTextKey>> = {
  Public: "designer.fields.classification.Public",
  Internal: "designer.fields.classification.Internal",
  Confidential: "designer.fields.classification.Confidential",
  Restricted: "designer.fields.classification.Restricted",
};

/** The label of a classification code (Phase C14); an unknown code is shown as itself. The code stays the identifier. */
export function classificationLabel(t: DesignerPageText, classification: string): string {
  return codeLabel(t, CLASSIFICATION_LABEL_KEY, classification);
}

/** Mirrors the server defaults (FieldProtectionPolicy): free text and documents are Confidential, structured values Internal. */
export function defaultClassification(dataType: string): string {
  return dataType === "String" || dataType === "File" ? "Confidential" : "Internal";
}

export function requiresEncryption(classification: string): boolean {
  return (RANK[classification] ?? 0) >= RANK["Confidential"]!;
}

export interface ResolvedEncryption {
  protectionMode: "Standard" | "ApplicationEncrypted";
  mandatory: boolean;
  allowed: boolean;
  reason: string | null;
}

/**
 * Client-side mirror of the server policy so the dialog explains before the server refuses; the server remains authoritative.
 * `reason` is interface text in the language rendered when this is called.
 */
export function resolveEncryption(dataType: string, classification: string, encryptChoice: boolean, policy: OrganizationSecurityPolicyResponse | undefined): ResolvedEncryption {
  if (dataType === "File") {
    return { protectionMode: "ApplicationEncrypted", mandatory: true, allowed: true, reason: null };
  }
  const mandatory = requiresEncryption(classification);
  const encrypted = mandatory || encryptChoice;
  if (policy && (RANK[classification] ?? 0) < (RANK[policy.minimumFieldClassification] ?? 0)) {
    return { protectionMode: encrypted ? "ApplicationEncrypted" : "Standard", mandatory, allowed: false, reason: textNow("designer.security.reasonMinimum", { classification: classificationLabel(textNow, policy.minimumFieldClassification) }) };
  }
  if (!encrypted && policy && !policy.plaintextInternalFieldsPermitted) {
    return { protectionMode: "Standard", mandatory, allowed: false, reason: textNow("designer.security.reasonNoPlaintext") };
  }
  return { protectionMode: encrypted ? "ApplicationEncrypted" : "Standard", mandatory, allowed: true, reason: null };
}

/** "Security & Encryption" section of the Add field / Add document collection dialog. */
export function FieldSecuritySection({ dataType, classification, encryptChoice, policy, policyPending, onClassificationChange, onEncryptChoiceChange }: { dataType: string; classification: string; encryptChoice: boolean; policy: OrganizationSecurityPolicyResponse | undefined; policyPending: boolean; onClassificationChange: (value: string) => void; onEncryptChoiceChange: (value: boolean) => void }) {
  const t = useText();
  const security = resolveEncryption(dataType, classification, encryptChoice, policy);
  const encrypted = security.protectionMode === "ApplicationEncrypted";
  return (
    <fieldset className="flex flex-col gap-3 rounded-control border border-line p-3">
      <legend className={`px-1 ${legendClass}`}>{t("designer.security.legend")}</legend>
      <Select label={t("designer.security.classification")} value={classification} required options={CLASSIFICATIONS.map((value) => ({ value, label: classificationLabel(t, value) }))} onValueChange={onClassificationChange} helpText={t(dataType === "File" ? "designer.security.classificationHelpFile" : "designer.security.classificationHelp")} />
      <div className="flex flex-wrap items-center gap-2">
        <span className="text-sm font-medium">{t("designer.security.appEncryption")}</span>
        <Badge tone={encrypted ? "success" : "warning"}>{t(encrypted ? (security.mandatory ? "designer.security.enabledRequired" : "designer.security.enabled") : "designer.security.off")}</Badge>
      </div>
      {dataType !== "File" && !security.mandatory ? <Checkbox label={t("designer.security.encryptChoice")} checked={encryptChoice} onCheckedChange={(checked) => onEncryptChoiceChange(checked === true)} /> : null}
      <p className="text-xs text-muted">{t(encrypted ? "designer.security.searchImpactEncrypted" : "designer.security.searchImpactPlaintext")}</p>
      {policyPending ? <p className="text-xs text-muted">{t("designer.security.readingPolicy")}</p> : null}
      {policy ? (
        <p className="text-xs text-muted">
          {t(policy.plaintextInternalFieldsPermitted ? "designer.security.policyPermitted" : "designer.security.policyNotPermitted", {
            classification: classificationLabel(t, policy.minimumFieldClassification),
            unreviewed: policy.isUnreviewedDefault ? t("designer.security.policyUnreviewed") : "",
          })}
        </p>
      ) : null}
      {!security.allowed && security.reason ? <StatusMessage tone="warning" title={t("designer.security.notAllowedTitle")}>{security.reason}</StatusMessage> : null}
      <p className="text-xs text-muted">{t("designer.security.strengthenLater")}</p>
    </fieldset>
  );
}

const MIGRATION_TONES: Record<string, "info" | "warning" | "danger" | "success"> = {
  Queued: "info",
  Running: "info",
  Verifying: "info",
  Blocked: "warning",
  Failed: "danger",
  Completed: "success",
  Cancelled: "warning",
};

/** Catalog keys of the migration badge, keyed by direction and the stable `migrationState` code. */
const MIGRATION_LABEL_KEY: Readonly<Record<"Encrypt" | "Decrypt", Readonly<Record<string, PlainTextKey>>>> = {
  Encrypt: {
    Queued: "designer.security.migration.Encrypt.Queued",
    Running: "designer.security.migration.Encrypt.Running",
    Verifying: "designer.security.migration.Encrypt.Verifying",
    Blocked: "designer.security.migration.Encrypt.Blocked",
    Failed: "designer.security.migration.Encrypt.Failed",
    Completed: "designer.security.migration.Encrypt.Completed",
    Cancelled: "designer.security.migration.Encrypt.Cancelled",
  },
  Decrypt: {
    Queued: "designer.security.migration.Decrypt.Queued",
    Running: "designer.security.migration.Decrypt.Running",
    Verifying: "designer.security.migration.Decrypt.Verifying",
    Blocked: "designer.security.migration.Decrypt.Blocked",
    Failed: "designer.security.migration.Decrypt.Failed",
    Completed: "designer.security.migration.Decrypt.Completed",
    Cancelled: "designer.security.migration.Decrypt.Cancelled",
  },
};

/*
 * What the "all listed records" badges do and do not establish (security finding G19, SECURITY_GAP_ASSESSMENT.md; catalog
 * text `designer.security.completenessNote`): the migration worker checked the Authority-accepted version of every record
 * the business database lists for this form. A hostile business-database administrator can hide records from that list, so
 * this is not an independently verified completeness guarantee; Authority-backed completeness verification is an open
 * requirement.
 *
 * A protection migration converts each record's current accepted version only (DR-C7-4 open; catalog text
 * `designer.security.historyNotMigrated`): earlier versions kept as history, write-ahead logs, replicas and backups keep the
 * form they were saved in. Shown with every "migrated" claim.
 */

/** The current-versions-only scope of a completed migration, with the Authority's count of retained earlier revisions when it has attested one. */
function HistoryScopeNote({ encrypted, retainedRevisions }: { encrypted: boolean; retainedRevisions: number | null }) {
  const t = useText();
  // `encrypted`: the field is now encrypted, so retained earlier versions may still hold it in plaintext (and the reverse).
  const text =
    retainedRevisions === null
      ? t(encrypted ? "designer.security.historyScopePlaintext" : "designer.security.historyScopeEncrypted")
      : t(encrypted ? "designer.security.historyScopeCountedPlaintext" : "designer.security.historyScopeCountedEncrypted", { count: retainedRevisions });
  return <p className="text-xs text-muted">{text}</p>;
}

/**
 * Phase C6 M0: the migration worker's last check against the Authorization Authority is shown apart from the local estimate,
 * with what it does not establish. Records the business database cannot match to their accepted version are reported as
 * not known locally, never counted either way.
 */
function VerificationSummary({ verification, unresolvedRecords }: { verification: FieldProtectionVerificationResponse | null; unresolvedRecords: number }) {
  useFormatter();
  const t = useText();
  if (verification === null && unresolvedRecords === 0) {
    return null;
  }

  const remaining = Number(verification?.remainingRecordCount ?? 0);
  const unverified = Number(verification?.unverifiedRecordCount ?? 0);
  return (
    <div className="flex flex-col gap-1 text-xs text-muted" role="group" aria-label={t("designer.security.migrationCheck")}>
      {verification ? (
        <p>
          {remaining === 0 && unverified === 0
            ? t("designer.security.lastCheckClean", { checkedOn: getActiveFormatter().instant(verification.checkedOn) })
            : unverified > 0
              ? t("designer.security.lastCheckRemainingUnverified", { checkedOn: getActiveFormatter().instant(verification.checkedOn), count: remaining, unverified: getActiveFormatter().number(unverified) })
              : t("designer.security.lastCheckRemaining", { checkedOn: getActiveFormatter().instant(verification.checkedOn), count: remaining })}{" "}
          {/* Phase C14: the basis statement by its code; the server's English only for an unknown code, marked as English. */}
          <CodedStatement text={publishStatementText(verification.basisCode)} fallback={verification.basis} />
        </p>
      ) : null}
      {unresolvedRecords > 0 ? <p>{t("designer.security.unresolvedRecords", { count: unresolvedRecords })}</p> : null}
    </div>
  );
}

const RECONCILIATION_TONES: Record<string, "info" | "warning" | "danger" | "success"> = {
  Queued: "info",
  Running: "info",
  Blocked: "warning",
  Complete: "success",
  Incomplete: "danger",
  Unavailable: "warning",
  Superseded: "warning",
};

/** Catalog keys of the reconciliation badge, keyed by the stable reconciliation `state` code. */
const RECONCILIATION_LABEL_KEY: Readonly<Record<string, PlainTextKey>> = {
  Queued: "designer.security.reconciliation.Queued",
  Running: "designer.security.reconciliation.Running",
  Blocked: "designer.security.reconciliation.Blocked",
  Complete: "designer.security.reconciliation.Complete",
  Incomplete: "designer.security.reconciliation.Incomplete",
  Unavailable: "designer.security.reconciliation.Unavailable",
  Superseded: "designer.security.reconciliation.Superseded",
};

const ACTIVE_RECONCILIATION = ["Queued", "Running", "Blocked"];

/** Why a reconciliation did not attest completion, in words (codes from the Authority attestation or the worker's decrypt check). */
const INCOMPLETE_REASON_KEY: Readonly<Record<string, PlainTextKey>> = {
  OLD_FORM_REMAINING: "designer.security.incomplete.OLD_FORM_REMAINING",
  RECORDS_QUARANTINED: "designer.security.incomplete.RECORDS_QUARANTINED",
  RECORDS_UNVERIFIED: "designer.security.incomplete.RECORDS_UNVERIFIED",
  RECORDS_NOT_CENSUSED: "designer.security.incomplete.RECORDS_NOT_CENSUSED",
  ENVELOPE_ISSUES: "designer.security.incomplete.ENVELOPE_ISSUES",
  SEARCH_APPROVAL_ACTIVE: "designer.security.incomplete.SEARCH_APPROVAL_ACTIVE",
  DECRYPT_CHECK_FAILED: "designer.security.incomplete.DECRYPT_CHECK_FAILED",
  LOGICAL_TYPE_MISMATCH: "designer.security.incomplete.LOGICAL_TYPE_MISMATCH",
  DECRYPT_CHECK_INCOMPLETE: "designer.security.incomplete.DECRYPT_CHECK_INCOMPLETE",
  RECONCILIATION_LIMIT: "designer.security.incomplete.RECONCILIATION_LIMIT",
  RECONCILIATION_DID_NOT_CONVERGE: "designer.security.incomplete.RECONCILIATION_DID_NOT_CONVERGE",
  VERIFIER_NOT_CONFIGURED: "designer.security.incomplete.VERIFIER_NOT_CONFIGURED",
  DECISION_SUPERSEDED: "designer.security.incomplete.DECISION_SUPERSEDED",
  MIGRATION_COMPLETION_REQUESTED: "designer.security.incomplete.MIGRATION_COMPLETION_REQUESTED",
};

function Count({ label, value }: { label: string; value: number | string | null | undefined }) {
  return (
    <div className="flex justify-between gap-3">
      <dt>{label}</dt>
      <dd className="font-medium text-body">{value === null || value === undefined ? "—" : value}</dd>
    </div>
  );
}

/**
 * Phase C7 M4 (G19): the latest reconciliation of the field against the Authorization Authority's complete record population.
 * The Authority's counts and the worker's own observations are shown apart; nothing here is a claim about retained history.
 */
function ReconciliationSummary({ reconciliation, decrypting, canRequest, onRequest, requesting, requestError }: { reconciliation: FieldProtectionReconciliationResponse | null; decrypting: boolean; canRequest: boolean; onRequest: (reason: string) => void; requesting: boolean; requestError: unknown }) {
  useFormatter();
  const t = useText();
  const [open, setOpen] = useState(false);
  const [reason, setReason] = useState("");
  const label = reconciliation ? { tone: RECONCILIATION_TONES[reconciliation.state] ?? ("warning" as const), label: codeLabel(t, RECONCILIATION_LABEL_KEY, reconciliation.state) } : null;
  const attestation = reconciliation?.attestation ?? null;
  const active = reconciliation !== null && ACTIVE_RECONCILIATION.includes(reconciliation.state);
  const reasonCode = attestation?.incompleteReason ?? reconciliation?.lastErrorCode ?? null;
  return (
    <div className="flex flex-col gap-2 rounded-control border border-line bg-page p-3" role="group" aria-label={t("designer.security.reconciliationAria")}>
      <div className="flex flex-wrap items-center gap-2">
        {label ? <Badge tone={label.tone}>{label.label}</Badge> : <span className="text-sm">{t("designer.security.noReconciliation")}</span>}
        {reconciliation ? (
          <span className="text-xs text-muted">
            {t("designer.security.reconciliationRequested", { mode: t(reconciliation.mode === "VerifyOnly" ? "designer.security.modeVerifyOnly" : "designer.security.modeCompletion"), requestedOn: getActiveFormatter().instant(reconciliation.requestedOn) })}
          </span>
        ) : null}
      </div>
      {active && reconciliation ? (
        <p className="text-xs text-muted" aria-live="polite">
          {reconciliation.catalogueEntryCount === null || reconciliation.catalogueEntryCount === undefined
            ? t("designer.security.readingPopulation")
            : t("designer.security.censusProgress", { processed: getActiveFormatter().number(Number(reconciliation.censusProcessedCount)), count: Number(reconciliation.catalogueEntryCount), round: String(reconciliation.roundCount) })}
          {reconciliation.state === "Blocked" && reconciliation.lastErrorCode ? ` ${t("designer.security.waiting", { code: reconciliation.lastErrorCode })}` : ""}
        </p>
      ) : null}
      {reconciliation && !active && reconciliation.state !== "Complete" && reasonCode ? <p className="text-xs">{t("designer.security.notAttested", { reason: codeLabel(t, INCOMPLETE_REASON_KEY, reasonCode) })}</p> : null}
      {attestation ? (
        <details className="text-xs text-muted">
          <summary className="cursor-pointer text-body">{t("designer.security.attestationSummary", { attestedOn: getActiveFormatter().instant(attestation.attestedOn) })}</summary>
          <dl className="mt-2 grid gap-1 sm:grid-cols-2 sm:gap-x-6">
            <Count label={t("designer.security.countExpected")} value={attestation.expectedRecordCount} />
            <Count label={t("designer.security.countAccepted")} value={attestation.acceptedRecordCount} />
            <Count label={t(decrypting ? "designer.security.countVerifiedPlaintext" : "designer.security.countVerifiedEncrypted")} value={attestation.compliantRecordCount} />
            <Count label={t("designer.security.countNoValue")} value={attestation.notApplicableRecordCount} />
            <Count label={t("designer.security.countOldForm")} value={attestation.oldFormRemainingRecordCount} />
            <Count label={t("designer.security.countQuarantined")} value={attestation.quarantinedRecordCount} />
            <Count label={t("designer.security.countUnverified")} value={attestation.unverifiedRecordCount} />
            <Count label={t("designer.security.countNotChecked")} value={attestation.notYetCensusedRecordCount} />
            <Count label={t("designer.security.countPendingCreations")} value={attestation.pendingCreationRecordCount} />
            <Count label={t("designer.security.countArchived")} value={attestation.archivedRecordCount} />
            <Count label={t("designer.security.countEnvelopeIssues")} value={attestation.envelopeIssueRecordCount} />
            <Count label={t("designer.security.countSearchApprovals")} value={attestation.activeSearchApprovalCount} />
          </dl>
          <p className="mt-2">
            <CodedStatement text={attestation.coverageStatementCode ? authorityText("statement", { code: attestation.coverageStatementCode }) : undefined} fallback={attestation.coverageStatement} />
          </p>
          <p className="mt-1 break-all">{t("designer.security.attestationLine", { attestationId: attestation.attestationId, digest: attestation.digestHex, revision: String(attestation.auditJournalRevision) })}</p>
        </details>
      ) : null}
      {reconciliation && (attestation || reconciliation.businessOnlyRecordCount !== null) ? (
        <details className="text-xs text-muted">
          <summary className="cursor-pointer text-body">{t("designer.security.workerObservations")}</summary>
          <dl className="mt-2 grid gap-1 sm:grid-cols-2 sm:gap-x-6">
            <Count label={t("designer.security.countBusinessOnly")} value={reconciliation.businessOnlyRecordCount} />
            <Count label={t("designer.security.countBusinessMissing")} value={reconciliation.businessMissingRecordCount} />
            {!decrypting ? <Count label={t("designer.security.countDecryptChecked")} value={reconciliation.decryptCheckedValueCount} /> : null}
            {!decrypting ? <Count label={t("designer.security.countDecryptFailures")} value={`${reconciliation.decryptFailedValueCount} / ${reconciliation.logicalTypeMismatchCount}`} /> : null}
            <Count label={t("designer.security.countRetainedOldForm")} value={reconciliation.retainedOldFormRowCount} />
          </dl>
        </details>
      ) : null}
      {reconciliation ? (
        <p className="text-xs text-muted">
          <CodedStatement text={publishStatementText(reconciliation.basisCode)} fallback={reconciliation.basis} />
        </p>
      ) : null}
      {canRequest && !active && !open ? (
        <div>
          <Button size="sm" variant="secondary" onClick={() => setOpen(true)}>
            {t("designer.security.verifyCompleteness")}
          </Button>
          <p className="mt-1 text-xs text-muted">{t("designer.security.verifyCompletenessHelp")}</p>
        </div>
      ) : null}
      {open ? (
        <div className="flex flex-col gap-2">
          <TextInput label={t("designer.security.reason")} value={reason} required maxLength={500} helpText={t("designer.security.reasonHelp")} onChange={(event) => setReason(event.target.value)} />
          <div className="flex gap-2">
            <Button size="sm" busy={requesting} disabled={reason.trim().length < 3} onClick={() => { onRequest(reason.trim()); setOpen(false); setReason(""); }}>
              {t("designer.security.startVerification")}
            </Button>
            <Button size="sm" variant="ghost" onClick={() => setOpen(false)} disabled={requesting}>
              {t("designer.security.cancel")}
            </Button>
          </div>
        </div>
      ) : null}
      {requestError ? <ErrorPanel error={requestError} /> : null}
    </div>
  );
}

/** Progress of the background re-encryption (B-28) or decryption (Amendment A1) of existing values. Shown until the server reports every listed record as converted (see `designer.security.completenessNote`: not an independent completeness proof). */
function MigrationProgress({ migration, legacyRecords, canRetry, onRetry, retrying, retryError }: { migration: FieldProtectionMigrationResponse; legacyRecords: number; canRetry: boolean; onRetry: () => void; retrying: boolean; retryError: unknown }) {
  const t = useText();
  const decrypting = migration.migrationDirection === "Decrypt";
  const tone = MIGRATION_TONES[migration.migrationState] ?? ("warning" as const);
  const stateKey = MIGRATION_LABEL_KEY[decrypting ? "Decrypt" : "Encrypt"][migration.migrationState];
  const badge = stateKey ? t(stateKey) : t(decrypting ? "designer.security.migrationUnknownDecrypt" : "designer.security.migrationUnknownEncrypt", { state: migration.migrationState });
  const totalRecords = Number(migration.totalRecordCount);
  const completedRecords = Number(migration.completedRecordCount);
  const percent = Math.round((completedRecords / Math.max(totalRecords, 1)) * 100);
  const counts = { completed: String(migration.completedRecordCount), total: String(migration.totalRecordCount), pending: String(migration.pendingRecordCount), failed: String(migration.failedRecordCount) };
  return (
    <div className="flex flex-col gap-2 rounded-control border border-line bg-page p-3" role="group" aria-label={t(decrypting ? "designer.security.progressAriaDecrypt" : "designer.security.progressAriaEncrypt")}>
      <div className="flex flex-wrap items-center gap-2">
        <Badge tone={tone}>{badge}</Badge>
        <span className="text-xs text-muted">{t(decrypting ? "designer.security.progressDecrypt" : "designer.security.progressEncrypt", counts)}</span>
      </div>
      <div className="h-2 w-full overflow-hidden rounded-control bg-line" role="progressbar" aria-valuemin={0} aria-valuemax={totalRecords} aria-valuenow={completedRecords} aria-label={t(decrypting ? "designer.security.progressBarDecrypt" : "designer.security.progressBarEncrypt")}>
        <div className="h-2 bg-primary" style={{ width: `${percent}%` }} />
      </div>
      <p className="text-xs text-muted">
        {t(decrypting ? "designer.security.progressExplainDecrypt" : "designer.security.progressExplainEncrypt", { count: legacyRecords })} {t("designer.security.historyNotMigrated")}
        {migration.lastErrorCode ? ` ${t("designer.security.lastError", { code: migration.lastErrorCode })}` : ""}
      </p>
      {migration.migrationState === "Failed" || migration.migrationState === "Blocked" ? (
        <div className="flex flex-col gap-2">
          <StatusMessage tone="warning" title={migration.migrationState === "Failed" ? t(decrypting ? "designer.security.failedTitleDecrypt" : "designer.security.failedTitleEncrypt") : t("designer.security.blockedTitle")}>
            {t(migration.migrationState === "Failed" ? "designer.security.failedBody" : "designer.security.blockedBody")}
          </StatusMessage>
          {canRetry ? (
            <div>
              <Button size="sm" variant="secondary" busy={retrying} onClick={onRetry}>
                {t("designer.security.retryFailed")}
              </Button>
            </div>
          ) : null}
          {retryError ? <ErrorPanel error={retryError} /> : null}
        </div>
      ) : null}
    </div>
  );
}

/**
 * The audit reason recorded when a designer retries failed records. It is audit data sent to the server (not interface text),
 * so it stays in English whatever the interface language.
 */
const RETRY_AUDIT_REASON = "Retried from the Edit field dialog after reviewing the failed records";

/** Read-only protection state of an existing field plus the audited "Strengthen protection" step and, for organization administrators, the governed removal of encryption (Edit field dialog). */
export function CurrentProtectionSection({ formDefinitionId, field, canEdit, onStrengthen, pending, error }: { formDefinitionId: string; field: FieldDefinitionResponse; canEdit: boolean; onStrengthen: (request: StrengthenFieldProtectionRequest) => void; pending: boolean; error: unknown }) {
  const api = useApi();
  const session = useSession();
  const t = useText();
  const queryClient = useQueryClient();
  const statusKey = ["forms", formDefinitionId, "protection", field.fieldDefinitionId];
  const status = useQuery({
    queryKey: statusKey,
    queryFn: () => api.forms.protection(formDefinitionId, field.fieldDefinitionId).then((r) => r.result),
    // A running migration is polled; the "all listed records" claims only ever come from the server status (worker check against the Authority heads of the records the business database lists — not an independent completeness proof, G19).
    refetchInterval: (query) =>
      (query.state.data?.migration && ["Queued", "Running", "Blocked", "Verifying"].includes(query.state.data.migration.migrationState)) || (query.state.data?.reconciliation && ACTIVE_RECONCILIATION.includes(query.state.data.reconciliation.state)) ? 2000 : false,
  });
  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: statusKey });
    await queryClient.invalidateQueries({ queryKey: ["forms", formDefinitionId], exact: true });
  };
  const retry = useMutation({
    mutationFn: () => api.forms.retryProtectionMigration(formDefinitionId, field.fieldDefinitionId, { retryReason: RETRY_AUDIT_REASON }).then((r) => r.result),
    onSuccess: refresh,
  });
  const reconcile = useMutation({
    mutationFn: (requestReason: string) => api.forms.requestProtectionReconciliation(formDefinitionId, field.fieldDefinitionId, { requestReason }).then((r) => r.result),
    onSuccess: refresh,
  });
  const reclassify = useMutation({
    mutationFn: (request: { targetClassification: string; approvalReference: string; changeReason: string }) => api.forms.reclassifyField(formDefinitionId, field.fieldDefinitionId, request).then((r) => r.result),
    onSuccess: refresh,
  });
  const downgrade = useMutation({
    mutationFn: (request: { changeReason: string; expectedProtectionRevision: number }) => api.forms.downgradeProtection(formDefinitionId, field.fieldDefinitionId, request).then((r) => r.result),
    onSuccess: refresh,
  });
  const cancelDowngrade = useMutation({
    mutationFn: (request: { changeReason: string }) => api.forms.cancelProtectionDowngrade(formDefinitionId, field.fieldDefinitionId, request).then((r) => r.result),
    onSuccess: refresh,
  });
  const [open, setOpen] = useState(false);
  const [target, setTarget] = useState<string>(field.fieldClassification);
  const [encrypt, setEncrypt] = useState(true);
  const [reason, setReason] = useState("");
  const [governanceOpen, setGovernanceOpen] = useState(false);
  const [declassifyTarget, setDeclassifyTarget] = useState("Internal");
  const [approval, setApproval] = useState("");
  const [governanceReason, setGovernanceReason] = useState("");
  // A successful change arrives as a new protection revision on the field: close the panels and reset their inputs.
  useEffect(() => {
    setOpen(false);
    setGovernanceOpen(false);
    setTarget(field.fieldClassification);
    setReason("");
    setGovernanceReason("");
    setApproval("");
  }, [field.protectionPolicyRevision, field.fieldClassification, field.fieldProtectionMode]);
  const encrypted = field.fieldProtectionMode === "ApplicationEncrypted";
  const isDocuments = field.fieldDataType === "File";
  const higher = CLASSIFICATIONS.filter((value) => (RANK[value] ?? 0) >= (RANK[field.fieldClassification] ?? 0));
  const changes = target !== field.fieldClassification || (!encrypted && encrypt);
  const mandatory = requiresEncryption(target);
  const migration = status.data?.migration ?? null;
  const migrationActive = migration !== null && ["Queued", "Running", "Blocked", "Verifying", "Failed"].includes(migration.migrationState);
  const reconciled = status.data?.authorityReconciledComplete === true;
  const reconciliation = status.data?.reconciliation ?? null;
  const decryptInProgress = migration !== null && migration.migrationDirection === "Decrypt" && !status.data?.fullyPlaintext && migration.migrationState !== "Cancelled";
  const administrator = session.hasCapability("organization.manage");
  const canReconcile = migration !== null && ["Completed", "Failed"].includes(migration.migrationState) && (migration.migrationDirection === "Decrypt" ? administrator : canEdit);
  const policyPermitsPlaintext = status.data?.organizationPermitsPlaintext === true;
  const sensitive = requiresEncryption(field.fieldClassification);
  const governanceAvailable = administrator && encrypted && !isDocuments && !migrationActive;
  // The server's search-impact statement has no code; it follows the field's protection mode (a code), so the catalog
  // statement for that mode is shown (Phase C14) — never chosen by the server's English wording.
  const searchImpact = status.data
    ? t(status.data.fieldProtectionMode === "ApplicationEncrypted" ? "designer.security.statusSearchImpactEncrypted" : "designer.security.statusSearchImpactPlaintext")
    : t(encrypted ? "designer.security.searchImpactEncrypted" : "designer.security.searchImpactPlaintext");
  return (
    <fieldset className="flex flex-col gap-3 rounded-control border border-line p-3">
      <legend className={`px-1 ${legendClass}`}>{t("designer.security.legend")}</legend>
      <div className="flex flex-wrap items-center gap-2 text-sm">
        <span>{t("designer.security.classification")}</span>
        <Badge tone="neutral">{classificationLabel(t, field.fieldClassification)}</Badge>
        <span>{t("designer.security.appEncryption")}</span>
        <Badge tone={encrypted ? "success" : "warning"}>{t(encrypted ? "designer.security.enabled" : "designer.security.off")}</Badge>
        {reconciled && encrypted ? <Badge tone="success">{t("designer.security.verifiedEncrypted")}</Badge> : null}
        {reconciled && !encrypted ? <Badge tone="warning">{t("designer.security.verifiedPlaintext")}</Badge> : null}
        {!reconciled && status.data?.fullyEncrypted ? <Badge tone="success">{t("designer.security.allListedEncrypted")}</Badge> : null}
        {!reconciled && status.data?.fullyPlaintext ? <Badge tone="warning">{t("designer.security.allListedPlaintext")}</Badge> : null}
        {status.data?.migrationState === "EncryptionPendingRewrite" ? <Badge tone="warning">{t("designer.security.pendingPlaintextCopy", { count: Number(status.data.legacyPlaintextRecordCount) })}</Badge> : null}
        {status.data?.migrationState === "DecryptionPendingRewrite" ? <Badge tone="warning">{t("designer.security.pendingEncryptedCopy", { count: Number(status.data.legacyEncryptedRecordCount) })}</Badge> : null}
      </div>
      {!reconciled && (status.data?.fullyEncrypted || status.data?.fullyPlaintext) ? <p className="text-xs text-muted">{t("designer.security.completenessNote")}</p> : null}
      {reconciled || status.data?.fullyEncrypted || status.data?.fullyPlaintext ? (
        <HistoryScopeNote encrypted={encrypted} retainedRevisions={reconciled && reconciliation?.attestation ? Number(reconciliation.attestation.retainedHistoryRevisionCount) : null} />
      ) : null}
      {status.data ? <VerificationSummary verification={status.data.verification ?? null} unresolvedRecords={Number(status.data.estimateUnresolvedRecordCount ?? 0)} /> : null}
      {status.data && (reconciliation || canReconcile) ? (
        <ReconciliationSummary reconciliation={reconciliation} decrypting={migration?.migrationDirection === "Decrypt"} canRequest={canReconcile} onRequest={(reason) => reconcile.mutate(reason)} requesting={reconcile.isPending} requestError={reconcile.error} />
      ) : null}
      {migration && !status.data?.fullyEncrypted && !status.data?.fullyPlaintext && migration.migrationState !== "Cancelled" ? (
        <MigrationProgress migration={migration} legacyRecords={Number(migration.migrationDirection === "Decrypt" ? status.data?.legacyEncryptedRecordCount : status.data?.legacyPlaintextRecordCount)} canRetry={migration.migrationDirection === "Decrypt" ? administrator : canEdit} onRetry={() => retry.mutate()} retrying={retry.isPending} retryError={retry.error} />
      ) : null}
      {decryptInProgress && administrator ? (
        <div className="flex flex-col gap-2 rounded-control border border-line bg-page p-3" role="group" aria-label={t("designer.security.cancelRemovalAria")}>
          <p className="text-xs text-muted">{t("designer.security.cancelRemovalNote")}</p>
          <TextInput label={t("designer.security.reasonForCancelling")} value={governanceReason} required maxLength={500} onChange={(event) => setGovernanceReason(event.target.value)} />
          <div>
            <Button size="sm" variant="secondary" busy={cancelDowngrade.isPending} disabled={governanceReason.trim().length < 3} onClick={() => cancelDowngrade.mutate({ changeReason: governanceReason.trim() })}>
              {t("designer.security.cancelAndReencrypt")}
            </Button>
          </div>
          {cancelDowngrade.error ? <ErrorPanel error={cancelDowngrade.error} /> : null}
        </div>
      ) : null}
      <p className="text-xs text-muted">{searchImpact}</p>
      {status.isError ? <ErrorPanel error={status.error} onRetry={() => void status.refetch()} /> : null}
      {(encrypted && field.fieldClassification === "Restricted") || migrationActive ? null : canEdit && !open ? (
        <div>
          <p className="text-xs text-muted">{t("designer.security.encryptionHelps")}</p>
          <Button size="sm" variant="secondary" onClick={() => setOpen(true)} className="mt-1">
            {t("designer.security.strengthen")}
          </Button>
          <p className="mt-1 text-xs text-muted">{t("designer.security.turningOffNote")}</p>
          <details className="mt-1 text-xs text-muted">
            <summary className="cursor-pointer text-body">{t("designer.security.learnMore")}</summary>
            <p className="mt-1">{t("designer.security.learnMoreBody")}</p>
          </details>
        </div>
      ) : null}
      {open ? (
        <div className="flex flex-col gap-3 rounded-control border border-line bg-page p-3">
          <Select label={t("designer.security.newClassification")} value={target} options={higher.map((value) => ({ value, label: classificationLabel(t, value) }))} onValueChange={setTarget} />
          {!encrypted && !mandatory ? <Checkbox label={t("designer.security.switchToEncryption")} checked={encrypt} onCheckedChange={(checked) => setEncrypt(checked === true)} /> : null}
          {!encrypted ? (
            <p className="text-xs text-muted">
              {t("designer.security.futureSaves")} {t("designer.security.historyNotMigrated")}
            </p>
          ) : null}
          <TextInput label={t("designer.security.reason")} value={reason} required maxLength={500} helpText={t("designer.security.reasonHelp")} onChange={(event) => setReason(event.target.value)} />
          <div className="flex gap-2">
            <Button size="sm" busy={pending} disabled={!changes || reason.trim().length < 3} onClick={() => onStrengthen({ targetClassification: target, targetProtectionMode: mandatory || encrypt || encrypted ? "ApplicationEncrypted" : "Standard", changeReason: reason.trim(), expectedProtectionRevision: Number(field.protectionPolicyRevision) })}>
              {t("designer.security.applyStrengthening")}
            </Button>
            <Button size="sm" variant="ghost" onClick={() => setOpen(false)} disabled={pending}>
              {t("designer.security.cancel")}
            </Button>
          </div>
          {error ? <ErrorPanel error={error} /> : null}
        </div>
      ) : null}
      {governanceAvailable && !governanceOpen ? (
        <div>
          <Button size="sm" variant="ghost" onClick={() => setGovernanceOpen(true)}>
            {t(sensitive ? "designer.security.declassifyForRemoval" : "designer.security.removeEncryptionEllipsis")}
          </Button>
          <p className="mt-1 text-xs text-muted">
            {t("designer.security.adminOnly")} {t(policyPermitsPlaintext ? "designer.security.policyMustPermit" : "designer.security.policyNoPlaintext")}
          </p>
        </div>
      ) : null}
      {governanceOpen ? (
        <div className="flex flex-col gap-3 rounded-control border border-line bg-page p-3" role="group" aria-label={t(sensitive ? "designer.security.declassifyAria" : "designer.security.removeEncryption")}>
          <StatusMessage tone="warning" title={t(sensitive ? "designer.security.declassifyStepTitle" : "designer.security.governedRemovalTitle")}>
            {sensitive ? t("designer.security.declassifyBody", { classification: classificationLabel(t, field.fieldClassification) }) : t("designer.security.exposureWarning")}
          </StatusMessage>
          {sensitive ? (
            <>
              <Select label={t("designer.security.declassifyTo")} value={declassifyTarget} options={[{ value: "Public", label: classificationLabel(t, "Public") }, { value: "Internal", label: classificationLabel(t, "Internal") }]} onValueChange={setDeclassifyTarget} />
              <TextInput label={t("designer.security.approvalReference")} value={approval} required maxLength={200} helpText={t("designer.security.approvalReferenceHelp")} onChange={(event) => setApproval(event.target.value)} />
            </>
          ) : null}
          <TextInput label={t("designer.security.reason")} value={governanceReason} required maxLength={500} helpText={t("designer.security.reasonHelp")} onChange={(event) => setGovernanceReason(event.target.value)} />
          <div className="flex gap-2">
            {sensitive ? (
              <Button size="sm" busy={reclassify.isPending} disabled={governanceReason.trim().length < 3 || approval.trim().length < 1} onClick={() => reclassify.mutate({ targetClassification: declassifyTarget, approvalReference: approval.trim(), changeReason: governanceReason.trim() })}>
                {t("designer.security.declassify")}
              </Button>
            ) : (
              <Button size="sm" variant="danger" busy={downgrade.isPending} disabled={governanceReason.trim().length < 3} onClick={() => downgrade.mutate({ changeReason: governanceReason.trim(), expectedProtectionRevision: Number(field.protectionPolicyRevision) })}>
                {t("designer.security.removeEncryption")}
              </Button>
            )}
            <Button size="sm" variant="ghost" onClick={() => setGovernanceOpen(false)} disabled={reclassify.isPending || downgrade.isPending}>
              {t("designer.security.cancel")}
            </Button>
          </div>
          {reclassify.error ? <ErrorPanel error={reclassify.error} /> : null}
          {downgrade.error ? <ErrorPanel error={downgrade.error} /> : null}
        </div>
      ) : null}
    </fieldset>
  );
}

/** A statement rendered from its code; the server's English sentence only when the code is unknown to this client (marked `lang="en"`). */
function CodedStatement({ text, fallback }: { text: string | undefined; fallback: string | null | undefined }) {
  return text ? <>{text}</> : fallback ? <span lang="en">{fallback}</span> : null;
}
