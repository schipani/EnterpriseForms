import type { FieldElement, FormLayout, LayoutRepeat, LayoutSection } from "./layout";
import { organizationDefaultFor, type RendererCatalog } from "./catalog";
import { cascadeDependentClears, defaultSelection } from "./options";
import { evaluateRuleStates, splitSelection, type FieldRuleState } from "./rules";
import { getActiveFormatter } from "@enterpriseforms/ui";
import { messageTextFor, ruleFieldsOf, validateElement, validateValues, valuesById, type ErrorMap, type RendererField, type ValueMap } from "./validation";
import { validationText } from "./validationCatalog";

/**
 * Repeating sections (Phase C3) on the client: entry state, defaults, per-entry rules, validation, the request payload and
 * dependent-dropdown clearing. Everything here is a convenience mirror of the server (CandidateBuilder), which re-checks
 * every entry id, bound, rule and combination; nothing here grants or withholds anything.
 */

/** A repeating group of the form, as the API names it. */
export interface GroupInfo {
  groupDefinitionId: string;
  groupKey: string;
}

/**
 * One entry being edited: its stable server id (null until saved), a client key for rendering, and its values by field key.
 * Phase C16: `children` holds the entries of the sections nested in this entry, by group key. A nested group that is absent
 * (undefined) was not loaded and is omitted from the save payload, so the server keeps it unchanged.
 */
export interface OccurrenceState {
  formRecordGroupId: string | null;
  clientKey: string;
  values: ValueMap;
  children?: GroupValueMap;
}

/** Entries per repeating section, by group key, in display order. */
export type GroupValueMap = Record<string, OccurrenceState[]>;

export type RepeatingSection = LayoutSection & { repeat: LayoutRepeat };

let clientCounter = 0;

/** A render key for an entry that has no server id yet. */
export function newClientKey(): string {
  clientCounter += 1;
  return `new-entry-${clientCounter}`;
}

export function repeatingSections(layout: FormLayout): RepeatingSection[] {
  return layout.sections.filter((section): section is RepeatingSection => section.repeat !== undefined);
}

/** Phase C16: repeating sections whose entries belong to the record itself (not nested in another section's entries). */
export function recordLevelSections(layout: FormLayout): RepeatingSection[] {
  return repeatingSections(layout).filter((section) => !section.repeat.parentGroupDefinitionId);
}

/** Phase C16: the repeating sections that repeat inside each entry of the group `parentGroupDefinitionId`. */
export function nestedSections(layout: FormLayout, parentGroupDefinitionId: string): RepeatingSection[] {
  return repeatingSections(layout).filter((section) => section.repeat.parentGroupDefinitionId === parentGroupDefinitionId);
}

/** The key a section's entries are stored under (the group key; the group id when the form's keys are not known, as in previews). */
function keyOf(infos: readonly GroupInfo[], section: RepeatingSection): string {
  return groupKeyFor(infos, section.repeat.groupDefinitionId) ?? section.repeat.groupDefinitionId;
}

export function groupKeyFor(groups: readonly GroupInfo[], groupDefinitionId: string): string | undefined {
  return groups.find((group) => group.groupDefinitionId === groupDefinitionId)?.groupKey;
}

function fieldElementsOf(section: LayoutSection): FieldElement[] {
  return section.elements.filter((element): element is FieldElement => element.kind === "field");
}

/** Field elements outside repeating sections (the record's own fields). */
export function topLevelFieldElements(layout: FormLayout): FieldElement[] {
  return layout.sections.filter((section) => !section.repeat).flatMap(fieldElementsOf);
}

/**
 * A new entry: each dropdown of the section starts with its default selection. With `layout` (Phase C16) the entry also starts
 * with each nested section's minimum number of (new) entries.
 */
