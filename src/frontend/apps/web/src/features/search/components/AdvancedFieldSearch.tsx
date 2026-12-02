import type { FieldSearchCapabilitiesResponse, FieldSearchCapabilityField } from "@enterpriseforms/api-client";
import { ActionIcons, Badge, Button, CatalogOptionPicker, helpTextClass, isUnavailableStatus, LoadingBlock, Select, StatusMessage, TextInput } from "@enterpriseforms/ui";
import { useEffect, useId, useState, type FormEvent, type ReactNode } from "react";
import { useText } from "../i18n";
import { withElement } from "../i18n/formName";
import { addCondition, arity, fieldFor, maximumConditions, newCondition, operatorLabel, removeCondition, setField, setOperator, setValue, validateConditions, type ConditionDraft, type ConditionErrors } from "./conditionModel";

export interface AdvancedFieldSearchProps {
  /** A form is selected in the main filters; advanced field search always runs over one form. */
  formSelected: boolean;
  /** Server capability response for the selected form (the only source of searchable fields and operators). */
  capabilities: FieldSearchCapabilitiesResponse | undefined;
  loading?: boolean | undefined;
  /** The capability request failed: nothing is offered (never a guessed field list). */
  loadFailed?: boolean | undefined;
  onRetryLoad?: (() => void) | undefined;
  /** Runs the search. Pass it only when the server reports field-value search available; otherwise Search records stays disabled. */
  onSearch?: ((conditions: ConditionDraft[]) => void) | undefined;
  searching?: boolean | undefined;
  defaultExpanded?: boolean | undefined;
  /**
   * false: the panel is always visible under a plain heading (the My Records side-by-side layout) and its controls stack in
   * one column. true (default): a disclosure, as in the gallery preview.
   */
  collapsible?: boolean | undefined;
  /** Shown above the conditions, e.g. the gallery's "synthetic preview" notice. */
  notice?: ReactNode;
}

/**
 * Advanced Search (PG-015, Phase C7; owner-approved layout): one or more conditions, each Field and Condition side by side
 * with the Value beneath, then Add condition and Search records. Conditions combine with AND. Fields, operators and option
 * choices come only from the server capability response; when it reports field-value search unavailable (Phase C7 M0:
 * trusted execution not enabled) every control is disabled and the reason is stated — nothing is searched.
 */
