import { errorText } from "@enterpriseforms/i18n";
import type { FieldElement, FormLayout, LayoutOptionFilter } from "./layout";
import { choicesFor } from "./options";
import { splitSelection } from "./rules";
import type { GroupValueMap } from "./groups";
import type { RendererField, ValueMap } from "./validation";

/**
 * Organization catalogues in the renderer (Phase C14b WP-0 §3.4, §3.6; CLAUDE.md §4F/§4G). Pure presentation: the integration
 * layer fetches organization availability and list dependencies through the request coordinator and hands them over as a
 * `RendererCatalog`; the renderer only applies them. The server validates every submitted value against the same policies; nothing
 * here grants or withholds anything, and no stored value is ever rewritten.
 */
export interface RendererCatalog {
  /**
   * Layout v3 `optionDependency` (catalogue-dependent dropdowns): for a child field, the child option keys the organization's
   * list dependencies allow under each LOADED parent option key. A parent key that is not present is not loaded yet.
   */
  dependentChoices?: Readonly<Record<string, Readonly<Record<string, readonly string[]>>>> | undefined;
  /** Per child field, parent option keys whose allowed children are being fetched (the child waits; nothing is cleared meanwhile). */
  pendingParentKeys?: Readonly<Record<string, readonly string[]>> | undefined;
  /** Organization-disabled option keys per field (list item or field-option policy): kept on stored values, never offered anew. */
  disabledOptionKeys?: Readonly<Record<string, readonly string[]>> | undefined;
  /** The organization's list default per field, as the field's own option key (§4F precedence for new records). */
  organizationDefaults?: Readonly<Record<string, string>> | undefined;
  /** Server availability statuses of stored option values, keyed by `valueStatusKey` (the record projection's `availabilityStatus`). */
  valueStatuses?: Readonly<Record<string, string>> | undefined;
  /** Catalogue types whose availability could not be verified for this read (m3): statuses of those types are absent. */
  integrityUnverifiedTypes?: readonly string[] | undefined;
}

/** Key of one stored option value's status: the entry id (empty for the record's own values), the field key and the option key. */
export function valueStatusKey(formRecordGroupId: string | null | undefined, fieldKey: string, optionKey: string): string {
  return `${formRecordGroupId ?? ""}|${fieldKey}|${optionKey}`;
}

/** The statuses of a record projection's values (only values that carry one: stored options of fields inside the projection). */
export function valueStatusesOf(values: ReadonlyArray<{ fieldKey: string; stringValue: string; formRecordGroupId?: string | null | undefined; availabilityStatus?: string | null | undefined }>): Record<string, string> {
  const statuses: Record<string, string> = {};
  for (const value of values) {
    if (value.availabilityStatus) {
      statuses[valueStatusKey(value.formRecordGroupId, value.fieldKey, value.stringValue)] = value.availabilityStatus;
    }
  }
  return statuses;
}

/** The option-key → status map of one field cell (the record's own values when `formRecordGroupId` is null). */
export function cellStatuses(catalog: RendererCatalog | undefined, formRecordGroupId: string | null | undefined, fieldKey: string): Record<string, string> {
  const prefix = `${formRecordGroupId ?? ""}|${fieldKey}|`;
  const result: Record<string, string> = {};
  for (const [key, status] of Object.entries(catalog?.valueStatuses ?? {})) {
    if (key.startsWith(prefix)) {
      result[key.slice(prefix.length)] = status;
    }
  }
  return result;
}

function fieldElements(layout: FormLayout): FieldElement[] {
  return layout.sections.flatMap((section) => section.elements).filter((element): element is FieldElement => element.kind === "field");
}

/**
 * The layout and fields the renderer works with once the organization catalogue is applied:
 * - options the organization disabled (and stored values the server reports as `DisabledByOrganization`) are marked
 *   `organizationDisabled` and not selectable; a stored one stays visible, labelled "Disabled by organization";
 * - a stored value the server reports as `DeactivatedByDesigner` is not selectable;
 * - every `optionDependency` child gets a derived dependent filter (the layout's own `optionFilter` mechanism): a child option is
 *   allowed under exactly the loaded parent keys whose organization dependencies list it, and under every parent key still being
 *   fetched (so a pending fetch never clears a child). Published layouts are never modified; this is a per-render projection.
 */
