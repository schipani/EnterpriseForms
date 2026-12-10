import type { FieldDefinitionResponse, GroupDefinitionResponse, RelationshipDefinitionResponse, StrengthenFieldProtectionRequest } from "@enterpriseforms/api-client";
import { applyEditValues, elementKey, fieldCells, findElement, isEmptyRow, maxSpanAt, maxSpanFor, moveToNewRow, neighbourKey, nestingParentCandidates, placeAtCell, placedIds, refusalMessage, sameScope, sectionGrid, setSectionRepeat, setSpan, setStartOnNewRow, swapElements, toEditValues, updateElementByKey, updateSection, validateEditValues, type DesignerSelection, type FieldEditValues, type GridEditResult, type GridOperation } from "@enterpriseforms/form-designer";
import { CONTROLS_BY_TYPE, MAX_GROUP_DEPTH, REPEAT_CEILING, type DocumentElement, type FieldDataType, type FieldElement, type FormLayout, type LayoutElement, type LayoutRepeat, type RelatedElement } from "@enterpriseforms/form-renderer";
import { ActionIcons, Badge, Button, Checkbox, errorTextClass, IconButton, Select, StatusMessage, Tabs, TextArea, TextInput } from "@enterpriseforms/ui";
import { useState, type ReactNode } from "react";
import { classificationLabel, CurrentProtectionSection } from "./FieldSecuritySection";
import { OptionsEditor } from "./OptionsEditor";
import { DocumentSecuritySection } from "../documentSecurity/DocumentSecuritySection";
import { DependentChoices, RulesTab } from "./RulesTab";
import { FieldSearchSection } from "../../search";
import { ErrorPanel } from "../../support";
import { t as textNow, useText, type DesignerPageText } from "../i18n";
import { useText as useNestingText } from "../nesting/i18n";
import { codeLabel, fieldTypeLabel, type PlainTextKey } from "./AddFieldDialog";
import { fieldLifecycleLabel } from "./EditFieldDialog";
import { FieldLifecycleSection } from "../lifecycle/FieldLifecycleSection";
import { useText as useLifecycleText } from "../lifecycle/i18n";

/** An exact desktop cell of a section (FD-01): a new or existing field placed here keeps this row and column. */
export interface PlacementTarget {
  sectionKey: string;
  row: number;
  column: number;
  /** The empty cell this is (`cell-<row>-<column>`). */
  slotId?: string | undefined;
}

export interface DesignerInspectorProps {
  layout: FormLayout;
  onChange: (layout: FormLayout) => void;
  selection: DesignerSelection;
  onSelect: (selection: DesignerSelection) => void;
  fields: readonly FieldDefinitionResponse[];
  relationships: readonly RelationshipDefinitionResponse[];
  formDefinitionId: string;
  canDesign: boolean;
  collapsed: ReadonlySet<string>;
  onToggleCollapse: (sectionKey: string) => void;
  onRequestRemoveSection: (sectionIndex: number) => void;
  onMoveSection: (sectionIndex: number, delta: number) => void;
  onDuplicateSection: (sectionIndex: number) => void;
  /** Opens the catalog editor dialog (display name, description; all five tabs). */
  onOpenFieldEditor: (fieldDefinitionId: string) => void;
  /** Starts creating a new field/document collection that is placed at `target` once the server confirms it. */
  onCreateAt: (kind: "field" | "documents", target: PlacementTarget) => void;
  /** Clear/Delete row or column for the selected cell (FD-01 row management); the page confirms before removing fields. */
  onRequestGridOperation?: ((operation: GridOperation) => void) | undefined;
  onOpenRelatedForms: () => void;
  onStrengthen: (fieldDefinitionId: string, request: StrengthenFieldProtectionRequest) => void;
  strengthenPending: boolean;
  strengthenError: unknown;
  announce: (message: string) => void;
  /** Opens the full Configure Field modal (Validation / Conditional Rules / Dropdown Choices / Placement & Alignment / Security & Encryption / Search / Advanced) on `key`, optionally landing on a given tab. */
  onOpenConfig: (key: string, tab?: string) => void;
  /** Repeating groups of the form (Phase C3). */
  groups?: readonly GroupDefinitionResponse[] | undefined;
  /** "Allow multiple entries" on an empty section: creates a group (or reuses an unplaced one) and places it in the section. */
  /** `parentGroupDefinitionId` (Phase C16): the group a new nested section repeats inside; null for a record-level section. */
  onEnableRepeat?: ((sectionIndex: number, existingGroupDefinitionId: string | null, parentGroupDefinitionId?: string | null) => void) | undefined;
  enableRepeatPending?: boolean | undefined;
  enableRepeatError?: unknown;
}

/** The field-width choices (1–4 of the four grid columns), in the interface language. */
function widthOptions(t: DesignerPageText): Array<{ value: string; label: string; disabled?: boolean }> {
  return [
    { value: "1", label: t("designer.inspector.width.1") },
    { value: "2", label: t("designer.inspector.width.2") },
    { value: "3", label: t("designer.inspector.width.3") },
    { value: "4", label: t("designer.inspector.width.4") },
  ];
}


/** Catalog keys of the quick inspector's storage-type labels, keyed by the stable `FieldDataType` code. */
const TYPE_LABEL_KEY: Readonly<Record<string, PlainTextKey>> = {
  String: "designer.inspector.type.String",
  Integer: "designer.inspector.type.Integer",
  Decimal: "designer.inspector.type.Decimal",
  Date: "designer.inspector.type.Date",
  DateTime: "designer.inspector.type.DateTime",
  Guid: "designer.inspector.type.Guid",
  Boolean: "designer.inspector.type.Boolean",
  Option: "designer.inspector.type.Option",
  File: "designer.inspector.type.File",
};

/**
 * Right-hand inspector (Phase C3 designer UX refinement): the single place a selection starts. A placed field or
 * document collection shows a short **Field Properties** summary (label, type, help text, placeholder) with a
 * **Configure Field** button that opens the full Validation / Conditional Rules / Dropdown Choices (Option fields
 * only) / Placement & Alignment / Security & Encryption / Search / Advanced workspace in a large modal (`FieldConfigModal`);
 * there is no separate General tab — nothing it would show is not already in this quick panel. A section shows
 * **Section Properties** (unchanged, still inline —
 * it is short); an empty cell shows the Add Field options for that exact position. Presentation edits change the
 * draft layout (undoable; saved with Save draft). Security changes reuse the existing Authority-backed workflow —
 * the inspector never offers its own encryption switch.
 */
