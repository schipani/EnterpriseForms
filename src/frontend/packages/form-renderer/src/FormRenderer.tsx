import { Button, Checkbox, RequiredMarker, Select, StatusMessage, TextArea, TextInput, errorTextClass, formatNumberForInput, helpTextClass, legendClass, parseLocaleNumber, sameInvariantNumber, useFormatter, getActiveFormatter, instantToLocalDateTime, localDateTimeToInstant, zoneOffsetLabel } from "@enterpriseforms/ui";
import { useEffect, useId, useMemo, useRef, useState, type ReactNode } from "react";
import { changeInOccurrence, changeTopLevel, groupKeyFor, initialGroups, moveOccurrence, nestedSections, newOccurrence, occurrenceErrorKey, occurrenceRuleStates, occurrenceScopeValues, type GroupInfo, type GroupValueMap, type RepeatingSection } from "./groups";
import { t as tText, useText } from "./i18n";
import { languageDirection } from "@enterpriseforms/i18n";
import { InterfaceLabel, RegionLanguageContext, USER_TEXT_ATTRIBUTES, UserValue, asUiText, contentNode, interfaceAttributes, listNode, sentinel, useLanguageMarks, useRegionMarks, withFragment } from "./languageMarks";
import type { DocumentElement, FieldElement, FormLayout, LayoutElement, LayoutSection, RelatedElement } from "./layout";
import { dependentChoicesFor, partNotice, selectionParts, type CellStatuses, type ChoiceOption } from "./options";
import { applyCatalog, cellStatuses, choicesPending, withoutUnloadedDependencies, type RendererCatalog } from "./catalog";
import { breakpointForWidth, packVisibleElements, visibleColumns, type Breakpoint } from "./packer";
import type { FieldRuleState } from "./rules";
import { splitSelection } from "./rules";
import { createFormText, defaultFormDisplayLanguage, offeredFormLanguages, sourceLanguageOf, type FormTextResolver, type ShownText } from "./translations";
import { usePreferenceLanguage } from "./FormLanguageSelector";
import { readUnparsedNumber, ruleStatesFor, unparsedNumberValue, type ErrorMap, type RendererField, type ValueMap } from "./validation";
import { validationText } from "./validationCatalog";

export interface FormRendererProps {
  layout: FormLayout;
  fields: readonly RendererField[];
  values: ValueMap;
  errors?: ErrorMap | undefined;
  /**
   * Keys of `errors` whose messages are interface-language text (for example server Problem Details rendered from the interface
   * catalogs) rather than form-display-language validation messages; they are marked with the interface language (C14 §3.4).
   */
  interfaceErrorKeys?: ReadonlySet<string> | undefined;
  onChange?: ((fieldKey: string, value: string) => void) | undefined;
  /** View mode: values only, no inputs. Shows every authorized field, including those the data-entry form leaves out (Show in form). */
  readOnly?: boolean | undefined;
  /**
   * Conditional visibility / required-if apply to a complete projection. A partial (shared) view must pass false: it lacks
   * the fields a rule may read, so evaluating rules would guess — and could hint at hidden values.
   */
  applyRules?: boolean | undefined;
  /** Force a breakpoint (designer preview); otherwise measured from the container width. */
  breakpoint?: Breakpoint | undefined;
  /**
   * Phase C14 (OD-C14-15 B): the form display language. Omitted → the viewer's default for this projection (preference when the
   * form offers it, base/regional match, `en`, else the source language). Each text then follows the §4F fallback chain.
   */
  displayLanguage?: string | undefined;
  /** Slots for elements the renderer does not own: child-record lists and document collections (with the form's text resolver). */
  renderRelatedList?: ((element: RelatedElement, text: FormTextResolver) => ReactNode) | undefined;
  renderDocumentCollection?: ((element: DocumentElement, field: RendererField | undefined, text: FormTextResolver) => ReactNode) | undefined;
  /** Fields present in the layout but not authorized/known are omitted silently (projection rules). */
  idPrefix?: string | undefined;
  /**
   * Repeating sections (Phase C3): the entries per group key. When omitted the renderer keeps its own entries (designer
   * preview), starting with each section's minimum. Errors of entry fields use the server's path keys (people[2].name).
   */
  groups?: GroupValueMap | undefined;
  /** Group keys of the layout's repeating groups (from the form definition or record). Without it the group id is used as key. */
  groupInfos?: readonly GroupInfo[] | undefined;
  onGroupsChange?: ((groups: GroupValueMap) => void) | undefined;
  /**
   * Phase C14b: the organization catalogue state of this view — organization-disabled options, catalogue-dependent dropdown choices
   * (layout v3 `optionDependency`), list defaults and the server's availability statuses of stored values. Presentation only; the
   * server enforces every policy and no stored value is ever rewritten.
   */
  catalog?: RendererCatalog | undefined;
}

const gapClass = { small: "gap-2", medium: "gap-4", large: "gap-6" } as const;

export function useContainerBreakpoint<T extends HTMLElement>(forced: Breakpoint | undefined): [React.RefObject<T | null>, Breakpoint] {
  const ref = useRef<T | null>(null);
  const [measured, setMeasured] = useState<Breakpoint>("desktop");
  useEffect(() => {
    if (forced || !ref.current || typeof ResizeObserver === "undefined") {
      return;
    }
    const observer = new ResizeObserver((entries) => {
      const width = entries[0]?.contentRect.width ?? 1024;
      setMeasured(breakpointForWidth(width));
    });
    observer.observe(ref.current);
    return () => observer.disconnect();
  }, [forced]);
  return [ref, forced ?? measured];
}

/** What the inner renderers need besides the layout: texts, marks and interface text. */
interface RenderContext {
  text: FormTextResolver;
  marks: ReturnType<typeof useLanguageMarks>;
  t: ReturnType<typeof useText>;
  interfaceErrorKeys: ReadonlySet<string> | undefined;
  catalog: RendererCatalog | undefined;
  allFields: readonly RendererField[];
}

/**
 * Four-column logical grid rendered as 1/2/4 visible columns from the measured container width (CLAUDE.md §4I). Phase C14: the
 * root is the form content region — `lang` is the form display language and `dir` its direction (`rtl` for Arabic), so the
 * grid's logical column 1 sits at the inline start (the right in RTL) while the DOM order, tab order and the deterministic
 * packer are unchanged. User-entered values are isolated (`dir="auto"`, `<bdi>`) and never translated.
 */
