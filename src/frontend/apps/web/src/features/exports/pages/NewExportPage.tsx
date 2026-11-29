import type { CreateExportRequest, ExportFormat, ExportPreviewField, ExportPreviewResponse, ExportScopeRequest } from "@enterpriseforms/api-client";
import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, Checkbox, LoadingBlock, PageHeader, RadioGroup, SearchableSelect, Select, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery } from "@tanstack/react-query";
import { Link, useNavigate, useRouterState, useSearch } from "@tanstack/react-router";
import { useEffect, useMemo, useRef, useState } from "react";
import { useExportRunner } from "../components/ExportRunnerProvider";
import { MAXIMUM_EXPORT_RECORD_IDS } from "../model/exportScope";
import { CLASSIFICATION_LABELS, classificationTone, exportErrorMessage, formatBytes } from "../model/exportText";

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
 * navigation state, a single record or a form in the query) or from the form picker below. The preview resolves the complete scope at the
 * Authority and returns counts, the field picker with classifications and whether the bounds hold; it decrypts nothing and creates no job.
 * Submission needs step-up and an Idempotency-Key that stays the same for every retry of the same submission. Nothing about the scope is
 * decided here: every refusal is the server's, shown as one fixed sentence.
 */
export function NewExportPage() {
  const formatter = useFormatter();
  const api = useApi();
  const session = useSession();
  const organizationId = session.session?.organizationId ?? null;
  const runner = useExportRunner();
  const navigate = useNavigate();
  const search = useSearch({ from: "/app/exports/new" });
  const handoff = useRouterState({ select: (state) => state.location.state.exportScope });
  const [pickedForm, setPickedForm] = useState<string | undefined>(undefined);

  const scope: Scope | null = useMemo(() => {
    if (handoff && handoff.scopeKind === "RecordList" && handoff.formRecordIds.length > 0) {
      return { scopeKind: "RecordList", formRecordIds: [...handoff.formRecordIds], source: handoff.source };
    }
    if (search.record) return { scopeKind: "RecordList", formRecordIds: [search.record], source: "record" };
    if (search.form) return { scopeKind: "Form", formDefinitionId: search.form };
    if (pickedForm) return { scopeKind: "Form", formDefinitionId: pickedForm };
    return null;
  }, [handoff, search.record, search.form, pickedForm]);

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
  const zones = useQuery({ queryKey: ["catalog", "time-zones", "organization"], queryFn: ({ signal }) => api.regional.timeZones(true, signal).then((r) => r.result), staleTime: Infinity });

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
      }
    : null;
  const preview = useQuery({
    queryKey: exportKeys.preview(organizationId, scopeRequest ?? ({} as ExportScopeRequest)),
    queryFn: () => api.exports.preview(scopeRequest!).then((r) => r.result),
    enabled: scopeRequest !== null && organizationId !== null,
    retry: false,
  });
  // A new preview (different scope or options) can change the readable fields: keep only choices that are still offered.
  const offered = useMemo(() => new Set((preview.data?.fields ?? []).map((field) => field.fieldDefinitionId)), [preview.data]);
  useEffect(() => {
    setSelected((current) => new Set([...current].filter((id) => offered.has(id))));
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
  });
  useEffect(() => {
    if (create.isError) {
      errorRef.current?.focus();
    }
  }, [create.isError, create.failureCount]);

  const data = preview.data;
  const formNames = new Map((forms.data ?? []).map((form) => [form.formDefinitionId, form.formDefinitionName]));
  const severalForms = (data?.formDefinitionIds.length ?? 0) > 1;
  const chosenIds = [...selected].sort();
  const canSubmit = scopeRequest !== null && data !== undefined && data.boundsHold && Number(data.recordCount) > 0 && stepUp && (fieldMode === "all" || chosenIds.length > 0) && !(csv && severalForms);
  const submit = () => {
    if (!scopeRequest || !canSubmit) return;
    create.mutate({ ...scopeRequest, selectedFieldDefinitionIds: fieldMode === "all" ? null : chosenIds, useDevelopmentStepUp: stepUp });
  };

  const zoneOptions = (() => {
    const entries = (zones.data?.timeZones ?? []).map((zone) => ({ value: zone.ianaTimeZoneId, label: `${zone.timeZoneDisplayName} (${zone.ianaTimeZoneId})` }));
    return entries.some((option) => option.value === timeZone) ? entries : [{ value: timeZone, label: timeZone }, ...entries];
  })();
  const recordCount = scope?.scopeKind === "RecordList" ? scope.formRecordIds.length : null;

  return (
    <>
      <PageHeader
        title="New export"
        lead="Export what you can currently read, as an encrypted file you download once it is ready."
        actions={
          <Link to="/app/jobs">
            <Button variant="secondary">My jobs</Button>
          </Link>
        }
      />
      <div className="flex flex-col gap-4">
        <Card title="What to export">
          {scope === null ? (
            <div className="flex flex-col gap-3">
              <p className="text-sm">Choose a form to export every record of it that you can find, or start from My Records: search results and a single record can be exported from there.</p>
              {forms.isPending ? <LoadingBlock label="Loading forms" /> : null}
              {forms.data ? (
                <Select label="Form" value={pickedForm} placeholder="Choose a form" options={forms.data.map((form) => ({ value: form.formDefinitionId, label: form.formDefinitionName || "Unnamed form" }))} onValueChange={setPickedForm} />
              ) : null}
            </div>
          ) : scope.scopeKind === "Form" ? (
            <p className="text-sm">Every record of the form {formNames.get(scope.formDefinitionId) ? <strong>{formNames.get(scope.formDefinitionId)}</strong> : "you chose"} that you can find.</p>
          ) : (
            <p className="text-sm">
              {scope.source === "record" && recordCount === 1 ? "This record." : `The ${recordCount} ${recordCount === 1 ? "record" : "records"} of your search results.`}
              {recordCount !== null && recordCount > MAXIMUM_EXPORT_RECORD_IDS ? ` An export holds at most ${MAXIMUM_EXPORT_RECORD_IDS} records.` : null}
            </p>
          )}
        </Card>

        <Card title="Format and options">
          <div className="flex flex-col gap-4">
            <RadioGroup
              legend="Format"
              value={format}
              onValueChange={(value) => setFormat(value === "Csv" ? "Csv" : "JsonArchive")}
              options={[
                { value: "JsonArchive", label: "JSON archive: every value, layout and document exactly as recorded (a ZIP file)" },
                { value: "Csv", label: "CSV (lossy): one form, one row per record and one column per field" },
              ]}
            />
            <Checkbox label="Include documents" checked={!csv && documentsIncluded} disabled={csv} onCheckedChange={setDocumentsIncluded} helpText={csv ? "CSV files cannot hold documents; choose JSON archive to include them." : "The documents you can download, with their versions."} />
            <Checkbox label="Include related records" checked={!csv && relatedIncluded} disabled={csv} onCheckedChange={setRelatedIncluded} helpText={csv ? "CSV files cannot hold related records; choose JSON archive to include them." : "Child records linked to the exported records that you can find. Their forms need export permission too."} />
            <SearchableSelect
              label="Time zone for date-time values"
              filterLabel="Filter time zones"
              value={timeZone}
              options={zoneOptions}
              onValueChange={setZoneChoice}
              helpText="Values are written in invariant form (ISO 8601 dates, decimal point, option ids). Date-times carry this time zone's offset; the zone is recorded in the file."
            />
          </div>
        </Card>

        <PreviewCard
          scopeChosen={scope !== null}
          loading={preview.isPending && scopeRequest !== null}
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

        <Card title="Before you export">
          <ul className="list-disc space-y-1 pl-5 text-sm">
            {csv ? <li>CSV is lossy: it has no documents, related records or repeating-group values, and its file name says so.</li> : null}
            <li>The export is stored encrypted and expires 24 hours after it is ready.</li>
            <li>A downloaded file is not encrypted on your device. Protect it as you would the records themselves.</li>
            <li>If any included record changes before you download the export, the export is withdrawn and you start a new one.</li>
            <li>The export is prepared while EnterpriseForms is open in a tab of this browser, and pauses when every tab is closed.</li>
            {data ? (
              <li>
                This export includes {String(data.recordCount)} {Number(data.recordCount) === 1 ? "record" : "records"}
                {!csv && documentsIncluded ? ` and ${String(data.documentCount)} ${Number(data.documentCount) === 1 ? "document" : "documents"} (${formatBytes(Number(data.documentTotalBytes))})` : ""}.
              </li>
            ) : null}
          </ul>
        </Card>

        <Card title="Create the export">
          <div className="flex flex-col gap-3">
            <Checkbox
              label="Confirm with the development-only step-up"
              checked={stepUp}
              onCheckedChange={setStepUp}
              helpText="Exports need a fresh passkey confirmation. This synthetic stand-in exists only in local development and test; elsewhere the authority refuses the export until passkey step-up is available."
            />
            {fieldMode === "chosen" && chosenIds.length === 0 ? <p className="text-sm text-muted">Choose at least one field, or export all readable fields.</p> : null}
            <div>
              <Button busy={create.isPending} disabled={!canSubmit || create.isPending} onClick={submit}>
                Create export
              </Button>
            </div>
            {create.isError ? (
              <div ref={errorRef} tabIndex={-1} role="alert">
                <StatusMessage tone="danger" title={exportErrorMessage(create.error).title}>
                  {exportErrorMessage(create.error).detail}
                </StatusMessage>
              </div>
            ) : null}
          </div>
        </Card>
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
  formNames: ReadonlyMap<string, string>;
  csvSeveralForms: boolean;
}) {
  const refresh = (
    <Button size="sm" variant="secondary" busy={loading} disabled={!scopeChosen} onClick={onRetry}>
      Refresh preview
    </Button>
  );
  if (!scopeChosen) {
    return (
      <Card title="Preview">
        <p className="text-sm text-muted">Choose what to export to see what the export would contain.</p>
      </Card>
    );
  }
  return (
    <Card title="Preview" actions={refresh}>
      <div aria-live="polite" className="flex flex-col gap-3">
        {loading ? <LoadingBlock label="Checking what you can export" /> : null}
        {error ? (
          <StatusMessage tone="danger" title={exportErrorMessage(error).title}>
            {exportErrorMessage(error).detail}
          </StatusMessage>
        ) : null}
        {data ? (
          <>
            <dl className="grid grid-cols-1 gap-2 text-sm sm:grid-cols-3">
              <div>
                <dt className="text-muted">Records</dt>
                <dd className="font-semibold">{String(data.recordCount)}</dd>
              </div>
              <div>
                <dt className="text-muted">Documents</dt>
                <dd className="font-semibold">{String(data.documentCount)}</dd>
              </div>
              <div>
                <dt className="text-muted">Document size</dt>
                <dd className="font-semibold">{formatBytes(Number(data.documentTotalBytes))}</dd>
              </div>
            </dl>
            {data.boundsHold ? null : (
              <StatusMessage tone="warning" title="This export is too large">
                An export holds at most {String(data.maximumRecords)} records, {String(data.maximumDocuments)} documents and {formatBytes(Number(data.maximumArtifactBytes))}. Select fewer records or leave documents out.
              </StatusMessage>
            )}
            {Number(data.recordCount) === 0 ? <StatusMessage tone="info" title="There is nothing to export">You cannot find any record in this selection.</StatusMessage> : null}
            {csvSeveralForms ? (
              <StatusMessage tone="warning" title="CSV exports one form only">
                This selection covers several forms. Choose JSON archive, or select records of a single form.
              </StatusMessage>
            ) : null}
            {data.documentClassifications.length > 0 ? (
              <div className="flex flex-wrap items-center gap-2 text-sm">
                <span>Document classifications:</span>
                {data.documentClassifications.map((classification) => (
                  <Badge key={classification} tone={classificationTone(classification)}>
                    {CLASSIFICATION_LABELS[classification] ?? classification}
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

function FieldPicker({ fields, mode, onModeChange, selected, onToggle, formNames, severalForms }: { fields: ExportPreviewField[]; mode: "all" | "chosen"; onModeChange: (mode: "all" | "chosen") => void; selected: ReadonlySet<string>; onToggle: (fieldDefinitionId: string, on: boolean) => void; formNames: ReadonlyMap<string, string>; severalForms: boolean }) {
  if (fields.length === 0) {
    return <p className="text-sm text-muted">You can read no field of these records; each record contributes only its identifiers.</p>;
  }
  return (
    <div className="flex flex-col gap-3">
      <RadioGroup
        legend="Fields"
        value={mode}
        onValueChange={(value) => onModeChange(value === "chosen" ? "chosen" : "all")}
        options={[
          { value: "all", label: "All readable fields" },
          { value: "chosen", label: "Choose fields" },
        ]}
        helpText="Only fields you can read in at least one of these records are listed. Each record contains only the fields you can read in it."
      />
      <ul className="flex flex-col gap-2" aria-label="Readable fields">
        {fields.map((field) => (
          <li key={`${field.formDefinitionId}:${field.fieldDefinitionId}`} className="flex flex-wrap items-center gap-x-3 gap-y-1 rounded-control border border-line px-3 py-2">
            <div className="min-w-0 flex-1">
              {mode === "chosen" ? <Checkbox label={field.fieldLabel} checked={selected.has(field.fieldDefinitionId)} onCheckedChange={(on) => onToggle(field.fieldDefinitionId, on)} /> : <span className="font-medium break-words">{field.fieldLabel}</span>}
              {severalForms ? <span className="block text-xs text-muted">{formNames.get(field.formDefinitionId) ?? "Related form"}</span> : null}
            </div>
            <Badge tone="neutral">{field.fieldDataType}</Badge>
            <Badge tone={classificationTone(field.fieldClassification)}>{CLASSIFICATION_LABELS[field.fieldClassification] ?? field.fieldClassification}</Badge>
            <span className="text-xs text-muted">readable in {String(field.recordCount)} {Number(field.recordCount) === 1 ? "record" : "records"}</span>
          </li>
        ))}
      </ul>
    </div>
  );
}