export function DesignerInspector(props: DesignerInspectorProps) {
  const { selection, layout } = props;
  const t = useText();
  let title = t("designer.inspector.title.properties");
  let body: ReactNode = <NothingSelected {...props} />;
  if (selection?.kind === "element") {
    const position = findElement(layout, selection.key);
    if (position) {
      const element = position.element;
      title = t(element.kind === "relatedFormList" ? "designer.inspector.title.relatedList" : "designer.inspector.title.field");
      body = <QuickElementProperties key={selection.key} {...props} element={element} />;
    }
  } else if (selection?.kind === "section") {
    const sectionIndex = layout.sections.findIndex((section) => section.sectionKey === selection.sectionKey);
    if (sectionIndex >= 0) {
      title = t("designer.inspector.title.section");
      body = <SectionProperties key={selection.sectionKey} {...props} sectionIndex={sectionIndex} />;
    }
  } else if (selection?.kind === "slot") {
    const sectionIndex = layout.sections.findIndex((section) => section.sectionKey === selection.sectionKey);
    if (sectionIndex >= 0) {
      title = t("designer.inspector.title.addField");
      body = <SlotOptions key={`${selection.sectionKey}:${selection.slotId}`} {...props} sectionIndex={sectionIndex} target={{ sectionKey: selection.sectionKey, row: selection.row, column: selection.column, slotId: selection.slotId }} />;
    }
  }
  const gridActions = <RowColumnActions {...props} />;
  return (
    <aside aria-labelledby="designer-inspector-heading" className="flex min-w-0 flex-col rounded-panel border border-line bg-surface">
      <div className="flex min-h-12 items-center gap-2 border-b border-line px-4 py-2">
        <h2 id="designer-inspector-heading" tabIndex={-1} className="min-w-0 flex-1 text-lg font-semibold focus-visible:outline-none">
          {title}
        </h2>
        {selection ? (
          <IconButton label={t("designer.inspector.close")} onClick={() => props.onSelect(null)}>
            <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" aria-hidden="true">
              <path d="M18 6L6 18M6 6l12 12" />
            </svg>
          </IconButton>
        ) : null}
      </div>
      <div className="flex min-w-0 flex-col gap-3 p-4">
        {body}
        {gridActions}
      </div>
    </aside>
  );
}

/**
 * FD-01 row management: the row and column of the selected field or empty cell, with Clear row / Delete row / Clear
 * column / Delete column. Clearing keeps the empty cells; deleting removes the row or the column position (later fields
 * move up or left). Every action that would remove a field asks for confirmation first, and all of them are undoable.
 */
function RowColumnActions({ layout, selection, canDesign, onRequestGridOperation }: DesignerInspectorProps) {
  const t = useText();
  if (!canDesign || !onRequestGridOperation || (selection?.kind !== "element" && selection?.kind !== "slot")) {
    return null;
  }
  let sectionKey: string;
  let row: number;
  let column: number;
  let span = 1;
  if (selection.kind === "element") {
    const position = findElement(layout, selection.key);
    const section = position ? layout.sections[position.sectionIndex] : undefined;
    const cell = section ? sectionGrid(section).find((candidate) => candidate.key === selection.key) : undefined;
    if (!section || !cell) {
      return null;
    }
    sectionKey = section.sectionKey;
    ({ row, column, span } = cell);
  } else {
    const section = layout.sections.find((candidate) => candidate.sectionKey === selection.sectionKey);
    if (!section || !sectionGrid(section).some((cell) => cell.row === selection.row)) {
      return null;
    }
    sectionKey = section.sectionKey;
    ({ row, column } = selection);
  }
  const section = layout.sections.find((candidate) => candidate.sectionKey === sectionKey)!;
  const cells = sectionGrid(section);
  const rowHasFields = fieldCells(cells).some((cell) => cell.row === row);
  const occupied = selection.kind === "element";
  const request = (kind: GridOperation["kind"]) => onRequestGridOperation({ kind, sectionKey, row, column });
  return (
    <section aria-labelledby="designer-row-column-heading" className="flex flex-col gap-2 border-t border-line pt-3" data-testid="row-column-actions">
      <h3 id="designer-row-column-heading" className="text-sm font-semibold">
        {span > 1 ? t("designer.inspector.gridHeadingColumns", { row, first: column, last: column + span - 1 }) : t("designer.inspector.gridHeadingColumn", { row, column })}
      </h3>
      <p className="text-xs text-muted">{t("designer.inspector.gridExplain")}</p>
      <div role="group" aria-label={t("designer.inspector.rowActions", { row })} className="flex flex-wrap gap-2">
        <Button size="sm" variant="secondary" icon={ActionIcons.clear} disabled={!rowHasFields} onClick={() => request("clearRow")} aria-label={t("designer.inspector.clearRowAria", { row })}>
          {t("designer.inspector.clearRow")}
        </Button>
        <Button size="sm" variant="danger" icon={ActionIcons.delete} disabled={!rowHasFields && cells.every((cell) => cell.row === row)} onClick={() => request("deleteRow")} aria-label={t("designer.inspector.deleteRowAria", { row })}>
          {t("designer.inspector.deleteRow")}
        </Button>
      </div>
      <div role="group" aria-label={t("designer.inspector.columnActions", { column })} className="flex flex-wrap gap-2">
        <Button size="sm" variant="secondary" icon={ActionIcons.clear} disabled={!occupied} onClick={() => request("clearColumn")} aria-label={span > 1 ? t("designer.inspector.clearColumnSpanAria", { column, row, first: column, last: column + span - 1 }) : t("designer.inspector.clearColumnAria", { column, row })}>
          {t("designer.inspector.clearColumn")}
        </Button>
        <Button size="sm" variant="danger" icon={ActionIcons.delete} disabled={isEmptyRow(cells, row)} onClick={() => request("deleteColumn")} aria-label={t("designer.inspector.deleteColumnAria", { column, row })}>
          {t("designer.inspector.deleteColumn")}
        </Button>
      </div>
    </section>
  );
}

function NothingSelected({ layout, fields, relationships }: DesignerInspectorProps) {
  const t = useText();
  const placed = placedIds(layout);
  const unplaced = fields.filter((field) => !placed.fieldIds.has(field.fieldDefinitionId)).length + relationships.filter((relationship) => !placed.relationshipIds.has(relationship.formRelationshipDefinitionId)).length;
  return (
    <div role="status">
      <p className="text-sm text-muted">{t("designer.inspector.nothingIntro")}</p>
      <p className="mt-2 text-sm">
        {t("designer.inspector.nothingSummary", { sections: t("designer.inspector.sectionCount", { count: layout.sections.length }), placement: unplaced === 0 ? t("designer.inspector.everyPlaced") : t("designer.inspector.notYetPlaced", { count: unplaced }) })}
      </p>
    </div>
  );
}

