import type { FormDefinitionDetailResponse } from "@enterpriseforms/api-client";
import { describe, expect, it } from "vitest";
import { mappingProblems, mappingRequest, restoreColumnChoices, targetCatalog, type MappingDraft } from "./mappingModel";
import { discoverJsonKeys, isOwnershipHeader, parseCsvHeader, parseKeyList, readCsvHeader, suggestField } from "./sourcePreview";

/**
 * Phase C13 PG-076 step 3 (WP-0 §3.2; OD-C13-8): the CSV header is read locally (RFC 4180 quoting, BOM, CRLF), ownership claims offer only
 * Do not import, suggestions are never applied, JSON keys that are not fields are listed for an explicit Do not import, and the mapping
 * request carries indexes, field keys and the importer's choices only.
 */

const FORM = "0199a2b3-c4d5-7e6f-8123-456789abcf00";
const F_NAME = "0199a2b3-c4d5-7e6f-8123-456789abcd01";
const F_RISK = "0199a2b3-c4d5-7e6f-8123-456789abcd02";
const F_ALIAS = "0199a2b3-c4d5-7e6f-8123-456789abcd03";
const F_FILE = "0199a2b3-c4d5-7e6f-8123-456789abcd04";
const F_OLD = "0199a2b3-c4d5-7e6f-8123-456789abcd05";
const GROUP = "0199a2b3-c4d5-7e6f-8123-456789abce01";

function field(fieldDefinitionId: string, fieldKey: string, fieldDataType: string, extra: Record<string, unknown> = {}) {
  return { fieldDefinitionId, fieldKey, fieldDisplayName: fieldKey, fieldDescription: "", fieldDataType, fieldClassification: "Confidential", lifecycleStatus: "Available", options: [], fieldDefinitionRevision: 1, fieldProtectionMode: "Standard", protectionPolicyRevision: 1, optionSelectionMode: "Single", ...extra };
}

const detail = {
  summary: { formDefinitionId: FORM, formDefinitionName: "Accused" },
  fields: [
    field(F_NAME, "family_name", "String"),
    field(F_RISK, "risk_level", "Option", { fieldClassification: "Internal", options: [{ fieldOptionId: "0199a2b3-c4d5-7e6f-8123-456789abc0a1", optionKey: "low", optionDisplayText: "Low", optionSortOrder: 2, isActive: true }, { fieldOptionId: "0199a2b3-c4d5-7e6f-8123-456789abc0a2", optionKey: "high", optionDisplayText: "High", optionSortOrder: 1, isActive: false }] }),
    field(F_ALIAS, "alias_name", "String", { groupDefinitionId: GROUP }),
    field(F_FILE, "documents", "File"),
    field(F_OLD, "old_field", "String"),
  ],
  currentVersion: {
    formVersionId: "0199a2b3-c4d5-7e6f-8123-456789abcf01",
    versionNumber: 3,
    layoutSchemaVersion: 2,
    layoutJson: JSON.stringify({
      layoutSchemaVersion: 2,
      title: "Accused",
      sections: [
        {
          sectionKey: "main",
          title: "Main",
          gridColumns: 4,
          elements: [
            { kind: "field", fieldDefinitionId: F_NAME, control: "text", label: "Family name", required: true, layout: { columnSpan: 4, startOnNewRow: false }, validation: {} },
            { kind: "field", fieldDefinitionId: F_RISK, control: "select", label: "Risk", required: false, layout: { columnSpan: 4, startOnNewRow: false }, validation: {} },
          ],
        },
      ],
    }),
    changeReason: "",
    restoredFromFormVersionId: null,
    publishedOn: "2026-11-01T00:00:00Z",
    publishedByUserId: "0199a2b3-c4d5-7e6f-8123-456789abc0ff",
  },
  draft: null,
  relationships: [],
  groups: [{ groupDefinitionId: GROUP, groupKey: "aliases", groupDisplayName: "Aliases", lifecycleStatus: "Available" }],
} as unknown as FormDefinitionDetailResponse;

