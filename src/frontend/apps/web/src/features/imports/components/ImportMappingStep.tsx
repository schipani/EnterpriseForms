import type { ImportJobResponse } from "@enterpriseforms/api-client";
import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, Checkbox, LoadingBlock, RadioGroup, CatalogOptionPicker, Select, StatusMessage, TextArea, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery } from "@tanstack/react-query";
import { useEffect, useMemo, useRef, useState } from "react";
import { ErrorPanel } from "../../support";
import { lookup, useText } from "../i18n";
import { DATE_PRESETS, NUMBER_PRESETS, mappingProblemText, mappingProblems, mappingRequest, presetOptions, restoreColumnChoices, type ColumnChoice, type MappingDraft, type TargetCatalog, type TargetField } from "../model/mappingModel";
import { importErrorMessage, importFormatLabel } from "../model/importText";
import { discoverJsonKeys, isOwnershipHeader, parseKeyList, readCsvHeader, suggestField } from "../model/sourcePreview";
import { useImportRunner, useImportRunnerEntry } from "./ImportRunnerProvider";
import { pickerOptions, storedKeyStatus, useCatalog } from "../../user-preferences";

const CLASSIFICATION_TONE: Record<string, "neutral" | "info" | "warning" | "danger"> = { Public: "neutral", Internal: "info", Confidential: "warning", Restricted: "danger" };

/** A field's data type in the rendered language (the code itself for a type this version does not know). */
function dataTypeLabel(dataType: string): string {
  return lookup(`imports.dataType.${dataType}`) ?? dataType;
}

/** A field's classification in the rendered language (the code itself for one this version does not know). */
function classificationLabel(classification: string): string {
  return lookup(`imports.classification.${classification}`) ?? classification;
}

type HeaderProblem = "empty" | "too-long" | "malformed";
type DiscoveryProblem = "too-large" | "malformed";

/**
 * PG-076 step 3 (WP-0 §3.2; OD-C13-8): the explicit mapping. CSV columns are listed by position with their header read locally from the
 * chosen file (the server never returns headers); each needs a field, Do not import, or the source record key. Owner, team, share and role
 * columns offer Do not import only. JSON sources list the root keys that are not fields of the form, each to be marked Do not import, and
 * archives can leave out values of fields that are not in the current version. Nothing is applied without the importer's choice; the
 * mapping is saved with If-Match and the dry run follows. When the job already has a saved mapping (C-218), the step reopens with it: the
 * server returns its structure only (column targets by index, presets, archive option, owner and duplicate detection), and the CSV
 * headers are read from the file again in this tab. JSON keys marked Do not import are not returned (they could be data), only their number.
 */
