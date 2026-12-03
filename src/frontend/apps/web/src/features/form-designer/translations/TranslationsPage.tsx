import type { FieldDefinitionResponse } from "@enterpriseforms/api-client";
import { OperationError, useApi } from "@enterpriseforms/app-runtime";
import { changeSourceLanguage, confirmTranslation, setTranslation, type LanguageCompleteness } from "@enterpriseforms/form-designer";
import { FORM_LANGUAGES, FormRenderer, canonicalDraft, emptyLayout, initialValues, serializeLayout, sourceLanguageOf, translatableTexts, tryParseLayout, type Breakpoint, type FormLanguage, type FormLayout, type RendererField, type TranslatableText, type TranslationTextProblem, type ValueMap } from "@enterpriseforms/form-renderer";
import { langAttributes } from "@enterpriseforms/i18n";
import { Badge, Button, Card, Dialog, LoadingBlock, StatusMessage, availabilityStatusText, errorTextClass, fieldLabelClass, helpTextClass, inputClass } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useParams } from "@tanstack/react-router";
import { useEffect, useId, useMemo, useState } from "react";
import { ErrorPanel, FormName } from "../../support";
import { enabledKeysOf, useCatalog } from "../../user-preferences";
import { FormNameTranslationsEditor } from "./FormNameTranslationsEditor";
import { useText } from "./i18n";
import { LanguageName, fragments, languageNameText, slot } from "./languageName";
import { completenessByLanguage, draftFromPublished, draftOptionSource, filterRows, languagesWithProblems, layoutToSave, translationProblems, translationRows, type TranslationFilter, type TranslationRow } from "./translationModel";

/** Renderer view of the catalog fields (the preview shows the draft with no record data). */
export function rendererFieldsOf(fields: readonly FieldDefinitionResponse[]): RendererField[] {
  return fields.map((field) => ({
    fieldDefinitionId: field.fieldDefinitionId,
    fieldKey: field.fieldKey,
    fieldDisplayName: field.fieldDisplayName,
    fieldDataType: field.fieldDataType,
    applicationEncrypted: field.fieldProtectionMode === "ApplicationEncrypted",
    optionSelectionMode: field.optionSelectionMode,
    groupDefinitionId: field.groupDefinitionId ?? null,
    options: field.options.map((option) => ({ fieldOptionId: option.fieldOptionId, optionKey: option.optionKey, optionDisplayText: option.optionDisplayText, optionSortOrder: Number(option.optionSortOrder), isActive: option.isActive })),
  }));
}

/** The draft to edit: the draft, else the current version turned into a draft, else an empty layout. */
export function editableLayout(draftJson: string | null | undefined, versionJson: string | null | undefined, formName: string): { layout: FormLayout; fromPublished: boolean } | { error: string } {
  const json = draftJson ?? versionJson;
  if (!json) {
    return { layout: emptyLayout(formName), fromPublished: false };
  }
  const parsed = tryParseLayout(json);
  if (!parsed.ok) {
    return { error: parsed.error };
  }
  return draftJson ? { layout: parsed.layout, fromPublished: false } : { layout: draftFromPublished(parsed.layout), fromPublished: true };
}

const fingerprint = (layout: FormLayout) => JSON.stringify(canonicalDraft(layout));

/**
 * PG-036 Form translations (Phase C14 §3.4; `form-designer`, design authority). Per target language: every translatable text
 * of the draft (form title, section titles and descriptions — repeating sections included —, field labels, help texts and
 * placeholders, related-list labels, document-collection labels and help, dropdown option labels) beside its source text, each
 * column marked with its own `lang`/`dir`; per-language completeness; filters for missing and source-changed texts; keyboard
 * editing in native inputs; a live renderer preview in any of the ten languages (right-to-left for Arabic) at the three widths;
 * the form name and description editor. Saving uses the existing draft PUT with the draft revision (409 on conflict); a
 * translation-only change makes the draft publishable. The server enforces design authority; the page follows `canDesign`.
 */