/**
 * `layout`/`onChange` are shared between every placement edit a field or related-list element makes — field width,
 * section, move earlier/later. `FieldConfigModal` reuses this unchanged with a local draft layout/setter so the
 * Advanced tab's Placement section behaves identically while deferring the actual commit to Apply Changes.
 */
export function placementControls({ layout, onChange, onSelect, announce, canDesign }: DesignerInspectorProps, element: LayoutElement, sectionIndex: number) {
  // Not a component: it runs while its caller renders (and the caller re-renders when the language changes), so it reads the
  // text of the interface language rendered now.
  const t = textNow;
  const key = elementKey(element);
  const section = layout.sections[sectionIndex]!;
  // FD-01: placement edits go through the grid edits; a refused edit changes nothing and is announced.
  const apply = (result: GridEditResult, message: string) => {
    if (!result.ok) {
      announce(refusalMessage(result.reason));
      return;
    }
    onChange(result.layout);
    onSelect({ kind: "element", key });
    announce(message);
  };
  const cell = sectionGrid(section).find((candidate) => candidate.key === key);
  const widest = maxSpanFor(layout, key);
  const previous = neighbourKey(layout, key, -1);
  const following = neighbourKey(layout, key, 1);
  return (
    <div className="flex flex-col gap-3">
      <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Select
          label={t("designer.inspector.fieldWidth")}
          value={String(element.layout.columnSpan)}
          disabled={!canDesign}
          options={widthOptions(t).map((option) => (Number(option.value) > widest ? { ...option, label: t("designer.inspector.widthNoRoomRow", { label: option.label }), disabled: true } : option))}
          helpText={cell ? t("designer.inspector.cellHelp", { row: cell.row, column: cell.column }) : undefined}
          onValueChange={(value) => apply(setSpan(layout, key, Number(value) as 1 | 2 | 3 | 4), t("designer.inspector.widthAnnounce", { span: value }))}
        />
        <Checkbox
          label={t("designer.inspector.startNewRow")}
          checked={element.layout.startOnNewRow}
          disabled={!canDesign}
          onCheckedChange={(checked) => {
            onChange(setStartOnNewRow(layout, key, checked));
            announce(t(checked ? "designer.inspector.startsNewRow" : "designer.inspector.joinsPreviousRow"));
          }}
        />
      </div>
      <Select
        label={t("designer.inspector.section")}
        value={section.sectionKey}
        disabled={!canDesign}
        options={layout.sections.filter((candidate) => sameScope(candidate, section)).map((candidate) => ({ value: candidate.sectionKey, label: candidate.title?.trim() || candidate.sectionKey }))}
        helpText={section.repeat ? t("designer.inspector.repeatSectionHelp") : undefined}
        onValueChange={(sectionKey) => {
          const target = layout.sections.findIndex((candidate) => candidate.sectionKey === sectionKey);
          if (target >= 0 && target !== sectionIndex) {
            apply(moveToNewRow(layout, key, target), t("designer.inspector.movedTo", { section: layout.sections[target]!.title ?? sectionKey }));
          }
        }}
      />
      <div className="flex flex-wrap gap-2" role="group" aria-label={t("designer.inspector.positionInSection")}>
        <Button size="sm" variant="secondary" disabled={!canDesign || previous === null} onClick={() => previous && apply(swapElements(layout, key, previous), t("designer.inspector.movedEarlier"))}>
          {t("designer.inspector.moveEarlier")}
        </Button>
        <Button size="sm" variant="secondary" disabled={!canDesign || following === null} onClick={() => following && apply(swapElements(layout, key, following), t("designer.inspector.movedLater"))}>
          {t("designer.inspector.moveLater")}
        </Button>
      </div>
    </div>
  );
}

/**
 * Quick properties (Phase C3 designer UX refinement): the four fields the right-hand panel always shows for a placed
 * field or document collection — label, type, help text, placeholder — plus "Configure Field" for everything else.
 * This panel edits the draft layout live, the same way the full inspector always has; it never needs its own
 * scrollbar because there is nothing else here to crowd it.
 */
function QuickElementProperties(props: DesignerInspectorProps & { element: LayoutElement }) {
  const { element } = props;
  const t = useText();
  if (element.kind === "relatedFormList") {
    return <QuickRelatedListProperties {...props} element={element} />;
  }
  const field = props.fields.find((candidate) => candidate.fieldDefinitionId === element.fieldDefinitionId);
  if (!field) {
    return <StatusMessage tone="warning" title={t("designer.inspector.unknownFieldTitle")}>{t("designer.inspector.unknownFieldBody")}</StatusMessage>;
  }
  return <QuickFieldProperties {...props} element={element} field={field} />;
}