export function AdvancedFieldSearch({ formSelected, capabilities, loading, loadFailed, onRetryLoad, onSearch, searching, defaultExpanded = false, collapsible = true, notice }: AdvancedFieldSearchProps) {
  const t = useText();
  const headingId = useId();
  const panelId = useId();
  const unavailableId = useId();
  const [expandedState, setExpanded] = useState(defaultExpanded);
  const expanded = collapsible ? expandedState : true;
  const stacked = !collapsible;
  const [conditions, setConditions] = useState<ConditionDraft[]>(() => [newCondition()]);
  const [errors, setErrors] = useState<Map<string, ConditionErrors>>(new Map());
  const [attempted, setAttempted] = useState(false);
  const formId = capabilities?.formDefinitionId;
  // A different form has different fields: start again rather than keep conditions that refer to the previous form.
  useEffect(() => {
    setConditions([newCondition()]);
    setErrors(new Map());
    setAttempted(false);
  }, [formId]);

  const available = formSelected && capabilities?.fieldValueSearchAvailable === true;
  const executable = available && onSearch !== undefined && (capabilities?.fields.length ?? 0) > 0;
  const maximum = maximumConditions(capabilities);
  // Phase C7 M2: the fields are the Authority-approved ones this person may search. They can be chosen and conditions
  // composed even while execution is off (M3), so the controls reflect real permissions; Search records stays disabled.
  const fields = formSelected && !loadFailed ? (capabilities?.fields ?? []) : [];
  const composable = fields.length > 0;
  const update = (next: ConditionDraft[]) => {
    setConditions(next);
    if (attempted) {
      setErrors(validateConditions(next, capabilities));
    }
  };
  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (!executable) {
      return;
    }
    const found = validateConditions(conditions, capabilities);
    setAttempted(true);
    setErrors(found);
    if (found.size === 0) {
      onSearch(conditions);
    }
  };
  const unavailableReason = !formSelected ? null : loading ? null : loadFailed ? "failed" : capabilities && !capabilities.fieldValueSearchAvailable ? (capabilities.unavailableReasonCode ?? "UNAVAILABLE") : null;
  const notSearchable = capabilities?.notSearchableFields ?? [];
  // Field labels are form content (the projected layout's labels), shown as given and bidi-isolated; the reason is a code.
  const encryptedLabels = notSearchable.filter((field) => field.reasonCode === "ENCRYPTED").map((field) => field.displayLabel);
  const notApprovedLabels = notSearchable.filter((field) => field.reasonCode !== "ENCRYPTED").map((field) => field.displayLabel);

  return (
    <section aria-labelledby={headingId} className={stacked ? "flex flex-col gap-4" : "flex flex-col gap-3 border-t border-input pt-4"}>
      <h3 id={headingId} className="m-0 text-base font-semibold">
        {collapsible ? (
          <button type="button" aria-expanded={expanded} aria-controls={panelId} onClick={() => setExpanded((open) => !open)} className="flex min-h-control w-full items-center justify-between gap-3 rounded-control px-1 text-left">
            <span>{t("search.advanced.heading")}</span>
            <span className="flex items-center gap-2">
              {unavailableReason ? <Badge tone="neutral">{t("search.advanced.notAvailableBadge")}</Badge> : null}
              <svg aria-hidden="true" viewBox="0 0 16 16" className={`h-4 w-4 transition-transform ${expanded ? "rotate-180" : ""}`} fill="none" stroke="currentColor" strokeWidth="2">
                <path d="M4 6l4 4 4-4" />
              </svg>
            </span>
          </button>
        ) : (
          <span className="flex items-center gap-2">
            <ActionIcons.filters aria-hidden="true" focusable="false" strokeWidth={2} className="h-[1.125rem] w-[1.125rem] shrink-0" />
            <span>{t("search.advanced.heading")}</span>
            {unavailableReason ? <Badge tone="neutral">{t("search.advanced.notAvailableBadge")}</Badge> : null}
          </span>
        )}
      </h3>
      <div id={panelId} hidden={!expanded} className="flex flex-col gap-4">
        <p className={helpTextClass}>{t("search.advanced.intro")}</p>
        {notice}
        {!formSelected ? (
          <StatusMessage tone="info" title={t("search.advanced.chooseFormTitle")}>
            {t("search.advanced.chooseFormBody")}
          </StatusMessage>
        ) : null}
        {formSelected && loading ? <LoadingBlock label={t("search.advanced.loadingFields")} /> : null}
        {unavailableReason === "failed" ? (
          <StatusMessage tone="danger" title={t("search.advanced.loadFailedTitle")} actions={onRetryLoad ? <Button variant="secondary" size="sm" onClick={onRetryLoad}>{t("search.advanced.tryAgain")}</Button> : undefined}>
            {t("search.advanced.loadFailedBody")}
          </StatusMessage>
        ) : null}
        {unavailableReason && unavailableReason !== "failed" ? (
          <div id={unavailableId}>
            <StatusMessage tone="info" title={t("search.advanced.unavailableTitle")}>
              {unavailableReason === "TRUSTED_SEARCH_NOT_ENABLED"
                ? t("search.advanced.unavailable.TRUSTED_SEARCH_NOT_ENABLED")
                : unavailableReason === "FORM_PUBLICATION_PENDING"
                  ? t("search.advanced.unavailable.FORM_PUBLICATION_PENDING")
                  : t("search.advanced.unavailable.other")}
            </StatusMessage>
          </div>
        ) : null}
        {composable && !available ? (
          <p className={helpTextClass}>{t("search.advanced.composeOnly")}</p>
        ) : null}
        {available && fields.length === 0 ? (
          <StatusMessage tone="info" title={t("search.advanced.noFieldsTitle")}>
            {t("search.advanced.noFieldsBody")}
          </StatusMessage>
        ) : null}
        {notSearchable.length > 0 ? (
          <p className={helpTextClass}>
            {encryptedLabels.length > 0 ? <>{withElement(t("search.advanced.encryptedFields", { fields: "{fields}" }), "fields", <FieldLabels labels={encryptedLabels} />)} </> : null}
            {notApprovedLabels.length > 0 ? withElement(t("search.advanced.notApprovedFields", { fields: "{fields}" }), "fields", <FieldLabels labels={notApprovedLabels} />) : null}
          </p>
        ) : null}
        <form onSubmit={submit} noValidate aria-label={t("search.advanced.conditionsLabel")} className="flex flex-col gap-4">
          {conditions.map((condition, index) => (
            <ConditionRow
              key={condition.key}
              number={index + 1}
              condition={condition}
              field={fieldFor(capabilities, condition.fieldDefinitionId)}
              fields={fields}
              enabled={composable}
              errors={errors.get(condition.key) ?? {}}
              removable={conditions.length > 1}
              stacked={stacked}
              onFieldChange={(fieldId) => update(setField(conditions, condition.key, fieldId, capabilities))}
              onOperatorChange={(operator) => update(setOperator(conditions, condition.key, operator))}
              onValueChange={(part, text) => update(setValue(conditions, condition.key, part, text))}
              onRemove={() => update(removeCondition(conditions, condition.key))}
            />
          ))}
          <div className="flex flex-col gap-1.5">
            <div className={stacked ? "flex flex-col gap-3 [&>button]:w-full" : "flex flex-wrap items-start gap-2"}>
              <Button type="button" variant="secondary" icon={ActionIcons.add} disabled={!composable || conditions.length >= maximum} onClick={() => update(addCondition(conditions, maximum))} aria-describedby={unavailableReason ? unavailableId : undefined}>
                {t("search.advanced.addCondition")}
              </Button>
              <Button type="submit" icon={ActionIcons.search} disabled={!executable} busy={Boolean(searching)} aria-describedby={unavailableReason ? unavailableId : undefined}>
                {t("search.advanced.searchRecords")}
              </Button>
            </div>
            {composable ? <p className={helpTextClass}>{conditions.length >= maximum ? t("search.advanced.maximumReached", { count: maximum }) : t("search.advanced.maximumHint", { count: maximum })}</p> : null}
          </div>
        </form>
      </div>
    </section>
  );
}

