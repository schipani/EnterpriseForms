import { ActionIcons, Badge, Button, helpTextClass, LoadingBlock, RadioGroup, Select, StatusMessage, TextInput } from "@enterpriseforms/ui";
import { useId, useState, type FormEvent } from "react";
import type { CrossFormSearchCapabilities, CrossFormSearchRequest } from "../api/crossFormSearchApi";
import { useText } from "../i18n";
import { ValueControl } from "./AdvancedFieldSearch";
import { arity, operatorLabel, type SearchFilters } from "./conditionModel";
import { conceptCapabilities, newCrossFormDraft, toCrossFormSearchRequest, validateCrossFormDraft, type CrossFormDraft } from "./crossFormModel";

export interface CrossFormSearchProps {
  capabilities: CrossFormSearchCapabilities | undefined;
  loading?: boolean | undefined;
  loadFailed?: boolean | undefined;
  onRetryLoad?: (() => void) | undefined;
  /** The My Records filters (status, archived, children, sort, page size) the search also applies. */
  filters: SearchFilters;
  /** Runs the search; absent while the server reports search across forms unavailable (Search stays disabled). */
  onSearch?: ((request: CrossFormSearchRequest) => void) | undefined;
  searching?: boolean | undefined;
}

/**
 * Phase C16 (CLAUDE.md §11 #13 within ADR-PB-004): search across the forms the person may search, shown in My Records while no form
 * is selected. "All text fields" finds a word or phrase in any approved text field; "Concept" applies one condition to the fields
 * designers mapped to a field concept. The server decides which fields of which form take part (only fields the Authorization Authority
 * approved for this person; never Confidential, Restricted or encrypted fields) and returns a complete verified result or a typed failure.
 */
