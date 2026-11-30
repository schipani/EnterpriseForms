import type { ImportJobResponse } from "@enterpriseforms/api-client";
import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, Checkbox, LoadingBlock, RadioGroup, SearchableSelect, Select, StatusMessage, TextArea, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery } from "@tanstack/react-query";
import { useEffect, useMemo, useRef, useState } from "react";
import { ErrorPanel } from "../../support";
import { DATE_PRESETS, MAPPING_PROBLEM_TEXT, NUMBER_PRESETS, mappingProblems, mappingRequest, restoreColumnChoices, type ColumnChoice, type MappingDraft, type TargetCatalog, type TargetField } from "../model/mappingModel";
import { importErrorMessage, importFormatLabel } from "../model/importText";
import { discoverJsonKeys, isOwnershipHeader, parseKeyList, readCsvHeader, suggestField } from "../model/sourcePreview";
import { useImportRunner, useImportRunnerEntry } from "./ImportRunnerProvider";

const CLASSIFICATION_TONE: Record<string, "neutral" | "info" | "warning" | "danger"> = { Public: "neutral", Internal: "info", Confidential: "warning", Restricted: "danger" };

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
  const [headerProblem, setHeaderProblem] = useState<string | null>(null);
  const [columns, setColumns] = useState<ColumnChoice[]>([]);
  const [discovered, setDiscovered] = useState<string[] | null>(null);
  const [discoveryProblem, setDiscoveryProblem] = useState<string | null>(null);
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

  const zones = useQuery({ queryKey: ["catalog", "time-zones", "organization"], queryFn: ({ signal }) => api.regional.timeZones(true, signal).then((r) => r.result), staleTime: Infinity, enabled: csv });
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
          setHeaderProblem(result.reason === "empty" ? "The file has no header row." : result.reason === "too-long" ? "The header row could not be read within the first megabyte of the file." : "The header row is not valid CSV.");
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
          setDiscoveryProblem(result.reason === "too-large" ? "This file is too large to list its keys here. Type the keys to leave out below." : "The keys could not be listed. Type the keys to leave out below; the dry run checks the file.");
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

  const zoneOptions = useMemo(() => {
    const entries = (zones.data?.timeZones ?? []).map((zone) => ({ value: zone.ianaTimeZoneId, label: `${zone.timeZoneDisplayName} (${zone.ianaTimeZoneId})` }));
    return entries.some((option) => option.value === timeZone) ? entries : [{ value: timeZone, label: timeZone }, ...entries];
  }, [zones.data, timeZone]);

  return (
    <div className="flex flex-col gap-4">
      {needsFile ? <ReselectFile job={job} purpose={csv ? "read its column headers" : "list its keys"} /> : null}
      {saved ? (
        <StatusMessage tone="info" title="The saved mapping of this import">
          Your earlier choices are shown again. Check them and save the mapping; saving replaces the earlier mapping, and an earlier dry run then has to run again.
          {hiddenExclusions > 0
            ? ` The ${hiddenExclusions === 1 ? "key" : `${hiddenExclusions} keys`} you marked Do not import ${hiddenExclusions === 1 ? "is" : "are"} not sent back to the browser (keys could be data): mark ${hiddenExclusions === 1 ? "it" : "them"} again below.`
            : ""}
        </StatusMessage>
      ) : null}

      {csv && headers ? (
        <Card title={`Map the ${headers.length} ${headers.length === 1 ? "column" : "columns"}`}>
          <p className="text-sm">Choose a field for every column, or Do not import. Nothing is mapped for you: a suggestion is shown when a header matches a field, and you choose it yourself. Option cells hold option keys (for example <code>high</code>), never display text.</p>
          <ol className="flex flex-col gap-3" aria-label="Source columns">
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
        <StatusMessage tone="danger" title="The header row could not be read">
          {headerProblem} A CSV import needs a header row.
        </StatusMessage>
      ) : null}

      {format === "Json" && !needsFile ? (
        <Card title="Keys that are not fields of the form">
          <p className="text-sm">Records are matched by field key and option key. Every key in the file that is not a field of this form must be marked Do not import, or the dry run refuses the file. Owner, team, share and role claims are always ignored.</p>
          {discovered === null && !discoveryProblem ? <LoadingBlock label="Reading the file's keys in this tab" /> : null}
          {discoveryProblem ? <StatusMessage tone="info" title="Keys not listed">{discoveryProblem}</StatusMessage> : null}
          {discovered && discovered.length === 0 ? <p className="text-sm text-muted">Every key of the top-level records is a field of this form.</p> : null}
          {discovered && discovered.length > 0 ? (
            <ul className="flex flex-col gap-2" aria-label="Keys that are not fields of the form">
              {discovered.map((key) => (
                <li key={key}>
                  <Checkbox label={`Do not import “${key}”`} checked={confirmed.has(key)} onCheckedChange={(on) => setConfirmed((current) => toggle(current, key, on))} />
                </li>
              ))}
            </ul>
          ) : null}
          <TextArea label="Other keys to leave out (related records)" helpText="Keys of related records are not listed here. Type each key to leave out, one per line." value={extraKeys} onChange={(event) => setExtraKeys(event.target.value)} rows={3} />
        </Card>
      ) : null}

      {format === "JsonArchive" ? (
        <Card title="Archive values">
          <p className="text-sm">An archive maps by this organization&apos;s field ids. Values of fields that are not in the current version of the form are row errors unless you leave them out here; every exclusion is listed in the dry-run report.</p>
          <Checkbox label="Leave out values of fields that are not in the current version" checked={excludeNotInVersion} onCheckedChange={setExcludeNotInVersion} />
        </Card>
      ) : null}

      <Card title="Target fields">
        <p className="text-sm">The current published version{catalog.versionNumber !== null ? ` (version ${catalog.versionNumber})` : ""} of the form. Values are stored under each field&apos;s current classification.</p>
        <FieldReference fields={csv ? eligible : catalog.fields.filter((field) => field.placed)} />
      </Card>

      <Card title="Owner and duplicates">
        <div className="flex flex-col gap-4">
          <RadioGroup
            legend="Owner of the imported records"
            value={owner}
            onValueChange={(value) => setOwner(value === "Team" ? "Team" : "User")}
            options={[
              { value: "User", label: "Me" },
              { value: "Team", label: "One of my teams" },
            ]}
            helpText="Ownership is never taken from the file. Related records belong to the owner of their parent record."
          />
          {owner === "Team" ? (
            teams.isPending ? (
              <LoadingBlock label="Loading teams" />
            ) : teams.isError ? (
              <ErrorPanel error={teams.error} onRetry={() => void teams.refetch()} />
            ) : (teams.data ?? []).length === 0 ? (
              <StatusMessage tone="info" title="You are not a member of any team">
                Only a team you are an active member of can own the imported records. Choose Me, or ask an organization owner to add you to a team.
              </StatusMessage>
            ) : (
              <Select
                label="Team"
                value={teamId}
                placeholder="Choose one of your teams"
                options={(teams.data ?? []).map((team) => ({ value: team.teamId, label: team.teamName }))}
                onValueChange={setTeamId}
                helpText="The list shows the teams you are an active member of. The authorization service checks your membership again when you approve and before every record."
              />
            )
          ) : null}
          <Checkbox
            label="Check for duplicates"
            checked={duplicateDetection}
            onCheckedChange={setDuplicateDetection}
            helpText={csv ? "Uses the column you mark as the source record key, and detects a file that was imported before. You decide what happens to each duplicate; nothing is merged." : "Uses each record's recordKey, and detects a file that was imported before. You decide what happens to each duplicate; nothing is merged."}
          />
        </div>
      </Card>

      {csv ? (
        <Card title="How CSV values are read">
          <div className="flex flex-col gap-4">
            <Select label="Dates" value={dateFormat} options={DATE_PRESETS.map((preset) => ({ value: preset.value, label: preset.label }))} onValueChange={setDateFormat} />
            <Select label="Numbers" value={numberFormat} options={NUMBER_PRESETS.map((preset) => ({ value: preset.value, label: preset.label }))} onValueChange={setNumberFormat} />
            <SearchableSelect label="Time zone of local date-times" filterLabel="Filter time zones" value={timeZone} options={zoneOptions} onValueChange={setZoneChoice} helpText="A date-time without an offset is read in this zone. A value that can be read more than one way is refused, never guessed." />
          </div>
        </Card>
      ) : null}

      <Card title="Save the mapping">
        <div className="flex flex-col gap-3">
          <p className="text-sm">
            Source: {importFormatLabel(format)}. Saving replaces any earlier mapping of this import; an earlier dry run then has to run again.
          </p>
          {problems.length > 0 ? (
            <ul className="list-disc pl-5 text-sm" aria-label="Before you can save">
              {problems.map((problem) => (
                <li key={problem}>{MAPPING_PROBLEM_TEXT[problem]}</li>
              ))}
            </ul>
          ) : null}
          <div>
            <Button busy={save.isPending} disabled={!canSave || save.isPending} onClick={() => save.mutate()}>
              Save mapping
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
  const ownership = isOwnershipHeader(header);
  const suggestion = suggestField(header, fields);
  const value = choice.kind === "field" ? `field:${choice.fieldKey}` : choice.kind === "do-not-import" ? "do-not-import" : choice.kind === "source-record-key" ? "source-record-key" : undefined;
  const options = ownership
    ? [{ value: "do-not-import", label: "Do not import" }]
    : [
        { value: "do-not-import", label: "Do not import" },
        { value: "source-record-key", label: "Source record key (for duplicate detection)" },
        ...fields.map((field) => ({ value: `field:${field.fieldKey}`, label: `${field.label} (${field.fieldKey}) · ${field.dataType}${field.required ? " · required" : ""}` })),
      ];
  const name = header.trim() ? `Column ${index + 1}, “${header}”` : `Column ${index + 1} (no header)`;
  return (
    <li className="flex flex-col gap-2 rounded-control border border-line p-3">
      <Select
        label={name}
        value={value}
        placeholder="Choose what this column holds"
        options={options}
        onValueChange={(next) => onChoose(next === "do-not-import" ? { kind: "do-not-import" } : next === "source-record-key" ? { kind: "source-record-key" } : { kind: "field", fieldKey: next.slice("field:".length) })}
        helpText={ownership ? "Owner, team, share, role and identifier columns can only be left out: imported records belong to the owner you choose below." : undefined}
      />
      {!ownership && suggestion && choice.kind === "unset" ? (
        <div className="flex flex-wrap items-center gap-2 text-sm">
          <span>
            Suggested: {suggestion.label} ({suggestion.fieldKey})
          </span>
          <Button size="sm" variant="secondary" aria-label={`Use the suggested field ${suggestion.label} for column ${index + 1}`} onClick={() => onChoose({ kind: "field", fieldKey: suggestion.fieldKey })}>
            Use suggestion
          </Button>
        </div>
      ) : null}
    </li>
  );
}

