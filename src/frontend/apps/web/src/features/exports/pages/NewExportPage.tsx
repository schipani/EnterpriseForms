import { usePreferenceLanguage } from "@enterpriseforms/form-renderer";
import type { CreateExportRequest, ExportFormat, FormDefinitionSummaryResponse, ExportPreviewField, ExportPreviewResponse, ExportScopeRequest } from "@enterpriseforms/api-client";
import { OperationError, useApi, useSession } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, Checkbox, LoadingBlock, PageHeader, RadioGroup, CatalogOptionPicker, Select, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { keepPreviousData, useMutation, useQuery } from "@tanstack/react-query";
import { Link, useNavigate, useRouterState, useSearch } from "@tanstack/react-router";
import { useEffect, useId, useMemo, useRef, useState, type ReactNode } from "react";
import { ErrorPanel } from "../../support";
import { useText, type ExportsText } from "../i18n";
import { FormName, formNameOption } from "../i18n/formName";
import { useExportRunner } from "../components/ExportRunnerProvider";
import { GovernanceExportBuilder } from "../components/GovernanceExportBuilder";
import type { GovernanceIntent } from "../api/governanceApi";
import { MAXIMUM_EXPORT_RECORD_IDS, acceptExportScope } from "../model/exportScope";
import { classificationLabel, classificationTone, dataTypeLabel, exportErrorMessage, formatBytes } from "../model/exportText";
import { pickerOptions, storedKeyStatus, useCatalog } from "../../user-preferences";

type Scope = { scopeKind: "Form"; formDefinitionId: string } | { scopeKind: "RecordList"; formRecordIds: string[]; source: "search" | "record" };

function newKey(): string {
  return typeof crypto !== "undefined" && "randomUUID" in crypto ? crypto.randomUUID() : `${Date.now()}-${Math.random().toString(16).slice(2)}`;
}

/** Query keys are bound to the organization, so a tenant switch can never show another organization's export data. */
export const exportKeys = {
  all: (organizationId: string | null) => ["exports", organizationId ?? "none"] as const,
  preview: (organizationId: string | null, request: ExportScopeRequest) => ["exports", organizationId ?? "none", "preview", request] as const,
};

/**
 * PG-068 authorized export builder (WP-0 §3.2; CLAUDE-DESIGN §25). The scope comes from PG-015 or PG-016 (an explicit record list in
 * navigation state, bound to the organization it was made in), from a form in the query, or from the form picker below. The preview
 * resolves the complete scope at the Authority and returns counts, the field picker with classifications and whether the bounds hold; it
 * decrypts nothing and creates no job. Submission needs step-up and an Idempotency-Key that stays the same for every retry of the same
 * submission. Nothing about the scope is decided here: every refusal is the server's, shown as one fixed sentence.
 */
/** Hours between an export becoming ready and its expiry (WP-0 §3.6). */
const EXPORT_READY_HOURS = 24;

/** Sentinel inserted for an element parameter: the translated sentence is split around it so the element keeps its own markup. */
/** A form's catalog name from its summary, through the feature's form-name helper (translated name, `lang`/`dir`). */
function FormNameOf({ form }: { form: FormDefinitionSummaryResponse }) {
  return <FormName name={form.formDefinitionName} sourceLanguage={form.formNameSourceLanguage} translations={form.formNameTranslations} />;
}

const ELEMENT_SLOT = "\u0000";

/** Renders a whole translated sentence with one element (a form name) in place of its parameter. */
function withElement(sentence: string, element: ReactNode): ReactNode {
  const [before, after] = sentence.split(ELEMENT_SLOT);
  return (
    <>
      {before}
      {element}
      {after}
    </>
  );
}