describe("CSV header", () => {
  it("reads quoted fields with commas, doubled quotes and line breaks, a BOM and CRLF", () => {
    expect(parseCsvHeader('\uFEFFfamily_name,"Risk, level","say ""hi""","two\nlines"\r\nvalue,1,2,3')).toEqual({ ok: true, headers: ["family_name", "Risk, level", 'say "hi"', "two\nlines"] });
    expect(parseCsvHeader("a,b,\n1,2,3")).toEqual({ ok: true, headers: ["a", "b", ""] });
  });

  it("refuses an empty file, a stray quote and an unterminated quoted header", () => {
    expect(parseCsvHeader("")).toEqual({ ok: false, reason: "empty" });
    expect(parseCsvHeader("\n1,2")).toEqual({ ok: false, reason: "empty" });
    expect(parseCsvHeader('a,b"c\n')).toEqual({ ok: false, reason: "malformed" });
    expect(parseCsvHeader('"never ends,')).toEqual({ ok: false, reason: "too-long" });
  });

  it("reads the header row from a file", async () => {
    expect(await readCsvHeader(new File(["owner_id,family_name\r\nx,y"], "a.csv"))).toEqual({ ok: true, headers: ["owner_id", "family_name"] });
  });

  it("recognizes ownership claims as the server does (only Do not import is offered) and never suggests a field for them", () => {
    for (const header of ["Owner", "owner_team_id", "Shared With", "ROLES", "createdBy", "Organization-ID", "tenant"]) {
      expect(isOwnershipHeader(header)).toBe(true);
    }
    expect(isOwnershipHeader("family_name")).toBe(false);
    const fields = [
      { fieldKey: "owner", label: "Owner" },
      { fieldKey: "family_name", label: "Family name" },
    ];
    expect(suggestField("Owner", fields)).toBeNull();
    expect(suggestField("Family Name", fields)?.fieldKey).toBe("family_name");
    expect(suggestField("FAMILY_NAME", fields)?.fieldKey).toBe("family_name");
    expect(suggestField("given", fields)).toBeNull();
  });
});

describe("JSON keys", () => {
  it("lists root value and group keys that are not fields or groups of the form", async () => {
    const source = JSON.stringify({ format: "enterpriseforms.import.records.v1", records: [{ values: { family_name: "x", nickname: "y" }, groups: { aliases: [{ alias_name: "a", alias_note: "b" }], extra_group: [] }, owner: "someone" }] });
    const catalog = targetCatalog(detail);
    expect(await discoverJsonKeys(new File([source], "r.json"), catalog.fieldKeys, catalog.groupKeys)).toEqual({ ok: true, unknownKeys: ["alias_note", "extra_group", "nickname"] });
    expect(await discoverJsonKeys(new File(["{ not json"], "r.json"), catalog.fieldKeys, catalog.groupKeys)).toEqual({ ok: false, reason: "malformed" });
  });

  it("parses keys typed by hand", () => {
    expect(parseKeyList(" a\nb, a ,\n\n c ")).toEqual(["a", "b", "c"]);
  });
});