export function TranslationsPage({ formDefinitionId: given }: { formDefinitionId?: string } = {}) {
  const t = useText();
  const params = useParams({ strict: false }) as { formDefinitionId?: string };
  const formDefinitionId = given ?? params.formDefinitionId ?? "";
  const api = useApi();
  const queryClient = useQueryClient();
  const detail = useQuery({ queryKey: ["forms", formDefinitionId], queryFn: () => api.forms.get(formDefinitionId).then((r) => r.result), enabled: formDefinitionId !== "" });
  const [layout, setLayout] = useState<FormLayout | null>(null);
  const [baseline, setBaseline] = useState<string>("");
  const [fromPublished, setFromPublished] = useState(false);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [target, setTarget] = useState<FormLanguage | null>(null);
  const [filter, setFilter] = useState<TranslationFilter>("all");
  const [pendingSource, setPendingSource] = useState<{ language: FormLanguage; removed: number } | null>(null);
  // A notice is kept as a key (and its parameters) and worded at display time, so it follows an interface-language change.
  const [notice, setNotice] = useState<{ key: "saved"; revision: string } | { key: "sourceChanged" } | null>(null);
  const idPrefix = useId();

  useEffect(() => {
    if (!detail.data || layout) {
      return;
    }
    const result = editableLayout(detail.data.draft?.layoutJson, detail.data.currentVersion?.layoutJson, detail.data.summary.formDefinitionName);
    if ("error" in result) {
      setLoadError(result.error);
      return;
    }
    setLayout(result.layout);
    setBaseline(fingerprint(result.layout)); // a draft made from the published version is unchanged until something is edited
    setFromPublished(result.fromPublished);
  }, [detail.data, layout]);

  const fields = useMemo(() => detail.data?.fields ?? [], [detail.data]);
  // Phase C14b (OD-C14b-6, M9, WP-0 §3.10): languages the organization disabled. New translations in them are not offered and
  // existing ones are shown read-only (never dropped); a source language cannot be SET to one (a form that already has it keeps it).
  const languageCatalog = useCatalog("languages");
  const enabledLanguages = enabledKeysOf(languageCatalog.data);
  const isDisabled = (code: string) => enabledLanguages !== undefined && !enabledLanguages.has(code);
  const designer = detail.data?.summary.canDesign === true;
  const source = layout ? sourceLanguageOf(layout) : "en";
  const language: FormLanguage = target && target !== source ? target : (FORM_LANGUAGES.find((code) => code !== source && !isDisabled(code)) ?? FORM_LANGUAGES.find((code) => code !== source) ?? "fr");
  // A disabled target language is viewed read-only (its translations are retained, never edited).
  const canEdit = designer && !isDisabled(language);

  const save = useMutation({
    mutationFn: (current: FormLayout) => api.forms.saveDraft(formDefinitionId, { expectedDraftRevision: Number(detail.data?.draft?.draftRevision ?? 0), layoutJson: serializeLayout(layoutToSave(current, fields)) }).then((r) => r.result),
    onSuccess: async (draft) => {
      const parsed = tryParseLayout(draft.layoutJson);
      if (parsed.ok) {
        setLayout(parsed.layout);
        setBaseline(fingerprint(parsed.layout));
      }
      setFromPublished(false);
      setNotice({ key: "saved", revision: String(draft.draftRevision) });
      await queryClient.invalidateQueries({ queryKey: ["forms", formDefinitionId] });
    },
  });
  const reload = () => {
    save.reset();
    setNotice(null);
    setLayout(null);
    setLoadError(null);
    void detail.refetch();
  };

  if (detail.isError) {
    return <ErrorPanel error={detail.error} onRetry={() => void detail.refetch()} />;
  }
  if (loadError) {
    return <StatusMessage tone="warning" title={t("translationEditor.page.layoutUnreadable")} />;
  }
  if (!detail.data || !layout) {
    return <LoadingBlock label={t("translationEditor.page.loading")} />;
  }

  const rows = translationRows(layout, fields, language);
  const shown = filterRows(rows, filter);
  const problems = translationProblems(rows);
  const invalidLanguages = languagesWithProblems(layout, fields);
  const completeness = completenessByLanguage(layout, fields);
  const dirty = fingerprint(layout) !== baseline;
  const conflict = save.error instanceof OperationError && save.error.status === 409;
  const edit = (next: FormLayout) => {
    setNotice(null);
    setLayout(next);
  };

  return (
    <div className="flex flex-col gap-6" data-page="PG-036">
      <header className="flex flex-col gap-2">
        <Link to="/app/forms/$formDefinitionId/design" params={{ formDefinitionId }} className="text-sm underline">
          {t("translationEditor.page.back")}
        </Link>
        <h1 className="m-0 text-2xl font-semibold">
          {t("translationEditor.page.title")}
          {" — "}
          <FormName source={{ name: detail.data.summary.formDefinitionName, sourceLanguage: detail.data.summary.formNameSourceLanguage, translations: detail.data.summary.formNameTranslations ?? null }} />
        </h1>
        <p className="m-0 text-sm text-muted">{t("translationEditor.page.intro")}</p>
        {!canEdit ? <StatusMessage tone="info" title={t("translationEditor.page.readOnly")} announce={false} /> : null}
        {fromPublished && canEdit ? <p className={`m-0 ${helpTextClass}`}>{t("translationEditor.page.fromPublished")}</p> : null}
      </header>

      <Card title={t("translationEditor.completeness.title")}>
        <CompletenessList entries={completeness} selected={language} onSelect={setTarget} />
      </Card>

      <Card title={t("translationEditor.page.title")}>
        <div className="flex flex-col gap-4">
          <div className="flex flex-wrap items-end gap-4">
            <LanguageSelect id={`${idPrefix}-source`} label={t("translationEditor.language.source")} help={t("translationEditor.language.sourceHelp")} value={source} languages={FORM_LANGUAGES.filter((code) => !isDisabled(code) || code === source)} disabledLanguages={FORM_LANGUAGES.filter(isDisabled)} disabled={!designer} onChange={(code) => {
              const { removedTranslations } = changeSourceLanguage(layout, code, draftOptionSource(fields));
              if (removedTranslations > 0) {
                setPendingSource({ language: code, removed: removedTranslations });
              } else {
                edit(changeSourceLanguage(layout, code, draftOptionSource(fields)).layout);
                setNotice({ key: "sourceChanged" });
              }
            }} />
            <LanguageSelect id={`${idPrefix}-target`} label={t("translationEditor.language.target")} value={language} languages={FORM_LANGUAGES.filter((code) => code !== source && (!isDisabled(code) || code === language || (completeness.find((entry) => entry.language === code)?.translated ?? 0) > 0))} disabledLanguages={FORM_LANGUAGES.filter(isDisabled)} selectableDisabled onChange={setTarget} />
            <div className="flex flex-col gap-1">
              <label htmlFor={`${idPrefix}-filter`} className={fieldLabelClass}>
                {t("translationEditor.filter.label")}
              </label>
              <select id={`${idPrefix}-filter`} className={`${inputClass} w-auto`} value={filter} onChange={(event) => setFilter(event.target.value as TranslationFilter)}>
                <option value="all">{t("translationEditor.filter.all")}</option>
                <option value="missing">{t("translationEditor.filter.missing")}</option>
                <option value="sourceChanged">{t("translationEditor.filter.sourceChanged")}</option>
                <option value="unverified">{t("translationEditor.filter.unverified")}</option>
              </select>
            </div>
          </div>
          {isDisabled(source) ? (
            <StatusMessage tone="info" announce={false}>
              {t("translationEditor.language.sourceDisabledNotice")}
            </StatusMessage>
          ) : null}
          {isDisabled(language) ? (
            <StatusMessage tone="warning" announce={false} title={availabilityStatusText("DisabledByOrganization")}>
              {t("translationEditor.language.disabledNotice")}
            </StatusMessage>
          ) : null}
          {rows.length === 0 ? <p className="m-0 text-sm text-muted">{t("translationEditor.page.empty")}</p> : null}
          {rows.length > 0 && shown.length === 0 ? <p className="m-0 text-sm text-muted">{t("translationEditor.filter.noMatch")}</p> : null}
          {shown.length > 0 ? (
            <ol className="m-0 flex list-none flex-col gap-3 p-0" aria-label={t("translationEditor.table.caption")}>
              {shown.map((row) => (
                <TranslationRowEditor key={row.text.key} row={row} layout={layout} language={language} sourceLanguage={source} problem={problems.get(row.text.key)} canEdit={canEdit} onChange={(text) => edit(setTranslation(layout, row.text, language, text))} onConfirm={() => edit(confirmTranslation(layout, row.text, language))} />
              ))}
            </ol>
          ) : null}
          {conflict ? (
            <StatusMessage
              tone="warning"
              title={t("translationEditor.save.conflictTitle")}
              actions={
                <Button size="sm" variant="secondary" onClick={reload}>
                  {t("translationEditor.save.reload")}
                </Button>
              }
            >
              {t("translationEditor.save.conflict")}
            </StatusMessage>
          ) : save.isError ? (
            <ErrorPanel error={save.error} />
          ) : null}
          {invalidLanguages.length > 0 ? (
            <p className={`m-0 ${errorTextClass}`} role="alert">
              {t("translationEditor.save.invalid")}{" "}
              {fragments(t("translationEditor.save.invalidLanguages", { languages: slot("languages") }), {
                languages: invalidLanguages.map((code, index) => (
                  <span key={code}>
                    {index > 0 ? ", " : null}
                    <LanguageName code={code} />
                  </span>
                )),
              })}
            </p>
          ) : null}
          <div className="flex flex-wrap items-center gap-3">
            {canEdit ? (
              <Button disabled={!dirty || invalidLanguages.length > 0 || save.isPending} onClick={() => save.mutate(layout)}>
                {save.isPending ? t("translationEditor.save.saving") : t("translationEditor.save.button")}
              </Button>
            ) : null}
            <p className="m-0 text-sm" role="status" aria-live="polite">
              {notice?.key === "saved" ? t("translationEditor.save.saved", { revision: notice.revision }) : notice?.key === "sourceChanged" ? t("translationEditor.language.sourceChangedNotice") : dirty ? t("translationEditor.save.unsaved") : ""}
            </p>
          </div>
        </div>
      </Card>

      <TranslationPreview layout={layout} fields={fields} initialLanguage={language} />

      <FormNameTranslationsEditor formDefinitionId={formDefinitionId} canEdit={designer} />

      <Dialog
        open={pendingSource !== null}
        onOpenChange={(open) => (open ? undefined : setPendingSource(null))}
        title={t("translationEditor.language.changeSourceTitle")}
        footer={
          <>
            <Button variant="secondary" onClick={() => setPendingSource(null)}>
              {t("translationEditor.language.cancel")}
            </Button>
            <Button
              onClick={() => {
                if (pendingSource) {
                  edit(changeSourceLanguage(layout, pendingSource.language, draftOptionSource(fields)).layout);
                  setNotice({ key: "sourceChanged" });
                }
                setPendingSource(null);
              }}
            >
              {t("translationEditor.language.changeSourceConfirm")}
            </Button>
          </>
        }
      >
        <p className="m-0">
          {pendingSource ? <LanguageName code={pendingSource.language} /> : null}
          {" — "}
          {t("translationEditor.language.changeSourceBody", { count: pendingSource?.removed ?? 0 })}
        </p>
      </Dialog>
    </div>
  );
}