export function NewExportPage() {
  // Phase C14: subscribes to the language preference so form-name options follow a change.
  const preference = usePreferenceLanguage();
  const t = useText();
  const formatter = useFormatter();
  const api = useApi();
  const session = useSession();
  const organizationId = session.session?.organizationId ?? null;
  const runner = useExportRunner();
  const navigate = useNavigate();
  const search = useSearch({ from: "/app/exports/new" });
  // A handoff made in another organization (a tenant switch in between, or a restored history entry) is ignored (review finding 13).
  const handoff = acceptExportScope(
    useRouterState({ select: (state) => state.location.state.exportScope }),
    organizationId,
  );
  const handoffIds = handoff ? handoff.formRecordIds.join(",") : null;
  const handoffSource = handoff?.source ?? null;
  const [pickedForm, setPickedForm] = useState<string | undefined>(undefined);
  // Phase C17 (OD-AI-15): the governance intents need an approved data-governance grant; a handed-over record list is always a projection.
  const [intent, setIntent] = useState<"AuthorizedProjection" | GovernanceIntent>("AuthorizedProjection");

  const scope: Scope | null = useMemo(() => {
    if (handoffIds !== null && handoffSource !== null) {
      return { scopeKind: "RecordList", formRecordIds: handoffIds.split(","), source: handoffSource };
    }
    if (search.form) return { scopeKind: "Form", formDefinitionId: search.form };
    if (pickedForm) return { scopeKind: "Form", formDefinitionId: pickedForm };
    return null;
  }, [handoffIds, handoffSource, search.form, pickedForm]);

  const [format, setFormat] = useState<ExportFormat>("JsonArchive");
  const [documentsIncluded, setDocumentsIncluded] = useState(true);
  const [relatedIncluded, setRelatedIncluded] = useState(false);
  // The person's effective zone (explicit > organization > browser, C8 M3) until they choose another; it is always sent explicitly.
  const [zoneChoice, setZoneChoice] = useState<string | null>(null);
  const timeZone = zoneChoice ?? formatter.settings.timeZone;
  const [fieldMode, setFieldMode] = useState<"all" | "chosen">("all");
  const [selected, setSelected] = useState<ReadonlySet<string>>(new Set());
  const [stepUp, setStepUp] = useState(false);
  const csv = format === "Csv";

  const forms = useQuery({ queryKey: [...exportKeys.all(organizationId), "forms"], queryFn: ({ signal }) => api.forms.list(signal).then((r) => r.result) });
  // Phase C14b (m5): the presentation zone is chosen from the organization's enabled zones, in the server's order; the export API
  // refuses a disabled zone server-side as well.
  const zones = useCatalog("timeZones");

  const scopeRequest: ExportScopeRequest | null = scope
    ? {
        exportIntent: "AuthorizedProjection",
        exportFormat: format,
        scopeKind: scope.scopeKind,
        formDefinitionId: scope.scopeKind === "Form" ? scope.formDefinitionId : null,
        formRecordIds: scope.scopeKind === "RecordList" ? scope.formRecordIds : null,
        documentsIncluded: !csv && documentsIncluded,
        relatedRecordsIncluded: !csv && relatedIncluded,
        // The picker lists every readable field; the chosen subset is bound at submission.
        selectedFieldDefinitionIds: null,
        presentationIanaTimeZoneId: timeZone,
        recordHistoryIncluded: false, // history only in a governance MigrationPackage (GovernanceExportBuilder)
      }
    : null;
  // The time zone changes neither the counts nor the field picker, so the preview always asks in the effective zone: choosing another
  // zone does not run the preview again (review finding 3). The chosen zone is sent and bound at submission.
  const previewRequest: ExportScopeRequest | null = scopeRequest ? { ...scopeRequest, presentationIanaTimeZoneId: formatter.settings.timeZone } : null;
  const preview = useQuery({
    queryKey: exportKeys.preview(organizationId, previewRequest ?? ({} as ExportScopeRequest)),
    queryFn: () => api.exports.preview(previewRequest!).then((r) => r.result),
    enabled: previewRequest !== null && organizationId !== null,
    retry: false,
    // While a changed option is previewed again, the last answer stays on screen, so the field picker and its choices do not vanish.
    placeholderData: keepPreviousData,
  });
  // A new preview (different scope or options) can change the readable fields: keep only choices that are still offered. Only a real
  // answer can drop a choice: nothing is filtered while a new preview loads, after it failed, or from the previous answer kept on screen.
  const previewSettled = preview.data !== undefined && !preview.isPlaceholderData;
  const offered = useMemo(() => (previewSettled && preview.data ? new Set(preview.data.fields.map((field) => field.fieldDefinitionId)) : null), [previewSettled, preview.data]);
  useEffect(() => {
    if (offered) {
      setSelected((current) => {
        const kept = [...current].filter((id) => offered.has(id));
        return kept.length === current.size ? current : new Set(kept);
      });
    }
  }, [offered]);

  // One Idempotency-Key per submission: the same request retried reuses it (a replay returns the same job); a changed request gets a new one.
  const submission = useRef<{ key: string; digest: string } | null>(null);
  const errorRef = useRef<HTMLDivElement>(null);
  const create = useMutation({
    mutationFn: (request: CreateExportRequest) => {
      const digest = JSON.stringify(request);
      if (!submission.current || submission.current.digest !== digest) {
        submission.current = { key: newKey(), digest };
      }
      return api.exports.create(request, submission.current.key).then((r) => r.result);
    },
    onSuccess: (job) => {
      submission.current = null;
      runner?.track(job);
      void navigate({ to: "/app/jobs", state: { createdExportJobId: job.exportJobId } });
    },
    onError: (error) => {
      // The key was already used with other details (review finding 7): the next submission must not reuse it.
      if (error instanceof OperationError && error.errorCode === "IDEMPOTENCY_KEY_REUSED") {
        submission.current = null;
      }
    },
  });
  useEffect(() => {
    if (create.isError) {
      errorRef.current?.focus();
    }
  }, [create.isError, create.failureCount]);

  const data = preview.data;
  const formNames = new Map((forms.data ?? []).map((form) => [form.formDefinitionId, form] as const));
  const severalForms = (data?.formDefinitionIds.length ?? 0) > 1;
  const chosenIds = [...selected].sort();
  const canSubmit = scopeRequest !== null && previewSettled && data !== undefined && data.boundsHold && Number(data.recordCount) > 0 && stepUp && (fieldMode === "all" || chosenIds.length > 0) && !(csv && severalForms);
  const submit = () => {
    if (!scopeRequest || !canSubmit) return;
    create.mutate({ ...scopeRequest, selectedFieldDefinitionIds: fieldMode === "all" ? null : chosenIds, useDevelopmentStepUp: stepUp });
  };

  const zoneOptions = pickerOptions(zones.data, (zones.data?.timeZones ?? []).map((zone) => ({ key: zone.ianaTimeZoneId, serverLabel: zone.timeZoneDisplayName, contextPriority: zone.contextPriority })), (key, name) => t("exports.options.timeZoneOption", { zoneName: name, zoneId: key }));
  const zoneStatus = zones.data && !zoneOptions.some((option) => option.value === timeZone) ? (storedKeyStatus(zones.data, timeZone) ?? "DisabledByOrganization") : undefined;
  const recordCount = scope?.scopeKind === "RecordList" ? scope.formRecordIds.length : null;

  return (
    <>
      <PageHeader
        title={t("exports.page.title")}
        lead={t("exports.page.lead")}
        actions={
          <Link to="/app/jobs">
            <Button variant="secondary">{t("exports.page.myJobs")}</Button>
          </Link>
        }
      />
      <div className="flex flex-col gap-4">
        {handoff === null && !search.form ? (
          <Card title={t("exports.intent.title")}>
            <RadioGroup
              legend={t("exports.intent.legend")}
              value={intent}
              onValueChange={(value) => setIntent(value === "FullTenantAuthorized" || value === "MigrationPackage" ? value : "AuthorizedProjection")}
              options={[
                { value: "AuthorizedProjection", label: t("exports.intent.AuthorizedProjection") },
                { value: "FullTenantAuthorized", label: t("exports.intent.FullTenantAuthorized") },
                { value: "MigrationPackage", label: t("exports.intent.MigrationPackage") },
              ]}
            />
          </Card>
        ) : null}
        {intent !== "AuthorizedProjection" ? <GovernanceExportBuilder intent={intent} /> : (
        <>
        <Card title={t("exports.scope.title")}>
          {scope === null ? (
            <div className="flex flex-col gap-3">
              <p className="text-sm">{t("exports.scope.chooseIntro")}</p>
              {forms.isPending ? <LoadingBlock label={t("exports.scope.loadingForms")} /> : null}
              {forms.isError ? <ErrorPanel error={forms.error} onRetry={() => void forms.refetch()} /> : null}
              {forms.data ? (
                <Select label={t("exports.scope.formLabel")} value={pickedForm} placeholder={t("exports.scope.formPlaceholder")} options={forms.data.map((form) => (form.formDefinitionName ? { value: form.formDefinitionId, ...formNameOption(form.formDefinitionName, form.formNameSourceLanguage, form.formNameTranslations, preference) } : { value: form.formDefinitionId, label: t("exports.scope.unnamedForm") }))} onValueChange={setPickedForm} />
              ) : null}
            </div>
          ) : scope.scopeKind === "Form" ? (
            <p className="text-sm">
              {formNames.get(scope.formDefinitionId)?.formDefinitionName
                ? withElement(t("exports.scope.everyRecordOfForm", { form: ELEMENT_SLOT }), <strong><FormNameOf form={formNames.get(scope.formDefinitionId)!} /></strong>)
                : t("exports.scope.everyRecordOfChosenForm")}
            </p>
          ) : (
            <p className="text-sm">
              {scope.source === "record" && recordCount === 1 ? t("exports.scope.thisRecord") : t("exports.scope.searchResults", { count: recordCount ?? 0 })}
              {recordCount !== null && recordCount > MAXIMUM_EXPORT_RECORD_IDS ? ` ${t("exports.scope.maximumRecords", { maximum: formatter.number(MAXIMUM_EXPORT_RECORD_IDS) })}` : null}
            </p>
          )}
        </Card>

        <Card title={t("exports.options.title")}>
          <div className="flex flex-col gap-4">
            <RadioGroup
              legend={t("exports.options.formatLegend")}
              value={format}
              onValueChange={(value) => setFormat(value === "Csv" ? "Csv" : "JsonArchive")}
              options={[
                { value: "JsonArchive", label: t("exports.options.formatJsonArchive") },
                { value: "Csv", label: t("exports.options.formatCsv") },
              ]}
            />
            <Checkbox label={t("exports.options.includeDocuments")} checked={!csv && documentsIncluded} disabled={csv} onCheckedChange={setDocumentsIncluded} helpText={csv ? t("exports.options.includeDocumentsCsvHelp") : t("exports.options.includeDocumentsHelp")} />
            <Checkbox label={t("exports.options.includeRelated")} checked={!csv && relatedIncluded} disabled={csv} onCheckedChange={setRelatedIncluded} helpText={csv ? t("exports.options.includeRelatedCsvHelp") : t("exports.options.includeRelatedHelp")} />
            <CatalogOptionPicker
              label={t("exports.options.timeZone")}
              filterLabel={t("exports.options.timeZoneFilter")}
              value={timeZone}
              options={zoneOptions}
              onValueChange={setZoneChoice}
              helpText={t("exports.options.timeZoneHelp")}
              historical={zoneStatus ? { label: timeZone, status: zoneStatus } : undefined}
            />
          </div>
        </Card>

        <PreviewCard
          scopeChosen={scope !== null}
          loading={(preview.isPending || preview.isFetching) && scopeRequest !== null}
          error={preview.isError ? preview.error : null}
          data={data}
          onRetry={() => void preview.refetch()}
          fieldMode={fieldMode}
          onFieldModeChange={setFieldMode}
          selected={selected}
          onToggle={(id, on) => setSelected((current) => {
            const next = new Set(current);
            if (on) next.add(id);
            else next.delete(id);
            return next;
          })}
          formNames={formNames}
          csvSeveralForms={csv && severalForms}
        />

        <Card title={t("exports.before.title")}>
          <ul className="list-disc space-y-1 pl-5 text-sm">
            {csv ? <li>{t("exports.before.csvLossy")}</li> : null}
            <li>{t("exports.before.encrypted", { hours: formatter.number(EXPORT_READY_HOURS) })}</li>
            <li>{t("exports.before.notEncryptedOnDevice")}</li>
            <li>{t("exports.before.withdrawnOnChange")}</li>
            <li>{t("exports.before.tabOpen")}</li>
            {!csv && documentsIncluded ? <li>{t("exports.before.protectedWithheld")}</li> : null}
            {data ? (
              <li>
                {!csv && documentsIncluded
                  ? t("exports.before.includesWithDocuments", { count: Number(data.recordCount), documents: t("exports.count.documents", { count: Number(data.documentCount) }), size: formatBytes(Number(data.documentTotalBytes)) })
                  : t("exports.before.includes", { count: Number(data.recordCount) })}
              </li>
            ) : null}
          </ul>
        </Card>

        <Card title={t("exports.create.title")}>
          <div className="flex flex-col gap-3">
            <Checkbox
              label={t("exports.create.stepUp")}
              checked={stepUp}
              onCheckedChange={setStepUp}
              helpText={t("exports.create.stepUpHelp")}
            />
            {fieldMode === "chosen" && chosenIds.length === 0 ? <p className="text-sm text-muted">{t("exports.create.chooseField")}</p> : null}
            <div>
              <Button busy={create.isPending} disabled={!canSubmit || create.isPending} onClick={submit}>
                {t("exports.create.submit")}
              </Button>
            </div>
            {/* The wrapper is a focus target only; the StatusMessage inside is the single alert (no nested live regions). */}
            {create.isError ? (
              <div ref={errorRef} tabIndex={-1}>
                <StatusMessage tone="danger" title={exportErrorMessage(create.error).title}>
                  {exportErrorMessage(create.error).detail}
                </StatusMessage>
              </div>
            ) : null}
          </div>
        </Card>
        </>
        )}
      </div>
    </>
  );
}

