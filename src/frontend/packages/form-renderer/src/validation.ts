import { getActiveFormatter, parseLocaleNumber } from "@enterpriseforms/ui";
import type { FieldElement, FormLayout } from "./layout";
import { choicesFor, dependentViolation } from "./options";
import { evaluateRuleStates, splitSelection, type FieldRuleState, type RuleField } from "./rules";
import { createFormText, defaultDisplayLanguageFor, type FormTextResolver } from "./translations";
import { validationText, type ValidationMessageKey } from "./validationCatalog";

export interface RendererField {
  fieldDefinitionId: string;
  fieldKey: string;
  fieldDisplayName: string;
  fieldDataType: string;
  /** True when the field is stored application-encrypted (shown as a badge; never a search capability). */
  applicationEncrypted?: boolean;
  /** Dropdowns: "Single" (default) or "Multiple". Permanent for the field. */
  optionSelectionMode?: string;
  /**
   * Phase C14b: `optionListItemId` links a copied option to its list item (copy-on-bind, §3.4); `organizationDisabled` marks an
   * option the organization disabled (its `isActive` is then false: kept on stored values, never offered anew).
   */
  options: Array<{ fieldOptionId: string; optionKey: string; optionDisplayText: string; optionSortOrder: number; isActive: boolean; optionListItemId?: string | null | undefined; organizationDisabled?: boolean | undefined }>;
  /** Phase C14b: the organization or global list this dropdown is bound to (catalogue-dependent dropdowns and list defaults). */
  optionListId?: string | null | undefined;
  /** Fields of a repeating section (Phase C3): one value per entry. Permanent for the field. */
  groupDefinitionId?: string | null | undefined;
}

export type ValueMap = Record<string, string>;
export type ErrorMap = Record<string, string>;

const DATE = /^\d{4}-\d{2}-\d{2}$/;
/** Wire form of a DateTime value: ISO 8601 instant in UTC at second precision (the server rejects sub-second input). */
const DATE_TIME = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2})?Z$/;
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const INTEGER = /^-?\d{1,18}$/;
const DECIMAL = /^-?\d{1,15}(\.\d{1,4})?$/;

export interface RuleContext {
  /** Visibility, required-if and clear rules apply only to a complete projection; a partial (shared) view never evaluates them. */
  applyRules: boolean;
  /**
   * Phase C14: the form display language the messages are written in (built-in validation messages are form presentation,
   * AC-C14-23). Defaults to the viewer's default display language for this layout (the same rule the renderer applies).
   */
  language?: string | undefined;
}

/** Field id → current wire value, from the values keyed by field key. */
export function valuesById(fields: readonly RendererField[], values: ValueMap): Map<string, string> {
  return new Map(fields.map((field) => [field.fieldDefinitionId, values[field.fieldKey] ?? ""]));
}

export function ruleFieldsOf(fields: readonly RendererField[]): Map<string, RuleField> {
  return new Map(fields.map((field) => [field.fieldDefinitionId, { fieldDefinitionId: field.fieldDefinitionId, fieldKey: field.fieldKey, fieldDataType: field.fieldDataType, optionSelectionMode: field.optionSelectionMode }]));
}

/** Rule state of every placed field element for the given values (everything visible/as-authored when rules do not apply). */
export function ruleStatesFor(layout: FormLayout, fields: readonly RendererField[], values: ValueMap, applyRules = true) {
  const elements = layout.sections.flatMap((section) => section.elements).filter((element): element is FieldElement => element.kind === "field");
  if (!applyRules) {
    return new Map(elements.map((element) => [element.fieldDefinitionId, { visible: true, required: element.required === true }]));
  }
  return evaluateRuleStates(elements, ruleFieldsOf(fields), valuesById(fields, values));
}

/** The text resolver validation messages use: the requested language, else the viewer's default display language for the layout. */
export function messageTextFor(layout: FormLayout, fields: readonly RendererField[], language?: string | undefined): FormTextResolver {
  return createFormText(layout, language ?? defaultDisplayLanguageFor(layout, fields));
}

/**
 * Client-side mirror of the server rules (FieldValueCodec + CandidateBuilder) for immediate feedback. The server
 * re-validates every value; nothing here grants or withholds authorization. Messages are in the form display language.
 */
