import type { RecordProjectionResponse } from "@enterpriseforms/api-client";
import { comparisonsOf, tryParseLayout, type FieldElement } from "@enterpriseforms/form-renderer";
import { t } from "../i18n";

type ProjectionField = RecordProjectionResponse["fields"][number];

/** Why a selected field would stay view only for a contributor (a code; the sentence is `sharing.viewOnlyReason.<code>`). */
export type ViewOnlyReason = "NotInForm" | "ReadOnly" | "Restricted" | "Document" | "RepeatingSection" | "MultipleChoice" | "DependsOnUnshared" | "AffectsUnshared";

/** The sentence for a view-only reason in the rendered interface language. */
export function viewOnlyReasonText(reason: ViewOnlyReason): string {
  return t(`sharing.viewOnlyReason.${reason}`);
}

/**
 * Phase C5 share-dialog preview: which of the selected fields a contributor could NOT change, and why — a client mirror
 * of the server's static eligibility (SharedFieldEligibility: read-only, restricted, multi-select, document, repeating
 * section, and rules R1/R2 against the selected field set). Advisory only: the server and the Authority decide on save.
 */
export function contributorViewOnlyReasons(layoutJson: string, fields: readonly ProjectionField[], selectedKeys: ReadonlySet<string>): Map<string, ViewOnlyReason> {
  const result = new Map<string, ViewOnlyReason>();
  const parsed = tryParseLayout(layoutJson);
  if (!parsed.ok) {
    return result;
  }
  const elements = parsed.layout.sections.flatMap((section) => section.elements).filter((element): element is FieldElement => element.kind === "field");
  const elementById = new Map(elements.map((element) => [element.fieldDefinitionId, element]));
  const closureOf = (fieldId: string): Set<string> => {
    const closure = new Set<string>();
    const pending: string[] = [];
    const add = (id: string, withRequiredAndFilter: boolean) => {
      const element = elementById.get(id);
      if (!element) {
        return;
      }
      const inputs = comparisonsOf(element.visibleWhen).map((c) => c.fieldDefinitionId);
      if (withRequiredAndFilter) {
        inputs.push(...comparisonsOf(element.requiredWhen).map((c) => c.fieldDefinitionId));
        if (element.optionFilter) {
          inputs.push(element.optionFilter.parentFieldDefinitionId);
        }
      }
      for (const input of inputs) {
        if (input !== fieldId && !closure.has(input)) {
          closure.add(input);
          pending.push(input);
        }
      }
    };
    add(fieldId, true);
    while (pending.length > 0) {
      add(pending.pop()!, false);
    }
    return closure;
  };
  const closures = new Map(elements.map((element) => [element.fieldDefinitionId, closureOf(element.fieldDefinitionId)]));
  const selectedIds = new Set(fields.filter((field) => selectedKeys.has(field.fieldKey)).map((field) => field.fieldDefinitionId));
  const allSelected = (ids: Iterable<string>) => [...ids].every((id) => selectedIds.has(id));

  const reasonFor = (field: ProjectionField): ViewOnlyReason | null => {
    const element = elementById.get(field.fieldDefinitionId);
    if (!element) {
      return "NotInForm";
    }
    if (element.readOnly) {
      return "ReadOnly";
    }
    if (field.fieldClassification === "Restricted") {
      return "Restricted";
    }
    if (field.fieldDataType === "File") {
      return "Document";
    }
    if (field.groupDefinitionId) {
      return "RepeatingSection";
    }
    if (field.fieldDataType === "Option" && field.optionSelectionMode === "Multiple") {
      return "MultipleChoice";
    }
    // R1: whatever decides this field's visibility, requiredness or choices must be shared too.
    if (!allSelected(closures.get(field.fieldDefinitionId) ?? [])) {
      return "DependsOnUnshared";
    }
    // R2: every field this one drives must be shared, with everything that decides it.
    const drives = [...closures].filter(([id, closure]) => id !== field.fieldDefinitionId && closure.has(field.fieldDefinitionId));
    if (drives.some(([id, closure]) => !selectedIds.has(id) || !allSelected(closure))) {
      return "AffectsUnshared";
    }
    return null;
  };

  for (const field of fields) {
    const reason = selectedKeys.has(field.fieldKey) ? reasonFor(field) : null;
    if (reason) {
      result.set(field.fieldKey, reason);
    }
  }
  return result;
}