function PreviewCard({
  scopeChosen,
  loading,
  error,
  data,
  onRetry,
  fieldMode,
  onFieldModeChange,
  selected,
  onToggle,
  formNames,
  csvSeveralForms,
}: {
  scopeChosen: boolean;
  loading: boolean;
  error: unknown;
  data: ExportPreviewResponse | undefined;
  onRetry: () => void;
  fieldMode: "all" | "chosen";
  onFieldModeChange: (mode: "all" | "chosen") => void;
  selected: ReadonlySet<string>;
  onToggle: (fieldDefinitionId: string, on: boolean) => void;
  formNames: ReadonlyMap<string, FormDefinitionSummaryResponse>;
  csvSeveralForms: boolean;
}) {
  const t = useText();
  const formatter = useFormatter();
  const refresh = (
    <Button size="sm" variant="secondary" busy={loading} disabled={!scopeChosen} onClick={onRetry}>
      {t("exports.preview.refresh")}
    </Button>
  );
  if (!scopeChosen) {
    return (
      <Card title={t("exports.preview.title")}>
        <p className="text-sm text-muted">{t("exports.preview.chooseFirst")}</p>
      </Card>
    );
  }
  return (
    <Card title={t("exports.preview.title")} actions={refresh}>
      {/* One short polite status (review finding 9a) instead of announcing the whole preview on every change. */}
      <p className="sr-only" role="status">
        {loading ? "" : data ? previewSummary(t, data) : ""}
      </p>
      <div className="flex flex-col gap-3">
        {loading ? <LoadingBlock label={t("exports.preview.checking")} /> : null}
        {error ? (
          <StatusMessage tone="danger" title={exportErrorMessage(error).title}>
            {exportErrorMessage(error).detail}
          </StatusMessage>
        ) : null}
        {data ? (
          <>
            <dl className="grid grid-cols-1 gap-2 text-sm sm:grid-cols-3">
              <div>
                <dt className="text-muted">{t("exports.preview.records")}</dt>
                <dd className="font-semibold">{formatter.number(data.recordCount)}</dd>
              </div>
              <div>
                <dt className="text-muted">{t("exports.preview.documents")}</dt>
                <dd className="font-semibold">{formatter.number(data.documentCount)}</dd>
              </div>
              <div>
                <dt className="text-muted">{t("exports.preview.documentSize")}</dt>
                <dd className="font-semibold">{formatBytes(Number(data.documentTotalBytes))}</dd>
              </div>
            </dl>
            {data.boundsHold ? null : (
              <StatusMessage tone="warning" title={t("exports.preview.tooLargeTitle")}>
                {t("exports.preview.tooLarge", { maxRecords: formatter.number(data.maximumRecords), maxDocuments: formatter.number(data.maximumDocuments), maxSize: formatBytes(Number(data.maximumArtifactBytes)) })}
              </StatusMessage>
            )}
            {Number(data.recordCount) === 0 ? <StatusMessage tone="info" title={t("exports.preview.nothingTitle")}>{t("exports.preview.nothing")}</StatusMessage> : null}
            {csvSeveralForms ? (
              <StatusMessage tone="warning" title={t("exports.preview.csvOneFormTitle")}>
                {t("exports.preview.csvOneForm")}
              </StatusMessage>
            ) : null}
            {data.documentClassifications.length > 0 ? (
              <div className="flex flex-wrap items-center gap-2 text-sm">
                <span>{t("exports.preview.documentClassifications")}</span>
                {data.documentClassifications.map((classification) => (
                  <Badge key={classification} tone={classificationTone(classification)}>
                    {classificationLabel(classification)}
                  </Badge>
                ))}
              </div>
            ) : null}
            <FieldPicker fields={data.fields} mode={fieldMode} onModeChange={onFieldModeChange} selected={selected} onToggle={onToggle} formNames={formNames} severalForms={data.formDefinitionIds.length > 1} />
          </>
        ) : null}
      </div>
    </Card>
  );
}