export function newOccurrence(section: LayoutSection, fields: readonly RendererField[], catalog?: RendererCatalog | undefined, topValues: ValueMap = {}, layout?: FormLayout, infos: readonly GroupInfo[] = []): OccurrenceState {
  const byId = new Map(fields.map((field) => [field.fieldDefinitionId, field]));
  const values: ValueMap = {};
  for (const element of fieldElementsOf(section)) {
    const field = byId.get(element.fieldDefinitionId);
    // Phase C14b (§4F precedence): the organization's list default when available and parent-compatible, else the form's default.
    const organizationDefault = field ? organizationDefaultFor(element, field, catalog, { ...topValues, ...values }, fields) : undefined;
    if (field && organizationDefault) {
      values[field.fieldKey] = organizationDefault;
      continue;
    }
    if (field && element.defaultOptionKeys?.length) {
      const selection = defaultSelection(element, field);
      if (selection) {
        values[field.fieldKey] = selection;
      }
    }
  }
  const occurrence: OccurrenceState = { formRecordGroupId: null, clientKey: newClientKey(), values };
  if (layout && section.repeat) {
    const nested = nestedSections(layout, section.repeat.groupDefinitionId);
    if (nested.length > 0) {
      occurrence.children = Object.fromEntries(nested.map((child) => [keyOf(infos, child), Array.from({ length: child.repeat.minOccurrences }, () => newOccurrence(child, fields, catalog, topValues, layout, infos))]));
    }
  }
  return occurrence;
}

/** Entries a new record starts with: each repeating section's minimum number of entries. */
export function initialGroups(layout: FormLayout, fields: readonly RendererField[], groups: readonly GroupInfo[], catalog?: RendererCatalog | undefined, topValues: ValueMap = {}): GroupValueMap {
  const result: GroupValueMap = {};
  for (const section of recordLevelSections(layout)) {
    const key = groupKeyFor(groups, section.repeat.groupDefinitionId);
    if (key) {
      result[key] = Array.from({ length: section.repeat.minOccurrences }, () => newOccurrence(section, fields, catalog, topValues, layout, groups));
    }
  }
  return result;
}

/** Wire values of a record grouped into entries (the response lists each value with its entry id and each section's entries in order). */
export function toGroupValueMap(values: ReadonlyArray<{ fieldKey: string; stringValue: string; formRecordGroupId?: string | null | undefined }>, groups: ReadonlyArray<{ groupKey: string; occurrences: ReadonlyArray<{ formRecordGroupId: string; parentFormRecordGroupId?: string | null | undefined }> }> | null | undefined): GroupValueMap {
  const result: GroupValueMap = {};
  const byOccurrence = new Map<string, OccurrenceState>();
  const nested: Array<{ groupKey: string; parent: string; state: OccurrenceState }> = [];
  for (const group of groups ?? []) {
    const own: OccurrenceState[] = [];
    for (const occurrence of group.occurrences) {
      const state: OccurrenceState = { formRecordGroupId: occurrence.formRecordGroupId, clientKey: occurrence.formRecordGroupId, values: {} };
      byOccurrence.set(occurrence.formRecordGroupId, state);
      if (occurrence.parentFormRecordGroupId) {
        nested.push({ groupKey: group.groupKey, parent: occurrence.parentFormRecordGroupId, state });
      } else {
        own.push(state);
      }
    }
    if (own.length > 0 || group.occurrences.length === 0) {
      result[group.groupKey] = own;
    }
  }
  // Phase C16: entries of nested sections go under their parent entry, in the order listed (the server orders them by position).
  for (const { groupKey, parent, state } of nested) {
    const owner = byOccurrence.get(parent);
    if (owner) {
      owner.children = { ...(owner.children ?? {}), [groupKey]: [...(owner.children?.[groupKey] ?? []), state] };
    }
  }
  for (const value of values) {
    const state = value.formRecordGroupId ? byOccurrence.get(value.formRecordGroupId) : undefined;
    if (state) {
      const existing = state.values[value.fieldKey];
      state.values[value.fieldKey] = existing !== undefined ? [...splitSelection(existing), value.stringValue].join(",") : value.stringValue;
    }
  }
  return result;
}