export function validateValues(layout: FormLayout, fields: readonly RendererField[], values: ValueMap, scope: "create" | "edit" = "create", context: RuleContext = { applyRules: true }): ErrorMap {
  const errors: ErrorMap = {};
  const byId = new Map(fields.map((field) => [field.fieldDefinitionId, field]));
  const states = ruleStatesFor(layout, fields, values, context.applyRules);
  const text = messageTextFor(layout, fields, context.language);
  for (const section of layout.sections) {
    if (section.repeat) {
      continue; // entries of a repeating section are validated per entry (validateGroups)
    }
    for (const element of section.elements) {
      if (element.kind !== "field") {
        continue;
      }
      const field = byId.get(element.fieldDefinitionId);
      const message = field ? validateElement(element, field, values, states.get(element.fieldDefinitionId), scope === "create" || field.fieldKey in values, context.applyRules, byId, text) : undefined;
      if (message && field) {
        errors[field.fieldKey] = message;
      }
    }
  }
  return errors;
}

/**
 * One field element against the values of its scope (the record, or one entry merged with the record's values), in the
 * server's order: hidden, read-only or not in the form → outside the editable scope, nothing to check (OPT-4G1); missing → required?; present → type and
 * format rules, then (full projections only) the dependent-dropdown filter. Messages come from the ten-language validation
 * catalog in the resolver's display language (default: English source texts when no resolver is given).
 */
export function validateElement(element: FieldElement, field: RendererField, scopeValues: ValueMap, state: FieldRuleState | undefined, requireMissing: boolean, applyRules: boolean, byId: ReadonlyMap<string, RendererField>, text?: FormTextResolver): string | undefined {
  if (state && !state.visible) {
    return undefined; // hidden by a rule: nothing is required, and its (retained) value is not re-validated here
  }
  if (element.readOnly) {
    return undefined; // the user cannot change it; the server applies its default and keeps its value
  }
  if (element.showInForm === false) {
    return undefined; // not in the data-entry form: submitted unchanged and, like a hidden or read-only field, outside the editable scope (OPT-4G1)
  }
  const messages = messagesFor(element, field, text);
  const raw = scopeValues[field.fieldKey];
  if (raw === undefined || raw === "") {
    return state?.required && requireMissing ? messages.say("required") : undefined;
  }
  const message = validateOne(element, field, raw, messages);
  if (message || !applyRules || !element.optionFilter) {
    return message;
  }
  const parent = byId.get(element.optionFilter.parentFieldDefinitionId);
  if (parent && dependentViolation(element.optionFilter, field, raw, scopeValues[parent.fieldKey] ?? "") !== undefined) {
    return messages.say("dependentUnavailable", { parent: messages.labelOf(parent) });
  }
  return undefined;
}

type MessageParams = Readonly<Record<string, string | number>> & { count?: number };

/** Message builder for one element: its label (display language) and the catalog of the resolver's language. */
function messagesFor(element: FieldElement, field: RendererField, text: FormTextResolver | undefined) {
  const language = text?.displayLanguage ?? "en";
  const labelOf = (candidate: RendererField, candidateElement?: FieldElement) => {
    if (!text) {
      return candidateElement ? candidateElement.label || candidate.fieldDisplayName : candidate.fieldDisplayName;
    }
    return (candidateElement ? text.label(candidateElement, candidate.fieldDisplayName)?.text : undefined) ?? candidate.fieldDisplayName;
  };
  const label = labelOf(field, element);
  const formatter = getActiveFormatter();
  const say = (key: ValidationMessageKey, params: MessageParams = {}) => {
    const { count, ...rest } = params;
    const formatted: Record<string, string | number> = {};
    for (const [name, value] of Object.entries(rest)) {
      formatted[name] = typeof value === "number" ? formatter.number(value) : value;
    }
    return validationText(language, key, { label, ...formatted, ...(count !== undefined ? { count, countText: formatter.number(count) } : {}) }).text;
  };
  return { say, labelOf: (candidate: RendererField) => (text ? text.fieldLabel(candidate.fieldDefinitionId, candidate.fieldDisplayName).text : candidate.fieldDisplayName) };
}

type Messages = ReturnType<typeof messagesFor>;