/** A labelled select of form languages, each option named natively in its own `lang`/`dir`. */
function LanguageSelect({ id, label, help, value, languages, disabled, disabledLanguages = [], selectableDisabled = false, onChange }: { id: string; label: string; help?: string; value: string; languages: readonly FormLanguage[]; disabled?: boolean; disabledLanguages?: readonly string[]; selectableDisabled?: boolean; onChange: (code: FormLanguage) => void }) {
  const t = useText();
  return (
    <div className="flex min-w-0 flex-col gap-1">
      <label htmlFor={id} className={fieldLabelClass}>
        {label}
      </label>
      <select id={id} className={`${inputClass} w-auto max-w-full`} value={value} disabled={disabled} aria-describedby={help ? `${id}-help` : undefined} onChange={(event) => onChange(event.target.value as FormLanguage)}>
        {languages.map((code) => (
          <option key={code} value={code} {...langAttributes(code)} disabled={disabledLanguages.includes(code) && !selectableDisabled && code !== value}>
            {disabledLanguages.includes(code) ? t("translationEditor.language.disabledOption", { language: languageNameText(code) }) : languageNameText(code)}
          </option>
        ))}
      </select>
      {help ? (
        <p id={`${id}-help`} className={`m-0 ${helpTextClass}`}>
          {help}
        </p>
      ) : null}
    </div>
  );
}