export function FormRenderer({ layout: layoutProp, fields: fieldsProp, values, errors = {}, interfaceErrorKeys, onChange, readOnly = false, applyRules = true, breakpoint, displayLanguage, renderRelatedList, renderDocumentCollection, groups, groupInfos, onGroupsChange, catalog }: FormRendererProps) {
  // Phase C14b: the catalogue is applied per render (organization availability, derived dependent filters); never persisted.
  const applied = useMemo(() => applyCatalog(layoutProp, fieldsProp, catalog), [layoutProp, fieldsProp, catalog]);
  const layout = applied.layout;
  const fields = applied.fields;
  const [ref, active] = useContainerBreakpoint<HTMLDivElement>(breakpoint);
  const preference = usePreferenceLanguage();
  const language = displayLanguage ?? defaultFormDisplayLanguage(offeredFormLanguages(layout, fields), preference, sourceLanguageOf(layout));
  const text = useMemo(() => createFormText(layout, language), [layout, language]);
  const marks = useLanguageMarks(text.region.lang);
  const t = useText();
  const context: RenderContext = { text, marks, t, interfaceErrorKeys, catalog, allFields: fields };
  const byId = new Map(fields.map((field) => [field.fieldDefinitionId, field]));
  const columns = visibleColumns(active);
  const states = ruleStatesFor(layout, fields, values, applyRules);
  const infos: GroupInfo[] = groupInfos ? [...groupInfos] : layout.sections.flatMap((section) => (section.repeat ? [{ groupDefinitionId: section.repeat.groupDefinitionId, groupKey: section.repeat.groupDefinitionId }] : []));
  const [localGroups, setLocalGroups] = useState<GroupValueMap>(() => initialGroups(layout, fields, infos));
  const currentGroups = groups ?? localGroups;
  const setGroups = (next: GroupValueMap) => (onGroupsChange ? onGroupsChange(next) : setLocalGroups(next));
  // The live region is interface text (interface language); field labels inside it keep their own language (m7).
  const [announcement, setAnnouncement] = useState<ReactNode>("");
  const labelOf = (key: string): ReactNode => {
    const field = fields.find((candidate) => candidate.fieldKey === key.replace(/^.*\]\./, ""));
    const entry = /^.*\[(\d+)\]\./.exec(key);
    if (!field) {
      return <bdi>{key}</bdi>;
    }
    const label = contentNode(text.fieldLabel(field.fieldDefinitionId, field.fieldDisplayName), marks.interfaceLanguage);
    return entry ? withFragment(t("formRenderer.entries.entryOf", { label: sentinel(), number: entry[1]! }), label) : label;
  };
  const announceCleared = (cleared: readonly string[]) => {
    if (cleared.length > 0) {
      setAnnouncement(withFragment(t("formRenderer.choices.cleared", { fields: sentinel() }), listNode(cleared.map(labelOf), marks.interfaceLanguage)));
    }
  };

  const changeTop = (fieldKey: string, value: string) => {
    const result = changeTopLevel(withoutUnloadedDependencies(layout, catalog, fields, { ...values, [fieldKey]: value }), fields, values, currentGroups, infos, fieldKey, value);
    onChange?.(fieldKey, value);
    for (const cleared of result.clearedFieldKeys.filter((key) => !key.includes("["))) {
      onChange?.(cleared, "");
    }
    if (result.groups !== currentGroups && result.clearedFieldKeys.some((key) => key.includes("["))) {
      setGroups(result.groups);
    }
    announceCleared(result.clearedFieldKeys);
    queueRecheck({ fieldKey, entry: null }, { ...values, [fieldKey]: value });
  };

  // Phase C14b: a parent dropdown changed while its dependent children's choices are still being fetched. Nothing is cleared
  // meanwhile; once the choices arrive the same change is applied again, so an incompatible child is cleared then (never a stored
  // historical pair: only parents the person changed are rechecked).
  const [rechecks, setRechecks] = useState<Recheck[]>([]);
  const parentPending = (fieldKey: string, scopeValues: ValueMap) => {
    const parent = fields.find((field) => field.fieldKey === fieldKey);
    return parent !== undefined && layout.sections.some((section) => section.elements.some((element) => element.kind === "field" && element.optionDependency?.parentFieldDefinitionId === parent.fieldDefinitionId && choicesPending(catalog, element, scopeValues[fieldKey] ?? "")));
  };
  // An entry is found again by its stable client key: entries removed or reordered while choices load are never confused (N-14).
  const entryOf = (entry: NonNullable<Recheck["entry"]>) => {
    const entries = currentGroups[entry.groupKey] ?? [];
    const index = entries.findIndex((candidate) => candidate.clientKey === entry.clientKey);
    return index < 0 ? undefined : { index, state: entries[index]! };
  };
  const scopeOf = (recheck: Recheck): ValueMap => {
    if (!recheck.entry) {
      return values;
    }
    const found = entryOf(recheck.entry);
    return found ? occurrenceScopeValues(values, found.state) : values;
  };
  function queueRecheck(recheck: Recheck, scope: ValueMap) {
    if (catalog && parentPending(recheck.fieldKey, scope)) {
      setRechecks((current) => [...current, recheck]);
    }
  }
  useEffect(() => {
    if (rechecks.length === 0) {
      return;
    }
    const resolved = rechecks.filter((recheck) => !parentPending(recheck.fieldKey, scopeOf(recheck)));
    if (resolved.length === 0) {
      return;
    }
    setRechecks((current) => current.filter((recheck) => !resolved.includes(recheck)));
    for (const recheck of resolved) {
      if (recheck.entry) {
        const section = layout.sections.find((candidate) => candidate.repeat && (groupKeyFor(infos, candidate.repeat.groupDefinitionId) ?? candidate.repeat.groupDefinitionId) === recheck.entry!.groupKey);
        const found = entryOf(recheck.entry);
        // A removed entry is simply dropped: nothing to check.
        if (section && found) {
          const result = changeInOccurrence(layout, section, fields, values, currentGroups, recheck.entry.groupKey, found.index, recheck.fieldKey, found.state.values[recheck.fieldKey] ?? "");
          setGroups(result.groups);
          announceCleared(result.clearedFieldKeys);
        }
      } else {
        const result = changeTopLevel(layout, fields, values, currentGroups, infos, recheck.fieldKey, values[recheck.fieldKey] ?? "");
        for (const cleared of result.clearedFieldKeys.filter((key) => !key.includes("["))) {
          onChange?.(cleared, "");
        }
        if (result.groups !== currentGroups && result.clearedFieldKeys.some((key) => key.includes("["))) {
          setGroups(result.groups);
        }
        announceCleared(result.clearedFieldKeys);
      }
    }
  }, [catalog, rechecks]);

  return (
    <RegionLanguageContext.Provider value={text.region.lang}>
    <div ref={ref} className="flex flex-col gap-6" data-breakpoint={active} lang={text.region.lang} dir={text.region.dir} data-form-language={text.region.lang}>
      <p className="sr-only" aria-live="polite" role="status" lang={marks.interfaceLanguage} dir="ltr">
        {announcement}
      </p>
      {catalog?.integrityUnverifiedTypes && catalog.integrityUnverifiedTypes.length > 0 ? (
        <div lang={marks.interfaceLanguage} dir={languageDirection(marks.interfaceLanguage)} data-catalog-unverified>
          <StatusMessage tone="warning" announce={false}>
            {t("formRenderer.catalog.unverified")}
          </StatusMessage>
        </div>
      ) : null}
      {layout.sections.map((section) => {
        if (section.repeat?.parentGroupDefinitionId) {
          // Phase C16: a nested repeating section is drawn inside each entry of its parent section.
          return null;
        }
        if (section.repeat) {
          const groupKey = groupKeyFor(infos, section.repeat.groupDefinitionId) ?? section.repeat.groupDefinitionId;
          return (
            <RepeatingSectionView
              key={section.sectionKey}
              layout={layout}
              section={section as RepeatingSection}
              groupKey={groupKey}
              fields={fields}
              byId={byId}
              values={values}
              entries={currentGroups[groupKey] ?? []}
              errors={errors}
              readOnly={readOnly}
              applyRules={applyRules}
              active={active}
              columns={columns}
              context={context}
              onEntriesChange={(entries, message) => {
                setGroups({ ...currentGroups, [groupKey]: entries });
                if (message) {
                  setAnnouncement(message);
                }
              }}
              onFieldChange={(index, fieldKey, value) => {
                const scope = occurrenceScopeValues(values, { ...(currentGroups[groupKey]?.[index] ?? { formRecordGroupId: null, clientKey: "", values: {} }), values: { ...(currentGroups[groupKey]?.[index]?.values ?? {}), [fieldKey]: value } });
                const provisional = withoutUnloadedDependencies(layout, catalog, fields, scope);
                const provisionalSection = provisional.sections.find((candidate) => candidate.sectionKey === section.sectionKey) ?? section;
                const result = changeInOccurrence(provisional, provisionalSection, fields, values, currentGroups, groupKey, index, fieldKey, value);
                setGroups(result.groups);
                announceCleared(result.clearedFieldKeys);
                const entry = result.groups[groupKey]?.[index];
                if (entry) {
                  queueRecheck({ fieldKey, entry: { groupKey, clientKey: entry.clientKey } }, occurrenceScopeValues(values, entry));
                }
              }}
              renderRelatedList={renderRelatedList}
              renderDocumentCollection={renderDocumentCollection}
              infos={infos}
              pathPrefix=""
            />
          );
        }
        // Not drawn: unauthorized/unknown fields, fields a rule hides, and — in the data-entry form only — fields the
        // designer chose not to show. "Show in form" is presentation, never security. FD-01: on desktop a hidden field with an
        // explicit column keeps its (empty) cell so nothing around it moves; unknown fields never reserve a cell.
        const visible = visibleElements(section, byId, states, readOnly);
        if (visible.length === 0 && section.elements.length > 0) {
          return null;
        }
        const cells = sectionCells(section, byId, states, readOnly, active);
        const description = text.sectionDescription(section);
        return (
          <fieldset key={section.sectionKey} className="min-w-0 rounded-panel border border-line bg-surface p-5">
            <legend className="px-1 text-lg font-semibold">{marks.content(text.sectionTitle(section)) ?? section.sectionKey}</legend>
            {description ? <p className="mb-3 text-sm text-muted">{marks.content(description)}</p> : null}
            <div className={`grid ${gapClass[section.layout?.columnGap ?? "medium"]}`} style={{ gridTemplateColumns: `repeat(${columns}, minmax(0, 1fr))` }} data-breakpoint={active}>
              {cells.map((cell) => (
                <div key={elementKey(cell.element)} className="min-w-0" style={{ gridColumn: `${cell.column} / span ${cell.span}`, gridRow: cell.row }} data-field-key={fieldKeyOfCell(cell.element, byId)}>
                  {renderElement(cell.element, byId, values, values, (key) => errorFor(errors, key, key, context), changeTop, readOnly, states, renderRelatedList, renderDocumentCollection, context, null)}
                </div>
              ))}
            </div>
          </fieldset>
        );
      })}
    </div>
    </RegionLanguageContext.Provider>
  );
}

