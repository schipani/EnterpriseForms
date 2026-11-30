import type { FormDefinitionDetailResponse, ImportColumnMapping, ImportParsingPresets, ImportSavedMappingResponse, UpdateImportMappingRequest } from "@enterpriseforms/api-client";
import { topLevelFieldElements, tryParseLayout } from "@enterpriseforms/form-renderer";

/**
 * Phase C13 mapping model (WP-0 §3.2 step 3, OD-C13-8): the target fields of the form's current published version, each with its type,
 * classification, required flag and option keys, and the mapping request the importer builds explicitly. Nothing is mapped automatically:
 * every CSV column starts unmapped and must be given a field, Do not import, or the source record key before the mapping can be saved.
 */
export interface TargetField {
  fieldDefinitionId: string;
  fieldKey: string;
  label: string;
  dataType: string;
  classification: string;
  required: boolean;
  /** Option keys (CSV cells and JSON values carry keys, never display text); inactive options are refused at the dry run. */
  options: { optionKey: string; optionDisplayText: string; isActive: boolean }[];
  /** Top-level, non-repeating, non-document field placed in the current version: the only fields a CSV column can fill. */
  csvEligible: boolean;
  /** Placed in the current version (anywhere). */
  placed: boolean;
}

export interface TargetCatalog {
  formVersionId: string | null;
  versionNumber: number | null;
  fields: TargetField[];
  fieldKeys: ReadonlySet<string>;
  groupKeys: ReadonlySet<string>;
  layoutReadable: boolean;
}

export function targetCatalog(detail: FormDefinitionDetailResponse): TargetCatalog {
  const version = detail.currentVersion;
  const parsed = version ? tryParseLayout(version.layoutJson) : null;
  const layout = parsed?.ok ? parsed.layout : null;
  const topLevel = new Map((layout ? topLevelFieldElements(layout) : []).map((element) => [element.fieldDefinitionId, element]));
  const placedIds = new Set<string>();
  if (layout) {
    for (const section of layout.sections) {
      for (const element of section.elements) {
        if (element.kind === "field") placedIds.add(element.fieldDefinitionId);
      }
    }
  }
  const fields = detail.fields
    .filter((field) => field.lifecycleStatus !== "Retired")
    .map((field): TargetField => {
      const element = topLevel.get(field.fieldDefinitionId);
      return {
        fieldDefinitionId: field.fieldDefinitionId,
        fieldKey: field.fieldKey,
        label: element?.label || field.fieldDisplayName || field.fieldKey,
        dataType: field.fieldDataType,
        classification: field.fieldClassification,
        required: element?.required === true,
        options: [...field.options].sort((a, b) => Number(a.optionSortOrder) - Number(b.optionSortOrder)).map((option) => ({ optionKey: option.optionKey, optionDisplayText: option.optionDisplayText, isActive: option.isActive })),
        csvEligible: element !== undefined && !field.groupDefinitionId && field.fieldDataType !== "File",
        placed: placedIds.has(field.fieldDefinitionId),
      };
    });
  return {
    formVersionId: version?.formVersionId ?? null,
    versionNumber: version ? Number(version.versionNumber) : null,
    fields,
    fieldKeys: new Set(detail.fields.map((field) => field.fieldKey)),
    groupKeys: new Set((detail.groups ?? []).map((group) => group.groupKey)),
    layoutReadable: layout !== null,
  };
}

/** One CSV column's explicit choice: unset until the importer chooses. */
export type ColumnChoice = { kind: "unset" } | { kind: "field"; fieldKey: string } | { kind: "do-not-import" } | { kind: "source-record-key" };

export const DATE_PRESETS = [
  { value: "yyyy-MM-dd", label: "2026-11-29 (year-month-day)" },
  { value: "dd/MM/yyyy", label: "29/11/2026 (day/month/year)" },
  { value: "MM/dd/yyyy", label: "11/29/2026 (month/day/year)" },
] as const;

export const NUMBER_PRESETS = [
  { value: "Invariant", label: "1234.56 (decimal point, no grouping)" },
  { value: "en-CA", label: "1,234.56 (English, Canada)" },
  { value: "fr-CA", label: "1 234,56 (French, Canada)" },
  { value: "de-DE", label: "1.234,56 (German)" },
] as const;