/** Values one entry's rules read: the record's values plus the entry's own (grouped field keys never collide with the record's). */
export function occurrenceScopeValues(topValues: ValueMap, occurrence: OccurrenceState): ValueMap {
  return { ...topValues, ...occurrence.values };
}

/** Rule state of the section's fields for one entry (rules may read the entry and the record, as on the server). */
export function occurrenceRuleStates(layout: FormLayout, section: LayoutSection, fields: readonly RendererField[], topValues: ValueMap, occurrence: OccurrenceState, applyRules = true): Map<string, FieldRuleState> {
  const elements = fieldElementsOf(section);
  if (!applyRules) {
    return new Map(elements.map((element) => [element.fieldDefinitionId, { visible: true, required: element.required === true }]));
  }
  return evaluateRuleStates([...topLevelFieldElements(layout), ...elements], ruleFieldsOf(fields), valuesById(fields, occurrenceScopeValues(topValues, occurrence)));
}

/** Error key of a field inside an entry: the server's path form, e.g. <c>people[2].person_name</c> (1-based). */
export function occurrenceErrorKey(groupKey: string, index: number, fieldKey: string): string {
  return `${groupKey}[${index + 1}].${fieldKey}`;
}

/**
 * Entry counts and every entry's fields, keyed like the server (section errors under the group key). Messages are in the form
 * display language (`language`; default: the viewer's default display language for the layout).
 */
export function validateGroups(layout: FormLayout, fields: readonly RendererField[], topValues: ValueMap, groups: GroupValueMap, infos: readonly GroupInfo[], scope: "create" | "edit" = "create", applyRules = true, language?: string): ErrorMap {
  const errors: ErrorMap = {};
  const byId = new Map(fields.map((field) => [field.fieldDefinitionId, field]));
  const text = messageTextFor(layout, fields, language);
  const formatter = getActiveFormatter();
  const say = (key: "entriesMinimum" | "entriesMaximum", title: string, count: number) => validationText(text.displayLanguage, key, { title, count, countText: formatter.number(count) }).text;
  // Phase C16: nested sections are checked per parent entry; their keys carry the parent's path, e.g. people[1].phones[2].number.
  // C16-AIR-15: a nested entry's scope is the record level plus its ancestor entries (as on the server), so its rules may read them.
  const check = (section: RepeatingSection, groupKey: string, entries: readonly OccurrenceState[], prefix: string, scopeTop: ValueMap) => {
    const title = text.sectionTitle(section)?.text ?? groupKey;
    if (entries.length < section.repeat.minOccurrences) {
      errors[prefix + groupKey] = say("entriesMinimum", title, section.repeat.minOccurrences);
    } else if (entries.length > section.repeat.maxOccurrences) {
      errors[prefix + groupKey] = say("entriesMaximum", title, section.repeat.maxOccurrences);
    }
    entries.forEach((entry, index) => {
      const states = occurrenceRuleStates(layout, section, fields, scopeTop, entry, applyRules);
      const scopeValues = occurrenceScopeValues(scopeTop, entry);
      for (const element of fieldElementsOf(section)) {
        const field = byId.get(element.fieldDefinitionId);
        const requireMissing = scope === "create" || entry.formRecordGroupId === null || (field !== undefined && field.fieldKey in entry.values);
        const message = field ? validateElement(element, field, scopeValues, states.get(element.fieldDefinitionId), requireMissing, applyRules, byId, text) : undefined;
        if (message && field) {
          errors[prefix + occurrenceErrorKey(groupKey, index, field.fieldKey)] = validationText(text.displayLanguage, "inEntry", { message, number: formatter.number(index + 1) }).text;
        }
      }
      for (const child of nestedSections(layout, section.repeat.groupDefinitionId)) {
        const childKey = groupKeyFor(infos, child.repeat.groupDefinitionId);
        const childEntries = childKey ? entry.children?.[childKey] : undefined;
        if (childKey && childEntries) {
          check(child, childKey, childEntries, `${prefix}${groupKey}[${index + 1}].`, scopeValues);
        }
      }
    });
  };
  for (const section of recordLevelSections(layout)) {
    const groupKey = groupKeyFor(infos, section.repeat.groupDefinitionId);
    if (groupKey) {
      check(section, groupKey, groups[groupKey] ?? [], "", topValues);
    }
  }
  return errors;
}

