import type { FieldDefinitionResponse } from "@enterpriseforms/api-client";
import { appendCondition, asGroup, candidateFilterParents, candidateSources, conditionProblem, fieldScopes, findOptionFilterCycle, findRuleCycle, newComparison, removeNode, replaceNode, type ConditionPath } from "@enterpriseforms/form-designer";
import {
  allowedOperators,
  ConditionSummary,
  comparisonsOf,
  sourceLanguageOf,
  evaluateRuleStates,
  splitSelection,
  RULE_MAX_DEPTH,
  RULE_MAX_NODES,
  type ComparisonOperator,
  type FieldElement,
  type FormLayout,
  type RuleCondition,
  type RuleField,
} from "@enterpriseforms/form-renderer";
import { Badge, Button, Checkbox, errorTextClass, legendClass, Select, StatusMessage, TextArea, TextInput } from "@enterpriseforms/ui";
import { useState } from "react";
import { useText, type DesignerPageText } from "../i18n";
import { fragments, slot } from "../translations/languageName";
import { langAttributes } from "@enterpriseforms/i18n";
import { codeLabel, type PlainTextKey } from "./AddFieldDialog";

type Source = RuleField & { fieldDisplayName: string };

const toSource = (field: FieldDefinitionResponse): Source => ({ fieldDefinitionId: field.fieldDefinitionId, fieldKey: field.fieldKey, fieldDataType: field.fieldDataType, optionSelectionMode: field.optionSelectionMode, fieldDisplayName: field.fieldDisplayName });

const countNodes = (node: RuleCondition): number => ("conditions" in node ? 1 + node.conditions.reduce((sum, child) => sum + countNodes(child), 0) : 1);

/** Catalog keys of the comparison operators, keyed by the stable operator code (Phase C14). */
const OPERATOR_KEY: Readonly<Record<string, PlainTextKey>> = {
  equals: "designer.rules.operator.equals",
  notEquals: "designer.rules.operator.notEquals",
  contains: "designer.rules.operator.contains",
  greaterThan: "designer.rules.operator.greaterThan",
  lessThan: "designer.rules.operator.lessThan",
  in: "designer.rules.operator.in",
  notIn: "designer.rules.operator.notIn",
  isEmpty: "designer.rules.operator.isEmpty",
  isNotEmpty: "designer.rules.operator.isNotEmpty",
};

const operatorLabel = (t: DesignerPageText, operator: string) => codeLabel(t, OPERATOR_KEY, operator);

/**
 * Conditional rules tab of Field Properties (Phase C2; Phase C3 designer UX refinement relocated dependent-dropdown
 * choices to their own "Dropdown choices and dependent choices" tab — see `DependentChoices` below): Show in form,
 * Read-only, a visibility rule, a required-if rule and the opt-in clear-when-hidden behaviour. Everything edits the
 * draft element (undoable, saved with Save draft); the server validates the same rules on save and publish and
 * enforces them on every record write.
 */