function QuickFieldProperties(props: DesignerInspectorProps & { element: FieldElement | DocumentElement; field: FieldDefinitionResponse }) {
  const { element, field, layout, onChange, canDesign } = props;
  const t = useText();
  const key = elementKey(element);
  const dataType = field.fieldDataType;
  // Values derive from the draft element on every render (so Undo/Redo and the Configure Field modal's Apply are
  // reflected immediately); only input that does not yet validate is held locally until it does.
  const [pending, setPending] = useState<Partial<FieldEditValues>>({});
  const base = toEditValues(element, field.fieldDisplayName);
  const values: FieldEditValues = { ...base, ...pending };
  const errors = validateEditValues(values, dataType);
  const set = <K extends keyof FieldEditValues>(name: K, value: FieldEditValues[K]) => {
    const next = { ...values, [name]: value };
    const nextErrors = validateEditValues(next, dataType);
    if (Object.keys(nextErrors).length === 0) {
      setPending({});
      onChange(updateElementByKey(layout, key, (current) => applyEditValues(current, next, dataType)));
    } else {
      setPending((current) => ({ ...current, [name]: value }));
    }
  };
  const supportsPlaceholder = element.kind === "field" && (dataType === "String" || dataType === "Integer" || dataType === "Decimal");

  return (
    <div className="flex flex-col gap-3">
      <TextInput label={t("designer.inspector.fieldLabel")} value={values.label} required maxLength={200} disabled={!canDesign} error={errors.label} onChange={(event) => set("label", event.target.value)} />
      <TextInput label={t("designer.inspector.fieldType")} value={dataType === "Option" ? t(field.optionSelectionMode === "Multiple" ? "designer.fields.dropdownMulti" : "designer.fields.dropdownSingle") : codeLabel(t, TYPE_LABEL_KEY, dataType)} readOnly helpText={t("designer.inspector.fieldTypeHelp")} />
      <TextArea label={t("designer.editField.helpText")} value={values.helpText} rows={2} maxLength={1000} disabled={!canDesign} error={errors.helpText} onChange={(event) => set("helpText", event.target.value)} />
      {supportsPlaceholder ? (
        <TextInput
          label={t("designer.inspector.placeholder")}
          value={element.kind === "field" ? (element.placeholder ?? "") : ""}
          maxLength={200}
          disabled={!canDesign}
          onChange={(event) => {
            const text = event.target.value.replace(/[<>]/g, "");
            onChange(
              updateElementByKey(layout, key, (current) => {
                if (current.kind !== "field") {
                  return current;
                }
                const next: FieldElement = { ...current };
                if (text) {
                  next.placeholder = text;
                } else {
                  delete next.placeholder;
                }
                return next;
              }),
            );
          }}
        />
      ) : null}
      <ConfigureFieldButton onClick={() => props.onOpenConfig(key)} />
      {/* Phase C16 (OD-AI-8): the field's lifecycle with Deprecate / Retire / Reinstate (each confirmed after its warning). */}
      <FieldLifecycleSection formDefinitionId={props.formDefinitionId} field={field} canDesign={canDesign} placed />
    </div>
  );
}

function QuickRelatedListProperties(props: DesignerInspectorProps & { element: RelatedElement }) {
  const { element, relationships, layout, onChange, canDesign } = props;
  const t = useText();
  const key = elementKey(element);
  const relationship = relationships.find((candidate) => candidate.formRelationshipDefinitionId === element.formRelationshipDefinitionId);
  return (
    <div className="flex flex-col gap-3">
      <TextInput
        label={t("designer.inspector.fieldLabel")}
        value={element.label}
        required
        maxLength={200}
        disabled={!canDesign}
        onChange={(event) => onChange(updateElementByKey(layout, key, (current) => (current.kind === "relatedFormList" ? { ...current, label: event.target.value.replace(/[<>]/g, "") } : current)))}
      />
      <TextInput label={t("designer.inspector.fieldType")} value={t("designer.inspector.relatedListType")} readOnly />
      <TextInput label={t("designer.inspector.childForm")} value={relationship?.childFormDefinitionName ?? t("designer.inspector.unknown")} readOnly />
      <ConfigureFieldButton onClick={() => props.onOpenConfig(key)} />
    </div>
  );
}

/** Prominent entry point to the full configuration workspace (Phase C3 designer UX refinement). */
export function ConfigureFieldButton({ onClick }: { onClick: () => void }) {
  const t = useText();
  return (
    <Button onClick={onClick} icon={ActionIcons.configure} className="justify-center">
      {t("designer.inspector.configureField")}
    </Button>
  );
}

/**
 * Full Field Properties content (Validation / Conditional Rules / Dropdown Choices for Option fields / Placement &
 * Alignment / Security & Encryption / Search / Advanced), used only inside `FieldConfigModal` (Phase C3 designer UX
 * refinement — this used to render inline in the right-hand panel, with a General tab that duplicated the quick
 * inspector's label/type/help text/placeholder; General is gone, Required moved to Validation, Control stayed on
 * Advanced, and Placement moved to its own tab so nothing here repeats the quick inspector). The vertical tab
 * navigation suits the modal's width; `Tabs` keeps the same `role="tab"`/`role="tablist"` semantics either way.
 */