describe("target catalog and mapping request", () => {
  it("lists the current version's fields with type, classification, required flag and option keys; only top-level non-document fields take CSV columns", () => {
    const catalog = targetCatalog(detail);
    expect(catalog.versionNumber).toBe(3);
    const byKey = new Map(catalog.fields.map((f) => [f.fieldKey, f]));
    expect(byKey.get("family_name")).toMatchObject({ label: "Family name", required: true, csvEligible: true, placed: true, classification: "Confidential" });
    expect(byKey.get("risk_level")?.options.map((o) => o.optionKey)).toEqual(["high", "low"]);
    expect(byKey.get("documents")?.csvEligible).toBe(false);
    expect(byKey.get("alias_name")?.csvEligible).toBe(false);
    expect(byKey.get("old_field")).toMatchObject({ csvEligible: false, placed: false });
  });

  const base: MappingDraft = {
    format: "Csv",
    columns: [{ kind: "do-not-import" }, { kind: "field", fieldKey: "family_name" }, { kind: "source-record-key" }],
    excludedSourceKeys: [],
    excludeFieldsNotInTargetVersion: false,
    presets: { dateFormat: "dd/MM/yyyy", numberFormat: "fr-CA", timeZone: "America/Toronto" },
    ownerSubjectKind: "User",
    ownerTeamId: null,
    duplicateDetection: true,
  };

  it("builds a CSV mapping by column index with the presets, and nothing for an unset column", () => {
    expect(mappingProblems(base, 0)).toEqual([]);
    expect(mappingRequest(base)).toEqual({
      columns: [
        { columnIndex: 0, target: "DoNotImport", fieldKey: null },
        { columnIndex: 1, target: "Field", fieldKey: "family_name" },
        { columnIndex: 2, target: "SourceRecordKey", fieldKey: null },
      ],
      excludedSourceKeys: null,
      excludeFieldsNotInTargetVersion: false,
      presets: { dateFormat: "dd/MM/yyyy", numberFormat: "fr-CA", timeZone: "America/Toronto" },
      ownerSubjectKind: "User",
      ownerTeamId: null,
      duplicateDetection: true,
    });
    expect(mappingProblems({ ...base, columns: [{ kind: "unset" }, { kind: "field", fieldKey: "a" }, { kind: "field", fieldKey: "a" }] }, 0)).toEqual(["column-unset", "field-twice"]);
    expect(mappingProblems({ ...base, ownerSubjectKind: "Team" }, 0)).toEqual(["team-missing"]);
  });

  it("builds a JSON mapping from the excluded keys and an archive mapping with the version exclusion; presets apply to CSV only", () => {
    expect(mappingRequest({ ...base, format: "Json", excludedSourceKeys: ["nickname"], excludeFieldsNotInTargetVersion: true })).toMatchObject({ columns: null, excludedSourceKeys: ["nickname"], excludeFieldsNotInTargetVersion: false, presets: null });
    expect(mappingRequest({ ...base, format: "JsonArchive", excludeFieldsNotInTargetVersion: true, ownerSubjectKind: "Team", ownerTeamId: "0199a2b3-c4d5-7e6f-8123-456789abc0d1" })).toMatchObject({ columns: null, excludeFieldsNotInTargetVersion: true, presets: null, ownerSubjectKind: "Team", ownerTeamId: "0199a2b3-c4d5-7e6f-8123-456789abc0d1" });
    expect(mappingProblems({ ...base, format: "Json" }, 2)).toEqual(["keys-unconfirmed"]);
  });
});

describe("restoring a saved CSV mapping (C-218)", () => {
  const eligible = new Set(["family_name", "risk_level"]);
  const column = (columnIndex: number, target: string, fieldKey: string | null = null) => ({ columnIndex, target, fieldKey });

  it("restores the saved targets by index; a field no longer eligible is unset and an owner column stays Do not import", () => {
    const saved = { columns: [column(0, "Field", "family_name"), column(1, "Field", "retired_field"), column(2, "SourceRecordKey"), column(3, "Field", "risk_level")] };
    expect(restoreColumnChoices(saved, ["Name", "Old", "Key", "owner_user_id"], eligible, isOwnershipHeader)).toEqual([
      { kind: "field", fieldKey: "family_name" },
      { kind: "unset" },
      { kind: "source-record-key" },
      { kind: "do-not-import" },
    ]);
  });

  it("returns null when the saved mapping does not cover exactly the columns of the file, or there is none", () => {
    expect(restoreColumnChoices({ columns: [column(0, "DoNotImport")] }, ["a", "b"], eligible, isOwnershipHeader)).toBeNull();
    expect(restoreColumnChoices({ columns: [column(0, "DoNotImport"), column(2, "DoNotImport")] }, ["a", "b"], eligible, isOwnershipHeader)).toBeNull();
    expect(restoreColumnChoices({ columns: null }, ["a"], eligible, isOwnershipHeader)).toBeNull();
    expect(restoreColumnChoices(null, ["a"], eligible, isOwnershipHeader)).toBeNull();
  });
});