function previewSummary(t: ExportsText, data: ExportPreviewResponse): string {
  const parameters = {
    records: t("exports.count.records", { count: Number(data.recordCount) }),
    documents: t("exports.count.documents", { count: Number(data.documentCount) }),
    fields: t("exports.count.readableFields", { count: data.fields.length }),
  };
  return data.boundsHold ? t("exports.preview.summary", parameters) : t("exports.preview.summaryTooLarge", parameters);
}

function FieldPicker({ fields, mode, onModeChange, selected, onToggle, formNames, severalForms }: { fields: ExportPreviewField[]; mode: "all" | "chosen"; onModeChange: (mode: "all" | "chosen") => void; selected: ReadonlySet<string>; onToggle: (fieldDefinitionId: string, on: boolean) => void; formNames: ReadonlyMap<string, FormDefinitionSummaryResponse>; severalForms: boolean }) {
  const t = useText();
  const idBase = useId();
  if (fields.length === 0) {
    return <p className="text-sm text-muted">{t("exports.fields.noneReadable")}</p>;
  }
  return (
    <div className="flex flex-col gap-3">
      <RadioGroup
        legend={t("exports.fields.legend")}
        value={mode}
        onValueChange={(value) => onModeChange(value === "chosen" ? "chosen" : "all")}
        options={[
          { value: "all", label: t("exports.fields.all") },
          { value: "chosen", label: t("exports.fields.choose") },
        ]}
        helpText={t("exports.fields.help")}
      />
      <ul className="flex flex-col gap-2" aria-label={t("exports.fields.listLabel")}>
        {fields.map((field, index) => {
          // The type, classification and record count describe the checkbox (review finding 9c), so a screen reader hears them with it.
          const metaId = `${idBase}-field-${index}`;
          return (
            <li key={`${field.formDefinitionId}:${field.fieldDefinitionId}`} className="flex flex-wrap items-center gap-x-3 gap-y-1 rounded-control border border-line px-3 py-2">
              <div className="min-w-0 flex-1">
                {mode === "chosen" ? <Checkbox label={field.fieldLabel} checked={selected.has(field.fieldDefinitionId)} onCheckedChange={(on) => onToggle(field.fieldDefinitionId, on)} describedBy={metaId} /> : <span className="font-medium break-words">{field.fieldLabel}</span>}
                {severalForms ? <span className="block text-xs text-muted">{formNames.get(field.formDefinitionId)?.formDefinitionName ? <FormNameOf form={formNames.get(field.formDefinitionId)!} /> : t("exports.fields.relatedForm")}</span> : null}
              </div>
              <span id={metaId} className="flex flex-wrap items-center gap-x-3 gap-y-1">
                <Badge tone="neutral">{dataTypeLabel(field.fieldDataType)}</Badge>
                <Badge tone={classificationTone(field.fieldClassification)}>{classificationLabel(field.fieldClassification)}</Badge>
                <span className="text-xs text-muted">{t("exports.fields.readableIn", { count: Number(field.recordCount) })}</span>
              </span>
            </li>
          );
        })}
      </ul>
    </div>
  );
}