/** An error message as a node: interface-language errors (server) are marked with the interface language, validation messages inherit the region's. */
function errorFor(errors: ErrorMap, errorKey: string, interfaceKey: string, context: RenderContext): ReactNode | undefined {
  const message = errors[errorKey];
  if (message === undefined) {
    return undefined;
  }
  return context.interfaceErrorKeys?.has(interfaceKey) || context.interfaceErrorKeys?.has(errorKey) ? asUiText(context.marks.ui(message)) : message;
}

function visibleElements(section: LayoutSection, byId: Map<string, RendererField>, states: ReadonlyMap<string, FieldRuleState>, readOnly: boolean): LayoutElement[] {
  return section.elements.filter((element) => isKnown(element, byId) && isShown(element, states, readOnly));
}

/** A field element the viewer has no definition for (unauthorized or unknown) is never drawn and never reserves a cell. */
function isKnown(element: LayoutElement, byId: Map<string, RendererField>): boolean {
  return element.kind !== "field" || byId.has(element.fieldDefinitionId);
}

function isShown(element: LayoutElement, states: ReadonlyMap<string, FieldRuleState>, readOnly: boolean): boolean {
  if (element.kind !== "field") {
    return true;
  }
  if (states.get(element.fieldDefinitionId)?.visible === false) {
    return false;
  }
  return readOnly || element.showInForm !== false;
}

/** The section's drawn cells through the one canonical packer (shared with the designer canvas and Preview). */
function sectionCells(section: LayoutSection, byId: Map<string, RendererField>, states: ReadonlyMap<string, FieldRuleState>, readOnly: boolean, breakpoint: Breakpoint) {
  return packVisibleElements(section.elements.filter((element) => isKnown(element, byId)), breakpoint, (element) => isShown(element, states, readOnly));
}

/**
 * A section that allows multiple entries: an ordered list of entries, each a labelled group with its own fields, rules and
 * errors. Add / move / remove follow the section's settings and bounds; the server enforces the same rules.
 */