export function FieldProperties(props: DesignerInspectorProps & { element: FieldElement | DocumentElement; field: FieldDefinitionResponse; sectionIndex: number; index: number; tab: string; setTab: (tab: string) => void }) {
  const { element, field, layout, onChange, canDesign } = props;
  const t = useText();
  const key = elementKey(element);
  const dataType = field.fieldDataType;
  const [pending, setPending] = useState<Partial<FieldEditValues>>({});
  const base = toEditValues(element, field.fieldDisplayName);
  const values: FieldEditValues = { ...base, ...pending };
  const errors = validateEditValues(values, dataType);
  const set = <K extends keyof FieldEditValues>(name: K, value: FieldEditValues[K]) => {
    const next = { ...values, [name]: value };
    const nextErrors = validateEditValues(next, dataType);
    if (Object.keys(nextErrors).length === 0) {
      setPending({});
      onChange(updateElementByKey(layout, key, (current) => applyEditValues(current, next, dataType)));
    } else {
      setPending((current) => ({ ...current, [name]: value }));
    }
  };
  const controls = element.kind === "field" ? (CONTROLS_BY_TYPE[dataType as FieldDataType] ?? []) : [];
  const encrypted = field.fieldProtectionMode === "ApplicationEncrypted";

  // Label, type, help text and placeholder live only in the quick inspector (Phase C3 designer UX refinement); this
  // modal never repeats them. Required moves here (it is a validation constraint); Control and Placement move to
  // Advanced; dropdown choices and dependent choices get their own tab below.
  const validation = (
    <div className="flex flex-col gap-3">
      <Checkbox label={t("designer.editField.required")} checked={values.required} disabled={!canDesign} onCheckedChange={(checked) => set("required", checked)} />
      {dataType === "String" ? (
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <TextInput label={t("designer.editField.minLength")} inputMode="numeric" value={values.minLength} disabled={!canDesign} error={errors.minLength} onChange={(event) => set("minLength", event.target.value)} />
          <TextInput label={t("designer.editField.maxLength")} inputMode="numeric" value={values.maxLength} disabled={!canDesign} error={errors.maxLength} onChange={(event) => set("maxLength", event.target.value)} />
        </div>
      ) : null}
      {dataType === "Integer" || dataType === "Decimal" ? (
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <TextInput label={t("designer.editField.minValue")} inputMode="decimal" value={values.minimum} disabled={!canDesign} error={errors.minimum} onChange={(event) => set("minimum", event.target.value)} />
          <TextInput label={t("designer.editField.maxValue")} inputMode="decimal" value={values.maximum} disabled={!canDesign} error={errors.maximum} onChange={(event) => set("maximum", event.target.value)} />
        </div>
      ) : null}
      {dataType === "Date" || dataType === "DateTime" ? (
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <TextInput label={t("designer.editField.earliestDate")} type="date" value={values.minDate} disabled={!canDesign} error={errors.minDate} onChange={(event) => set("minDate", event.target.value)} />
          <TextInput label={t("designer.editField.latestDate")} type="date" value={values.maxDate} disabled={!canDesign} error={errors.maxDate} onChange={(event) => set("maxDate", event.target.value)} />
        </div>
      ) : null}
      {dataType === "File" ? (
        <>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <TextInput label={t("designer.editField.maxFiles")} inputMode="numeric" value={values.maxFiles} disabled={!canDesign} error={errors.maxFiles} onChange={(event) => set("maxFiles", event.target.value)} />
            <TextInput label={t("designer.editField.maxFileSize")} inputMode="numeric" value={values.maxFileSizeMb} disabled={!canDesign} error={errors.maxFileSizeMb} onChange={(event) => set("maxFileSizeMb", event.target.value)} />
          </div>
          <TextInput label={t("designer.editField.allowedTypes")} value={values.allowedContentTypes} disabled={!canDesign} helpText={t("designer.inspector.allowedTypesHelp")} onChange={(event) => set("allowedContentTypes", event.target.value)} />
        </>
      ) : null}
      {dataType === "Boolean" || dataType === "Option" || dataType === "Guid" ? <p className="text-sm text-muted">{t(dataType === "Option" ? "designer.inspector.optionNote" : "designer.inspector.otherTypeNote")}</p> : null}
      <p className="text-xs text-muted">{t("designer.inspector.rulesApplyNote")}</p>
    </div>
  );

  const items = [
    { value: "validation", label: t("designer.editField.tabValidation"), content: validation },
    {
      value: "rules",
      label: t("designer.inspector.tabRules"),
      content: element.kind === "field" ? <RulesTab layout={layout} element={element} field={field} fields={props.fields} canDesign={canDesign} onElementChange={(next) => onChange(updateElementByKey(layout, key, () => next))} /> : <RulesNotice />,
    },
    dataType === "Option" && element.kind === "field"
      ? {
          value: "dropdown",
          label: t("designer.inspector.tabDropdown"),
          content: (
            <div className="flex flex-col gap-4">
              <OptionsEditor formDefinitionId={props.formDefinitionId} field={field} element={element} canDesign={canDesign} onElementChange={(next) => onChange(updateElementByKey(layout, key, () => next))} />
              <div className="border-t border-line pt-4">
                <DependentChoices layout={layout} element={element} field={field} fields={props.fields} canDesign={canDesign} onElementChange={(next) => onChange(updateElementByKey(layout, key, () => next))} />
              </div>
            </div>
          ),
        }
      : null,
    {
      value: "placement",
      label: t("designer.inspector.tabPlacement"),
      content: <div className="flex flex-col gap-4">{placementControls(props, element, props.sectionIndex)}</div>,
    },
    {
      value: "security",
      label: t("designer.inspector.tabSecurity"),
      content: (
        <div className="flex flex-col gap-3">
          <p className="flex flex-wrap items-center gap-2 text-sm">
            <Badge tone={encrypted ? "success" : "warning"}>
              {t(encrypted ? "designer.fields.encrypted" : "designer.fields.plaintext", { classification: classificationLabel(t, field.fieldClassification) })}
            </Badge>
          </p>
          <CurrentProtectionSection formDefinitionId={props.formDefinitionId} field={field} canEdit={canDesign} onStrengthen={(request) => props.onStrengthen(field.fieldDefinitionId, request)} pending={props.strengthenPending} error={props.strengthenError} />
          {element.kind === "documentCollection" ? (
            <div className="border-t border-line pt-3">
              <DocumentSecuritySection settings={element.documentSecurity} canDesign={canDesign} onChange={(next) => onChange(updateElementByKey(layout, key, (current) => (current.kind === "documentCollection" ? { ...current, documentSecurity: next } : current)))} />
            </div>
          ) : null}
        </div>
      ),
    },
    element.kind === "field"
      ? {
          value: "search",
          label: t("designer.inspector.tabSearch"),
          content: <FieldSearchSection formDefinitionId={props.formDefinitionId} fieldDefinitionId={field.fieldDefinitionId} />,
        }
      : null,
    {
      value: "advanced",
      label: t("designer.editField.tabAdvanced"),
      content: (
        <div className="flex flex-col gap-4">
          {controls.length > 1 && element.kind === "field" ? (
            <Select label={t("designer.inspector.control")} value={element.control} disabled={!canDesign} options={controls.map((control) => ({ value: control, label: t(control === "textarea" ? "designer.inspector.controlTextarea" : "designer.inspector.controlText") }))} onValueChange={(value) => onChange(updateElementByKey(layout, key, (current) => (current.kind === "field" ? { ...current, control: value as FieldElement["control"] } : current)))} />
          ) : null}
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <TextInput label={t("designer.inspector.fieldId")} value={field.fieldDefinitionId} readOnly helpText={t("designer.inspector.fieldIdHelp")} />
            <TextInput label={t("designer.addField.fieldKey")} value={field.fieldKey} readOnly />
          </div>
          <TextInput label={t("designer.inspector.catalogName")} value={field.fieldDisplayName} readOnly helpText={t("designer.inspector.catalogNameHelp")} />
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <TextInput label={t("designer.editField.fieldRevision")} value={String(field.fieldDefinitionRevision)} readOnly />
            <TextInput label={t("designer.editField.lifecycleStatus")} value={fieldLifecycleLabel(t, field.lifecycleStatus)} readOnly />
          </div>
          <Button size="sm" variant="secondary" onClick={() => props.onOpenFieldEditor(field.fieldDefinitionId)}>
            {t(canDesign ? "designer.inspector.editCatalog" : "designer.inspector.viewDetails")}
          </Button>
        </div>
      ),
    },
  ].filter((item): item is NonNullable<typeof item> => item !== null);
  return <Tabs label={t("designer.inspector.propertiesOf", { name: values.label || field.fieldDisplayName })} orientation="vertical" value={props.tab} onValueChange={props.setTab} items={items} />;
}