export interface MappingDraft {
  format: string;
  columns: ColumnChoice[];
  excludedSourceKeys: string[];
  excludeFieldsNotInTargetVersion: boolean;
  presets: ImportParsingPresets;
  ownerSubjectKind: "User" | "Team";
  ownerTeamId: string | null;
  duplicateDetection: boolean;
}

export type MappingProblem = "column-unset" | "field-twice" | "key-twice" | "team-missing" | "keys-unconfirmed";

/** Why the draft cannot be saved yet (the server validates it again; these only keep the importer from sending an incomplete mapping). */
export function mappingProblems(draft: MappingDraft, unconfirmedKeys: number): MappingProblem[] {
  const problems: MappingProblem[] = [];
  if (draft.format === "Csv") {
    if (draft.columns.length === 0 || draft.columns.some((column) => column.kind === "unset")) problems.push("column-unset");
    const keys = draft.columns.flatMap((column) => (column.kind === "field" ? [column.fieldKey] : []));
    if (new Set(keys).size !== keys.length) problems.push("field-twice");
    if (draft.columns.filter((column) => column.kind === "source-record-key").length > 1) problems.push("key-twice");
  }
  if (draft.ownerSubjectKind === "Team" && !draft.ownerTeamId) problems.push("team-missing");
  if (unconfirmedKeys > 0) problems.push("keys-unconfirmed");
  return problems;
}

export const MAPPING_PROBLEM_TEXT: Record<MappingProblem, string> = {
  "column-unset": "Choose a field, Do not import or the source record key for every column.",
  "field-twice": "Each field can receive one column only.",
  "key-twice": "Choose at most one source record key column.",
  "team-missing": "Choose the team that will own the imported records.",
  "keys-unconfirmed": "Mark every source key that is not a field of the form as Do not import.",
};

export function mappingRequest(draft: MappingDraft): UpdateImportMappingRequest {
  const csv = draft.format === "Csv";
  const columns: ImportColumnMapping[] | null = csv
    ? draft.columns.map((column, columnIndex) =>
        column.kind === "field" ? { columnIndex, target: "Field", fieldKey: column.fieldKey } : { columnIndex, target: column.kind === "source-record-key" ? "SourceRecordKey" : "DoNotImport", fieldKey: null },
      )
    : null;
  return {
    columns,
    excludedSourceKeys: csv ? null : draft.excludedSourceKeys,
    excludeFieldsNotInTargetVersion: draft.format === "JsonArchive" && draft.excludeFieldsNotInTargetVersion,
    presets: csv ? draft.presets : null,
    ownerSubjectKind: draft.ownerSubjectKind,
    ownerTeamId: draft.ownerSubjectKind === "Team" ? draft.ownerTeamId : null,
    duplicateDetection: draft.duplicateDetection,
  };
}

/**
 * Restores the CSV column choices of a saved mapping (C-218) when the importer reopens the job: the server returns the mapping's structure
 * only (column indexes and targets, never a header), and the headers come from the file read again in this tab. The saved choices are used
 * only when they cover exactly the columns of that file; a field that can no longer receive a CSV value (the form was published again)
 * becomes unset, and an owner, team, share or role column is always Do not import. Returns null when the saved mapping does not fit, so
 * the step starts from scratch as before.
 */
export function restoreColumnChoices(
  saved: Pick<ImportSavedMappingResponse, "columns"> | null | undefined,
  headers: readonly string[],
  csvFieldKeys: ReadonlySet<string>,
  isOwnershipHeader: (header: string) => boolean,
): ColumnChoice[] | null {
  const columns = saved?.columns;
  if (!columns || columns.length !== headers.length) return null;
  const byIndex = new Map(columns.map((column) => [Number(column.columnIndex), column]));
  if (byIndex.size !== headers.length || headers.some((_, index) => !byIndex.has(index))) return null;
  return headers.map((header, index): ColumnChoice => {
    if (isOwnershipHeader(header)) return { kind: "do-not-import" };
    const column = byIndex.get(index)!;
    switch (column.target) {
      case "Field":
        return column.fieldKey && csvFieldKeys.has(column.fieldKey) ? { kind: "field", fieldKey: column.fieldKey } : { kind: "unset" };
      case "SourceRecordKey":
        return { kind: "source-record-key" };
      case "DoNotImport":
        return { kind: "do-not-import" };
      default:
        return { kind: "unset" };
    }
  });
}