export function ImportMappingStep({ job, catalog, onSaved, onError }: { job: ImportJobResponse; catalog: TargetCatalog; onSaved: (job: ImportJobResponse) => void; onError?: () => void }) {
  const api = useApi();
  const session = useSession();
  const formatter = useFormatter();
  const t = useText();
  const runner = useImportRunner();
  const entry = useImportRunnerEntry(job.importJobId);
  const format = job.sourceFormat ?? "";
  const csv = format === "Csv";
  const file = runner?.file(job.importJobId);
  // The entry re-renders this step when a file is attached again; the file itself is read from the runner.
  void entry;

  // The saved mapping as it was when the step opened; later reads of the job do not overwrite the importer's edits.
  const [saved] = useState(() => job.savedMapping ?? null);
  const restoredCsv = csv && saved?.columns ? saved : null;
  const [headers, setHeaders] = useState<string[] | null>(null);
  const [headerProblem, setHeaderProblem] = useState<HeaderProblem | null>(null);
  const [columns, setColumns] = useState<ColumnChoice[]>([]);
  const [discovered, setDiscovered] = useState<string[] | null>(null);
  const [discoveryProblem, setDiscoveryProblem] = useState<DiscoveryProblem | null>(null);
  const [confirmed, setConfirmed] = useState<ReadonlySet<string>>(new Set());
  const [extraKeys, setExtraKeys] = useState("");
  const [excludeNotInVersion, setExcludeNotInVersion] = useState(format === "JsonArchive" && saved?.excludeFieldsNotInTargetVersion === true);
  const [dateFormat, setDateFormat] = useState<string>(restoredCsv?.presets.dateFormat ?? "yyyy-MM-dd");
  const [numberFormat, setNumberFormat] = useState<string>(restoredCsv?.presets.numberFormat ?? "Invariant");
  const [zoneChoice, setZoneChoice] = useState<string | null>(restoredCsv?.presets.timeZone ?? null);
  const timeZone = zoneChoice ?? formatter.settings.timeZone;
  const [owner, setOwner] = useState<"User" | "Team">(job.ownerSubjectKind === "Team" ? "Team" : "User");
  const [teamId, setTeamId] = useState<string | undefined>(job.ownerTeamId ?? undefined);
  const [duplicateDetection, setDuplicateDetection] = useState(job.duplicateDetectionEnabled);

  const csvFieldKeys = useMemo(() => new Set(catalog.fields.filter((field) => field.csvEligible).map((field) => field.fieldKey)), [catalog.fields]);
  const hiddenExclusions = format === "Json" ? Number(saved?.excludedSourceKeyCount ?? 0) : 0;

  // Phase C14b (m5): the interpretation zone is chosen from the organization's enabled zones, in the server's order; the import API
  // refuses a disabled zone server-side as well.
  const zones = useCatalog("timeZones", { enabled: csv });
  // Owner decision 2026-11-29 (item 3): only the teams the person is an active member of are offered (GET /teams/mine); this is not an
  // authorization control, the Authority validates the owner team at approval and before every record.
  const teams = useQuery({ queryKey: ["teams", session.session?.organizationId ?? "none", "mine"], queryFn: ({ signal }) => api.teams.mine(signal).then((r) => r.result), enabled: owner === "Team" });

  // Read the header row (CSV) or the root keys (JSON) from the file chosen in this tab.
  useEffect(() => {
    let live = true;
    if (!file) return;
    if (csv) {
      void readCsvHeader(file).then((result) => {
        if (!live) return;
        if (result.ok) {
          setHeaders(result.headers);
          setHeaderProblem(null);
          setColumns((current) =>
            current.length === result.headers.length
              ? current
              : (restoreColumnChoices(saved, result.headers, csvFieldKeys, isOwnershipHeader) ?? result.headers.map((header) => (isOwnershipHeader(header) ? { kind: "do-not-import" } : { kind: "unset" }))),
          );
        } else {
          setHeaders(null);
          setHeaderProblem(result.reason);
        }
      });
    } else if (format === "Json") {
      void discoverJsonKeys(file, catalog.fieldKeys, catalog.groupKeys).then((result) => {
        if (!live) return;
        if (result.ok) {
          setDiscovered(result.unknownKeys);
          setDiscoveryProblem(null);
        } else {
          setDiscovered(null);
          setDiscoveryProblem(result.reason);
        }
      });
    }
    return () => {
      live = false;
    };
  }, [file, csv, format, catalog.fieldKeys, catalog.groupKeys, csvFieldKeys, saved]);

  const eligible = catalog.fields.filter((field) => field.csvEligible);
  const unconfirmed = (discovered ?? []).filter((key) => !confirmed.has(key)).length;
  const draft: MappingDraft = {
    format,
    columns,
    excludedSourceKeys: [...new Set([...confirmed, ...parseKeyList(extraKeys)])].sort(),
    excludeFieldsNotInTargetVersion: excludeNotInVersion,
    presets: { dateFormat, numberFormat, timeZone },
    ownerSubjectKind: owner,
    ownerTeamId: owner === "Team" ? (teamId ?? null) : null,
    duplicateDetection,
  };
  const needsFile = (csv || format === "Json") && !file;
  const problems = needsFile ? [] : mappingProblems(draft, unconfirmed);
  const canSave = !needsFile && problems.length === 0 && (!csv || headers !== null);

  const errorRef = useRef<HTMLDivElement>(null);
  const save = useMutation({
    mutationFn: () => api.imports.updateMapping(job.importJobId, mappingRequest(draft), job.importJobRevision).then((r) => r.result),
    onSuccess: onSaved,
    onError: () => onError?.(),
  });
  useEffect(() => {
    if (save.isError) errorRef.current?.focus();
  }, [save.isError, save.failureCount]);

  const zoneOptions = useMemo(() => pickerOptions(zones.data, (zones.data?.timeZones ?? []).map((zone) => ({ key: zone.ianaTimeZoneId, serverLabel: zone.timeZoneDisplayName, contextPriority: zone.contextPriority })), (key, name) => `${name} (${key})`), [zones.data]);
  const zoneStatus = zones.data && !zoneOptions.some((option) => option.value === timeZone) ? (storedKeyStatus(zones.data, timeZone) ?? "DisabledByOrganization") : undefined;

  return (
    <div className="flex flex-col gap-4">
      {needsFile ? <ReselectFile job={job} purpose={csv ? "headers" : "keys"} /> : null}
      {saved ? (
        <StatusMessage tone="info" title={t("imports.mapping.savedTitle")}>
          {hiddenExclusions > 0 ? `${t("imports.mapping.savedText")} ${t("imports.mapping.savedHidden", { count: hiddenExclusions })}` : t("imports.mapping.savedText")}
        </StatusMessage>
      ) : null}

      {csv && headers ? (
        <Card title={t("imports.mapping.columnsTitle", { count: headers.length })}>
          <p className="text-sm">{t("imports.mapping.columnsText", { example: "high" })}</p>
          <ol className="flex flex-col gap-3" aria-label={t("imports.mapping.columnsList")}>
            {headers.map((header, index) => (
              <ColumnRow
                key={index}
                index={index}
                header={header}
                choice={columns[index] ?? { kind: "unset" }}
                fields={eligible}
                onChoose={(choice) => setColumns((current) => current.map((existing, at) => (at === index ? choice : existing)))}
              />
            ))}
          </ol>
        </Card>
      ) : null}
      {csv && headerProblem ? (
        <StatusMessage tone="danger" title={t("imports.mapping.headerProblemTitle")}>
          {`${headerProblem === "empty" ? t("imports.mapping.headerEmpty") : headerProblem === "too-long" ? t("imports.mapping.headerTooLong") : t("imports.mapping.headerMalformed")} ${t("imports.mapping.headerNeeded")}`}
        </StatusMessage>
      ) : null}

      {format === "Json" && !needsFile ? (
        <Card title={t("imports.mapping.keysTitle")}>
          <p className="text-sm">{t("imports.mapping.keysText")}</p>
          {discovered === null && !discoveryProblem ? <LoadingBlock label={t("imports.mapping.readingKeys")} /> : null}
          {discoveryProblem ? (
            <StatusMessage tone="info" title={t("imports.mapping.keysNotListedTitle")}>
              {discoveryProblem === "too-large" ? t("imports.mapping.keysTooLarge") : t("imports.mapping.keysMalformed")}
            </StatusMessage>
          ) : null}
          {discovered && discovered.length === 0 ? <p className="text-sm text-muted">{t("imports.mapping.keysAllFields")}</p> : null}
          {discovered && discovered.length > 0 ? (
            <ul className="flex flex-col gap-2" aria-label={t("imports.mapping.keysTitle")}>
              {discovered.map((key) => (
                <li key={key}>
                  <Checkbox label={t("imports.mapping.doNotImportKey", { key })} checked={confirmed.has(key)} onCheckedChange={(on) => setConfirmed((current) => toggle(current, key, on))} />
                </li>
              ))}
            </ul>
          ) : null}
          <TextArea label={t("imports.mapping.otherKeys")} helpText={t("imports.mapping.otherKeysHelp")} value={extraKeys} onChange={(event) => setExtraKeys(event.target.value)} rows={3} />
        </Card>
      ) : null}

      {format === "JsonArchive" ? (
        <Card title={t("imports.mapping.archiveTitle")}>
          <p className="text-sm">{t("imports.mapping.archiveText")}</p>
          <Checkbox label={t("imports.mapping.archiveExclude")} checked={excludeNotInVersion} onCheckedChange={setExcludeNotInVersion} />
        </Card>
      ) : null}

      <Card title={t("imports.mapping.targetTitle")}>
        <p className="text-sm">{catalog.versionNumber !== null ? t("imports.mapping.targetTextVersion", { version: formatter.number(catalog.versionNumber) }) : t("imports.mapping.targetText")}</p>
        <FieldReference fields={csv ? eligible : catalog.fields.filter((field) => field.placed)} />
      </Card>

      <Card title={t("imports.mapping.ownerTitle")}>
        <div className="flex flex-col gap-4">
          <RadioGroup
            legend={t("imports.mapping.ownerLegend")}
            value={owner}
            onValueChange={(value) => setOwner(value === "Team" ? "Team" : "User")}
            options={[
              { value: "User", label: t("imports.mapping.ownerMe") },
              { value: "Team", label: t("imports.mapping.ownerTeam") },
            ]}
            helpText={t("imports.mapping.ownerHelp")}
          />
          {owner === "Team" ? (
            teams.isPending ? (
              <LoadingBlock label={t("imports.mapping.loadingTeams")} />
            ) : teams.isError ? (
              <ErrorPanel error={teams.error} onRetry={() => void teams.refetch()} />
            ) : (teams.data ?? []).length === 0 ? (
              <StatusMessage tone="info" title={t("imports.mapping.noTeamTitle")}>
                {t("imports.mapping.noTeamText")}
              </StatusMessage>
            ) : (
              <Select
                label={t("imports.mapping.team")}
                value={teamId}
                placeholder={t("imports.mapping.teamPlaceholder")}
                options={(teams.data ?? []).map((team) => ({ value: team.teamId, label: team.teamName }))}
                onValueChange={setTeamId}
                helpText={t("imports.mapping.teamHelp")}
              />
            )
          ) : null}
          <Checkbox
            label={t("imports.mapping.duplicates")}
            checked={duplicateDetection}
            onCheckedChange={setDuplicateDetection}
            helpText={csv ? t("imports.mapping.duplicatesCsvHelp") : t("imports.mapping.duplicatesJsonHelp")}
          />
        </div>
      </Card>

      {csv ? (
        <Card title={t("imports.mapping.csvTitle")}>
          <div className="flex flex-col gap-4">
            <Select label={t("imports.mapping.dates")} value={dateFormat} options={presetOptions(DATE_PRESETS)} onValueChange={setDateFormat} />
            <Select label={t("imports.mapping.numbers")} value={numberFormat} options={presetOptions(NUMBER_PRESETS)} onValueChange={setNumberFormat} />
            <CatalogOptionPicker label={t("imports.mapping.timeZone")} filterLabel={t("imports.mapping.timeZoneFilter")} value={timeZone} options={zoneOptions} onValueChange={setZoneChoice} helpText={t("imports.mapping.timeZoneHelp")} historical={zoneStatus ? { label: timeZone, status: zoneStatus } : undefined} />
          </div>
        </Card>
      ) : null}

      <Card title={t("imports.mapping.saveTitle")}>
        <div className="flex flex-col gap-3">
          <p className="text-sm">{t("imports.mapping.saveText", { format: importFormatLabel(format) })}</p>
          {problems.length > 0 ? (
            <ul className="list-disc pl-5 text-sm" aria-label={t("imports.mapping.problemsList")}>
              {problems.map((problem) => (
                <li key={problem}>{mappingProblemText(problem)}</li>
              ))}
            </ul>
          ) : null}
          <div>
            <Button busy={save.isPending} disabled={!canSave || save.isPending} onClick={() => save.mutate()}>
              {t("imports.mapping.save")}
            </Button>
          </div>
          {save.isError ? (
            <div ref={errorRef} tabIndex={-1}>
              <StatusMessage tone="danger" title={importErrorMessage(save.error).title}>
                {importErrorMessage(save.error).detail}
              </StatusMessage>
            </div>
          ) : null}
        </div>
      </Card>
    </div>
  );
}