export function RelatedListProperties(props: DesignerInspectorProps & { element: RelatedElement; sectionIndex: number; index: number; tab: string; setTab: (tab: string) => void }) {
  const { element } = props;
  const t = useText();
  const relationship = props.relationships.find((candidate) => candidate.formRelationshipDefinitionId === element.formRelationshipDefinitionId);
  // The list label lives in the quick inspector now (Phase C3 designer UX refinement), matching Field Properties.
  const items = [
    { value: "validation", label: t("designer.editField.tabValidation"), content: <p className="text-sm text-muted">{t("designer.inspector.relatedBounds", { bounds: relationship ? t("designer.inspector.relatedBoundsRange", { minimum: String(relationship.minimumChildCount), maximum: String(relationship.maximumChildCount) }) : t("designer.inspector.relatedBoundsUnknown") })}</p> },
    { value: "rules", label: t("designer.inspector.tabRules"), content: <RulesNotice /> },
    {
      value: "placement",
      label: t("designer.inspector.tabPlacement"),
      content: <div className="flex flex-col gap-4">{placementControls(props, element, props.sectionIndex)}</div>,
    },
    { value: "security", label: t("designer.inspector.tabSecurity"), content: <p className="text-sm text-muted">{t("designer.inspector.relatedSecurity")}</p> },
    {
      value: "advanced",
      label: t("designer.editField.tabAdvanced"),
      content: (
        <div className="flex flex-col gap-4">
          <TextInput label={t("designer.inspector.relationshipId")} value={element.formRelationshipDefinitionId} readOnly helpText={t("designer.inspector.relationshipIdHelp")} />
          <TextInput label={t("designer.inspector.childForm")} value={relationship?.childFormDefinitionName ?? t("designer.inspector.unknown")} readOnly />
          <Button size="sm" variant="secondary" onClick={props.onOpenRelatedForms}>
            {t("designer.inspector.manageRelated")}
          </Button>
        </div>
      ),
    },
  ];
  return <Tabs label={t("designer.inspector.propertiesOf", { name: element.label || t("designer.inspector.relatedListName") })} orientation="vertical" value={props.tab} onValueChange={props.setTab} items={items} />;
}

function RulesNotice() {
  const t = useText();
  return (
    <StatusMessage tone="info" title={t("designer.inspector.rulesNoticeTitle")}>
      {t("designer.inspector.rulesNoticeBody")}
    </StatusMessage>
  );
}

function SectionProperties(props: DesignerInspectorProps & { sectionIndex: number }) {
  const { layout, onChange, sectionIndex, canDesign } = props;
  const t = useText();
  const section = layout.sections[sectionIndex]!;
  const collapsed = props.collapsed.has(section.sectionKey);
  return (
    <div className="flex flex-col gap-3">
      {/* R-BF-10 (owner disposition 2026-12-01): a section title may contain `<` and `>` and is kept verbatim (rendered as text). */}
      <TextInput label={t("designer.inspector.sectionTitle")} value={section.title ?? ""} required maxLength={200} disabled={!canDesign} error={(section.title ?? "").trim() ? undefined : t("designer.inspector.sectionTitleError")} onChange={(event) => onChange(updateSection(layout, sectionIndex, { title: event.target.value }))} />
      <TextArea label={t("designer.inspector.description")} value={section.description ?? ""} rows={2} maxLength={1000} disabled={!canDesign} helpText={t("designer.inspector.descriptionHelp")} onChange={(event) => onChange(updateSection(layout, sectionIndex, { description: event.target.value.replace(/[<>]/g, "") }))} />
      <div className="rounded-control border border-line bg-page p-3 text-sm">
        <p className="font-medium">{t("designer.inspector.gridTitle")}</p>
        <p className="text-muted">{t("designer.inspector.gridBody", { count: section.elements.length })}</p>
      </div>
      <RepeatSettings {...props} sectionIndex={sectionIndex} />
      <Checkbox label={t("designer.inspector.collapsed")} checked={collapsed} onCheckedChange={() => props.onToggleCollapse(section.sectionKey)} helpText={t("designer.inspector.collapsedHelp")} />
      {canDesign ? (
        <div className="flex flex-wrap gap-2">
          <Button size="sm" variant="secondary" disabled={sectionIndex === 0} onClick={() => props.onMoveSection(sectionIndex, -1)}>
            {t("designer.inspector.moveSectionUp")}
          </Button>
          <Button size="sm" variant="secondary" disabled={sectionIndex === layout.sections.length - 1} onClick={() => props.onMoveSection(sectionIndex, 1)}>
            {t("designer.inspector.moveSectionDown")}
          </Button>
          <Button size="sm" variant="secondary" onClick={() => props.onDuplicateSection(sectionIndex)}>
            {t(section.repeat ? "designer.inspector.duplicatePlain" : "designer.inspector.duplicateSection")}
          </Button>
          <Button size="sm" variant="danger" disabled={layout.sections.length <= 1} onClick={() => props.onRequestRemoveSection(sectionIndex)}>
            {t("designer.inspector.removeSection")}
          </Button>
        </div>
      ) : null}
    </div>
  );
}

/**
 * "Allow multiple entries" (Phase C3). A section that allows multiple entries holds the fields of one repeating group: each
 * entry has its own values, and those fields stay in the section for life. It can be switched on or off only while the
 * section is empty; the entry settings can change at any time and take effect when the version is published.
 */