export function applyCatalog(layout: FormLayout, fields: readonly RendererField[], catalog: RendererCatalog | undefined): { layout: FormLayout; fields: RendererField[] } {
  if (!catalog) {
    return { layout, fields: [...fields] };
  }
  const statusByOption = new Map<string, string>();
  for (const [key, status] of Object.entries(catalog.valueStatuses ?? {})) {
    const [, fieldKey = "", optionKey = ""] = key.split("|");
    if (status === "DisabledByOrganization" || status === "DeactivatedByDesigner") {
      statusByOption.set(`${fieldKey}|${optionKey}`, status);
    }
  }
  const nextFields: RendererField[] = fields.map((field) => {
    const disabled = new Set(catalog.disabledOptionKeys?.[field.fieldDefinitionId] ?? []);
    if (field.fieldDataType !== "Option" || (disabled.size === 0 && ![...statusByOption.keys()].some((key) => key.startsWith(`${field.fieldKey}|`)))) {
      return field;
    }
    return {
      ...field,
      options: field.options.map((option) => {
        const status = statusByOption.get(`${field.fieldKey}|${option.optionKey}`);
        const organizationDisabled = disabled.has(option.optionKey) || status === "DisabledByOrganization";
        const designerDeactivated = status === "DeactivatedByDesigner";
        return organizationDisabled || designerDeactivated ? { ...option, isActive: false, ...(organizationDisabled ? { organizationDisabled: true } : {}) } : option;
      }),
    };
  });
  const byId = new Map(nextFields.map((field) => [field.fieldDefinitionId, field]));
  const nextLayout: FormLayout = {
    ...layout,
    sections: layout.sections.map((section) => ({
      ...section,
      elements: section.elements.map((element) => {
        if (element.kind !== "field" || !element.optionDependency || element.optionFilter) {
          return element;
        }
        const child = byId.get(element.fieldDefinitionId);
        if (!child) {
          return element;
        }
        if (catalog.dependentChoices?.[element.fieldDefinitionId] === undefined && catalog.pendingParentKeys?.[element.fieldDefinitionId] === undefined) {
          return element; // the integration supplied nothing for this child: the server alone filters it
        }
        const loaded = catalog.dependentChoices?.[element.fieldDefinitionId] ?? {};
        const pending = catalog.pendingParentKeys?.[element.fieldDefinitionId] ?? [];
        const parentOptionKeysByOption: Record<string, string[]> = {};
        for (const option of child.options) {
          const parents = Object.entries(loaded)
            .filter(([, allowed]) => allowed.includes(option.optionKey))
            .map(([parentKey]) => parentKey);
          parentOptionKeysByOption[option.optionKey] = [...new Set([...parents, ...pending])];
        }
        const filter: LayoutOptionFilter = { parentFieldDefinitionId: element.optionDependency.parentFieldDefinitionId, parentOptionKeysByOption };
        return { ...element, optionFilter: filter };
      }),
    })),
  };
  return { layout: nextLayout, fields: nextFields };
}

/** Whether a child cell is waiting for its allowed choices (its parent's current selection is still being fetched). */
export function choicesPending(catalog: RendererCatalog | undefined, element: FieldElement, parentWire: string | undefined): boolean {
  if (!catalog || !element.optionDependency || parentWire === undefined || parentWire === "") {
    return false;
  }
  const loaded = catalog.dependentChoices?.[element.fieldDefinitionId];
  const pending = catalog.pendingParentKeys?.[element.fieldDefinitionId];
  if (loaded === undefined && pending === undefined) {
    return false;
  }
  return splitSelection(parentWire).some((key) => pending?.includes(key) === true || loaded?.[key] === undefined);
}

/**
 * The layout a parent change cascades through: a catalogue-dependent child whose choices for the parent's NEW selection are not
 * loaded yet keeps its value for now (its derived filter is dropped for this cascade only); the change is applied again once the
 * choices arrive, so a compatible child is never cleared by a fetch in flight.
 */