export function RulesTab({ layout, element, field, fields, canDesign, onElementChange }: { layout: FormLayout; element: FieldElement; field: FieldDefinitionResponse; fields: readonly FieldDefinitionResponse[]; canDesign: boolean; onElementChange: (next: FieldElement) => void }) {
  const t = useText();
  const sources = fields.map(toSource);
  const candidates = candidateSources(layout, field.fieldDefinitionId, sources, (source) => allowedOperators(source).length > 0) as Source[];
  const cycle = findRuleCycle(layout);
  const named = (id: string) => sources.find((source) => source.fieldDefinitionId === id)?.fieldDisplayName ?? t("designer.rules.unknownField");

  const set = (patch: Partial<FieldElement>, remove: Array<keyof FieldElement> = []) => {
    const next: FieldElement = { ...element, ...patch };
    for (const key of remove) {
      delete next[key];
    }
    onElementChange(next);
  };
  const required = element.required === true;
  const noSources = candidates.length === 0;
  const startRule = (): RuleCondition => {
    const first = candidates[0]!;
    return { op: "and", conditions: [newComparison(first.fieldDefinitionId, allowedOperators(first))] };
  };

  return (
    <div className="flex flex-col gap-4">
      <section aria-label={t("designer.rules.behaviorAria")} className="flex flex-col gap-1">
        <h3 className="text-sm font-semibold">{t("designer.rules.behavior")}</h3>
        <Checkbox
          label={t("designer.rules.showInForm")}
          checked={element.showInForm !== false}
          disabled={!canDesign}
          helpText={t("designer.rules.showInFormHelp")}
          onCheckedChange={(checked) => (checked ? set({}, ["showInForm"]) : set({ showInForm: false }))}
        />
        {element.showInForm === false && (required || element.requiredWhen) ? <p className={errorTextClass}>{t("designer.rules.notShownRequired")}</p> : null}
        <Checkbox
          label={t("designer.rules.readOnly")}
          checked={element.readOnly === true}
          disabled={!canDesign}
          helpText={t("designer.rules.readOnlyHelp")}
          onCheckedChange={(checked) => (checked ? set({ readOnly: true }) : set({}, ["readOnly"]))}
        />
      </section>

      <section aria-label={t("designer.rules.visibilityAria")} className="flex flex-col gap-2">
        <h3 className="text-sm font-semibold">{t("designer.rules.visibility")}</h3>
        <Checkbox
          label={t("designer.rules.showWhen")}
          checked={element.visibleWhen !== undefined}
          disabled={!canDesign || (noSources && element.visibleWhen === undefined)}
          onCheckedChange={(checked) => (checked ? set({ visibleWhen: startRule() }) : set({}, ["visibleWhen", "clearWhenHidden"]))}
        />
        {noSources && element.visibleWhen === undefined ? <p className="text-xs text-muted">{t("designer.rules.placeOtherField")}</p> : null}
        {element.visibleWhen ? (
          <>
            <ConditionEditor ruleKind="visibility" label={t("designer.rules.visibility")} contentLanguage={sourceLanguageOf(layout)} root={element.visibleWhen} candidates={candidates} fields={fields} canDesign={canDesign} onChange={(next) => (next ? set({ visibleWhen: next }) : set({}, ["visibleWhen", "clearWhenHidden"]))} />
            <Checkbox
              label={t("designer.rules.clearWhenHidden")}
              checked={element.clearWhenHidden === true}
              disabled={!canDesign}
              helpText={t("designer.rules.clearWhenHiddenHelp")}
              onCheckedChange={(checked) => (checked ? set({ clearWhenHidden: true }) : set({}, ["clearWhenHidden"]))}
            />
          </>
        ) : null}
      </section>

      <section aria-label={t("designer.rules.requiredAria")} className="flex flex-col gap-2">
        <h3 className="text-sm font-semibold">{t("designer.rules.required")}</h3>
        <p className="text-xs text-muted">{t(required ? "designer.rules.alwaysRequired" : "designer.rules.optionalUnless")}</p>
        <Checkbox
          label={t("designer.rules.requiredWhen")}
          checked={element.requiredWhen !== undefined}
          disabled={!canDesign || (noSources && element.requiredWhen === undefined)}
          onCheckedChange={(checked) => (checked ? set({ requiredWhen: startRule() }) : set({}, ["requiredWhen"]))}
        />
        {element.requiredWhen ? <ConditionEditor ruleKind="required" label={t("designer.rules.required")} contentLanguage={sourceLanguageOf(layout)} root={element.requiredWhen} candidates={candidates} fields={fields} canDesign={canDesign} onChange={(next) => (next ? set({ requiredWhen: next }) : set({}, ["requiredWhen"]))} /> : null}
      </section>

      {cycle ? (
        <StatusMessage tone="danger" title={t("designer.rules.cycleTitle")}>
          {fragments(t("designer.rules.cycleBody", { path: slot("path") }), { path: <CyclePath connector={t("designer.rules.cyclePathConnector")} ids={cycle} name={named} known={(id) => sources.some((source) => source.fieldDefinitionId === id)} language={sourceLanguageOf(layout)} /> })}
        </StatusMessage>
      ) : null}

      {element.visibleWhen || element.requiredWhen ? <TryIt layout={layout} element={element} sources={sources} fields={fields} /> : null}
    </div>
  );
}