/** Per-language completeness; choosing a language opens it for translation. */
function CompletenessList({ entries, selected, onSelect }: { entries: readonly LanguageCompleteness[]; selected: string; onSelect: (code: FormLanguage) => void }) {
  const t = useText();
  return (
    <ul className="m-0 grid list-none grid-cols-1 gap-2 p-0 sm:grid-cols-2 lg:grid-cols-3" data-translation-completeness>
      {entries.map((entry) => (
        <li key={entry.language} data-language={entry.language}>
          <button type="button" aria-pressed={entry.language === selected} onClick={() => onSelect(entry.language)} className={`flex w-full flex-col items-start gap-1 rounded-control border p-3 text-start ${entry.language === selected ? "border-focus ring-2 ring-focus" : "border-line hover:border-input"}`}>
            <span className="font-medium">
              <LanguageName code={entry.language} />
            </span>
            <span className="text-sm">{t("translationEditor.completeness.value", { translated: entry.translated, count: entry.total })}</span>
            {entry.sourceChanged > 0 ? <span className="text-sm">{t("translationEditor.completeness.review", { count: entry.sourceChanged })}</span> : null}
            {entry.unverified > 0 ? <span className="text-sm">{t("translationEditor.completeness.unverified", { count: entry.unverified })}</span> : null}
            {entry.total > 0 && entry.translated === entry.total && entry.sourceChanged === 0 && entry.unverified === 0 ? <Badge tone="success">{t("translationEditor.completeness.complete")}</Badge> : entry.translated === 0 ? <Badge tone="neutral">{t("translationEditor.completeness.none")}</Badge> : null}
          </button>
        </li>
      ))}
    </ul>
  );
}