function RepeatingSectionView({
  layout,
  section,
  groupKey,
  fields,
  byId,
  values,
  entries,
  errors,
  readOnly,
  applyRules,
  active,
  columns,
  context,
  onEntriesChange,
  onFieldChange,
  renderRelatedList,
  renderDocumentCollection,
  infos,
  pathPrefix,
}: {
  layout: FormLayout;
  section: RepeatingSection;
  groupKey: string;
  fields: readonly RendererField[];
  byId: Map<string, RendererField>;
  values: ValueMap;
  entries: GroupValueMap[string];
  errors: ErrorMap;
  readOnly: boolean;
  applyRules: boolean;
  active: Breakpoint;
  columns: number;
  context: RenderContext;
  onEntriesChange: (entries: GroupValueMap[string], announcement?: ReactNode) => void;
  onFieldChange: (index: number, fieldKey: string, value: string) => void;
  renderRelatedList: FormRendererProps["renderRelatedList"];
  renderDocumentCollection: FormRendererProps["renderDocumentCollection"];
  /** Group keys of the form (Phase C16: nested sections find their entries under their own key). */
  infos: readonly GroupInfo[];
  /** Phase C16: the error-key path of the parent entry (`people[1].`), empty for a record-level section. */
  pathPrefix: string;
}) {
  const { repeat } = section;
  const nested = nestedSections(layout, repeat.groupDefinitionId);
  const entryPath = (index: number) => `${pathPrefix}${groupKey}[${index + 1}].`;
  const { text, marks, t } = context;
  const shownTitle: ShownText = text.sectionTitle(section) ?? text.source(section.sectionKey);
  const headingId = useId();
  const focusKey = useRef<string | null>(null);
  const entryRefs = useRef(new Map<string, HTMLElement>());
  useEffect(() => {
    if (focusKey.current) {
      entryRefs.current.get(focusKey.current)?.focus();
      focusKey.current = null;
    }
  });
  const canAdd = !readOnly && repeat.allowAdd && entries.length < repeat.maxOccurrences;
  const canRemove = !readOnly && repeat.allowRemove && entries.length > repeat.minOccurrences;
  const canReorder = !readOnly && repeat.allowReorder && entries.length > 1;
  const sectionError = errorFor(errors, pathPrefix + groupKey, groupKey, context);
  const description = text.sectionDescription(section);
  const count = { current: entries.length, count: repeat.maxOccurrences };
  // Accessible names are interface text with the section title embedded in its own language (M1): hidden labelling elements.
  const ui = marks.interfaceLanguage;
  const uiAttributes = interfaceAttributes(ui, text.region.lang);
  const said = (message: string) => withFragment(message, contentNode(shownTitle, ui));
  return (
    <fieldset className="min-w-0 rounded-panel border border-line bg-surface p-5" data-repeating-section={groupKey} data-nesting-path={pathPrefix || undefined} aria-describedby={sectionError ? `${headingId}-error` : undefined}>
      <legend className="px-1 text-lg font-semibold">{marks.content(shownTitle)}</legend>
      {description ? <p className="mb-3 text-sm text-muted">{marks.content(description)}</p> : null}
      {!readOnly ? <p className="mb-3 text-sm text-muted">{marks.ui(repeat.minOccurrences > 0 ? t("formRenderer.entries.countWithMinimum", { ...count, minimum: repeat.minOccurrences }) : t("formRenderer.entries.countPlain", count))}</p> : null}
      {sectionError ? (
        <p id={`${headingId}-error`} role="alert" className={`mb-3 ${errorTextClass}`}>
          {sectionError}
        </p>
      ) : null}
      {entries.length === 0 ? <p className="mb-3 text-sm text-muted">{marks.ui(readOnly ? t("formRenderer.entries.none") : t("formRenderer.entries.noneYet"))}</p> : null}
      <InterfaceLabel id={`${headingId}-list`} message={t("formRenderer.entries.listLabel", { title: sentinel() })} fragment={shownTitle} interfaceLanguage={ui} />
      <ol className="m-0 flex list-none flex-col gap-3 p-0" aria-labelledby={`${headingId}-list`}>
        {entries.map((entry, index) => {
          const scopeValues = occurrenceScopeValues(values, entry);
          const states = occurrenceRuleStates(layout, section, fields, values, entry, applyRules);
          const cells = sectionCells(section, byId, states, readOnly, active);
          const number = index + 1;
          return (
            <li key={entry.clientKey}>
              <section
                ref={(node) => {
                  if (node) {
                    entryRefs.current.set(entry.clientKey, node);
                  } else {
                    entryRefs.current.delete(entry.clientKey);
                  }
                }}
                tabIndex={-1}
                aria-labelledby={`${headingId}-${entry.clientKey}-position`}
                data-entry-index={number}
                className="rounded-control border border-line p-3 focus:outline focus:outline-2 focus:outline-offset-2"
              >
                <InterfaceLabel id={`${headingId}-${entry.clientKey}-position`} message={t("formRenderer.entries.position", { title: sentinel(), number, total: entries.length })} fragment={shownTitle} interfaceLanguage={ui} />
                <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
                  <h3 className="m-0 text-base font-semibold">{marks.uiWith(t("formRenderer.entries.heading", { title: sentinel(), number }), shownTitle)}</h3>
                  {!readOnly ? (
                    <div className="flex flex-wrap gap-2">
                      {canReorder ? (
                        <>
                          <InterfaceLabel id={`${headingId}-${entry.clientKey}-up`} message={t("formRenderer.entries.moveUpLabel", { title: sentinel(), number })} fragment={shownTitle} interfaceLanguage={ui} />
                          <Button size="sm" variant="ghost" {...uiAttributes} disabled={index === 0} aria-labelledby={`${headingId}-${entry.clientKey}-up`} onClick={() => onEntriesChange(moveOccurrence(entries, index, -1), said(t("formRenderer.entries.moved", { title: sentinel(), number, position: index })))}>
                            {t("formRenderer.entries.moveUp")}
                          </Button>
                          <InterfaceLabel id={`${headingId}-${entry.clientKey}-down`} message={t("formRenderer.entries.moveDownLabel", { title: sentinel(), number })} fragment={shownTitle} interfaceLanguage={ui} />
                          <Button size="sm" variant="ghost" {...uiAttributes} disabled={index === entries.length - 1} aria-labelledby={`${headingId}-${entry.clientKey}-down`} onClick={() => onEntriesChange(moveOccurrence(entries, index, 1), said(t("formRenderer.entries.moved", { title: sentinel(), number, position: index + 2 })))}>
                            {t("formRenderer.entries.moveDown")}
                          </Button>
                        </>
                      ) : null}
                      {canRemove ? (
                        <>
                          <InterfaceLabel id={`${headingId}-${entry.clientKey}-remove`} message={t("formRenderer.entries.removeLabel", { title: sentinel(), number })} fragment={shownTitle} interfaceLanguage={ui} />
                          <Button size="sm" variant="secondary" {...uiAttributes} aria-labelledby={`${headingId}-${entry.clientKey}-remove`} onClick={() => onEntriesChange(entries.filter((_, i) => i !== index), said(t("formRenderer.entries.removed", { title: sentinel(), number, count: entries.length - 1 })))}>
                            {t("formRenderer.entries.remove")}
                          </Button>
                        </>
                      ) : null}
                    </div>
                  ) : null}
                </div>
                <div className={`grid ${gapClass[section.layout?.columnGap ?? "medium"]}`} style={{ gridTemplateColumns: `repeat(${columns}, minmax(0, 1fr))` }} data-breakpoint={active}>
                  {cells.map((cell) => (
                    <div key={elementKey(cell.element)} className="min-w-0" style={{ gridColumn: `${cell.column} / span ${cell.span}`, gridRow: cell.row }} data-field-key={entryFieldKeyOfCell(cell.element, byId, groupKey, index, pathPrefix)}>
                      {renderElement(cell.element, byId, scopeValues, entry.values, (key) => errorFor(errors, pathPrefix + occurrenceErrorKey(groupKey, index, key), key, context), (key, value) => onFieldChange(index, key, value), readOnly, states, renderRelatedList, renderDocumentCollection, context, entry.formRecordGroupId)}
                    </div>
                  ))}
                </div>
                {nested.map((child) => {
                  const childKey = groupKeyFor(infos, child.repeat.groupDefinitionId) ?? child.repeat.groupDefinitionId;
                  const children = entry.children ?? {};
                  const setChildren = (next: GroupValueMap, message?: ReactNode) => onEntriesChange(entries.map((candidate, i) => (i === index ? { ...candidate, children: next } : candidate)), message);
                  return (
                    <div key={child.sectionKey} className="mt-3">
                      <RepeatingSectionView
                        layout={layout}
                        section={child}
                        groupKey={childKey}
                        fields={fields}
                        byId={byId}
                        values={scopeValues}
                        entries={children[childKey] ?? []}
                        errors={errors}
                        readOnly={readOnly}
                        applyRules={applyRules}
                        active={active}
                        columns={columns}
                        context={context}
                        onEntriesChange={(childEntries, message) => setChildren({ ...children, [childKey]: childEntries }, message)}
                        onFieldChange={(childIndex, fieldKey, value) => setChildren(changeInOccurrence(layout, child, fields, scopeValues, children, childKey, childIndex, fieldKey, value).groups)}
                        renderRelatedList={renderRelatedList}
                        renderDocumentCollection={renderDocumentCollection}
                        infos={infos}
                        pathPrefix={entryPath(index)}
                      />
                    </div>
                  );
                })}
              </section>
            </li>
          );
        })}
      </ol>
      {canAdd ? (
        <div className="mt-3">
          <Button
            variant="secondary"
            onClick={() => {
              const entry = newOccurrence(section, fields, context.catalog, values, layout, infos);
              focusKey.current = entry.clientKey;
              onEntriesChange([...entries, entry], said(t("formRenderer.entries.added", { title: sentinel(), number: entries.length + 1 })));
            }}
          >
            {marks.uiWith(t("formRenderer.entries.add", { title: sentinel() }), shownTitle)}
          </Button>
        </div>
      ) : null}
    </fieldset>
  );
}

function elementKey(element: LayoutElement): string {
  return element.kind === "relatedFormList" ? `rel:${element.formRelationshipDefinitionId}` : `${element.kind}:${element.fieldDefinitionId}`;
}