interface ConditionRowProps {
  number: number;
  condition: ConditionDraft;
  field: FieldSearchCapabilityField | undefined;
  fields: readonly FieldSearchCapabilityField[];
  enabled: boolean;
  errors: ConditionErrors;
  removable: boolean;
  /** Single column (field, condition, value stacked) with no frame around a lone condition. */
  stacked: boolean;
  onFieldChange: (fieldDefinitionId: string) => void;
  onOperatorChange: (operator: string) => void;
  onValueChange: (part: "value" | "lowerBound" | "upperBound", text: string) => void;
  onRemove: () => void;
}

function ConditionRow({ number, condition, field, fields, enabled, errors, removable, stacked, onFieldChange, onOperatorChange, onValueChange, onRemove }: ConditionRowProps) {
  const t = useText();
  const kind = arity(condition.operator);
  const bare = stacked && !removable;
  const columns = stacked ? "grid-cols-1" : "sm:grid-cols-2";
  // Inside a <form>, Radix Select's hidden native select can report "" while its options change (for example when a new
  // field replaces the operator list); that is never a choice the person made, so it must not clear the condition.
  const chosen = (handler: (value: string) => void) => (value: string) => {
    if (value !== "") handler(value);
  };
  return (
    <fieldset className={`flex min-w-0 flex-col gap-3 ${bare ? "border-0 p-0" : "rounded-control border border-input p-3"}`}>
      <legend className={bare ? "sr-only" : "px-1 text-sm font-semibold text-body"}>{t("search.advanced.conditionLegend", { number })}</legend>
      <div className={`grid items-start gap-x-4 gap-y-3 ${columns}`}>
        <Select
          label={t("search.advanced.fieldLabel")}
          value={condition.fieldDefinitionId}
          placeholder={enabled && fields.length > 0 ? t("search.advanced.chooseField") : t("search.advanced.noSearchableFields")}
          options={fields.map((candidate) => ({ value: candidate.fieldDefinitionId, label: candidate.inCurrentVersion === false ? t("search.advanced.fieldNoLongerInForm", { field: candidate.displayLabel }) : candidate.displayLabel }))}
          disabled={!enabled || fields.length === 0}
          error={errors.field}
          onValueChange={chosen(onFieldChange)}
        />
        <Select
          label={t("search.advanced.conditionLabel")}
          value={condition.operator}
          placeholder={field ? t("search.advanced.chooseCondition") : t("search.advanced.chooseFieldFirst")}
          options={(field?.operators ?? []).map((operator) => ({ value: operator, label: operatorLabel(operator, field?.valueType) }))}
          disabled={!enabled || !field}
          error={errors.operator}
          onValueChange={chosen(onOperatorChange)}
        />
      </div>
      {kind === "range" && field ? (
        <div className={`grid items-start gap-x-4 gap-y-3 ${columns}`}>
          <ValueControl label={t("search.advanced.from")} field={field} text={condition.lowerBound} error={errors.lowerBound} enabled={enabled} onChange={(text) => onValueChange("lowerBound", text)} />
          <ValueControl label={t("search.advanced.to")} field={field} text={condition.upperBound} error={errors.upperBound} enabled={enabled} onChange={(text) => onValueChange("upperBound", text)} />
        </div>
      ) : kind === "none" && field ? (
        <p className={helpTextClass}>{t("search.advanced.noValueNeeded")}</p>
      ) : (
        <ValueControl label={t("search.advanced.value")} field={field} text={condition.value} error={errors.value} enabled={enabled && Boolean(field)} onChange={(text) => onValueChange("value", text)} />
      )}
      {removable ? (
        <div>
          <Button variant="ghost" size="sm" icon={ActionIcons.delete} aria-label={t("search.advanced.removeConditionLabel", { number })} onClick={onRemove}>
            {t("search.advanced.remove")}
          </Button>
        </div>
      ) : null}
    </fieldset>
  );
}