export interface RecordGroupPayload {
  groupKey: string;
  /** `groups` (Phase C16): the complete entry lists of the sections nested in this entry; omitted when the entry has none loaded. */
  occurrences: Array<{ formRecordGroupId: string | null; values: Record<string, string>; groups?: RecordGroupPayload[] }>;
}

/**
 * The complete entry list of every repeating section, in display order. An entry sends only the fields a person can change
 * in it (shown, not read-only, not hidden by a rule); everything else is omitted, which the server keeps unchanged (or, for
 * a new entry, fills with the read-only default).
 */
export function groupPayload(layout: FormLayout, fields: readonly RendererField[], topValues: ValueMap, groups: GroupValueMap, infos: readonly GroupInfo[], applyRules = true): RecordGroupPayload[] {
  const byId = new Map(fields.map((field) => [field.fieldDefinitionId, field]));
  // C16-AIR-15: nested entries are judged on the record level plus their ancestor entries, as the server evaluates them.
  const build = (section: RepeatingSection, groupKey: string, entries: readonly OccurrenceState[], scopeTop: ValueMap): RecordGroupPayload => ({
    groupKey,
    occurrences: entries.map((entry) => {
      const states = occurrenceRuleStates(layout, section, fields, scopeTop, entry, applyRules);
      const values: Record<string, string> = {};
      for (const element of fieldElementsOf(section)) {
        const field = byId.get(element.fieldDefinitionId);
        const editable = field && !element.readOnly && element.showInForm !== false && states.get(element.fieldDefinitionId)?.visible !== false;
        if (field && editable && (entry.formRecordGroupId === null ? (entry.values[field.fieldKey] ?? "") !== "" : field.fieldKey in entry.values)) {
          values[field.fieldKey] = entry.values[field.fieldKey] ?? "";
        }
      }
      const nested: RecordGroupPayload[] = [];
      for (const child of nestedSections(layout, section.repeat.groupDefinitionId)) {
        const childKey = groupKeyFor(infos, child.repeat.groupDefinitionId);
        const childEntries = childKey ? entry.children?.[childKey] : undefined;
        if (childKey && childEntries) {
          nested.push(build(child, childKey, childEntries, occurrenceScopeValues(scopeTop, entry)));
        }
      }
      return nested.length > 0 ? { formRecordGroupId: entry.formRecordGroupId, values, groups: nested } : { formRecordGroupId: entry.formRecordGroupId, values };
    }),
  });
  const result: RecordGroupPayload[] = [];
  for (const section of recordLevelSections(layout)) {
    const groupKey = groupKeyFor(infos, section.repeat.groupDefinitionId);
    if (groupKey) {
      result.push(build(section, groupKey, groups[groupKey] ?? [], topValues));
    }
  }
  return result;
}

/** Result of a change with the dependent selections it cleared (field keys; entry fields as server paths) for announcement. */
export interface ChangeResult {
  values: ValueMap;
  groups: GroupValueMap;
  clearedFieldKeys: string[];
}

