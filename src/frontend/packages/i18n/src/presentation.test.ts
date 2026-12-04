import { afterEach, describe, expect, it } from "vitest";
import { auditText, historyText, presentationText } from "./catalogs";
import {
  auditActionDescription,
  auditActionLabel,
  auditActorNameText,
  auditBooleanText,
  auditMetadataLabel,
  auditPolicyText,
  auditStatementText,
  authorityText,
  classificationText,
  comparisonLabelMissing,
  comparisonText,
  comparisonValueText,
  historyActorNameText,
  historyChangeKindText,
  noticeSeverityText,
  publishNoticeText,
  publishStatementText,
  globalListText,
  statementText,
} from "./presentation";
import { resetLanguageSource, setLanguageSource, type LanguageSource } from "./source";

const source = (language: string): LanguageSource => ({
  getLanguage: () => language,
  subscribe: () => () => undefined,
  formatNumber: (value) => (language === "fr" ? String(value).replace(".", ",") : String(value)),
  formatInstant: (value) => `<${value.slice(0, 10)}>`,
});

afterEach(() => resetLanguageSource());

describe("built-in option list names (C14b PD-2)", () => {
  it("names a global list from its stable key in the rendered language and falls back to the seeded name for an unknown or absent key", () => {
    setLanguageSource(source("fr"));
    expect(globalListText("countries", "name", "Countries")).toBe("Pays");
    expect(globalListText("administrative_divisions_ca", "name", "x")).toBe("Provinces et territoires du Canada");
    expect(globalListText("administrative_divisions_us", "name", "x")).toBe("États, district et territoires des États-Unis");
    expect(globalListText("administrative_divisions_mx", "name", "x")).toBe("Entités fédératives du Mexique");
    expect(globalListText("countries", "description", "x")).toMatch(/^Pays /);
    expect(globalListText("unknown_list", "name", "Seeded name")).toBe("Seeded name");
    expect(globalListText(null, "name", "Offices")).toBe("Offices");
    setLanguageSource(source("en"));
    expect(globalListText("countries", "name", "Seeded")).toBe("Countries");
  });
});