function FieldReference({ fields }: { fields: TargetField[] }) {
  if (fields.length === 0) {
    return <p className="text-sm text-muted">The current version has no field that can receive imported values.</p>;
  }
  return (
    <ul className="flex flex-col gap-2" aria-label="Target fields">
      {fields.map((field) => (
        <li key={field.fieldDefinitionId} className="flex flex-col gap-1 rounded-control border border-line px-3 py-2">
          <span className="font-medium break-words">
            {field.label} <span className="font-mono text-xs text-muted">{field.fieldKey}</span>
          </span>
          <span className="flex flex-wrap items-center gap-2 text-xs">
            <Badge tone="neutral">{field.dataType}</Badge>
            <Badge tone={CLASSIFICATION_TONE[field.classification] ?? "neutral"}>{field.classification}</Badge>
            {field.required ? <Badge tone="warning">Required</Badge> : null}
            {field.options.length > 0 ? <span className="break-all text-muted">Option keys: {field.options.map((option) => `${option.optionKey}${option.isActive ? "" : " (inactive)"}`).join(", ")}</span> : null}
          </span>
        </li>
      ))}
    </ul>
  );
}

/** The file stays in the tab that chose it; after a reload the importer chooses it again so it can be read locally (exact size required). */
export function ReselectFile({ job, purpose }: { job: ImportJobResponse; purpose: string }) {
  const runner = useImportRunner();
  const input = useRef<HTMLInputElement>(null);
  const [mismatch, setMismatch] = useState(false);
  return (
    <StatusMessage
      tone="info"
      title="Choose the file again"
      actions={
        <>
          <Button size="sm" variant="secondary" onClick={() => input.current?.click()}>
            Choose the file
          </Button>
          <input
            ref={input}
            type="file"
            className="sr-only"
            aria-label="Choose the same file again"
            onChange={(event) => {
              const chosen = event.target.files?.[0];
              event.target.value = "";
              if (chosen) setMismatch(!(runner?.attachFile(job, chosen) ?? false));
            }}
          />
        </>
      }
    >
      The file you chose is kept only in the tab that sent it. Choose the same file again to {purpose}; it is read in this tab and not sent again.
      {mismatch ? " That file is not the one that was sent (its size differs)." : ""}
    </StatusMessage>
  );
}