function toggle(current: ReadonlySet<string>, key: string, on: boolean): ReadonlySet<string> {
  const next = new Set(current);
  if (on) next.add(key);
  else next.delete(key);
  return next;
}

function ColumnRow({ index, header, choice, fields, onChoose }: { index: number; header: string; choice: ColumnChoice; fields: TargetField[]; onChoose: (choice: ColumnChoice) => void }) {
  const t = useText();
  const ownership = isOwnershipHeader(header);
  const suggestion = suggestField(header, fields);
  const value = choice.kind === "field" ? `field:${choice.fieldKey}` : choice.kind === "do-not-import" ? "do-not-import" : choice.kind === "source-record-key" ? "source-record-key" : undefined;
  const options = ownership
    ? [{ value: "do-not-import", label: t("imports.mapping.doNotImport") }]
    : [
        { value: "do-not-import", label: t("imports.mapping.doNotImport") },
        { value: "source-record-key", label: t("imports.mapping.sourceRecordKey") },
        ...fields.map((field) => ({
          value: `field:${field.fieldKey}`,
          label: t(field.required ? "imports.mapping.fieldOptionRequired" : "imports.mapping.fieldOption", { label: field.label, key: field.fieldKey, type: dataTypeLabel(field.dataType) }),
        })),
      ];
  const name = header.trim() ? t("imports.mapping.column", { number: index + 1, header }) : t("imports.mapping.columnNoHeader", { number: index + 1 });
  return (
    <li className="flex flex-col gap-2 rounded-control border border-line p-3">
      <Select
        label={name}
        value={value}
        placeholder={t("imports.mapping.columnPlaceholder")}
        options={options}
        onValueChange={(next) => onChoose(next === "do-not-import" ? { kind: "do-not-import" } : next === "source-record-key" ? { kind: "source-record-key" } : { kind: "field", fieldKey: next.slice("field:".length) })}
        helpText={ownership ? t("imports.mapping.ownershipColumnHelp") : undefined}
      />
      {!ownership && suggestion && choice.kind === "unset" ? (
        <div className="flex flex-wrap items-center gap-2 text-sm">
          <span>{t("imports.mapping.suggested", { label: suggestion.label, key: suggestion.fieldKey })}</span>
          <Button size="sm" variant="secondary" aria-label={t("imports.mapping.useSuggestionLabel", { label: suggestion.label, number: index + 1 })} onClick={() => onChoose({ kind: "field", fieldKey: suggestion.fieldKey })}>
            {t("imports.mapping.useSuggestion")}
          </Button>
        </div>
      ) : null}
    </li>
  );
}