/** A record-level field changed: clears dependent selections at the record level and in every entry that depends on it. */
export function changeTopLevel(layout: FormLayout, fields: readonly RendererField[], values: ValueMap, groups: GroupValueMap, infos: readonly GroupInfo[], fieldKey: string, value: string): ChangeResult {
  const top = cascadeDependentClears(topLevelFieldElements(layout), fields, { ...values, [fieldKey]: value }, [fieldKey]);
  const cleared = [...top.clearedFieldKeys];
  // Entries (nested ones included, C16) clear selections that depend on the changed record-level field.
  const visit = (sections: readonly RepeatingSection[], map: GroupValueMap, prefix: string): GroupValueMap => {
    let changed = false;
    const next: GroupValueMap = { ...map };
    for (const section of sections) {
      const groupKey = keyOf(infos, section);
      const entries = map[groupKey];
      if (!entries) {
        continue;
      }
      next[groupKey] = entries.map((entry, index) => {
        let current = entry;
        const scoped = cascadeDependentClears(fieldElementsOf(section), fields, occurrenceScopeValues(top.values, entry), [fieldKey, ...top.clearedFieldKeys]);
        if (scoped.clearedFieldKeys.length > 0) {
          cleared.push(...scoped.clearedFieldKeys.map((key) => prefix + occurrenceErrorKey(groupKey, index, key)));
          const ownKeys = new Set([...Object.keys(entry.values), ...scoped.clearedFieldKeys]);
          current = { ...entry, values: Object.fromEntries([...ownKeys].map((key) => [key, scoped.values[key] ?? ""])) };
        }
        if (entry.children) {
          const children = visit(nestedSections(layout, section.repeat.groupDefinitionId), entry.children, `${prefix}${groupKey}[${index + 1}].`);
          if (children !== entry.children) {
            current = { ...current, children };
          }
        }
        if (current !== entry) {
          changed = true;
        }
        return current;
      });
    }
    return changed ? next : map;
  };
  return { values: top.values, groups: visit(recordLevelSections(layout), groups, ""), clearedFieldKeys: cleared };
}

/** A field inside one entry changed: clears dependent selections of that entry only. */
export function changeInOccurrence(layout: FormLayout, section: LayoutSection, fields: readonly RendererField[], values: ValueMap, groups: GroupValueMap, groupKey: string, index: number, fieldKey: string, value: string): ChangeResult {
  const entries = groups[groupKey] ?? [];
  const entry = entries[index];
  if (!entry) {
    return { values, groups, clearedFieldKeys: [] };
  }
  const scoped = cascadeDependentClears(fieldElementsOf(section), fields, occurrenceScopeValues(values, { ...entry, values: { ...entry.values, [fieldKey]: value } }), [fieldKey]);
  const ownKeys = new Set([...Object.keys(entry.values), fieldKey, ...scoped.clearedFieldKeys]);
  const nextEntry: OccurrenceState = { ...entry, values: Object.fromEntries([...ownKeys].map((key) => [key, scoped.values[key] ?? ""])) };
  return { values, groups: { ...groups, [groupKey]: entries.map((candidate, i) => (i === index ? nextEntry : candidate)) }, clearedFieldKeys: scoped.clearedFieldKeys.map((key) => occurrenceErrorKey(groupKey, index, key)) };
}

/** Moves an entry one place up (-1) or down (+1); identity is kept, only the order changes. */
export function moveOccurrence(entries: readonly OccurrenceState[], index: number, delta: -1 | 1): OccurrenceState[] {
  const target = index + delta;
  if (target < 0 || target >= entries.length) {
    return [...entries];
  }
  const next = [...entries];
  [next[index], next[target]] = [next[target]!, next[index]!];
  return next;
}

/**
 * Every client validation of a record in one call (record-level fields and repeating sections), in the form display
 * `language`. Pages re-run it when the viewer switches the form display language so a message shown is never in a stale language.
 */
export function validateAll(layout: FormLayout, fields: readonly RendererField[], values: ValueMap, groups: GroupValueMap, infos: readonly GroupInfo[], scope: "create" | "edit", applyRules: boolean, language: string): ErrorMap {
  return { ...validateValues(layout, fields, values, scope, { applyRules, language }), ...validateGroups(layout, fields, values, groups, infos, scope, applyRules, language) };
}
