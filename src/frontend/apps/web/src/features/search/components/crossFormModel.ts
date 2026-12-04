import type { FieldSearchCapabilitiesResponse } from "@enterpriseforms/api-client";
import type { CrossFormSearchCapabilities, CrossFormSearchConcept, CrossFormSearchMode, CrossFormSearchRequest } from "../api/crossFormSearchApi";
import { arity, validateCondition, type ConditionDraft, type ConditionErrors, type SearchFilters } from "./conditionModel";

/**
 * Phase C16 search across forms: one typed condition — the text of "all text fields" or a concept condition — validated with the same
 * client rules as an Advanced Search condition (the server remains the authority) by presenting it as a one-field capability.
 */
export interface CrossFormDraft {
  mode: CrossFormSearchMode;
  text: string;
  fieldConceptId: string | undefined;
  condition: ConditionDraft;
}

export function newCrossFormDraft(): CrossFormDraft {
  return { mode: "FreeText", text: "", fieldConceptId: undefined, condition: { key: "cross-form", fieldDefinitionId: undefined, operator: undefined, value: "", lowerBound: "", upperBound: "" } };
}

/** The selected concept presented as the single searchable "field" of a capability response (for validation and value controls). */
export function conceptCapabilities(capabilities: CrossFormSearchCapabilities, concept: CrossFormSearchConcept | undefined): FieldSearchCapabilitiesResponse {
  return {
    formDefinitionId: "",
    fieldValueSearchAvailable: capabilities.available,
    unavailableReasonCode: capabilities.unavailableReasonCode,
    maximumConditions: 1,
    conditionJoin: "Or",
    notSearchableFields: [],
    policyRevision: null,
    fields: concept
      ? [{ fieldDefinitionId: concept.fieldConceptId, displayLabel: concept.conceptDisplayName, valueType: concept.conceptDataType, operators: concept.operators, options: [], minimumTextLength: capabilities.minimumTextLength, maximumTextLength: capabilities.maximumTextLength, inCurrentVersion: true }]
      : [],
  } as FieldSearchCapabilitiesResponse;
}

/** Errors of the draft (empty when it may be sent). */
export function validateCrossFormDraft(draft: CrossFormDraft, capabilities: CrossFormSearchCapabilities): ConditionErrors & { concept?: string } {
  if (draft.mode === "FreeText") {
    const errors = validateCondition({ ...draft.condition, fieldDefinitionId: "text", operator: "contains", value: draft.text }, {
      ...conceptCapabilities(capabilities, { fieldConceptId: "text", conceptDisplayName: "", conceptDataType: "String", operators: ["contains"] }),
    });
    return errors;
  }
  const concept = capabilities.concepts.find((c) => c.fieldConceptId === draft.fieldConceptId);
  if (!concept) {
    return { concept: "missing" };
  }
  return validateCondition({ ...draft.condition, fieldDefinitionId: concept.fieldConceptId }, conceptCapabilities(capabilities, concept));
}

/** A `datetime-local` value is wall-clock time in the browser's zone; the wire needs an unambiguous UTC instant. */
function wireText(valueType: string, text: string): string {
  const trimmed = valueType === "String" ? text : text.trim();
  return valueType === "DateTime" ? new Date(trimmed).toISOString() : trimmed;
}

/** Builds the request body; call only after `validateCrossFormDraft` returned no errors. */
export function toCrossFormSearchRequest(draft: CrossFormDraft, capabilities: CrossFormSearchCapabilities, filters: SearchFilters): CrossFormSearchRequest {
  const common = {
    ...(filters.recordStatus ? { recordStatus: filters.recordStatus } : {}),
    ...(filters.includeArchived ? { includeArchived: true } : {}),
    ...(filters.includeChildren ? { includeChildren: true } : {}),
    // Sorting by form name is meaningful across forms; the server sorts by verified metadata only.
    ...(filters.sortBy ? { sortBy: filters.sortBy } : {}),
    ...(filters.sortDirection ? { sortDirection: filters.sortDirection } : {}),
    pageSize: filters.pageSize,
  };
  if (draft.mode === "FreeText") {
    return { searchMode: "FreeText", text: draft.text, ...common };
  }
  const concept = capabilities.concepts.find((c) => c.fieldConceptId === draft.fieldConceptId)!;
  const kind = arity(draft.condition.operator);
  return {
    searchMode: "Concept",
    fieldConceptId: concept.fieldConceptId,
    operator: draft.condition.operator!,
    ...(kind === "single" ? { value: wireText(concept.conceptDataType, draft.condition.value) } : {}),
    ...(kind === "range" ? { lowerBound: wireText(concept.conceptDataType, draft.condition.lowerBound), upperBound: wireText(concept.conceptDataType, draft.condition.upperBound) } : {}),
    ...common,
  };
}
