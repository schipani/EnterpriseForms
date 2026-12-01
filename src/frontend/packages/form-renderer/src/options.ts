import { t } from "./i18n";
import { splitSelection } from "./rules";
import type { FieldElement, FormLayout, LayoutOptionFilter } from "./layout";
import type { FormTextResolver, ShownText } from "./translations";
import type { RendererField } from "./validation";

/** What option lookups need of a layout element: its published snapshot and, in a draft, its option translations. */
export type OptionSource = Pick<FieldElement, "options"> & Partial<Pick<FieldElement, "optionTranslations">>;

export interface ChoiceOption {
  optionKey: string;
  /** Stable option id when known (the snapshot entry's, or the catalog option's). */
  fieldOptionId?: string | undefined;
  /** The label shown: the snapshot (or catalog) text, or — with a text resolver — its translation by the §4F chain. */
  label: string;
  /** With a text resolver: the label with the language it is actually in (Phase C14). */
  shown?: ShownText | undefined;
  /** Selectable now (the live catalog decides: deactivation takes effect immediately). */
  isActive: boolean;
  /** Dependent dropdown: false when the parent's current selection does not allow this (stored) choice. */
  allowedByParent?: boolean | undefined;
}

/**
 * Whether a dependent dropdown's option is allowed by the parent's selected keys (mirror of FormRules.DependentOptionViolation):
 * an option without a mapping is always allowed; a mapped option needs one of its parents selected.
 */
export function allowedByParent(filter: LayoutOptionFilter, optionKey: string, parentKeys: readonly string[]): boolean {
  const allowed = filter.parentOptionKeysByOption[optionKey];
  return allowed === undefined || allowed.some((key) => parentKeys.includes(key));
}

/** The first selected key the parent's selection does not allow, or undefined. */
export function dependentViolation(filter: LayoutOptionFilter, field: Pick<RendererField, "optionSelectionMode">, wire: string, parentWire: string): string | undefined {
  const parentKeys = splitSelection(parentWire);
  const keys = field.optionSelectionMode === "Multiple" ? splitSelection(wire) : wire ? [wire] : [];
  return keys.find((key) => !allowedByParent(filter, key, parentKeys));
}

/**
 * Choices of a dependent dropdown for the parent's current selection: choices the parent does not allow are removed, except a
 * stored selection, which stays visible marked as not available so the person can see what to change (it cannot be saved).
 */
export function dependentChoicesFor(element: OptionSource & Pick<FieldElement, "optionFilter">, field: RendererField, selected: readonly string[], parentWire: string | undefined, text?: FormTextResolver): ChoiceOption[] {
  const choices = choicesFor(element, field, selected, text);
  const filter = element.optionFilter;
  if (!filter || parentWire === undefined) {
    return choices;
  }
  const parentKeys = splitSelection(parentWire);
  return choices
    .map((choice) => ({ ...choice, allowedByParent: allowedByParent(filter, choice.optionKey, parentKeys) }))
    .filter((choice) => choice.allowedByParent || selected.includes(choice.optionKey));
}

/**
 * After a parent dropdown changes, clears dependent selections that are no longer allowed, following chains (Country →
 * Province → City). Only children of a changed field are touched: a combination made invalid by a later form version is
 * left for the person to fix (the server refuses to save it), never cleared behind their back.
 */
export function cascadeDependentClears(elements: readonly FieldElement[], fields: readonly RendererField[], values: Readonly<Record<string, string>>, changedFieldKeys: readonly string[]): { values: Record<string, string>; clearedFieldKeys: string[] } {
  const byId = new Map(fields.map((field) => [field.fieldDefinitionId, field]));
  const next: Record<string, string> = { ...values };
  const cleared: string[] = [];
  const queue = [...changedFieldKeys];
  const seen = new Set<string>(queue);
  while (queue.length > 0) {
    const changedKey = queue.shift()!;
    for (const element of elements) {
      const filter = element.optionFilter;
      const parent = filter ? byId.get(filter.parentFieldDefinitionId) : undefined;
      const child = byId.get(element.fieldDefinitionId);
      if (!filter || !parent || !child || parent.fieldKey !== changedKey) {
        continue;
      }
      const wire = next[child.fieldKey] ?? "";
      if (!wire || dependentViolation(filter, child, wire, next[parent.fieldKey] ?? "") === undefined) {
        continue;
      }
      const parentKeys = splitSelection(next[parent.fieldKey] ?? "");
      // A multi-select keeps the choices that are still allowed; a single selection is cleared.
      next[child.fieldKey] = child.optionSelectionMode === "Multiple" ? splitSelection(wire).filter((key) => allowedByParent(filter, key, parentKeys)).join(",") : "";
      cleared.push(child.fieldKey);
      if (!seen.has(child.fieldKey)) {
        seen.add(child.fieldKey);
        queue.push(child.fieldKey);
      }
    }
  }
  return { values: next, clearedFieldKeys: cleared };
}