function RepeatSettings(props: DesignerInspectorProps & { sectionIndex: number }) {
  const { layout, onChange, sectionIndex, canDesign } = props;
  const t = useText();
  const section = layout.sections[sectionIndex]!;
  const repeat = section.repeat;
  const placedGroups = new Set(layout.sections.flatMap((candidate) => (candidate.repeat ? [candidate.repeat.groupDefinitionId] : [])));
  // A group nested in another (C16) can be reused only while its parent section is placed.
  const reusable = (props.groups ?? []).filter((group) => !placedGroups.has(group.groupDefinitionId) && (!group.parentGroupDefinitionId || placedGroups.has(group.parentGroupDefinitionId)));
  const [reuse, setReuse] = useState<string>("new");
  const nestingText = useNestingText();
  const nestingParents = nestingParentCandidates(layout, sectionIndex);
  const [nestIn, setNestIn] = useState<string>("none");
  const parentSection = repeat?.parentGroupDefinitionId ? layout.sections.find((candidate) => candidate.repeat?.groupDefinitionId === repeat.parentGroupDefinitionId) : undefined;
  const group = repeat ? props.groups?.find((candidate) => candidate.groupDefinitionId === repeat.groupDefinitionId) : undefined;
  const update = (patch: Partial<LayoutRepeat>) => repeat && onChange(setSectionRepeat(layout, sectionIndex, { ...repeat, ...patch }));
  const [minText, setMinText] = useState(String(repeat?.minOccurrences ?? 0));
  const [maxText, setMaxText] = useState(String(repeat?.maxOccurrences ?? 10));
  const min = Number(minText);
  const max = Number(maxText);
  const boundsError = !/^\d+$/.test(minText) || !/^\d+$/.test(maxText) ? t("designer.inspector.boundsWholeNumbers") : max < 1 || max > REPEAT_CEILING ? t("designer.inspector.boundsMaximumRange", { ceiling: REPEAT_CEILING }) : min > max ? t("designer.inspector.boundsMinimumExceeds") : repeat && !repeat.allowAdd && min < 1 ? t("designer.inspector.boundsMinimumOne") : undefined;
  const commitBounds = (nextMin: string, nextMax: string) => {
    setMinText(nextMin);
    setMaxText(nextMax);
    const a = Number(nextMin);
    const b = Number(nextMax);
    if (/^\d+$/.test(nextMin) && /^\d+$/.test(nextMax) && b >= 1 && b <= REPEAT_CEILING && a <= b && (repeat?.allowAdd !== false || a >= 1)) {
      update({ minOccurrences: a, maxOccurrences: b });
    }
  };
  return (
    <div className="flex flex-col gap-2 rounded-control border border-line p-3" data-repeat-settings>
      <Checkbox
        label={t("designer.inspector.allowMultiple")}
        checked={repeat !== undefined}
        disabled={!canDesign || props.enableRepeatPending === true || section.elements.length > 0}
        helpText={
          section.elements.length > 0
            ? repeat
              ? t("designer.inspector.allowMultipleRemoveFirst")
              : t("designer.inspector.allowMultipleEmptyOnly")
            : t("designer.inspector.allowMultipleHelp")
        }
        onCheckedChange={(checked) => {
          if (checked) {
            props.onEnableRepeat?.(sectionIndex, reuse === "new" ? null : reuse, reuse === "new" && nestIn !== "none" ? nestIn : null);
          } else {
            onChange(setSectionRepeat(layout, sectionIndex, undefined));
          }
        }}
      />
      {!repeat && reusable.length > 0 && section.elements.length === 0 ? (
        <Select label={t("designer.inspector.entriesGroup")} value={reuse} disabled={!canDesign} options={[{ value: "new", label: t("designer.inspector.newGroup") }, ...reusable.map((candidate) => ({ value: candidate.groupDefinitionId, label: t("designer.inspector.existingGroup", { name: candidate.groupDisplayName }) }))]} onValueChange={setReuse} helpText={t("designer.inspector.reuseGroupHelp")} />
      ) : null}
      {!repeat && reuse === "new" && nestingParents.length > 0 && section.elements.length === 0 ? (
        <Select
          label={nestingText("designerNesting.inspector.nestIn")}
          value={nestIn}
          disabled={!canDesign}
          options={[{ value: "none", label: nestingText("designerNesting.inspector.nestNone") }, ...nestingParents.map((candidate) => ({ value: candidate.repeat!.groupDefinitionId, label: nestingText("designerNesting.inspector.nestEach", { name: candidate.title?.trim() || candidate.sectionKey }) }))]}
          onValueChange={setNestIn}
          helpText={nestingText("designerNesting.inspector.nestHelp", { depth: MAX_GROUP_DEPTH })}
        />
      ) : null}
      {props.enableRepeatError ? <ErrorPanel error={props.enableRepeatError} /> : null}
      {repeat ? (
        <>
          {repeat.parentGroupDefinitionId ? <p className="text-xs text-muted">{nestingText("designerNesting.inspector.nestedIn", { name: parentSection?.title?.trim() || parentSection?.sectionKey || repeat.parentGroupDefinitionId })}</p> : null}
          {group ? (
            <p className="text-xs text-muted">
              {t("designer.inspector.groupKey")} <code>{group.groupKey}</code> {t("designer.inspector.groupKeyPermanent")}
            </p>
          ) : null}
          <div className="grid grid-cols-2 gap-2">
            <TextInput label={t("designer.inspector.minEntries")} inputMode="numeric" value={minText} disabled={!canDesign} onChange={(event) => commitBounds(event.target.value.trim(), maxText)} />
            <TextInput label={t("designer.inspector.maxEntries")} inputMode="numeric" value={maxText} disabled={!canDesign} onChange={(event) => commitBounds(minText, event.target.value.trim())} />
          </div>
          {boundsError ? (
            <p role="alert" className={errorTextClass}>
              {boundsError}
            </p>
          ) : (
            <p className="text-xs text-muted">{t("designer.inspector.boundsSummary", { minimum: min, maximum: max, count: min, ceiling: REPEAT_CEILING })}</p>
          )}
          <Checkbox label={t("designer.inspector.allowAdd")} checked={repeat.allowAdd} disabled={!canDesign || (!repeat.allowAdd && repeat.minOccurrences < 1)} onCheckedChange={(checked) => (checked || repeat.minOccurrences >= 1 ? update({ allowAdd: checked }) : undefined)} helpText={repeat.minOccurrences < 1 ? t("designer.inspector.allowAddHelp") : undefined} />
          <Checkbox label={t("designer.inspector.allowRemove")} checked={repeat.allowRemove} disabled={!canDesign} onCheckedChange={(checked) => update({ allowRemove: checked })} />
          <Checkbox label={t("designer.inspector.allowReorder")} checked={repeat.allowReorder} disabled={!canDesign} onCheckedChange={(checked) => update({ allowReorder: checked })} />
          <p className="text-xs text-muted">{t("designer.inspector.entryIdentity")}</p>
        </>
      ) : null}
    </div>
  );
}