export function withoutUnloadedDependencies(layout: FormLayout, catalog: RendererCatalog | undefined, fields: readonly RendererField[], scopeValues: ValueMap): FormLayout {
  if (!catalog) {
    return layout;
  }
  const byId = new Map(fields.map((field) => [field.fieldDefinitionId, field]));
  return {
    ...layout,
    sections: layout.sections.map((section) => ({
      ...section,
      elements: section.elements.map((element) => {
        if (element.kind !== "field" || !element.optionDependency || !element.optionFilter) {
          return element;
        }
        const parent = byId.get(element.optionDependency.parentFieldDefinitionId);
        if (!parent || !choicesPending(catalog, element, scopeValues[parent.fieldKey] ?? "")) {
          return element;
        }
        const { optionFilter: _dropped, ...rest } = element;
        void _dropped;
        return rest;
      }),
    })),
  };
}

/** One list lookup the integration layer must make for a catalogue-dependent dropdown: the child list's items under a parent item. */
export interface DependencyRequest {
  childFieldDefinitionId: string;
  childOptionListId: string;
  parentFieldDefinitionId: string;
  parentOptionKey: string;
  parentOptionListItemId: string;
}

/**
 * The list lookups needed to show every catalogue-dependent dropdown of the layout for the current values: one per child field and
 * distinct parent option currently selected — in the record's own values and in every entry of a repeating section (a child in an
 * entry reads its parent in the same entry, or the record's own parent; m10). Deduplicated; parents without a list item are skipped.
 */
export function dependencyRequests(layout: FormLayout, fields: readonly RendererField[], values: ValueMap, groups: GroupValueMap = {}): DependencyRequest[] {
  const byId = new Map(fields.map((field) => [field.fieldDefinitionId, field]));
  const scopes: ValueMap[] = [values, ...Object.values(groups).flatMap((entries) => entries.map((entry) => ({ ...values, ...entry.values })))];
  const seen = new Set<string>();
  const requests: DependencyRequest[] = [];
  for (const element of fieldElements(layout)) {
    const dependency = element.optionDependency;
    const child = byId.get(element.fieldDefinitionId);
    const parent = dependency ? byId.get(dependency.parentFieldDefinitionId) : undefined;
    if (!dependency || !child?.optionListId || !parent) {
      continue;
    }
    for (const scope of scopes) {
      for (const parentKey of splitSelection(scope[parent.fieldKey] ?? "")) {
        const item = parent.options.find((option) => option.optionKey === parentKey)?.optionListItemId;
        const id = `${child.fieldDefinitionId}|${parentKey}`;
        if (item && !seen.has(id)) {
          seen.add(id);
          requests.push({ childFieldDefinitionId: child.fieldDefinitionId, childOptionListId: child.optionListId, parentFieldDefinitionId: parent.fieldDefinitionId, parentOptionKey: parentKey, parentOptionListItemId: item });
        }
      }
    }
  }
  return requests;
}

/** Maps a list lookup's effective item ids to the child field's own option keys (copy-on-bind: options carry their list item id). */
export function optionKeysForListItems(field: RendererField, listItemIds: readonly string[]): string[] {
  const wanted = new Set(listItemIds);
  return field.options.filter((option) => option.optionListItemId && wanted.has(option.optionListItemId)).map((option) => option.optionKey);
}

/**
 * Values a new record starts with, by the §4F precedence (AC-C14b-26): a saved value is never touched (new records have none);
 * otherwise a list-bound dropdown starts with the organization's list default when it is available (designer-active and
 * organization-enabled) and — for a dependent dropdown — allowed by the parent's starting selection; else the form's default.
 * A preselection is not stored until the record is saved, and the server validates whatever is submitted.
 */