function validateOne(element: FieldElement, field: RendererField, raw: string, messages: Messages): string | undefined {
  const rules = element.validation ?? {};
  const say = messages.say;
  switch (field.fieldDataType) {
    case "String": {
      if (raw.length > (rules.maxLength ?? 4000)) {
        return say("maxLength", { count: rules.maxLength ?? 4000 });
      }
      if (rules.minLength !== undefined && raw.length < rules.minLength) {
        return say("minLength", { count: rules.minLength });
      }
      if (rules.pattern) {
        try {
          if (!new RegExp(`^(?:${rules.pattern})$`, "u").test(raw)) {
            return say("pattern");
          }
        } catch {
          return undefined; // an invalid pattern is rejected by the server when the layout is saved
        }
      }
      return undefined;
    }
    case "Integer": {
      const unparsedInteger = readUnparsedNumber(raw);
      if (unparsedInteger) {
        // Checked before the invariant pattern: text the preset refused is never read as an invariant number (B-1).
        return unparsedInteger.problem === "ambiguous" ? say("numberAmbiguous") : say("wholeNumber");
      }
      if (!INTEGER.test(raw)) {
        // Phase C14b (§11 #44): an input the number preset cannot read unambiguously is named as such, never reinterpreted.
        return isAmbiguousNumber(raw, "Integer") ? say("numberAmbiguous") : say("wholeNumber");
      }
      return range(Number(raw), rules, say);
    }
    case "Decimal": {
      const unparsedDecimal = readUnparsedNumber(raw);
      if (unparsedDecimal) {
        return unparsedDecimal.problem === "ambiguous" ? say("numberAmbiguous") : say("decimal");
      }
      if (!DECIMAL.test(raw)) {
        return isAmbiguousNumber(raw, "Decimal") ? say("numberAmbiguous") : say("decimal");
      }
      return range(Number(raw), rules, say);
    }
    case "Date": {
      if (!DATE.test(raw) || Number.isNaN(Date.parse(`${raw}T00:00:00Z`))) {
        return say("dateFormat");
      }
      return dateRange(raw, rules, say);
    }
    case "DateTime": {
      if (!DATE_TIME.test(raw) || Number.isNaN(Date.parse(raw))) {
        return say("dateTime");
      }
      return dateRange(raw.slice(0, 10), rules, say);
    }
    case "Guid":
      return GUID.test(raw) && raw !== "00000000-0000-0000-0000-000000000000" ? undefined : say("uuid", { example: "0199a2b3-c4d5-7e6f-8123-456789abcdef" });
    case "Boolean":
      return raw === "true" || raw === "false" ? undefined : say("boolean");
    case "Option": {
      const keys = field.optionSelectionMode === "Multiple" ? splitSelection(raw) : [raw];
      if (keys.length === 0) {
        return undefined;
      }
      const choices = choicesFor(element, field, keys);
      const catalog = new Map(field.options.map((option) => [option.optionKey, option]));
      for (const key of keys) {
        if (!catalog.has(key)) {
          return say("optionUnknown");
        }
        if (catalog.get(key)!.organizationDisabled === true) {
          return say("optionDisabledByOrganization");
        }
        if (!catalog.get(key)!.isActive || choices.find((choice) => choice.optionKey === key)?.isActive === false) {
          return say("optionUnavailable");
        }
      }
      return undefined;
    }
    default:
      return undefined;
  }
}

/** Whether a value that is not an invariant number is text the effective number preset reads as ambiguous (`1,234`). */
function isAmbiguousNumber(raw: string, kind: "Integer" | "Decimal"): boolean {
  const parsed = parseLocaleNumber(raw, getActiveFormatter().settings.numberLocale, kind);
  return !parsed.ok && parsed.problem === "ambiguous";
}

/**
 * Phase C14b (B-1, §11 #44): what a number input holds when the person's text could not be read under the effective number preset.
 * It starts with a control character, so it can never match the invariant number patterns and can never be saved: validation reports
 * it first (ambiguous or not a number) and blocks submission. The text after the marker is what the person typed.
 */
const UNPARSED_NUMBER = "\u001fnumber:";

export function unparsedNumberValue(problem: "ambiguous" | "invalid", typed: string): string {
  return `${UNPARSED_NUMBER}${problem}:${typed}`;
}

/** The problem and the typed text of an unparsed number value, or undefined for any other value. */
export function readUnparsedNumber(value: string): { problem: "ambiguous" | "invalid"; typed: string } | undefined {
  if (!value.startsWith(UNPARSED_NUMBER)) {
    return undefined;
  }
  const rest = value.slice(UNPARSED_NUMBER.length);
  const problem = rest.startsWith("ambiguous:") ? "ambiguous" : "invalid";
  return { problem, typed: rest.slice(rest.indexOf(":") + 1) };
}

function range(value: number, rules: NonNullable<FieldElement["validation"]>, say: Messages["say"]): string | undefined {
  if (rules.minimum !== undefined && value < rules.minimum) {
    return say("minimumValue", { minimum: rules.minimum });
  }
  if (rules.maximum !== undefined && value > rules.maximum) {
    return say("maximumValue", { maximum: rules.maximum });
  }
  return undefined;
}

function dateRange(day: string, rules: NonNullable<FieldElement["validation"]>, say: Messages["say"]): string | undefined {
  if (rules.minDate && day < rules.minDate) {
    return say("dateOnOrAfter", { date: rules.minDate });
  }
  if (rules.maxDate && day > rules.maxDate) {
    return say("dateOnOrBefore", { date: rules.maxDate });
  }
  return undefined;
}
