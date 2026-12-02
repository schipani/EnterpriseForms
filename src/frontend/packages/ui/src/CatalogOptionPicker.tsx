import { langAttributes, presentationText, uiText, useRenderedLanguage } from "@enterpriseforms/i18n";
import * as RadixSelect from "@radix-ui/react-select";
import { Fragment, useId, useState, type ReactNode } from "react";
import { Button } from "./Button";
import { FieldShell, TextInput } from "./Field";
import { useText } from "./i18n";
import { Badge } from "./Surfaces";

/**
 * Availability of a catalogue entry or a stored option value (CLAUDE.md §4G, WP-0 §3.6). `Available` is the normal case; the
 * three other statuses describe a stored value that cannot be chosen again.
 */
export type AvailabilityStatus = "Available" | "DisabledByOrganization" | "DeactivatedByDesigner" | "IncompatibleWithParent";

/** Whether a status names a value that can no longer be chosen. An unknown non-empty status is treated as unavailable (fail safe). */
export function isUnavailableStatus(status: string | null | undefined): boolean {
  return status !== null && status !== undefined && status !== "" && status !== "Available";
}

/** The localized name of an availability status (« Désactivé par l'organisation », « N'est plus disponible », …). */
export function availabilityStatusText(status: string): string {
  return presentationText.lookup(`presentation.availability.${status}`) ?? presentationText.t("presentation.availability.DeactivatedByDesigner");
}

/** One choice of a catalogue picker, in the server's order. The caller decides whether `value` is the entry id or its key. */
export interface CatalogPickerOption {
  value: string;
  label: ReactNode;
  /** Plain text of a node `label` (typeahead and filtering). */
  textValue?: string | undefined;
  /** Language and direction of the label when it is not the interface language (a language's native name). */
  lang?: string | undefined;
  dir?: "ltr" | "rtl" | undefined;
  /** The server's tier reason (`ORGANIZATION_COUNTRY`, `ORGANIZATION_REGION`, `OTHER`); used only to label groups, never to sort. */
  contextReason?: string | null | undefined;
  /** The organization default (preselected by callers; marked here; never moved). */
  isDefault?: boolean | undefined;
}

/** A stored value that is not among the offered choices: shown as the selected, non-selectable item with its status. */
export interface CatalogHistoricalValue {
  label: ReactNode;
  textValue?: string | undefined;
  status: string;
}

export interface CatalogOptionPickerProps {
  label: ReactNode;
  value: string | undefined;
  onValueChange: (value: string) => void;
  /** The effective options in the server's order (`effectiveSortOrder`). Rendered verbatim: this control never re-sorts. */
  options: readonly CatalogPickerOption[];
  /**
   * OD-C14b-5 (record search builders only): organization-disabled entries offered in a separate "No longer available" group so
   * historical records can be found. Never passed by a picker that chooses a new value.
   */
  unavailableOptions?: readonly CatalogPickerOption[] | undefined;
  /** Label runs of the same `contextReason` as groups (presentation only; default true when more than one reason is present). */
  groupByContext?: boolean | undefined;
  /** A stored value that is no longer offered (disabled, deactivated or incompatible): read-only, with an instruction. */
  historical?: CatalogHistoricalValue | undefined;
  /** Adds a filter box above the control; it narrows the loaded choices without reordering them and keeps the selection. */
  filterLabel?: string | undefined;
  noMatchText?: string | undefined;
  /** Cursor paging (PB-06): more choices exist on the server. */
  hasMore?: boolean | undefined;
  onLoadMore?: (() => void) | undefined;
  loadingMore?: boolean | undefined;
  placeholder?: string | undefined;
  helpText?: ReactNode | undefined;
  note?: ReactNode | undefined;
  error?: ReactNode | undefined;
  required?: boolean | undefined;
  disabled?: boolean | undefined;
  name?: string | undefined;
}

type Run = { reason: string | null; options: CatalogPickerOption[] };

/** Consecutive options of the same tier, in the given order (no option ever moves). */
function contextRuns(options: readonly CatalogPickerOption[]): Run[] {
  const runs: Run[] = [];
  for (const option of options) {
    const reason = option.contextReason ?? null;
    const last = runs[runs.length - 1];
    if (last && last.reason === reason) {
      last.options.push(option);
    } else {
      runs.push({ reason, options: [option] });
    }
  }
  return runs;
}

const itemClass = "flex min-h-10 cursor-default select-none items-center rounded-control px-3 py-2 text-control text-body outline-none data-[disabled]:opacity-60 data-[highlighted]:bg-primary data-[highlighted]:text-primary-foreground";
const groupLabelClass = "px-3 pb-1 pt-2 text-help font-semibold text-muted";