function ValueControl({ label, field, text, error, enabled, onChange }: { label: string; field: FieldSearchCapabilityField | undefined; text: string; error: string | undefined; enabled: boolean; onChange: (text: string) => void }) {
  const t = useText();
  if (field?.valueType === "Option") {
    // OD-C14b-5 (WP-0 §3.6): options the organization disabled (or a designer deactivated) stay searchable — they find historical
    // records — but are listed apart, in a "No longer available" group; no new value is chosen here. The capability response's
    // optional `availabilityStatus` per option drives it (absent from servers that do not send it: one plain list).
    const statusOf = (option: FieldSearchCapabilityField["options"][number]) => (option as typeof option & { availabilityStatus?: string | null }).availabilityStatus;
    const toChoice = (option: FieldSearchCapabilityField["options"][number]) => ({ value: option.fieldOptionId, label: option.displayText });
    const available = field.options.filter((option) => !isUnavailableStatus(statusOf(option))).map(toChoice);
    const unavailable = field.options.filter((option) => isUnavailableStatus(statusOf(option))).map(toChoice);
    return <CatalogOptionPicker label={label} value={text || undefined} placeholder={t("search.advanced.chooseOption")} options={available} unavailableOptions={unavailable} groupByContext={false} disabled={!enabled} error={error} onValueChange={(value) => value !== "" && onChange(value)} />;
  }
  const type = field?.valueType === "Date" ? "date" : field?.valueType === "DateTime" ? "datetime-local" : "text";
  const inputMode = field?.valueType === "Integer" ? "numeric" : field?.valueType === "Decimal" ? "decimal" : undefined;
  const helpText = field?.valueType === "DateTime" ? t("search.advanced.dateTimeHelp") : field?.valueType === "Decimal" ? t("search.advanced.decimalHelp") : undefined;
  return (
    <TextInput
      label={label}
      type={type}
      value={text}
      disabled={!enabled}
      autoComplete="off"
      spellCheck={false}
      maxLength={field?.valueType === "String" ? Number(field.maximumTextLength ?? 200) : undefined}
      {...(inputMode ? { inputMode } : {})}
      helpText={helpText}
      error={error}
      onChange={(event) => onChange(event.target.value)}
    />
  );
}

/** Form-content field labels in a sentence: each label keeps its own direction (bidi-isolated), separated as in the source list. */
function FieldLabels({ labels }: { labels: readonly string[] }) {
  return (
    <>
      {labels.map((label, index) => (
        <span key={`${index}:${label}`}>
          {index > 0 ? ", " : null}
          <bdi dir="auto">{label}</bdi>
        </span>
      ))}
    </>
  );
}