const byOrder = (a: { optionSortOrder: number | string }, b: { optionSortOrder: number | string }) => Number(a.optionSortOrder) - Number(b.optionSortOrder);

/**
 * Dependent dropdown (Phase C3): this dropdown offers only the choices that fit another dropdown's selection, mapped by
 * stable option keys (labels can change freely). A choice left unmapped is always available. Saved with the draft and
 * validated by the server (parent, keys, scope and no loops); the server refuses records whose selections do not fit.
 * Rendered from the "Dropdown choices and dependent choices" tab (Phase C3 designer UX refinement), alongside the
 * dropdown's own option list — not from the Conditional rules tab, so the two kinds of choice configuration are not
 * split across two different tabs.
 */
export function DependentChoices({ layout, element, field, fields, canDesign, onElementChange }: { layout: FormLayout; element: FieldElement; field: FieldDefinitionResponse; fields: readonly FieldDefinitionResponse[]; canDesign: boolean; onElementChange: (next: FieldElement) => void }) {
  // C14: field names and option labels are designer texts in the form's source language; inside interface sentences they keep it.
  const source = langAttributes(sourceLanguageOf(layout));
  const inSource = (name: string) => <span {...source}>{name}</span>;
  const t = useText();
  const candidates = candidateFilterParents(layout, field.fieldDefinitionId, fields.map(toSource)).map((candidate) => fields.find((f) => f.fieldDefinitionId === candidate.fieldDefinitionId)!);
  const filter = element.optionFilter;
  const parent = filter ? fields.find((candidate) => candidate.fieldDefinitionId === filter.parentFieldDefinitionId) : undefined;
  const parentChoices = parent ? (candidates.some((candidate) => candidate.fieldDefinitionId === parent.fieldDefinitionId) ? candidates : [parent, ...candidates]) : candidates;
  const childOptions = [...field.options].filter((option) => option.isActive || filter?.parentOptionKeysByOption[option.optionKey] !== undefined).sort(byOrder);
  const parentOptions = parent ? [...parent.options].filter((option) => option.isActive).sort(byOrder) : [];
  const cycle = findOptionFilterCycle(layout);
  const scopes = fieldScopes(layout);
  const named = (id: string) => fields.find((candidate) => candidate.fieldDefinitionId === id)?.fieldDisplayName ?? t("designer.rules.unknownField");
  const write = (next: FieldElement["optionFilter"]) => {
    const updated: FieldElement = { ...element };
    if (next) {
      updated.optionFilter = next;
    } else {
      delete updated.optionFilter;
    }
    onElementChange(updated);
  };
  const setMapping = (childKey: string, parentKeys: string[]) => {
    if (!filter) {
      return;
    }
    const map = { ...filter.parentOptionKeysByOption };
    if (parentKeys.length > 0) {
      map[childKey] = parentKeys;
    } else {
      delete map[childKey];
    }
    write({ ...filter, parentOptionKeysByOption: map });
  };
  return (
    <section aria-label={t("designer.rules.dependentTitle")} className="flex flex-col gap-2">
      <h3 className="text-sm font-semibold">{t("designer.rules.dependentTitle")}</h3>
      <p className="text-xs text-muted">{t("designer.rules.dependentIntro")}</p>
      <Checkbox
        label={t("designer.rules.filterByDropdown")}
        checked={filter !== undefined}
        disabled={!canDesign || (candidates.length === 0 && filter === undefined)}
        onCheckedChange={(checked) => (checked && candidates[0] ? write({ parentFieldDefinitionId: candidates[0].fieldDefinitionId, parentOptionKeysByOption: {} }) : write(undefined))}
      />
      {candidates.length === 0 && filter === undefined ? <p className="text-xs text-muted">{t(scopes.get(field.fieldDefinitionId) ? "designer.rules.placeDropdownInSection" : "designer.rules.placeDropdownOutside")}</p> : null}
      {filter && parent ? (
        <>
          <Select label={t("designer.rules.dependsOn")} value={parent.fieldDefinitionId} disabled={!canDesign} options={parentChoices.map((candidate) => ({ value: candidate.fieldDefinitionId, label: candidate.fieldDisplayName, ...source }))} onValueChange={(id) => id !== parent.fieldDefinitionId && write({ parentFieldDefinitionId: id, parentOptionKeysByOption: {} })} />
          <p className="text-xs text-muted">{fragments(t("designer.rules.tickHelp", { parent: slot("parent") }), { parent: inSource(parent.fieldDisplayName) })}</p>
          {childOptions.map((option) => {
            const mapped = filter.parentOptionKeysByOption[option.optionKey] ?? [];
            return (
              <fieldset key={option.optionKey} className="flex flex-col gap-1 rounded-control border border-line p-2" data-dependent-choice={option.optionKey}>
                <legend className={`px-1 ${legendClass}`}>
                  {mapped.length === 0
                    ? fragments(t("designer.rules.choiceAlways", { option: slot("option") }), { option: inSource(option.optionDisplayText) })
                    : fragments(t("designer.rules.choiceWhen", { option: slot("option"), parent: slot("parent"), values: slot("values") }), {
                        option: inSource(option.optionDisplayText),
                        parent: inSource(parent.fieldDisplayName),
                        values: mapped.map((key, index) => (
                          <span key={key}>
                            {index > 0 ? ` ${t("designer.rules.valuesOr")} ` : null}
                            {inSource(parent.options.find((candidate) => candidate.optionKey === key)?.optionDisplayText ?? key)}
                          </span>
                        )),
                      })}
                </legend>
                {parentOptions.map((parentOption) => (
                  <Checkbox
                    key={parentOption.optionKey}
                    label={fragments(t("designer.rules.choiceWhenOption", { option: slot("option"), parentOption: slot("parentOption") }), { option: inSource(option.optionDisplayText), parentOption: inSource(parentOption.optionDisplayText) })}
                    checked={mapped.includes(parentOption.optionKey)}
                    disabled={!canDesign}
                    onCheckedChange={(checked) => setMapping(option.optionKey, parentOptions.map((candidate) => candidate.optionKey).filter((key) => (key === parentOption.optionKey ? checked : mapped.includes(key))))}
                  />
                ))}
              </fieldset>
            );
          })}
        </>
      ) : null}
      {cycle ? (
        <StatusMessage tone="danger" title={t("designer.rules.filterCycleTitle")}>
          {fragments(t("designer.rules.filterCycleBody", { path: slot("path") }), { path: <CyclePath connector={t("designer.rules.cyclePathConnector")} ids={cycle} name={named} known={(id) => fields.some((candidate) => candidate.fieldDefinitionId === id)} language={sourceLanguageOf(layout)} /> })}
        </StatusMessage>
      ) : null}
    </section>
  );
}