/**
 * The shared catalogue picker (Phase C14b WP-0 §3.5, §3.11): every organization catalogue choice (time zones, languages, date and
 * number presets, countries, lists) is chosen with it. It renders the server's `effectiveOptions` in the order received — it never
 * re-sorts, groups only consecutive runs of one tier, marks the organization default without moving it, pages with the server's
 * cursor, and shows a stored value that is no longer available as a selected, non-selectable item with an instruction. Keyboard:
 * Radix Select (typeahead, arrow keys, Home/End); the optional filter is an ordinary text box before the control.
 */
export function CatalogOptionPicker({
  label,
  value,
  onValueChange,
  options,
  unavailableOptions,
  groupByContext,
  historical,
  filterLabel,
  noMatchText,
  hasMore,
  onLoadMore,
  loadingMore,
  placeholder,
  helpText,
  note,
  error,
  required,
  disabled,
  name,
}: CatalogOptionPickerProps) {
  const t = useText();
  const shared = uiText.useText();
  const language = useRenderedLanguage();
  const id = useId();
  const [filter, setFilter] = useState("");
  const needle = filter.trim().toLocaleLowerCase(language);
  const textOf = (option: CatalogPickerOption) => (typeof option.label === "string" ? option.label : (option.textValue ?? "")).toLocaleLowerCase(language);
  const matches = (option: CatalogPickerOption) => !needle || textOf(option).includes(needle) || option.value.toLocaleLowerCase(language).includes(needle);
  const keep = (option: CatalogPickerOption) => option.value === value || matches(option);
  const visible = options.filter(keep);
  const visibleUnavailable = (unavailableOptions ?? []).filter(keep);
  const matchCount = options.filter(matches).length + (unavailableOptions ?? []).filter(matches).length;
  const offered = options.some((option) => option.value === value) || (unavailableOptions ?? []).some((option) => option.value === value);
  const showHistorical = historical !== undefined && value !== undefined && value !== "" && !offered;
  const runs = contextRuns(visible);
  const grouped = (groupByContext ?? true) && new Set(options.map((option) => option.contextReason ?? null)).size > 1;
  const statusText = historical ? availabilityStatusText(historical.status) : "";
  const instructionKey = showHistorical ? instructionKeyFor(historical.status) : undefined;
  const combinedNote =
    instructionKey || note ? (
      <>
        {note}
        {note && instructionKey ? " " : null}
        {instructionKey ? t(instructionKey) : null}
      </>
    ) : undefined;

  const item = (option: CatalogPickerOption, itemDisabled = false) => (
    <RadixSelect.Item key={option.value} value={option.value} disabled={itemDisabled} {...(option.textValue !== undefined ? { textValue: option.textValue } : {})} {...(option.lang ? { lang: option.lang } : {})} {...(option.dir ? { dir: option.dir } : {})} className={itemClass}>
      <RadixSelect.ItemText {...(option.lang ? { lang: option.lang } : {})} {...(option.dir ? { dir: option.dir } : {})}>
        {option.label}
      </RadixSelect.ItemText>
      {option.isDefault ? (
        <span className="ms-3" {...langAttributes(language)}>
          <Badge tone="neutral">{t("uiCatalogue.picker.organizationDefault")}</Badge>
        </span>
      ) : null}
      <RadixSelect.ItemIndicator className="ms-auto ps-2" aria-hidden="true">
        <svg viewBox="0 0 16 16" className="h-4 w-4" fill="none" stroke="currentColor" strokeWidth="3">
          <path d="M3 8.5l3.2 3L13 4.5" />
        </svg>
      </RadixSelect.ItemIndicator>
    </RadixSelect.Item>
  );

  return (
    <div className="flex min-w-0 flex-col gap-2">
      {filterLabel ? (
        <>
          <TextInput label={filterLabel} value={filter} onChange={(event) => setFilter(event.target.value)} aria-describedby={`${id}-matches`} autoComplete="off" />
          <p id={`${id}-matches`} className="text-help text-muted" role="status">
            {matchCount === 0 ? (noMatchText ?? shared("ui.searchableSelect.noMatch")) : shared("ui.searchableSelect.choices", { count: matchCount })}
          </p>
        </>
      ) : null}
      <FieldShell label={label} helpText={helpText} note={combinedNote} error={error} required={required}>
        {({ inputId, describedBy, invalid }) => (
          <RadixSelect.Root value={value ?? ""} onValueChange={onValueChange} {...(disabled !== undefined ? { disabled } : {})} {...(name !== undefined ? { name } : {})} {...(required !== undefined ? { required } : {})}>
            <RadixSelect.Trigger
              id={inputId}
              aria-describedby={describedBy}
              aria-invalid={invalid || undefined}
              data-availability={showHistorical ? historical.status : undefined}
              className="flex min-h-control w-full items-center justify-between gap-2 rounded-control border border-input bg-surface px-3 py-2 text-start text-control text-body data-[placeholder]:text-muted disabled:cursor-not-allowed disabled:bg-page disabled:text-muted aria-[invalid=true]:border-danger"
            >
              <RadixSelect.Value placeholder={<span {...langAttributes(language)}>{placeholder ?? shared("ui.select.placeholder")}</span>} />
              <RadixSelect.Icon aria-hidden="true">
                <svg viewBox="0 0 16 16" className="h-4 w-4" fill="none" stroke="currentColor" strokeWidth="2">
                  <path d="M4 6l4 4 4-4" />
                </svg>
              </RadixSelect.Icon>
            </RadixSelect.Trigger>
            <RadixSelect.Portal>
              <RadixSelect.Content position="popper" sideOffset={4} className="z-50 max-h-96 min-w-[var(--radix-select-trigger-width)] overflow-auto rounded-control border border-input bg-surface p-1 shadow-lg">
                <RadixSelect.Viewport>
                  {showHistorical ? (
                    <RadixSelect.Item value={value} disabled textValue={t("uiCatalogue.picker.historicalOption", { label: historical.textValue ?? (typeof historical.label === "string" ? historical.label : value), status: statusText })} className={itemClass}>
                      <RadixSelect.ItemText>
                        {historical.label}{" "}
                        <span {...langAttributes(language)}>({statusText})</span>
                      </RadixSelect.ItemText>
                    </RadixSelect.Item>
                  ) : null}
                  {grouped
                    ? runs.map((run, index) => (
                        <Fragment key={`${run.reason ?? "none"}-${index}`}>
                          {index > 0 ? <RadixSelect.Separator className="my-1 h-px bg-line" /> : null}
                          <RadixSelect.Group>
                            <RadixSelect.Label className={groupLabelClass} {...langAttributes(language)}>
                              {presentationText.lookup(`presentation.contextReason.${run.reason ?? "OTHER"}`) ?? presentationText.t("presentation.contextReason.OTHER")}
                            </RadixSelect.Label>
                            {run.options.map((option) => item(option))}
                          </RadixSelect.Group>
                        </Fragment>
                      ))
                    : visible.map((option) => item(option))}
                  {visibleUnavailable.length > 0 ? (
                    <>
                      <RadixSelect.Separator className="my-1 h-px bg-line" />
                      <RadixSelect.Group>
                        <RadixSelect.Label className={groupLabelClass} {...langAttributes(language)}>
                          {t("uiCatalogue.picker.unavailableGroup")}
                        </RadixSelect.Label>
                        {visibleUnavailable.map((option) => item(option))}
                      </RadixSelect.Group>
                    </>
                  ) : null}
                </RadixSelect.Viewport>
              </RadixSelect.Content>
            </RadixSelect.Portal>
          </RadixSelect.Root>
        )}
      </FieldShell>
      {hasMore && onLoadMore ? (
        <div className="flex flex-wrap items-center gap-2">
          <Button type="button" size="sm" variant="secondary" busy={loadingMore === true} onClick={onLoadMore}>
            {loadingMore ? t("uiCatalogue.picker.loadingMore") : t("uiCatalogue.picker.loadMore")}
          </Button>
          <p className="text-help text-muted" role="status">
            {t("uiCatalogue.picker.loaded", { count: options.length + (unavailableOptions?.length ?? 0) })}
          </p>
        </div>
      ) : null}
    </div>
  );
}