export function catalogInitialValues(layout: FormLayout, fields: readonly RendererField[], catalog: RendererCatalog | undefined, starting: ValueMap): ValueMap {
  const applied = applyCatalog(layout, fields, catalog);
  const byId = new Map(applied.fields.map((field) => [field.fieldDefinitionId, field]));
  const values: ValueMap = { ...starting };
  for (const section of applied.layout.sections) {
    if (section.repeat) {
      continue;
    }
    for (const element of section.elements) {
      if (element.kind !== "field") {
        continue;
      }
      const field = byId.get(element.fieldDefinitionId);
      const preferred = field ? organizationDefaultFor(element, field, catalog, values, applied.fields) : undefined;
      if (field && preferred) {
        values[field.fieldKey] = preferred;
      }
    }
  }
  return values;
}

/**
 * The organization default option key of one dropdown cell when it may be preselected now, else undefined (§4F): the default must
 * be designer-active and organization-enabled, and a dependent dropdown's default must be allowed by its parent's selection.
 */
export function organizationDefaultFor(element: FieldElement, field: RendererField, catalog: RendererCatalog | undefined, scopeValues: ValueMap, fields: readonly RendererField[]): string | undefined {
  const key = catalog?.organizationDefaults?.[field.fieldDefinitionId];
  if (!key || field.fieldDataType !== "Option") {
    return undefined;
  }
  if (!choicesFor(element, field).some((choice) => choice.optionKey === key && choice.isActive)) {
    return undefined;
  }
  const filter = element.optionFilter;
  if (filter) {
    const parent = fields.find((candidate) => candidate.fieldDefinitionId === filter.parentFieldDefinitionId);
    const parentKeys = splitSelection(parent ? (scopeValues[parent.fieldKey] ?? "") : "");
    const allowedParents = filter.parentOptionKeysByOption[key];
    if (allowedParents !== undefined && !allowedParents.some((parentKey) => parentKeys.includes(parentKey))) {
      return undefined;
    }
  }
  return key;
}

/** One entry of a refusal's `unavailable_options` extension (OPT-4G1, CLAUDE.md §4G; delta review m2). */
export interface UnavailableOptionEntry {
  /** The field path in the caller's editable scope: `field_key` or `group_key[n].field_key`. */
  fieldPath: string;
  fieldOptionId: string;
  /** Always `ORGANIZATION_OPTION_DISABLED` (§4G). */
  reason: string;
  /** `DISABLED_BY_ORGANIZATION`, `DESIGNER_DEACTIVATED` or `INCOMPATIBLE_WITH_PARENT`; absent from servers before C14b. */
  cause: string | undefined;
}

/** The `unavailable_options` entries of a Problem Details body (anything else is ignored). */
export function unavailableOptionsOf(problem: unknown): UnavailableOptionEntry[] {
  const list = typeof problem === "object" && problem !== null ? (problem as { unavailable_options?: unknown }).unavailable_options : undefined;
  if (!Array.isArray(list)) {
    return [];
  }
  return list.flatMap((entry) => {
    if (typeof entry !== "object" || entry === null) {
      return [];
    }
    const item = entry as Record<string, unknown>;
    const fieldPath = typeof item.field_key === "string" ? item.field_key : undefined;
    if (!fieldPath) {
      return [];
    }
    return [{ fieldPath, fieldOptionId: typeof item.field_option_id === "string" ? item.field_option_id : "", reason: typeof item.reason === "string" ? item.reason : "ORGANIZATION_OPTION_DISABLED", cause: typeof item.cause === "string" && /^[A-Z_]{1,64}$/.test(item.cause) ? item.cause : undefined }];
  });
}

/**
 * Field-level messages for a refusal's `unavailable_options` (interface language, AC-C14b-05): one per field path, by cause
 * (`errors.reason.ORGANIZATION_OPTION_DISABLED.<CAUSE>`), else the code's own message. Only fields of the caller's editable scope
 * are ever named by the server; the stored value is never cleared here.
 */
export function unavailableOptionErrors(problem: unknown): Record<string, string> {
  const errors: Record<string, string> = {};
  for (const entry of unavailableOptionsOf(problem)) {
    const byCause = entry.cause ? errorText.lookup(`errors.reason.ORGANIZATION_OPTION_DISABLED.${entry.cause}`) : undefined;
    errors[entry.fieldPath] = byCause ?? errorText.t("errors.code.ORGANIZATION_OPTION_DISABLED");
  }
  return errors;
}