const KIND_KEYS = {
  title: "translationEditor.kind.title",
  sectionTitle: "translationEditor.kind.sectionTitle",
  sectionDescription: "translationEditor.kind.sectionDescription",
  label: "translationEditor.kind.label",
  helpText: "translationEditor.kind.helpText",
  placeholder: "translationEditor.kind.placeholder",
  option: "translationEditor.kind.option",
} as const;

/** The interface name of a translatable text's kind (document collections and related lists have their own names). */
function kindKey(text: TranslatableText) {
  if (text.element?.kind === "relatedFormList" && text.kind === "label") {
    return "translationEditor.kind.relatedLabel" as const;
  }
  if (text.element?.kind === "documentCollection") {
    return text.kind === "helpText" ? ("translationEditor.kind.documentsHelp" as const) : ("translationEditor.kind.documentsLabel" as const);
  }
  return KIND_KEYS[text.kind];
}

const PROBLEM_MESSAGES: Record<Exclude<TranslationTextProblem, "tooLong">, "translationEditor.problem.empty" | "translationEditor.problem.markup" | "translationEditor.problem.invisible"> = {
  empty: "translationEditor.problem.empty",
  markup: "translationEditor.problem.markup",
  invisible: "translationEditor.problem.invisible",
};

/** One text: where it is, its source (source language), the translation input (target language), its state and actions. */
function TranslationRowEditor({ row, layout, language, sourceLanguage, problem, canEdit, onChange, onConfirm }: { row: TranslationRow; layout: FormLayout; language: FormLanguage; sourceLanguage: FormLanguage; problem: TranslationTextProblem | undefined; canEdit: boolean; onChange: (text: string) => void; onConfirm: () => void }) {
  const t = useText();
  const id = useId();
  const { text } = row;
  const kind = t(kindKey(text));
  const section = text.sectionKey ? layout.sections.find((candidate) => candidate.sectionKey === text.sectionKey) : undefined;
  const elementLabel = text.kind === "option" && text.element ? text.element.label : undefined;
  const sourceAttributes = langAttributes(sourceLanguage);
  const targetAttributes = langAttributes(language);
  const multiline = text.maxLength > 200;
  const describedBy = [`${id}-source`, row.state === "sourceChanged" || row.state === "unverified" ? `${id}-changed` : null, problem ? `${id}-problem` : null].filter(Boolean).join(" ");
  const inputProps = {
    id: `${id}-input`,
    className: multiline ? `${inputClass} min-h-20` : inputClass,
    ...targetAttributes,
    value: row.value,
    maxLength: text.maxLength,
    readOnly: !canEdit,
    "aria-describedby": describedBy,
    "aria-invalid": problem ? true : undefined,
  };
  return (
    <li className="grid grid-cols-1 gap-3 rounded-control border border-line p-3 md:grid-cols-2" data-translation-row={text.key} data-translation-state={row.state}>
      <div className="flex min-w-0 flex-col gap-1">
        <span className="text-sm font-medium">{kind}</span>
        {section && text.kind !== "sectionTitle" && text.kind !== "sectionDescription" && section.title ? (
          <span className="text-xs text-muted" {...sourceAttributes}>
            {section.title}
          </span>
        ) : null}
        {elementLabel ? (
          <span className="text-xs text-muted" {...sourceAttributes}>
            {elementLabel}
          </span>
        ) : null}
        <p id={`${id}-source`} className="m-0 whitespace-pre-line break-words" {...sourceAttributes}>
          {text.source}
        </p>
      </div>
      <div className="flex min-w-0 flex-col gap-1">
        <label htmlFor={`${id}-input`} className={fieldLabelClass}>
          {t("translationEditor.row.inputLabel", { kind })} (<LanguageName code={language} />)
        </label>
        {multiline ? <textarea {...inputProps} onChange={(event) => onChange(event.target.value)} /> : <input {...inputProps} onChange={(event) => onChange(event.target.value)} />}
        {problem ? (
          <p id={`${id}-problem`} className={`m-0 ${errorTextClass}`}>
            {problem === "tooLong" ? t("translationEditor.problem.tooLong", { maximum: text.maxLength }) : t(PROBLEM_MESSAGES[problem])}
          </p>
        ) : null}
        <div className="flex flex-wrap items-center gap-2">
          <Badge tone={row.state === "sourceChanged" || row.state === "unverified" ? "warning" : row.state === "missing" ? "neutral" : "success"}>{row.state === "sourceChanged" ? t("translationEditor.row.sourceChanged") : row.state === "missing" ? t("translationEditor.row.missing") : row.state === "unverified" ? t("translationEditor.row.unverified") : t("translationEditor.row.current")}</Badge>
          {row.state === "sourceChanged" || row.state === "unverified" ? (
            <>
              <span id={`${id}-changed`} className="sr-only">
                {row.state === "sourceChanged" ? t("translationEditor.row.sourceChangedHelp") : t("translationEditor.row.unverifiedHelp")}
              </span>
              {canEdit ? (
                <Button size="sm" variant="secondary" onClick={onConfirm}>
                  {t("translationEditor.row.confirm")}
                </Button>
              ) : null}
            </>
          ) : null}
        </div>
      </div>
    </li>
  );
}