function renderElement(
  element: LayoutElement,
  byId: Map<string, RendererField>,
  scopeValues: ValueMap,
  ownValues: ValueMap,
  errorOf: (fieldKey: string) => ReactNode | undefined,
  onChange: FormRendererProps["onChange"],
  readOnly: boolean,
  states: ReturnType<typeof ruleStatesFor>,
  renderRelatedList: FormRendererProps["renderRelatedList"],
  renderDocumentCollection: FormRendererProps["renderDocumentCollection"],
  context: RenderContext,
  groupId: string | null,
): ReactNode {
  const { text, marks, t } = context;
  if (element.kind === "relatedFormList") {
    if (renderRelatedList) {
      return renderRelatedList(element, text);
    }
    const label = text.label(element);
    return <p className="text-sm text-muted">{label ? marks.uiWith(t("formRenderer.field.relatedUnavailable", { label: sentinel() }), label) : marks.ui(t("formRenderer.field.relatedUnavailable", { label: t("formRenderer.field.relatedFallback") }))}</p>;
  }
  if (element.kind === "documentCollection") {
    if (renderDocumentCollection) {
      return renderDocumentCollection(element, byId.get(element.fieldDefinitionId), text);
    }
    const label = text.label(element, byId.get(element.fieldDefinitionId)?.fieldDisplayName);
    return <p className="text-sm text-muted">{label ? marks.uiWith(t("formRenderer.field.relatedUnavailable", { label: sentinel() }), label) : marks.ui(t("formRenderer.field.relatedUnavailable", { label: t("formRenderer.field.documentsFallback") }))}</p>;
  }
  const field = byId.get(element.fieldDefinitionId);
  if (!field) {
    return null;
  }
  const parent = element.optionFilter ? byId.get(element.optionFilter.parentFieldDefinitionId) : undefined;
  const statuses = context.catalog ? cellStatuses(context.catalog, groupId, field.fieldKey) : undefined;
  const parentWire = parent ? (scopeValues[parent.fieldKey] ?? "") : undefined;
  return (
    <FieldControl
      statuses={statuses && Object.keys(statuses).length > 0 ? statuses : undefined}
      loadingChoices={choicesPending(context.catalog, element, parentWire)}
      element={element}
      field={field}
      value={ownValues[field.fieldKey] ?? ""}
      error={errorOf(field.fieldKey)}
      onChange={(value) => onChange?.(field.fieldKey, value)}
      readOnly={readOnly}
      required={states.get(element.fieldDefinitionId)?.required ?? element.required}
      parentValue={parent ? (scopeValues[parent.fieldKey] ?? "") : undefined}
      parentLabel={parent ? text.fieldLabel(parent.fieldDefinitionId, parent.fieldDisplayName).text : undefined}
      parentShown={parent ? text.fieldLabel(parent.fieldDefinitionId, parent.fieldDisplayName) : undefined}
      text={text}
    />
  );
}

/** A resolver over just the element (source texts only) for a FieldControl used outside a FormRenderer. */
const SOURCE_ONLY_LAYOUT: FormLayout = { layoutSchemaVersion: 3, sourceLanguage: "en", title: "", sections: [{ sectionKey: "main", gridColumns: 4, elements: [] }] };

export function FieldControl({
  element,
  field,
  value,
  error,
  onChange,
  readOnly,
  required,
  parentValue,
  parentLabel,
  parentShown,
  text: givenText,
  statuses,
  loadingChoices,
}: {
  element: FieldElement;
  field: RendererField;
  value: string;
  error: ReactNode | undefined;
  onChange: (value: string) => void;
  readOnly: boolean;
  required?: boolean | undefined;
  parentValue?: string | undefined;
  parentLabel?: string | undefined;
  /** The parent dropdown's label with its language (C14); `parentLabel` alone is treated as region-language text. */
  parentShown?: ShownText | undefined;
  /** The form's text resolver (C14); omitted outside a FormRenderer: the element's source texts are shown. */
  text?: FormTextResolver | undefined;
  /** Phase C14b: the server's availability statuses of this cell's stored options (option key → status). */
  statuses?: CellStatuses | undefined;
  /** Phase C14b: the dependent choices for the parent's current selection are being fetched. */
  loadingChoices?: boolean | undefined;
}) {
  const text = givenText ?? createFormText(SOURCE_ONLY_LAYOUT, "en");
  const marks = useLanguageMarks(text.region.lang);
  const t = useText();
  const shownLabel = text.label(element, field.fieldDisplayName) ?? text.source(field.fieldDisplayName);
  const shownHelp = text.helpText(element);
  const shownPlaceholder = text.placeholder(element);
  const parent: ShownText | undefined = parentShown ?? (parentLabel !== undefined ? { text: parentLabel, lang: text.region.lang, dir: text.region.dir, fallback: false } : undefined);
  const label = asUiText(marks.content(shownLabel));
  const helpText = shownHelp ? asUiText(marks.content(shownHelp)) : undefined;
  const encrypted = field.applicationEncrypted === true;
  const isRequired = required ?? element.required;
  // The encryption notice sits below the control (a status of the stored value), separate from the designer's help text above it.
  const note = encrypted ? asUiText(marks.ui(t("formRenderer.field.encryptedNote"))) : undefined;
  const common = { label, helpText, note, error, required: isRequired, disabled: readOnly } as const;
  // A placeholder is an attribute (it cannot carry its own lang); the text shown follows the §4F chain.
  const placeholder = shownPlaceholder?.text || undefined;
  if (readOnly) {
    return <ReadOnlyValue label={marks.content(shownLabel)} value={valueNode(field, value, element, text, marks, t, statuses)} helpText={shownHelp ? marks.content(shownHelp) : undefined} encrypted={encrypted} />;
  }
  if (element.readOnly) {
    // The designer made this field read-only: the value is shown but cannot be edited, and the server refuses any change.
    return <ReadOnlyValue label={marks.content(shownLabel)} value={valueNode(field, value, element, text, marks, t, statuses)} helpText={shownHelp ? marks.content(shownHelp) : undefined} encrypted={encrypted} locked />;
  }
  switch (field.fieldDataType) {
    case "String":
      // User-entered text: language unknown (lang=""), its own direction (dir="auto"), never translated (M2).
      return element.control === "textarea" ? (
        <TextArea {...common} {...USER_TEXT_ATTRIBUTES} value={value} placeholder={placeholder} maxLength={element.validation?.maxLength ?? 4000} onChange={(event) => onChange(event.target.value)} />
      ) : (
        <TextInput {...common} {...USER_TEXT_ATTRIBUTES} type="text" value={value} placeholder={placeholder} maxLength={element.validation?.maxLength ?? 4000} autoComplete="off" onChange={(event) => onChange(event.target.value)} />
      );
    case "Integer":
    case "Decimal":
      // Phase C14b (§11 #44): typed in the effective number preset, strictly; the wire value stays invariant.
      return <NumberControl common={common} kind={field.fieldDataType} placeholder={placeholder} value={value} onChange={onChange} />;
    case "Date":
      return <TextInput {...common} type="date" value={value} min={element.validation?.minDate} max={element.validation?.maxDate} onChange={(event) => onChange(event.target.value)} />;
    case "DateTime":
      // The control edits wall-clock time in the user's effective time zone; the value sent and stored is the UTC instant.
      return <DateTimeControl common={common} value={value} onChange={onChange} language={text.displayLanguage} marks={marks} />;
    case "Guid":
      return <TextInput {...common} lang="" dir="ltr" type="text" inputMode="text" autoComplete="off" spellCheck={false} placeholder="0199a2b3-c4d5-7e6f-8123-456789abcdef" value={value} maxLength={36} onChange={(event) => onChange(event.target.value.trim().toLowerCase())} />;
    case "Boolean":
      return <Checkbox label={label} helpText={helpText || note ? asUiText(<>{helpText ? marks.content(shownHelp) : null}{helpText && note ? " " : null}{note ? marks.ui(t("formRenderer.field.encryptedNote")) : null}</>) : undefined} error={error} required={isRequired} disabled={readOnly} checked={value === "true"} onCheckedChange={(checked) => onChange(checked ? "true" : "false")} />;
    case "Option":
      return field.optionSelectionMode === "Multiple" ? (
        <MultiSelectControl element={element} field={field} value={value} label={marks.content(shownLabel)} helpText={shownHelp ? marks.content(shownHelp) : undefined} note={note} error={error} required={isRequired} onChange={onChange} parentValue={parentValue} parent={parent} text={text} marks={marks} statuses={statuses} loadingChoices={loadingChoices} />
      ) : (
        <SingleSelectControl element={element} field={field} value={value} common={common} shownLabel={shownLabel} onChange={onChange} parentValue={parentValue} parent={parent} text={text} marks={marks} statuses={statuses} loadingChoices={loadingChoices} />
      );
    default:
      return null;
  }
}