describe("shared presentation helpers (Phase C14 §3.3)", () => {
  it("audit: action, metadata (per-action row preferred), policy, boolean, statement and actor kind by code; unknown codes give undefined", () => {
    setLanguageSource(source("en"));
    expect(auditActionLabel("FORM_CREATED")).toBe("Form created");
    expect(auditActionDescription("FORM_CREATED")).toBe(auditText.t("audit.action.FORM_CREATED.description"));
    expect(auditActionLabel("NOT_AN_ACTION")).toBeUndefined();
    expect(auditActionLabel("<script>")).toBeUndefined();
    expect(auditMetadataLabel("revision", "ORGANIZATION_LOGO_REPLACED")).toBe("Branding revision");
    expect(auditMetadataLabel("revision")).toBe("Revision");
    expect(auditMetadataLabel("revision", "SOME_OTHER_ACTION")).toBe("Revision");
    expect(auditMetadataLabel("unknownKey")).toBeUndefined();
    expect(auditPolicyText("FREE_TEXT")).toMatch(/withheld by policy/);
    expect(auditBooleanText(true)).toBe("Yes");
    expect(auditStatementText("AUDIT_EVENT_TIME_ORDER")).toMatch(/event time/);
    expect(auditActorNameText("FormerMember")).toBe("Former member");
    expect(auditActorNameText("Directory")).toBeUndefined();
    setLanguageSource(source("fr"));
    expect(auditActionLabel("FORM_CREATED")).toBe(auditText.textIn("fr")("audit.action.FORM_CREATED.label"));
    expect(auditBooleanText(false)).toBe(auditText.textIn("fr")("audit.value.no"));
  });

  it("history: change kinds with and without the restored version, actor name kinds", () => {
    setLanguageSource(source("fr"));
    expect(historyChangeKindText("Restored", 3)).toBe(historyText.textIn("fr")("history.changeKind.Restored.withParameters", { restoredFromVersion: 3 }));
    expect(historyChangeKindText("Restored")).toBe(historyText.textIn("fr")("history.changeKind.Restored"));
    expect(historyChangeKindText("Edited", 4)).toBe(historyText.textIn("fr")("history.changeKind.Edited"));
    expect(historyChangeKindText("Nope")).toBeUndefined();
    expect(historyActorNameText("UnknownUser")).toBe(historyText.textIn("fr")("history.actorName.UnknownUser"));
  });

  it("statements with parameters, publish statements, notices and severities", () => {
    setLanguageSource(source("en"));
    expect(statementText("SECURITY_COMMANDS_UNRESOLVED_LIST", { listLimit: 50 })).toContain("at most 50");
    expect(statementText("SECURITY_COMMANDS_UNRESOLVED_LIST")).toContain("at most —");
    expect(publishStatementText("PUBLISH_PRESERVES_STORED_VALUES")).toMatch(/never deletes/);
    expect(publishNoticeText("NO_CHANGES")).toBe("No changes");
    expect(noticeSeverityText("Attention")).toBe("Attention");
    expect(statementText("UNKNOWN_STATEMENT")).toBeUndefined();
  });

  it("comparison: codes, the no-label marker and every value kind; unknown kinds fall back to undefined", () => {
    setLanguageSource(source("en"));
    expect(comparisonText("aspect", "HelpText")).toBe("Help text");
    expect(comparisonText("target", "RelatedFormList")).toBe("Related form list");
    expect(comparisonLabelMissing()).toBe("(no label)");
    expect(comparisonValueText("BOOLEAN", { value: true })).toBe("Yes");
    expect(comparisonValueText("PRESENCE", { present: false })).toBe("Not set");
    expect(comparisonValueText("AVAILABILITY", { available: true })).toBe("Available");
    expect(comparisonValueText("PLACEMENT", { columnSpan: 2, startOnNewRow: true, columnStart: 3 })).toBe("2 of 4 columns, from column 3, starts a new row");
    expect(comparisonValueText("REPEAT", { minOccurrences: 1, maxOccurrences: 5, allowAdd: true, allowRemove: false, allowReorder: true })).toBe("1 to 5 entries, entries can be added, entries can be reordered");
    expect(comparisonValueText("UPLOAD_POLICY", { allowMultiple: true, maxFiles: 10, maxFileSizeBytes: 52428800, allowedContentTypes: "application/pdf,image/png" })).toBe("up to 10 files, several files at once, at most 50 MB each, types: application/pdf, image/png");
    expect(comparisonValueText("PROTECTION", { classification: "Confidential", protectionMode: "ApplicationEncrypted" })).toBe("Confidential, Application-encrypted");
    expect(comparisonValueText("UNKNOWN_KIND", { value: true })).toBeUndefined();
    expect(comparisonValueText("BOOLEAN", null)).toBeUndefined();
    setLanguageSource(source("fr"));
    expect(classificationText("Restricted")).toBe(presentationText.textIn("fr")("presentation.classification.Restricted"));
    expect(comparisonValueText("PLACEMENT", { columnSpan: 4 })).toBe(presentationText.textIn("fr")("presentation.comparison.value.placement", { columnSpan: 4 }));
  });

  it("Authority coded texts: identity values as given, role and assurance mode codes from the catalog, numbers and instants formatted", () => {
    setLanguageSource(source("fr"));
    const granted = authorityText("consequence", { code: "MEMBERSHIP_GRANTED", parameters: { subjectIdentifier: "ava@example", issuerUri: "https://idp", organizationDisplayName: "Northwind", role: "Designer" } });
    expect(granted).toContain("ava@example");
    expect(granted).toContain(presentationText.textIn("fr")("presentation.authority.role.Designer"));
    const approvals = authorityText("consequence", { code: "APPROVALS_REQUIRED_REGISTERED_APPROVERS", parameters: { count: 2, assuranceMode: "SyntheticDevelopment" } });
    expect(approvals).toContain(presentationText.textIn("fr")("presentation.authority.assuranceMode.SyntheticDevelopment"));
    expect(authorityText("consequence", { code: "REQUESTED_BY_OWNER", parameters: { ownerUserId: "u-1", expiresOn: "2026-12-01T10:00:00Z" } })).toContain("<2026-12-01>");
    expect(authorityText("statement", { code: "PROTECTION_ATTESTATION_COVERAGE" })).toBe(presentationText.textIn("fr")("presentation.authority.statement.PROTECTION_ATTESTATION_COVERAGE"));
    expect(authorityText("attestationIncompleteReason", { code: "RECORDS_QUARANTINED" })).toBeDefined();
    expect(authorityText("warning", { code: "NOT_LISTED" })).toBeUndefined();
  });
});