/**
 * `ruleKind` is the stable identifier of the rule (`visibility` / `required`) used for test and data attributes; `label` is
 * its interface text, used only in accessible names (Phase C14: identifiers never derive from translated text).
 */
function ConditionEditor({ ruleKind, label, contentLanguage, root, candidates, fields, canDesign, onChange }: { ruleKind: "visibility" | "required"; label: string; contentLanguage: string; root: RuleCondition; candidates: Source[]; fields: readonly FieldDefinitionResponse[]; canDesign: boolean; onChange: (next: RuleCondition | undefined) => void }) {
  const t = useText();
  const group = asGroup(root);
  const all = fields.map(toSource);
  const fieldsById = new Map(all.map((source) => [source.fieldDefinitionId, source]));
  const problem = conditionProblem(group, fieldsById);
  const nodes = countNodes(group);
  const commit = (next: RuleCondition | undefined) => onChange(next);
  const optionLabel = (fieldId: string, key: string) => fields.find((candidate) => candidate.fieldDefinitionId === fieldId)?.options.find((option) => option.optionKey === key)?.optionDisplayText ?? key;

  function renderNode(node: RuleCondition, path: ConditionPath, depth: number, position: string): React.ReactNode {
    if ("conditions" in node) {
      const canAdd = canDesign && nodes < RULE_MAX_NODES && candidates.length > 0;
      const first = candidates[0];
      return (
        <fieldset key={path.join(".")} className="flex flex-col gap-2 rounded-control border border-line bg-page p-2" aria-label={t(node.op === "not" ? "designer.rules.negatedGroupAria" : "designer.rules.groupAria", { label, position })}>
          <div className="flex flex-wrap items-center gap-2">
            {node.op === "not" ? (
              <Badge tone="neutral">{t("designer.rules.not")}</Badge>
            ) : (
              <Select
                label={t("designer.rules.groupMatches", { label, position })}
                value={node.op}
                disabled={!canDesign}
                options={[
                  { value: "and", label: t("designer.rules.matchAll") },
                  { value: "or", label: t("designer.rules.matchAny") },
                ]}
                onValueChange={(value) => commit(replaceNode(group, path, { ...node, op: value as "and" | "or" }))}
              />
            )}
          </div>
          {node.conditions.map((child, index) => renderNode(child, [...path, index], depth + 1, `${position}.${index + 1}`))}
          {node.op !== "not" && canDesign ? (
            <div className="flex flex-wrap gap-2">
              <Button size="sm" variant="secondary" disabled={!canAdd} onClick={() => first && commit(appendCondition(group, path, newComparison(first.fieldDefinitionId, allowedOperators(first))))}>
                {t("designer.rules.addCondition")}
              </Button>
              <Button size="sm" variant="secondary" disabled={!canAdd || depth + 1 >= RULE_MAX_DEPTH} onClick={() => first && commit(appendCondition(group, path, { op: "and", conditions: [newComparison(first.fieldDefinitionId, allowedOperators(first))] }))}>
                {t("designer.rules.addGroup")}
              </Button>
              {path.length > 0 ? (
                <Button size="sm" variant="ghost" onClick={() => commit(removeNode(group, path))}>
                  {t("designer.rules.removeGroup")}
                </Button>
              ) : null}
            </div>
          ) : null}
        </fieldset>
      );
    }
    const source = fieldsById.get(node.fieldDefinitionId);
    const sourceCandidates = candidates.some((candidate) => candidate.fieldDefinitionId === node.fieldDefinitionId) || !source ? candidates : [source, ...candidates];
    const operators = source ? allowedOperators(source) : [];
    const rowProblem = conditionProblem(node, fieldsById);
    return (
      <div key={path.join(".")} className="flex flex-col gap-2 rounded-control border border-line bg-surface p-2" data-condition-row={position}>
        <Select
          label={t("designer.rules.conditionField", { label, position })}
          value={node.fieldDefinitionId}
          disabled={!canDesign}
          options={sourceCandidates.map((candidate) => ({ value: candidate.fieldDefinitionId, label: candidate.fieldDisplayName }))}
          onValueChange={(id) => {
            const next = fieldsById.get(id);
            if (next) {
              commit(replaceNode(group, path, newComparison(id, allowedOperators(next))));
            }
          }}
        />
        <Select
          label={t("designer.rules.conditionOperator", { label, position })}
          value={node.op}
          disabled={!canDesign}
          options={operators.map((operator) => ({ value: operator, label: operatorLabel(t, operator) }))}
          onValueChange={(operator) => commit(replaceNode(group, path, switchOperator(node, operator as ComparisonOperator)))}
        />
        {source ? <OperandEditor label={t("designer.rules.conditionLabel", { label, position })} field={fields.find((candidate) => candidate.fieldDefinitionId === node.fieldDefinitionId)!} condition={node} disabled={!canDesign} onChange={(next) => commit(replaceNode(group, path, next))} /> : null}
        {rowProblem ? (
          <p role="alert" className={errorTextClass}>
            {rowProblem}
          </p>
        ) : null}
        {canDesign ? (
          <div>
            <Button size="sm" variant="ghost" onClick={() => commit(removeNode(group, path))}>
              {t("designer.rules.removeCondition", { position })}
            </Button>
          </div>
        ) : null}
      </div>
    );
  }

  return (
    <div className="flex flex-col gap-2" data-rule-editor={ruleKind}>
      {renderNode(group, [], 0, "1")}
      {/* R-PG036-7: the summary is worded in the interface language; field names and option labels carry the form's source language. */}
      <p className="text-xs text-muted">
        <ConditionSummary data-testid={`${ruleKind}-summary`} condition={group} fieldsById={new Map(all.map((source) => [source.fieldDefinitionId, source]))} optionLabel={optionLabel} contentLanguage={contentLanguage} />
      </p>
      {problem ? <p className="text-xs text-muted">{t("designer.rules.completeCondition")}</p> : null}
    </div>
  );
}