function instructionKeyFor(status: string): "uiCatalogue.instruction.DisabledByOrganization" | "uiCatalogue.instruction.DeactivatedByDesigner" | "uiCatalogue.instruction.IncompatibleWithParent" {
  return status === "DisabledByOrganization" ? "uiCatalogue.instruction.DisabledByOrganization" : status === "IncompatibleWithParent" ? "uiCatalogue.instruction.IncompatibleWithParent" : "uiCatalogue.instruction.DeactivatedByDesigner";
}

/** The instruction sentence for a stored value with an unavailable status (interface language). */
export function useAvailabilityInstruction(): (status: string) => string {
  const t = useText();
  return (status) => t(instructionKeyFor(status));
}

/**
 * A stored value that is no longer available, shown read-only (§4G): its historical label, a status badge (« Désactivé par
 * l'organisation », « N'est plus disponible », …) and, when the value is in an editable field, the instruction to replace it.
 * Never a control: the value cannot be chosen again.
 */
export function UnavailableValue({ label, status, instruction = false, labelLang }: { label: ReactNode; status: string; instruction?: boolean; labelLang?: string | undefined }) {
  const t = useText();
  const language = useRenderedLanguage();
  return (
    <span className="inline-flex flex-wrap items-center gap-2" data-availability={status}>
      <span {...(labelLang ? langAttributes(labelLang) : {})}>{label}</span>
      <span {...langAttributes(language)}>
        <Badge tone="warning">{availabilityStatusText(status)}</Badge>
      </span>
      {instruction ? (
        <span className="text-help text-muted" {...langAttributes(language)}>
          {t(instructionKeyFor(status))}
        </span>
      ) : null}
    </span>
  );
}