const BREAKPOINTS: Breakpoint[] = ["phone", "tablet", "desktop"];

/**
 * Preview of the (unsaved) draft through the form renderer in any of the ten languages, at phone, tablet or desktop width.
 * No record data: values typed here are local and never saved. Fallback texts are marked by the renderer.
 */
function TranslationPreview({ layout, fields, initialLanguage }: { layout: FormLayout; fields: readonly FieldDefinitionResponse[]; initialLanguage: FormLanguage }) {
  const t = useText();
  const id = useId();
  const rendererFields = useMemo(() => rendererFieldsOf(fields), [fields]);
  const [language, setLanguage] = useState<FormLanguage | null>(null);
  const [breakpoint, setBreakpoint] = useState<Breakpoint>("desktop");
  const [values, setValues] = useState<ValueMap>(() => initialValues(layout, rendererFields));
  const shownLanguage = language ?? initialLanguage;
  const width = breakpoint === "phone" ? "max-w-[360px]" : breakpoint === "tablet" ? "max-w-[768px]" : "max-w-none";
  return (
    <Card title={t("translationEditor.preview.title")}>
      <div className="flex flex-col gap-4" data-translation-preview>
        <p className="m-0 text-sm text-muted">{t("translationEditor.preview.note")}</p>
        <div className="flex flex-wrap items-end gap-4">
          <LanguageSelect id={`${id}-language`} label={t("translationEditor.preview.language")} value={shownLanguage} languages={FORM_LANGUAGES} onChange={setLanguage} />
          <fieldset className="m-0 flex flex-wrap items-center gap-2 border-0 p-0">
            <legend className={`${fieldLabelClass} mb-1`}>{t("translationEditor.preview.width")}</legend>
            {BREAKPOINTS.map((candidate) => (
              <Button key={candidate} size="sm" variant={candidate === breakpoint ? "primary" : "secondary"} aria-pressed={candidate === breakpoint} onClick={() => setBreakpoint(candidate)}>
                {t(`translationEditor.preview.${candidate}`)}
              </Button>
            ))}
          </fieldset>
        </div>
        <div className={`w-full ${width}`}>
          <FormRenderer layout={layout} fields={rendererFields} values={values} onChange={(key, value) => setValues((current) => ({ ...current, [key]: value }))} breakpoint={breakpoint} displayLanguage={shownLanguage} />
        </div>
      </div>
    </Card>
  );
}

/** Texts of the draft (for tests and the designer): the same inventory the page edits. */
export function draftTexts(layout: FormLayout, fields: readonly FieldDefinitionResponse[]): TranslatableText[] {
  return translatableTexts(layout, draftOptionSource(fields));
}