/**
 * The choices a dropdown offers, in display order. A published version carries a snapshot of its options (ids, keys,
 * labels, order): the snapshot decides which options this version offers and how they read, the live catalog decides
 * whether an option is still selectable, so relabelling or adding options needs a publish while deactivation applies
 * at once. A version without a snapshot (published before snapshots existed) falls back to the catalog. A stored
 * selection that is no longer selectable stays visible, marked, but cannot be chosen again.
 */
export function choicesFor(element: OptionSource | undefined, field: RendererField, selected: readonly string[] = [], text?: FormTextResolver): ChoiceOption[] {
  const catalog = new Map(field.options.map((option) => [option.optionKey, option]));
  const snapshot = element?.options;
  // Phase C14: with a text resolver an option label follows the §4F chain over the snapshot entry's (or the draft's)
  // translations; the option key and id stay the identity. A catalog label (no snapshot) is in the form's source language.
  const choice = (optionKey: string, fieldOptionId: string | undefined, label: string, isActive: boolean): ChoiceOption => {
    const shown = text ? text.option(element, fieldOptionId, label) : undefined;
    return { optionKey, fieldOptionId, label: shown ? shown.text : label, shown, isActive };
  };
  const base: ChoiceOption[] = snapshot
    ? [...snapshot]
        .sort((a, b) => a.sortOrder - b.sortOrder || a.optionKey.localeCompare(b.optionKey))
        .map((option) => choice(option.optionKey, option.fieldOptionId, option.label, catalog.has(option.optionKey) ? catalog.get(option.optionKey)!.isActive : option.isActive))
    : [...field.options].sort((a, b) => a.optionSortOrder - b.optionSortOrder || a.optionKey.localeCompare(b.optionKey)).map((option) => choice(option.optionKey, option.fieldOptionId, option.optionDisplayText, option.isActive));
  const known = new Set(base.map((option) => option.optionKey));
  // A stored selection the version never offered (e.g. an option added after publishing) is still shown with its catalog label.
  for (const key of selected) {
    const option = catalog.get(key);
    if (!known.has(key) && option) {
      base.push({ optionKey: key, fieldOptionId: option.fieldOptionId, label: option.optionDisplayText, shown: text ? text.source(option.optionDisplayText) : undefined, isActive: option.isActive });
    }
  }
  return base.filter((option) => option.isActive || selected.includes(option.optionKey));
}

/** One selected choice of a stored dropdown value, in display order (for language-marked rendering). */
export interface SelectionPart {
  optionKey: string;
  /** The label shown (the raw key when the option is unknown to the catalog). */
  label: string;
  shown?: ShownText | undefined;
  /** False when the option is no longer available (rendered with an interface-language notice). */
  isActive: boolean;
}

/** The selected choices of a stored dropdown value (a single key or a comma-joined multi-selection), in display order. */
export function selectionParts(element: OptionSource | undefined, field: RendererField, value: string, text?: FormTextResolver): SelectionPart[] {
  const keys = splitSelection(value);
  const choices = choicesFor(element, field, keys, text);
  const position = (key: string) => {
    const index = choices.findIndex((candidate) => candidate.optionKey === key);
    return index < 0 ? Number.MAX_SAFE_INTEGER : index;
  };
  return [...keys]
    .sort((a, b) => position(a) - position(b))
    .map((key) => {
      const choice = choices.find((candidate) => candidate.optionKey === key);
      return choice ? { optionKey: key, label: choice.label, shown: choice.shown, isActive: choice.isActive } : { optionKey: key, label: key, isActive: true };
    });
}

/** Human-readable text of a stored dropdown value (a single key or a comma-joined multi-selection). */
export function describeSelection(element: OptionSource | undefined, field: RendererField, value: string, text?: FormTextResolver): string {
  return selectionParts(element, field, value, text)
    .map((part) => (part.isActive ? part.label : `${part.label} ${t("formRenderer.choices.noLongerAvailable")}`))
    .join(", ");
}

/** The default selection for a new record: only options that are still selectable. */
export function defaultSelection(element: Pick<FieldElement, "options" | "defaultOptionKeys">, field: RendererField): string {
  const active = new Set(choicesFor(element, field).filter((choice) => choice.isActive).map((choice) => choice.optionKey));
  const order = new Map(choicesFor(element, field).map((choice, index) => [choice.optionKey, index]));
  return (element.defaultOptionKeys ?? [])
    .filter((key) => active.has(key))
    .sort((a, b) => (order.get(a) ?? 0) - (order.get(b) ?? 0))
    .join(",");
}

/**
 * Values a new record starts with: each dropdown's default selection (still selectable options only). A convenience for
 * the data-entry form — the server validates whatever is submitted and a default never overwrites a saved value.
 */
export function initialValues(layout: FormLayout, fields: readonly RendererField[]): Record<string, string> {
  const byId = new Map(fields.map((field) => [field.fieldDefinitionId, field]));
  const values: Record<string, string> = {};
  for (const section of layout.sections) {
    for (const element of section.elements) {
      if (element.kind !== "field" || !element.defaultOptionKeys?.length) {
        continue;
      }
      const field = byId.get(element.fieldDefinitionId);
      const selection = field ? defaultSelection(element, field) : "";
      if (field && selection) {
        values[field.fieldKey] = selection;
      }
    }
  }
  return values;
}