type Marks = ReturnType<typeof useLanguageMarks>;

/** Label of a choice (a node): the option text in its language, plus an interface-language notice when it is not selectable. */
function choiceNode(choice: ChoiceOption, parent: ShownText | undefined, marks: Marks, t: ReturnType<typeof useText>): ReactNode {
  const shownLabel = choice.shown ? marks.content(choice.shown) : choice.label;
  if (!choice.isActive) {
    return (
      <>
        {shownLabel} {marks.ui(unavailableNotice(choice, t))}
      </>
    );
  }
  if (choice.allowedByParent === false) {
    return (
      <>
        {shownLabel} {parent ? marks.uiWith(t("formRenderer.choices.notAvailableFor", { parent: sentinel() }), parent) : marks.ui(t("formRenderer.choices.notAvailableForValue"))}
      </>
    );
  }
  return shownLabel;
}

/**
 * A dropdown option for the shared Select (R-PW-3). The open list renders in a portal outside the form region, so nothing may be
 * inherited: every option carries the language it is actually in (`lang`/`dir` on its item), and an interface-language notice
 * ("no longer available") inside it carries the interface language. The label node is marked relative to the option's own
 * language; inside the closed trigger (within the form region) a fallback option text is additionally marked by its own span.
 */
function portalOption(choice: ChoiceOption, parent: ShownText | undefined, region: { lang: string; dir: "ltr" | "rtl" }, interfaceLanguage: string, t: ReturnType<typeof useText>): { label: ReactNode; textValue: string; lang: string; dir: "ltr" | "rtl" } {
  const lang = choice.shown?.lang ?? region.lang;
  const dir = choice.shown?.dir ?? region.dir;
  const own = choice.shown && choice.shown.lang !== region.lang ? contentNode(choice.shown, region.lang) : choice.label;
  let notice: ReactNode = null;
  let noticeText = "";
  if (!choice.isActive) {
    noticeText = unavailableNotice(choice, t);
    // Always marked: the Radix trigger shows the item's text without the item's lang (m1).
    notice = <span lang={interfaceLanguage} dir={languageDirection(interfaceLanguage)}>{noticeText}</span>;
  } else if (choice.allowedByParent === false) {
    noticeText = parent ? t("formRenderer.choices.notAvailableFor", { parent: parent.text }) : t("formRenderer.choices.notAvailableForValue");
    const message = parent ? withFragment(t("formRenderer.choices.notAvailableFor", { parent: sentinel() }), contentNode(parent, interfaceLanguage)) : noticeText;
    notice = <span lang={interfaceLanguage} dir={languageDirection(interfaceLanguage)}>{message}</span>;
  }
  return {
    label: notice === null ? own : (
      <>
        {own} {notice}
      </>
    ),
    textValue: noticeText ? `${choice.label} ${noticeText}` : choice.label,
    lang,
    dir,
  };
}

/** The interface-language notice of a choice that cannot be chosen, by its reason (Phase C14b). */
function unavailableNotice(choice: ChoiceOption, t: ReturnType<typeof useText>): string {
  return choice.unavailableReason === "DisabledByOrganization" ? t("formRenderer.choices.disabledByOrganization") : t("formRenderer.choices.noLongerAvailable");
}

/** Whether a choice label needs a node (another language, or an interface-language notice) rather than plain region text. */
function needsMarking(choice: ChoiceOption, regionLanguage: string): boolean {
  return !choice.isActive || choice.allowedByParent === false || (choice.shown !== undefined && choice.shown.lang !== regionLanguage);
}

function SingleSelectControl({ element, field, value, common, shownLabel, onChange, parentValue, parent, text, marks, statuses, loadingChoices }: { element: FieldElement; field: RendererField; value: string; common: Omit<React.ComponentProps<typeof Select>, "value" | "onValueChange" | "options">; shownLabel: ShownText; onChange: (value: string) => void; parentValue: string | undefined; parent: ShownText | undefined; text: FormTextResolver; marks: Marks; statuses?: CellStatuses | undefined; loadingChoices?: boolean | undefined }) {
  const t = useText();
  const choices = dependentChoicesFor(element, field, value ? [value] : [], parentValue, text, statuses);
  const dependentHint = parentValue !== undefined && parentValue === "" && element.optionFilter ? (parent ? marks.uiWith(t("formRenderer.choices.dependOn", { parent: sentinel() }), parent) : marks.ui(t("formRenderer.choices.dependOnAnother"))) : null;
  const selected = value ? choices.find((choice) => choice.optionKey === value) : undefined;
  const historical = selected !== undefined && (!selected.isActive || selected.allowedByParent === false);
  const hint = loadingChoices ? marks.ui(t("formRenderer.choices.loading")) : historical ? marks.ui(t("formRenderer.choices.historicalInstruction")) : dependentHint;
  const note = common.note || hint ? asUiText(<>{common.note}{common.note && hint ? " " : null}{hint}</>) : undefined;
  return (
    <div className="flex min-w-0 flex-col gap-1" data-availability={historical ? (selected?.unavailableReason ?? "IncompatibleWithParent") : undefined}>
      <Select
        {...common}
        disabled={common.disabled || loadingChoices === true}
        note={note}
        placeholder={t("formRenderer.choices.placeholder")}
        value={value || undefined}
        options={choices.map((choice) => ({ value: choice.optionKey, ...portalOption(choice, parent, text.region, marks.interfaceLanguage, t), disabled: !choice.isActive || choice.allowedByParent === false }))}
        onValueChange={onChange}
      />
      {value && !common.required ? (
        <div>
          <Button size="sm" variant="ghost" onClick={() => onChange("")}>
            {marks.uiWith(t("formRenderer.choices.clearSelection", { label: sentinel() }), shownLabel)}
          </Button>
        </div>
      ) : null}
    </div>
  );
}