export function CrossFormSearch({ capabilities, loading, loadFailed, onRetryLoad, filters, onSearch, searching }: CrossFormSearchProps) {
  const t = useText();
  const headingId = useId();
  const unavailableId = useId();
  const [draft, setDraft] = useState<CrossFormDraft>(newCrossFormDraft);
  const [attempted, setAttempted] = useState(false);
  const available = capabilities?.available === true;
  const executable = available && onSearch !== undefined;
  const concepts = capabilities?.concepts ?? [];
  const concept = concepts.find((c) => c.fieldConceptId === draft.fieldConceptId);
  const field = capabilities && concept ? conceptCapabilities(capabilities, concept).fields[0] : undefined;
  const errors = attempted && capabilities ? validateCrossFormDraft(draft, capabilities) : {};
  const update = (next: Partial<CrossFormDraft>) => setDraft((current) => ({ ...current, ...next }));
  const setCondition = (next: Partial<CrossFormDraft["condition"]>) => setDraft((current) => ({ ...current, condition: { ...current.condition, ...next } }));
  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (!executable || !capabilities) {
      return;
    }
    setAttempted(true);
    if (Object.keys(validateCrossFormDraft(draft, capabilities)).length === 0) {
      onSearch(toCrossFormSearchRequest(draft, capabilities, filters));
    }
  };
  const unavailableReason = loading ? null : loadFailed ? "failed" : capabilities && !capabilities.available ? (capabilities.unavailableReasonCode ?? "UNAVAILABLE") : null;
  const kind = arity(draft.condition.operator);

  return (
    <section aria-labelledby={headingId} className="flex flex-col gap-4">
      <h3 id={headingId} className="m-0 flex items-center gap-2 text-base font-semibold">
        <ActionIcons.search aria-hidden="true" focusable="false" strokeWidth={2} className="h-[1.125rem] w-[1.125rem] shrink-0" />
        <span>{t("search.crossForm.heading")}</span>
        {unavailableReason ? <Badge tone="neutral">{t("search.advanced.notAvailableBadge")}</Badge> : null}
      </h3>
      <p className={helpTextClass}>{t("search.crossForm.intro")}</p>
      {loading ? <LoadingBlock label={t("search.crossForm.loading")} /> : null}
      {unavailableReason === "failed" ? (
        <StatusMessage tone="danger" title={t("search.advanced.loadFailedTitle")} actions={onRetryLoad ? <Button variant="secondary" size="sm" onClick={onRetryLoad}>{t("search.advanced.tryAgain")}</Button> : undefined}>
          {t("search.crossForm.loadFailedBody")}
        </StatusMessage>
      ) : null}
      {unavailableReason && unavailableReason !== "failed" ? (
        <div id={unavailableId}>
          <StatusMessage tone="info" title={t("search.crossForm.unavailableTitle")}>
            {unavailableReason === "TRUSTED_SEARCH_NOT_ENABLED" ? t("search.advanced.unavailable.TRUSTED_SEARCH_NOT_ENABLED") : t("search.advanced.unavailable.other")}
          </StatusMessage>
        </div>
      ) : null}
      <form onSubmit={submit} noValidate aria-label={t("search.crossForm.formLabel")} className="flex flex-col gap-4">
        <RadioGroup
          legend={t("search.crossForm.modeLegend")}
          value={draft.mode}
          onValueChange={(mode) => update({ mode: mode === "Concept" ? "Concept" : "FreeText" })}
          options={[
            { value: "FreeText", label: t("search.crossForm.modeFreeText"), details: t("search.crossForm.modeFreeTextHelp") },
            { value: "Concept", label: t("search.crossForm.modeConcept"), details: t("search.crossForm.modeConceptHelp"), disabled: concepts.length === 0 },
          ]}
        />
        {draft.mode === "FreeText" ? (
          <TextInput
            label={t("search.crossForm.textLabel")}
            value={draft.text}
            autoComplete="off"
            spellCheck={false}
            disabled={!available}
            maxLength={capabilities?.maximumTextLength ?? 200}
            helpText={t("search.crossForm.textHelp", { count: capabilities?.minimumTextLength ?? 3 })}
            error={errors.value}
            onChange={(event) => update({ text: event.target.value })}
          />
        ) : (
          <div className="flex flex-col gap-3">
            <Select
              label={t("search.crossForm.conceptLabel")}
              value={draft.fieldConceptId}
              placeholder={concepts.length > 0 ? t("search.crossForm.chooseConcept") : t("search.crossForm.noConcepts")}
              options={concepts.map((c) => ({ value: c.fieldConceptId, label: c.conceptDisplayName }))}
              disabled={!available || concepts.length === 0}
              error={errors.concept ? t("search.crossForm.chooseConcept") : undefined}
              onValueChange={(value) => value !== "" && setDraft((current) => ({ ...current, fieldConceptId: value, condition: { ...current.condition, operator: undefined, value: "", lowerBound: "", upperBound: "" } }))}
            />
            <Select
              label={t("search.advanced.conditionLabel")}
              value={draft.condition.operator}
              placeholder={concept ? t("search.advanced.chooseCondition") : t("search.crossForm.chooseConceptFirst")}
              options={(concept?.operators ?? []).map((operator) => ({ value: operator, label: operatorLabel(operator, concept?.conceptDataType) }))}
              disabled={!available || !concept}
              error={errors.operator}
              onValueChange={(operator) => operator !== "" && setCondition({ operator })}
            />
            {kind === "range" && field ? (
              <div className="grid items-start gap-x-4 gap-y-3 sm:grid-cols-2">
                <ValueControl label={t("search.advanced.from")} field={field} text={draft.condition.lowerBound} error={errors.lowerBound} enabled={available} onChange={(text) => setCondition({ lowerBound: text })} />
                <ValueControl label={t("search.advanced.to")} field={field} text={draft.condition.upperBound} error={errors.upperBound} enabled={available} onChange={(text) => setCondition({ upperBound: text })} />
              </div>
            ) : kind === "none" && field ? (
              <p className={helpTextClass}>{t("search.advanced.noValueNeeded")}</p>
            ) : (
              <ValueControl label={t("search.advanced.value")} field={field} text={draft.condition.value} error={errors.value} enabled={available && Boolean(field)} onChange={(text) => setCondition({ value: text })} />
            )}
          </div>
        )}
        <p className={helpTextClass}>{t("search.crossForm.scopeNote")}</p>
        <div>
          <Button type="submit" icon={ActionIcons.search} disabled={!executable} busy={Boolean(searching)} aria-describedby={unavailableReason ? unavailableId : undefined}>
            {t("search.crossForm.search")}
          </Button>
        </div>
      </form>
    </section>
  );
}