function FieldReference({ fields }: { fields: TargetField[] }) {
  const t = useText();
  if (fields.length === 0) {
    return <p className="text-sm text-muted">{t("imports.mapping.noTargetField")}</p>;
  }
  return (
    <ul className="flex flex-col gap-2" aria-label={t("imports.mapping.targetTitle")}>
      {fields.map((field) => (
        <li key={field.fieldDefinitionId} className="flex flex-col gap-1 rounded-control border border-line px-3 py-2">
          <span className="font-medium break-words">
            {field.label} <span className="font-mono text-xs text-muted">{field.fieldKey}</span>
          </span>
          <span className="flex flex-wrap items-center gap-2 text-xs">
            <Badge tone="neutral">{dataTypeLabel(field.dataType)}</Badge>
            <Badge tone={CLASSIFICATION_TONE[field.classification] ?? "neutral"}>{classificationLabel(field.classification)}</Badge>
            {field.required ? <Badge tone="warning">{t("imports.mapping.required")}</Badge> : null}
            {field.options.length > 0 ? (
              <span className="break-all text-muted">
                {t("imports.mapping.optionKeys", { keys: field.options.map((option) => (option.isActive ? option.optionKey : t("imports.mapping.inactiveOption", { key: option.optionKey }))).join(", ") })}
              </span>
            ) : null}
          </span>
        </li>
      ))}
    </ul>
  );
}

/** The file stays in the tab that chose it; after a reload the importer chooses it again so it can be read locally (exact size required). */
export function ReselectFile({ job, purpose }: { job: ImportJobResponse; purpose: "headers" | "keys" }) {
  const t = useText();
  const runner = useImportRunner();
  const input = useRef<HTMLInputElement>(null);
  const [mismatch, setMismatch] = useState(false);
  return (
    <StatusMessage
      tone="info"
      title={t("imports.mapping.reselectTitle")}
      actions={
        <>
          <Button size="sm" variant="secondary" onClick={() => input.current?.click()}>
            {t("imports.mapping.reselectButton")}
          </Button>
          <input
            ref={input}
            type="file"
            className="sr-only"
            aria-label={t("imports.source.chooseSameLabel")}
            onChange={(event) => {
              const chosen = event.target.files?.[0];
              event.target.value = "";
              if (chosen) setMismatch(!(runner?.attachFile(job, chosen) ?? false));
            }}
          />
        </>
      }
    >
      {purpose === "headers" ? t("imports.mapping.reselectHeaders") : t("imports.mapping.reselectKeys")}
      {mismatch ? ` ${t("imports.mapping.reselectMismatch")}` : null}
    </StatusMessage>
  );
}