/** Multi-select dropdown as an accessible group of checkboxes: every option is a real, labelled control with an obvious checked state. */
function MultiSelectControl({ element, field, value, label, helpText, note: givenNote, error, required, onChange, parentValue, parent, text, marks, statuses, loadingChoices }: { element: FieldElement; field: RendererField; value: string; label: ReactNode; helpText: ReactNode | undefined; note: ReactNode | undefined; error: ReactNode | undefined; required: boolean | undefined; onChange: (value: string) => void; parentValue: string | undefined; parent: ShownText | undefined; text: FormTextResolver; marks: Marks; statuses?: CellStatuses | undefined; loadingChoices?: boolean | undefined }) {
  useFormatter();
  const t = useText();
  const id = useId();
  const selected = splitSelection(value);
  const choices = dependentChoicesFor(element, field, selected, parentValue, text, statuses);
  const historical = choices.some((choice) => selected.includes(choice.optionKey) && (!choice.isActive || choice.allowedByParent === false));
  const extra = loadingChoices ? marks.ui(t("formRenderer.choices.loading")) : historical ? marks.ui(t("formRenderer.choices.historicalInstruction")) : null;
  const note = givenNote || extra ? asUiText(<>{givenNote}{givenNote && extra ? " " : null}{extra}</>) : undefined;
  const order = new Map(choices.map((choice, index) => [choice.optionKey, index]));
  const toggle = (key: string, checked: boolean) => {
    const next = checked ? [...new Set([...selected, key])] : selected.filter((candidate) => candidate !== key);
    onChange(next.sort((a, b) => (order.get(a) ?? 0) - (order.get(b) ?? 0)).join(","));
  };
  const describedBy = [helpText ? `${id}-help` : null, note ? `${id}-note` : null, error ? `${id}-error` : null].filter(Boolean).join(" ") || undefined;
  return (
    <fieldset aria-describedby={describedBy} aria-invalid={error ? true : undefined} className="flex min-w-0 flex-col gap-1 border-0 p-0">
      <legend className={legendClass}>
        {label}
        {required ? <RequiredMarker /> : null}
      </legend>
      {choices.length === 0 ? <p className="text-sm text-muted">{marks.ui(t("formRenderer.choices.none"))}</p> : null}
      {choices.map((choice) => (
        <Checkbox key={choice.optionKey} label={needsMarking(choice, text.region.lang) ? asUiText(choiceNode(choice, parent, marks, t)) : choice.label} checked={selected.includes(choice.optionKey)} disabled={loadingChoices === true || ((!choice.isActive || choice.allowedByParent === false) && !selected.includes(choice.optionKey))} onCheckedChange={(checked) => toggle(choice.optionKey, checked)} />
      ))}
      {helpText ? (
        <p id={`${id}-help`} className={helpTextClass}>
          {helpText}
        </p>
      ) : null}
      {note ? (
        <p id={`${id}-note`} className={helpTextClass}>
          {note}
        </p>
      ) : null}
      {error ? (
        <p id={`${id}-error`} role="alert" className={errorTextClass}>
          {error}
        </p>
      ) : null}
    </fieldset>
  );
}

/**
 * The error-map key of a field cell (`fieldKey`, or `groupKey[n].fieldKey` inside entry n), exposed as `data-field-key`
 * so a form-level validation summary can move focus to the field. Presentation only; never used for authorization.
 */
function fieldKeyOfCell(element: LayoutElement, byId: ReadonlyMap<string, RendererField>): string | undefined {
  return element.kind === "field" ? byId.get(element.fieldDefinitionId)?.fieldKey : undefined;
}

function entryFieldKeyOfCell(element: LayoutElement, byId: ReadonlyMap<string, RendererField>, groupKey: string, index: number, pathPrefix = ""): string | undefined {
  const key = fieldKeyOfCell(element, byId);
  return key ? pathPrefix + occurrenceErrorKey(groupKey, index, key) : undefined;
}

/**
 * A stored value as text: booleans as Yes/No (interface language), instants in the viewer's zone, option keys as their labels
 * (in the display language when a resolver is given). User-entered text is returned unchanged — never translated.
 */
export function displayValue(field: RendererField, value: string | undefined, element?: Pick<FieldElement, "options"> & Partial<Pick<FieldElement, "optionTranslations">> | undefined, text?: FormTextResolver): string {
  if (value === undefined || value === "") {
    return "";
  }
  if (field.fieldDataType === "Boolean") {
    return value === "true" ? tText("formRenderer.field.yes") : tText("formRenderer.field.no");
  }
  if (field.fieldDataType === "DateTime") {
    const parsed = Date.parse(value);
    return Number.isNaN(parsed) ? value : `${getActiveFormatter().instant(parsed)} (${value})`;
  }
  if (field.fieldDataType === "Option") {
    return selectionParts(element, field, value, text)
      .map((part) => {
        const notice = partNotice(part);
        return notice ? `${part.label} ${notice}` : part.label;
      })
      .join(", ");
  }
  return value;
}

/** A stored value as a language-marked, bidi-isolated node for the read-only view. */
function valueNode(field: RendererField, value: string, element: FieldElement, text: FormTextResolver, marks: Marks, t: ReturnType<typeof useText>, statuses?: CellStatuses): ReactNode {
  if (value === "") {
    return "";
  }
  if (field.fieldDataType === "Option") {
    const parts = selectionParts(element, field, value, text, statuses);
    if (parts.every((part) => part.isActive && !part.incompatibleWithParent && (!part.shown || part.shown.lang === text.region.lang))) {
      return parts.map((part) => part.label).join(", "); // all in the region's language: one plain text
    }
    return parts.map((part, index) => (
      <span key={part.optionKey}>
        {index > 0 ? ", " : null}
        {part.shown ? marks.content(part.shown) : <UserValue>{part.label}</UserValue>}
        {partNotice(part) ? (
          <span data-availability={part.unavailableReason ?? (part.incompatibleWithParent ? "IncompatibleWithParent" : "DeactivatedByDesigner")}>
            {" "}
            {marks.ui(partNotice(part))}
          </span>
        ) : null}
      </span>
    ));
  }
  if (field.fieldDataType === "Boolean") {
    return marks.ui(value === "true" ? t("formRenderer.field.yes") : t("formRenderer.field.no"));
  }
  // User-entered values and formatted instants keep their own direction and are isolated from the surrounding text.
  return <UserValue>{displayValue(field, value, element, text)}</UserValue>;
}


const pad = (n: number) => String(n).padStart(2, "0");

/** UTC instant (wire) -> value of an <input type="datetime-local"> as wall-clock time in the given IANA zone; empty/invalid -> "". */
export function toLocalDateTimeInput(wire: string, timeZone: string): string {
  if (!wire) {
    return "";
  }
  const parsed = new Date(wire);
  if (Number.isNaN(parsed.getTime())) {
    return "";
  }
  const l = instantToLocalDateTime(parsed, timeZone);
  return `${l.year}-${pad(l.month)}-${pad(l.day)}T${pad(l.hour)}:${pad(l.minute)}`;
}

export type LocalEntry = { kind: "empty" } | { kind: "invalid" } | { kind: "ok"; wire: string } | { kind: "gap" } | { kind: "ambiguous"; earlier: string; later: string };

const toWire = (date: Date) => date.toISOString().replace(/\.\d{3}Z$/, "Z");

/**
 * datetime-local text (wall-clock time in `timeZone`) -> what it means. A time inside a spring-forward gap does not exist and a
 * time inside a fall-back fold occurs twice; both are reported, never resolved silently.
 */