/** Switching operators keeps the operand when its shape still fits, otherwise starts the new shape empty. */
function switchOperator(node: Extract<RuleCondition, { fieldDefinitionId: string }>, operator: ComparisonOperator): RuleCondition {
  const base = { fieldDefinitionId: node.fieldDefinitionId };
  if (operator === "isEmpty" || operator === "isNotEmpty") {
    return { op: operator, ...base };
  }
  if (operator === "in" || operator === "notIn") {
    return { op: operator, ...base, values: node.values ?? (node.value ? [node.value] : []) };
  }
  return { op: operator, ...base, value: node.value ?? node.values?.[0] ?? "" };
}

function OperandEditor({ label, field, condition, disabled, onChange }: { label: string; field: FieldDefinitionResponse; condition: Extract<RuleCondition, { fieldDefinitionId: string }>; disabled: boolean; onChange: (next: RuleCondition) => void }) {
  const t = useText();
  if (condition.op === "isEmpty" || condition.op === "isNotEmpty") {
    return null;
  }
  const activeOptions = [...field.options].filter((option) => option.isActive).sort((a, b) => Number(a.optionSortOrder) - Number(b.optionSortOrder));
  const isOption = field.fieldDataType === "Option";
  if (condition.op === "in" || condition.op === "notIn") {
    const values = condition.values ?? [];
    if (isOption) {
      return (
        <fieldset className="flex flex-col gap-1 border-0 p-0">
          <legend className={legendClass}>{t("designer.rules.operandValues", { label })}</legend>
          {activeOptions.map((option) => (
            <Checkbox key={option.optionKey} label={option.optionDisplayText} checked={values.includes(option.optionKey)} disabled={disabled} onCheckedChange={(checked) => onChange({ ...condition, values: checked ? [...values, option.optionKey] : values.filter((value) => value !== option.optionKey) })} />
          ))}
        </fieldset>
      );
    }
    return <TextArea label={t("designer.rules.operandValuesLines", { label })} rows={3} value={values.join("\n")} disabled={disabled} maxLength={2000} onChange={(event) => onChange({ ...condition, values: event.target.value.split("\n").map((line) => line.trim()).filter(Boolean) })} />;
  }
  const value = condition.value ?? "";
  if (isOption) {
    const multi = field.optionSelectionMode === "Multiple" && (condition.op === "equals" || condition.op === "notEquals");
    if (multi) {
      const selected = splitSelection(value);
      return (
        <fieldset className="flex flex-col gap-1 border-0 p-0">
          <legend className={legendClass}>{t("designer.rules.operandSelection", { label })}</legend>
          {activeOptions.map((option) => (
            <Checkbox key={option.optionKey} label={option.optionDisplayText} checked={selected.includes(option.optionKey)} disabled={disabled} onCheckedChange={(checked) => onChange({ ...condition, value: activeOptions.map((candidate) => candidate.optionKey).filter((key) => (key === option.optionKey ? checked : selected.includes(key))).join(",") })} />
          ))}
        </fieldset>
      );
    }
    return <Select label={t("designer.rules.operandValue", { label })} value={value || undefined} disabled={disabled} options={activeOptions.map((option) => ({ value: option.optionKey, label: option.optionDisplayText }))} placeholder={t("designer.rules.chooseOption")} onValueChange={(next) => onChange({ ...condition, value: next })} />;
  }
  switch (field.fieldDataType) {
    case "Boolean":
      return <Select label={t("designer.rules.operandValue", { label })} value={value || undefined} disabled={disabled} options={[{ value: "true", label: t("designer.rules.yesChecked") }, { value: "false", label: t("designer.rules.noUnchecked") }]} placeholder={t("designer.rules.choose")} onValueChange={(next) => onChange({ ...condition, value: next })} />;
    case "Date":
      return <TextInput label={t("designer.rules.operandValue", { label })} type="date" value={value} disabled={disabled} onChange={(event) => onChange({ ...condition, value: event.target.value })} />;
    case "DateTime":
      return <TextInput label={t("designer.rules.operandValue", { label })} type="datetime-local" value={toLocal(value)} disabled={disabled} onChange={(event) => onChange({ ...condition, value: fromLocal(event.target.value) })} />;
    case "Integer":
    case "Decimal":
      return <TextInput label={t("designer.rules.operandValue", { label })} inputMode="decimal" value={value} disabled={disabled} onChange={(event) => onChange({ ...condition, value: event.target.value.trim() })} />;
    default:
      return <TextInput label={t("designer.rules.operandValue", { label })} value={value} maxLength={200} disabled={disabled} onChange={(event) => onChange({ ...condition, value: event.target.value.replace(/[<>]/g, "") })} />;
  }
}