describe("timeline codes (phase 5)", () => {
  it("labels detail keys, kinds and states by code", async () => {
    const { timelineCodeText } = await import("./presentation");
    setLanguageSource(source("en"));
    expect(timelineCodeText("detailKey", "content_sha256")).toBe("Content SHA-256");
    expect(timelineCodeText("commandState", "Effective")).toBe("Effective");
    expect(timelineCodeText("kind", "NotAKind")).toBeUndefined();
    setLanguageSource(source("fr"));
    expect(timelineCodeText("kind", "CreateShare")).not.toBe("Create share");
  });
});

describe("unrecognized audit actions", () => {
  it("have a fixed label and explanation in the rendered language", async () => {
    const { auditUnrecognizedDescription, auditUnrecognizedLabel } = await import("./presentation");
    setLanguageSource(source("en"));
    expect(auditUnrecognizedLabel()).toBe("Unrecognized action");
    expect(auditUnrecognizedDescription()).toMatch(/envelope/);
    expect(auditUnrecognizedLabel("fr")).toBe(auditText.textIn("fr")("audit.unrecognized.label"));
  });
});

describe("search scope statements (R-L-WEB-2-12)", () => {
  it("renders the plural sentence by code with formatted counts, and undefined without counts or for another code", async () => {
    const { searchScopeText } = await import("./presentation");
    setLanguageSource(source("en"));
    expect(searchScopeText("FIELD_SEARCH_SCOPE_VERIFIED", { scopeRecordCount: 1, pendingCreationCount: 0 })).toMatch(/^Complete: the 1 record of this form/);
    expect(searchScopeText("FIELD_SEARCH_SCOPE_INDEXED", { scopeRecordCount: 12, pendingCreationCount: "2" })).toMatch(/all 12 records .* match: 2\./);
    expect(searchScopeText("FIELD_SEARCH_SCOPE_VERIFIED_INDEX_FALLBACK", { scopeRecordCount: 3, pendingCreationCount: 0 })).toMatch(/every record in scope was verified instead\.$/);
    expect(searchScopeText("FIELD_SEARCH_SCOPE_VERIFIED", { scopeRecordCount: 3 })).toBeUndefined();
    expect(searchScopeText("OTHER_CODE", { scopeRecordCount: 3, pendingCreationCount: 0 })).toBeUndefined();
    setLanguageSource(source("fr"));
    expect(searchScopeText("FIELD_SEARCH_SCOPE_VERIFIED", { scopeRecordCount: 4, pendingCreationCount: 0 })).toMatch(/^Recherche complète/);
  });
});

describe("search scope statements: passphrase-protected records not searched (C15-D-15)", () => {
  it("appends the localized count of locked records only when the typed parameter is positive", async () => {
    const { searchScopeText } = await import("./presentation");
    setLanguageSource(source("en"));
    expect(searchScopeText("FIELD_SEARCH_SCOPE_VERIFIED", { scopeRecordCount: 3, pendingCreationCount: 0, lockedRecordCount: 1 })).toMatch(/ 1 record protected by a passphrase that you have not unlocked was not searched\.$/);
    expect(searchScopeText("FIELD_SEARCH_SCOPE_VERIFIED", { scopeRecordCount: 3, pendingCreationCount: 0, lockedRecordCount: 2 })).toMatch(/ 2 records protected by a passphrase .* were not searched\.$/);
    expect(searchScopeText("FIELD_SEARCH_SCOPE_VERIFIED", { scopeRecordCount: 3, pendingCreationCount: 0, lockedRecordCount: 0 })).not.toMatch(/passphrase/);
    setLanguageSource(source("fr"));
    expect(searchScopeText("FIELD_SEARCH_SCOPE_VERIFIED", { scopeRecordCount: 3, pendingCreationCount: 0, lockedRecordCount: 2 })).toMatch(/ 2 fiches protégées par une phrase de passe .* n'ont pas été recherchées\.$/);
  });
});

describe("plural Authority warnings", () => {
  it("RECOVERY_LEAVES_FEW_OWNERS agrees with its count", () => {
    setLanguageSource(source("en"));
    expect(authorityText("warning", { code: "RECOVERY_LEAVES_FEW_OWNERS", parameters: { count: 1, recommended: 3 } })).toBe("The case leaves 1 eligible owner: 3 are recommended");
    expect(authorityText("warning", { code: "RECOVERY_LEAVES_FEW_OWNERS", parameters: { count: 2, recommended: 3 } })).toBe("The case leaves 2 eligible owners: 3 are recommended");
    setLanguageSource(source("fr"));
    expect(authorityText("warning", { code: "RECOVERY_LEAVES_FEW_OWNERS", parameters: { count: 1, recommended: 3 } })).toMatch(/1 propriétaire admissible/);
  });
});