export function fromLocalDateTimeInput(local: string, timeZone: string): LocalEntry {
  if (!local) {
    return { kind: "empty" };
  }
  const m = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})$/.exec(local);
  if (!m) {
    return { kind: "invalid" };
  }
  const result = localDateTimeToInstant({ year: Number(m[1]), month: Number(m[2]), day: Number(m[3]), hour: Number(m[4]), minute: Number(m[5]) }, timeZone);
  if (result.kind === "ok") {
    return { kind: "ok", wire: toWire(result.instant) };
  }
  return result.kind === "gap" ? { kind: "gap" } : { kind: "ambiguous", earlier: toWire(result.earlier), later: toWire(result.later) };
}

/** A parent dropdown change whose dependent choices were still being fetched (Phase C14b). */
type Recheck = { fieldKey: string; entry: { groupKey: string; clientKey: string } | null };

/**
 * Integer and decimal input in the effective number preset (Phase C14b, OD-C14b-7, §11 #44): the person types `1 234,5` in fr-CA
 * or `1,234.5` in en-CA; the value handed on is the invariant wire form (`1234.5`). Input that the preset cannot read strictly —
 * including an ambiguous `1,234`, or `1.234` in de-DE — is handed on as an UNPARSED value (`unparsedNumberValue`) that can never
 * match an invariant number, so validation names it, submission is blocked and nothing is reinterpreted (B-1). A stored value is
 * shown with the preset's decimal separator and no grouping, so the text always parses back to the same number.
 */
function NumberControl({ common, kind, value, placeholder, onChange }: { common: { label: ReactNode; helpText: ReactNode | undefined; note: ReactNode | undefined; error: ReactNode | undefined; required: boolean; disabled: boolean }; kind: "Integer" | "Decimal"; value: string; placeholder: string | undefined; onChange: (value: string) => void }) {
  const { settings } = useFormatter();
  const locale = settings.numberLocale;
  const [text, setText] = useState(() => formatNumberForInput(value, locale));
  const parsed = parseLocaleNumber(text, locale, kind);
  const represents = parsed.ok ? sameInvariantNumber(parsed.value, value) || (parsed.value === "" && value === "") : unparsedNumberValue(parsed.problem, text) === value;
  useEffect(() => {
    if (!represents) {
      setText(formatNumberForInput(value, locale));
    }
  }, [value, locale]);
  return (
    <TextInput
      {...common}
      lang=""
      dir="ltr"
      type="text"
      inputMode={kind === "Integer" ? "numeric" : "decimal"}
      autoComplete="off"
      placeholder={placeholder}
      value={represents ? text : (readUnparsedNumber(value)?.typed ?? formatNumberForInput(value, locale))}
      onChange={(event) => {
        const next = event.target.value;
        setText(next);
        const result = parseLocaleNumber(next, locale, kind);
        onChange(result.ok ? result.value : unparsedNumberValue(result.problem, next));
      }}
    />
  );
}

function DateTimeControl({ common, value, onChange, language, marks }: { common: { label: ReactNode; helpText: ReactNode | undefined; note: ReactNode | undefined; error: ReactNode | undefined; required: boolean; disabled: boolean }; value: string; onChange: (value: string) => void; language: string; marks: Marks }) {
  const { settings } = useFormatter();
  const t = useText();
  const zone = settings.timeZone;
  const [draft, setDraft] = useState<string | null>(null);
  const [fold, setFold] = useState<"earlier" | "later" | null>(null);
  const emitted = useRef(value);
  useEffect(() => {
    if (value !== emitted.current) {
      emitted.current = value;
      setDraft(null);
      setFold(null);
    }
  }, [value]);
  const emit = (wire: string) => {
    emitted.current = wire;
    onChange(wire);
  };
  const text = draft ?? toLocalDateTimeInput(value, zone);
  const entry = draft === null ? ({ kind: "empty" } as LocalEntry) : fromLocalDateTimeInput(draft, zone);
  const formatter = getActiveFormatter();
  const offsetOf = (wire: string) => zoneOffsetLabel(zone, new Date(wire));
  // Gap and fold problems are built-in validation messages: in the form display language (ten-language catalog).
  let problem: string | undefined;
  if (entry.kind === "gap") {
    problem = validationText(language, "dateTimeGap", { zone }).text;
  } else if (entry.kind === "ambiguous" && fold === null) {
    problem = validationText(language, "dateTimeAmbiguous", { zone }).text;
  }
  return (
    <div className="flex min-w-0 flex-col gap-2">
      <TextInput
        {...common}
        error={common.error ?? problem}
        note={common.note ?? asUiText(marks.ui(t("formRenderer.dateTime.zoneNote", { zone })))}
        type="datetime-local"
        step={60}
        value={text}
        onChange={(event) => {
          const next = event.target.value;
          setDraft(next);
          setFold(null);
          const parsed = fromLocalDateTimeInput(next, zone);
          emit(parsed.kind === "ok" ? parsed.wire : "");
        }}
      />
      {entry.kind === "ambiguous" ? (
        <div role="group" aria-label={t("formRenderer.dateTime.whichOccurrence")} className="flex flex-wrap gap-2" lang={marks.interfaceLanguage} dir={languageDirection(marks.interfaceLanguage)}>
          {(["earlier", "later"] as const).map((which) => (
            <Button
              key={which}
              type="button"
              variant={fold === which ? "primary" : "secondary"}
              aria-pressed={fold === which}
              onClick={() => {
                setFold(which);
                emit(which === "earlier" ? entry.earlier : entry.later);
              }}
            >
              {marks.ui(t(which === "earlier" ? "formRenderer.dateTime.firstTime" : "formRenderer.dateTime.secondTime", { offset: offsetOf(which === "earlier" ? entry.earlier : entry.later), time: formatter.instant(which === "earlier" ? entry.earlier : entry.later, "time") }))}
            </Button>
          ))}
        </div>
      ) : null}
    </div>
  );
}

/** A read-only field: its label, the value (bidi-isolated; "Not provided" when empty), help text and badges. Text props accept language-marked nodes. */
export function ReadOnlyValue({ label, value, helpText, encrypted, locked }: { label: ReactNode; value: ReactNode; helpText?: ReactNode | undefined; encrypted?: boolean | undefined; locked?: boolean | undefined }) {
  const t = useText();
  const marks = useRegionMarks();
  // Badges and their title tooltips are interface text: the badge element itself carries the interface language (M1, minor 3).
  const badge = interfaceAttributes(marks.interfaceLanguage, marks.regionLanguage);
  const empty = value === "" || value === null || value === undefined;
  return (
    <div className="flex min-w-0 flex-col gap-1" data-readonly-field={locked ? "true" : undefined}>
      <span className="flex flex-wrap items-center gap-2 text-sm font-medium text-muted">
        <span>{label}</span>
        {locked ? (
          <span className="rounded-control border border-line px-1.5 py-0.5 text-xs font-normal" title={t("formRenderer.field.readOnlyTitle")} {...badge}>
            {t("formRenderer.field.readOnlyBadge")}
          </span>
        ) : null}
        {encrypted ? (
          <span className="rounded-control border border-line px-1.5 py-0.5 text-xs font-normal" title={t("formRenderer.field.encryptedTitle")} {...badge}>
            {t("formRenderer.field.encryptedBadge")}
          </span>
        ) : null}
      </span>
      <span className="min-h-6 break-words text-base text-body">{empty ? <span className="text-muted">{marks.ui(t("formRenderer.field.notProvided"))}</span> : typeof value === "string" ? <UserValue>{value}</UserValue> : value}</span>
      {helpText ? <span className="text-xs text-muted">{helpText}</span> : null}
    </div>
  );
}