const pad = (n: number) => String(n).padStart(2, "0");
function toLocal(wire: string): string {
  const parsed = new Date(wire);
  return !wire || Number.isNaN(parsed.getTime()) ? "" : `${parsed.getFullYear()}-${pad(parsed.getMonth() + 1)}-${pad(parsed.getDate())}T${pad(parsed.getHours())}:${pad(parsed.getMinutes())}`;
}
function fromLocal(local: string): string {
  const parsed = new Date(local);
  return !local || Number.isNaN(parsed.getTime()) ? "" : parsed.toISOString().replace(/\.\d{3}Z$/, "Z");
}

/** Evaluates this field's rules for synthetic sample values of the fields they read; nothing here is saved or sent. */
function TryIt({ layout, element, sources, fields }: { layout: FormLayout; element: FieldElement; sources: Source[]; fields: readonly FieldDefinitionResponse[] }) {
  const t = useText();
  const [samples, setSamples] = useState<Record<string, string>>({});
  const referenced = [...new Set([...comparisonsOf(element.visibleWhen), ...comparisonsOf(element.requiredWhen)].map((comparison) => comparison.fieldDefinitionId))];
  const elements = layout.sections.flatMap((section) => section.elements).filter((candidate): candidate is FieldElement => candidate.kind === "field");
  const states = evaluateRuleStates(elements, new Map(sources.map((source) => [source.fieldDefinitionId, source])), new Map(Object.entries(samples)));
  const state = states.get(element.fieldDefinitionId);
  return (
    <section aria-label={t("designer.rules.tryAria")} className="flex flex-col gap-2 rounded-control border border-dashed border-input p-3">
      <h3 className="text-sm font-semibold">{t("designer.rules.tryTitle")}</h3>
      <p className="text-xs text-muted">{t("designer.rules.trySynthetic")}</p>
      {referenced.map((id) => {
        const field = fields.find((candidate) => candidate.fieldDefinitionId === id);
        if (!field) {
          return null;
        }
        const options = [...field.options].filter((option) => option.isActive).sort((a, b) => Number(a.optionSortOrder) - Number(b.optionSortOrder));
        const value = samples[id] ?? "";
        const set = (next: string) => setSamples((current) => ({ ...current, [id]: next }));
        if (field.fieldDataType === "Option" && field.optionSelectionMode === "Multiple") {
          const selected = splitSelection(value);
          return (
            <fieldset key={id} className="flex flex-col gap-1 border-0 p-0">
              <legend className={legendClass}>{t("designer.rules.sample", { name: field.fieldDisplayName })}</legend>
              {options.map((option) => (
                <Checkbox key={option.optionKey} label={option.optionDisplayText} checked={selected.includes(option.optionKey)} onCheckedChange={(checked) => set(options.map((candidate) => candidate.optionKey).filter((key) => (key === option.optionKey ? checked : selected.includes(key))).join(","))} />
              ))}
            </fieldset>
          );
        }
        if (field.fieldDataType === "Option") {
          return <Select key={id} label={t("designer.rules.sample", { name: field.fieldDisplayName })} value={value || undefined} options={options.map((option) => ({ value: option.optionKey, label: option.optionDisplayText }))} placeholder={t("designer.rules.sampleEmpty")} onValueChange={set} />;
        }
        if (field.fieldDataType === "Boolean") {
          return <Select key={id} label={t("designer.rules.sample", { name: field.fieldDisplayName })} value={value || undefined} options={[{ value: "true", label: t("designer.rules.yes") }, { value: "false", label: t("designer.rules.no") }]} placeholder={t("designer.rules.sampleEmpty")} onValueChange={set} />;
        }
        if (field.fieldDataType === "Date") {
          return <TextInput key={id} label={t("designer.rules.sample", { name: field.fieldDisplayName })} type="date" value={value} onChange={(event) => set(event.target.value)} />;
        }
        if (field.fieldDataType === "DateTime") {
          return <TextInput key={id} label={t("designer.rules.sample", { name: field.fieldDisplayName })} type="datetime-local" value={toLocal(value)} onChange={(event) => set(fromLocal(event.target.value))} />;
        }
        return <TextInput key={id} label={t("designer.rules.sample", { name: field.fieldDisplayName })} value={value} onChange={(event) => set(event.target.value)} />;
      })}
      <p role="status" aria-live="polite" className="text-sm font-medium" data-testid="rule-preview-result">
        {t("designer.rules.tryResult", { visibility: t(state?.visible === false ? "designer.rules.tryHidden" : "designer.rules.tryShown"), requirement: t(state?.required ? "designer.rules.tryRequired" : "designer.rules.tryOptional") })}
      </p>
    </section>
  );
}

/**
 * A dependency cycle as an ordered path (C14 phase 4): each field name is a designer text in the form's source language and is
 * marked with it; an unknown field's placeholder is interface text. The arrow separator keeps the order the path is followed in
 * (a list conjunction such as "a, b and c" would lose which field depends on which). The arrow is visual only (aria-hidden); assistive
 * technology reads the localized connector instead (C14 closure, owner condition: an accessible textual representation).
 */
export function CyclePath({ ids, name, known, language, connector }: { ids: readonly string[]; name: (id: string) => string; known: (id: string) => boolean; language: string; connector: string }) {
  return (
    <>
      {ids.map((id, index) => (
        <span key={`${id}-${index}`}>
          {index > 0 ? (
            <>
              <span aria-hidden="true"> → </span>
              <span className="sr-only"> {connector} </span>
            </>
          ) : null}
          {known(id) ? <span {...langAttributes(language)}>{name(id)}</span> : name(id)}
        </span>
      ))}
    </>
  );
}