function SlotOptions(props: DesignerInspectorProps & { sectionIndex: number; target: PlacementTarget }) {
  const { layout, onChange, sectionIndex, target, fields, relationships, canDesign } = props;
  const t = useText();
  const section = layout.sections[sectionIndex]!;
  const placed = placedIds(layout);
  // A section that allows multiple entries offers only its group's fields; every other section only record-level fields.
  const groupId = section.repeat?.groupDefinitionId ?? null;
  // Phase C16 (OD-AI-8): retired fields are never offered; deprecated ones only when the designer asks for them (with a warning).
  const lifecycleText = useLifecycleText();
  const [showDeprecated, setShowDeprecated] = useState(false);
  const hasDeprecated = fields.some((field) => field.lifecycleStatus === "Deprecated" && !placed.fieldIds.has(field.fieldDefinitionId) && (field.groupDefinitionId ?? null) === groupId);
  const options = [
    ...fields.filter((field) => !placed.fieldIds.has(field.fieldDefinitionId) && (field.groupDefinitionId ?? null) === groupId && field.lifecycleStatus !== "Retired" && (showDeprecated || field.lifecycleStatus !== "Deprecated")).map((field) => ({ value: `field:${field.fieldDefinitionId}`, label: field.fieldDataType === "File" ? t("designer.inspector.slotDocuments", { name: field.fieldDisplayName }) : t("designer.inspector.slotField", { name: field.fieldDisplayName, type: field.fieldDataType === "Option" ? t("designer.fields.dataType.Option") : fieldTypeLabel(t, field.fieldDataType) }) })),
    ...(groupId ? [] : relationships.filter((relationship) => !placed.relationshipIds.has(relationship.formRelationshipDefinitionId)).map((relationship) => ({ value: `relationship:${relationship.formRelationshipDefinitionId}`, label: t("designer.inspector.slotRelated", { name: relationship.relationshipDisplayName }) }))),
  ];
  const [choice, setChoice] = useState<string | undefined>(undefined);
  const [width, setWidth] = useState("1");
  const [problem, setProblem] = useState<string | null>(null);
  // FD-01: widths that do not fit the free cells from this column are offered but disabled (a new row fits any width).
  const roomHere = maxSpanAt(sectionGrid(section), target.row, target.column);
  if (!canDesign) {
    return <p className="text-sm text-muted">{t("designer.inspector.viewOnly")}</p>;
  }
  const place = () => {
    if (!choice) {
      return;
    }
    const [kind, id] = choice.split(":", 2) as [string, string];
    const columnSpan = Number(width) as 1 | 2 | 3 | 4;
    let element: LayoutElement;
    if (kind === "relationship") {
      const relationship = relationships.find((candidate) => candidate.formRelationshipDefinitionId === id)!;
      element = { kind: "relatedFormList", formRelationshipDefinitionId: id, label: relationship.relationshipDisplayName, layout: { columnSpan, startOnNewRow: false }, summaryFieldKeys: [] };
    } else {
      const field = fields.find((candidate) => candidate.fieldDefinitionId === id)!;
      element = newElementFor(field, columnSpan);
    }
    const placed = placeAtCell(layout, sectionIndex, element, target.row, target.column);
    if (!placed.ok) {
      setProblem(refusalMessage(placed.reason));
      props.announce(refusalMessage(placed.reason));
      return;
    }
    onChange(placed.layout);
    props.onSelect({ kind: "element", key: elementKey(element) });
    props.announce(t("designer.inspector.placedIn", { name: element.label, section: section.title ?? section.sectionKey }));
  };
  return (
    <div className="flex flex-col gap-3">
      <p className="text-sm text-muted">{t("designer.inspector.slotLocation", { row: target.row, column: target.column, section: section.title ?? section.sectionKey })}</p>
      <Select label={t("designer.inspector.placeExisting")} value={choice} onValueChange={setChoice} options={options} placeholder={t(options.length === 0 ? "designer.inspector.everyFieldPlaced" : "designer.inspector.chooseField")} disabled={options.length === 0} />
      {hasDeprecated ? (
        <Checkbox
          label={lifecycleText("formLifecycle.field.showDeprecated")}
          checked={showDeprecated}
          onCheckedChange={(checked) => {
            setShowDeprecated(checked === true);
            if (checked !== true && choice && fields.some((field) => `field:${field.fieldDefinitionId}` === choice && field.lifecycleStatus === "Deprecated")) {
              setChoice(undefined);
            }
          }}
        />
      ) : null}
      {choice && fields.some((field) => `field:${field.fieldDefinitionId}` === choice && field.lifecycleStatus === "Deprecated") ? (
        <StatusMessage tone="warning" title={lifecycleText("formLifecycle.field.deprecatedChosenTitle")}>
          {lifecycleText("formLifecycle.field.deprecatedChosen")}
        </StatusMessage>
      ) : null}
      <Select
        label={t("designer.inspector.width")}
        value={width}
        onValueChange={(value) => {
          setWidth(value);
          setProblem(null);
        }}
        options={widthOptions(t).map((option) => (Number(option.value) > roomHere ? { ...option, label: t("designer.inspector.widthNoRoomHere", { label: option.label }), disabled: true } : option))}
      />
      {problem ? (
        <p role="alert" className={errorTextClass}>
          {problem}
        </p>
      ) : null}
      <div>
        <Button disabled={!choice} onClick={place}>
          {t("designer.inspector.placeHere")}
        </Button>
      </div>
      <div className="flex flex-col gap-2 border-t border-line pt-3">
        <p className="text-sm font-medium">{t("designer.inspector.createNew")}</p>
        <div className="flex flex-wrap gap-2">
          <Button size="sm" variant="secondary" onClick={() => props.onCreateAt("field", target)}>
            {t(groupId ? "designer.inspector.newFieldEntry" : "designer.inspector.newField")}
          </Button>
          {groupId ? null : (
            <>
              <Button size="sm" variant="secondary" onClick={() => props.onCreateAt("documents", target)}>
                {t("designer.inspector.newDocuments")}
              </Button>
              <Button size="sm" variant="secondary" onClick={props.onOpenRelatedForms}>
                {t("designer.inspector.relatedFormList")}
              </Button>
            </>
          )}
        </div>
      </div>
    </div>
  );
}

/** The draft element for a newly placed catalog field (documents get a document-collection element with safe upload defaults). */
export function newElementFor(field: Pick<FieldDefinitionResponse, "fieldDefinitionId" | "fieldDisplayName" | "fieldDataType"> & { optionSelectionMode?: string | undefined }, columnSpan: 1 | 2 | 3 | 4): LayoutElement {
  if (field.fieldDataType === "File") {
    return { kind: "documentCollection", fieldDefinitionId: field.fieldDefinitionId, label: field.fieldDisplayName, required: false, layout: { columnSpan, startOnNewRow: false }, upload: { allowMultiple: true, maxFiles: 20, maxFileSizeBytes: 50 * 1024 * 1024, allowedContentTypes: ["application/pdf", "image/png", "image/jpeg"] } };
  }
  // The control of a dropdown follows the field's permanent selection mode: choose-one is a select, choose-several a multiselect.
  const control = field.fieldDataType === "Option" && field.optionSelectionMode === "Multiple" ? "multiselect" : (CONTROLS_BY_TYPE[field.fieldDataType as FieldDataType]?.[0] ?? "text");
  return { kind: "field", fieldDefinitionId: field.fieldDefinitionId, control, label: field.fieldDisplayName, required: false, layout: { columnSpan, startOnNewRow: false } };
}
