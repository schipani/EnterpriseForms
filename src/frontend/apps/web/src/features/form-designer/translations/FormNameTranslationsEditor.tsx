import { OperationError, useApi } from "@enterpriseforms/app-runtime";
import { FORM_LANGUAGES, translationTextProblem, type FormLanguage } from "@enterpriseforms/form-renderer";
import { langAttributes } from "@enterpriseforms/i18n";
import { Badge, Button, Card, LoadingBlock, StatusMessage, availabilityStatusText, fieldLabelClass, helpTextClass, inputClass, errorTextClass } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useId, useState } from "react";
import { ErrorPanel } from "../../support";
import { enabledKeysOf, useCatalog } from "../../user-preferences";
import { useText } from "./i18n";
import { LanguageName, languageNameText } from "./languageName";
import { nameTranslationsClient, type FormNameTranslationsResponse, type ReplaceFormNameTranslationsRequest } from "./nameTranslationsApi";

/** One editable form-name translation (texts only; the server keeps digests and removal history). */
export interface NameTranslationDraft {
  languageCode: FormLanguage;
  formDefinitionName: string;
  formDefinitionDescription: string;
  sourceChanged: boolean;
  refreshSourceDigest: boolean;
}

export interface NameTranslationsState {
  nameSourceLanguage: FormLanguage;
  revision: string;
  entries: NameTranslationDraft[];
}

export function nameStateFrom(response: FormNameTranslationsResponse): NameTranslationsState {
  return {
    nameSourceLanguage: (FORM_LANGUAGES as readonly string[]).includes(response.nameSourceLanguage) ? (response.nameSourceLanguage as FormLanguage) : "en",
    revision: String(response.nameTranslationsRevision),
    entries: response.translations
      .filter((entry): entry is typeof entry & { languageCode: FormLanguage } => (FORM_LANGUAGES as readonly string[]).includes(entry.languageCode))
      .map((entry) => ({ languageCode: entry.languageCode, formDefinitionName: entry.formDefinitionName, formDefinitionDescription: entry.formDefinitionDescription ?? "", sourceChanged: entry.sourceChanged, refreshSourceDigest: false })),
  };
}

/**
 * Client mirror of the server's name-translation rules: a name of 1–200 characters and a description of up to 2 000 (line breaks
 * allowed). Like the source name and description, a translation may contain `<` and `>` (R-BF-10, owner disposition 2026-12-01:
 * preserve and escape; rendered as text).
 */
export function nameTranslationProblems(entries: readonly NameTranslationDraft[]): Map<FormLanguage, { name?: string; description?: string }> {
  const problems = new Map<FormLanguage, { name?: string; description?: string }>();
  for (const entry of entries) {
    const found: { name?: string; description?: string } = {};
    const name = entry.formDefinitionName.trim();
    const nameProblem = translationTextProblem(name, 200, { allowAngleBrackets: true });
    if (nameProblem) {
      found.name = nameProblem;
    }
    const description = entry.formDefinitionDescription.trim();
    if (description.length > 0) {
      const descriptionProblem = translationTextProblem(description.replace(/[\n\r\t]/g, " "), 2000, { allowAngleBrackets: true });
      if (descriptionProblem) {
        found.description = descriptionProblem;
      }
    }
    if (found.name || found.description) {
      problems.set(entry.languageCode, found);
    }
  }
  return problems;
}

/** The replace request: the whole active map (omitted languages are soft-removed by the server). */
export function nameTranslationsRequest(state: NameTranslationsState): ReplaceFormNameTranslationsRequest {
  return {
    nameSourceLanguage: state.nameSourceLanguage,
    translations: state.entries.map((entry) => ({
      languageCode: entry.languageCode,
      formDefinitionName: entry.formDefinitionName.trim().normalize("NFC"),
      formDefinitionDescription: entry.formDefinitionDescription.trim().length > 0 ? entry.formDefinitionDescription.trim().normalize("NFC") : null,
      refreshSourceDigest: entry.refreshSourceDigest,
    })),
  };
}

/**
 * Form-name translation editor (PG-036 part; OD-C14-11 B): the relational form name and description in other languages, edited
 * under the form's design authority through `/name-translations` with the aggregate token (`If-Match`; 412 stale, 428 missing).
 * A saved change applies at once (catalog names are not versioned). Only texts are shown — no record data.
 */
export function FormNameTranslationsEditor({ formDefinitionId, canEdit }: { formDefinitionId: string; canEdit: boolean }) {
  const t = useText();
  // Phase C14b (M9, OD-C14b-6): languages the organization disabled (none known from a pre-C14b server).
  const languageCatalog = useCatalog("languages");
  const enabledLanguages = enabledKeysOf(languageCatalog.data);
  const isDisabled = (code: string) => enabledLanguages !== undefined && !enabledLanguages.has(code);
  const api = useApi();
  const client = nameTranslationsClient(api);
  const queryClient = useQueryClient();
  const idPrefix = useId();
  const queryKey = ["forms", formDefinitionId, "name-translations"] as const;
  const query = useQuery({ queryKey, queryFn: ({ signal }) => client!.nameTranslations(formDefinitionId, signal).then((r) => r.result), enabled: client !== null, retry: false });
  const [state, setState] = useState<NameTranslationsState | null>(null);
  const [adding, setAdding] = useState<FormLanguage | "">("");
  const [saved, setSaved] = useState(false);
  useEffect(() => {
    if (query.data && state === null) {
      setState(nameStateFrom(query.data));
    }
  }, [query.data, state]);
  const save = useMutation({
    mutationFn: (current: NameTranslationsState) => client!.replaceNameTranslations(formDefinitionId, nameTranslationsRequest(current), current.revision).then((r) => r.result),
    onSuccess: (response) => {
      setState(nameStateFrom(response));
      setSaved(true);
      queryClient.setQueryData(queryKey, response);
      void queryClient.invalidateQueries({ queryKey: ["forms"] });
    },
  });
  const problemText = (problem: string, maximum: number) =>
    problem === "tooLong" ? t("translationEditor.problem.tooLong", { maximum }) : problem === "markup" ? t("translationEditor.problem.markup") : problem === "invisible" ? t("translationEditor.problem.invisible") : t("translationEditor.names.nameRequired");
  const reload = () => {
    setState(null);
    save.reset();
    setSaved(false);
    void query.refetch();
  };

  if (client === null) {
    return (
      <Card title={t("translationEditor.names.title")}>
        <p className="m-0 text-sm text-muted">{t("translationEditor.names.unavailable")}</p>
      </Card>
    );
  }
  if (query.isError) {
    return (
      <Card title={t("translationEditor.names.title")}>
        <ErrorPanel error={query.error} onRetry={() => void query.refetch()} />
      </Card>
    );
  }
  if (!query.data || !state) {
    return (
      <Card title={t("translationEditor.names.title")}>
        <LoadingBlock label={t("translationEditor.names.loading")} />
      </Card>
    );
  }
  const source = query.data;
  const problems = nameTranslationProblems(state.entries);
  const used = new Set(state.entries.map((entry) => entry.languageCode));
  // Phase C14b (M9): no new name translation in a language the organization disabled; existing ones stay (shown read-only).
  const addable = FORM_LANGUAGES.filter((code) => code !== state.nameSourceLanguage && !used.has(code) && !isDisabled(code));
  const update = (languageCode: FormLanguage, patch: Partial<NameTranslationDraft>) => {
    setSaved(false);
    setState((current) => (current ? { ...current, entries: current.entries.map((entry) => (entry.languageCode === languageCode ? { ...entry, ...patch } : entry)) } : current));
  };
  const conflict = save.error instanceof OperationError && (save.error.status === 412 || save.error.status === 428) ? save.error.status : null;
  const sourceAttributes = langAttributes(state.nameSourceLanguage);
  return (
    <Card title={t("translationEditor.names.title")}>
      <div className="flex flex-col gap-4" data-name-translations>
        <p className="m-0 text-sm text-muted">{t("translationEditor.names.intro")}</p>
        <div className="flex flex-col gap-1">
          <label htmlFor={`${idPrefix}-source`} className={fieldLabelClass}>
            {t("translationEditor.names.sourceLanguage")}
          </label>
          <select
            id={`${idPrefix}-source`}
            className={`${inputClass} w-auto max-w-full`}
            value={state.nameSourceLanguage}
            disabled={!canEdit}
            onChange={(event) => {
              setSaved(false);
              setState({ ...state, nameSourceLanguage: event.target.value as FormLanguage });
            }}
          >
            {FORM_LANGUAGES.filter((code) => !isDisabled(code) || code === state.nameSourceLanguage).map((code) => (
              <option key={code} value={code} {...langAttributes(code)}>
                {isDisabled(code) ? t("translationEditor.language.disabledOption", { language: languageNameText(code) }) : languageNameText(code)}
              </option>
            ))}
          </select>
        </div>
        <dl className="m-0 grid gap-x-4 gap-y-1 text-sm sm:grid-cols-[auto_minmax(0,1fr)]">
          <dt className="font-medium">{t("translationEditor.names.sourceName")}</dt>
          <dd className="m-0 break-words" {...sourceAttributes}>
            {source.formDefinitionName}
          </dd>
          {source.formDefinitionDescription ? (
            <>
              <dt className="font-medium">{t("translationEditor.names.sourceDescription")}</dt>
              <dd className="m-0 whitespace-pre-line break-words" {...sourceAttributes}>
                {source.formDefinitionDescription}
              </dd>
            </>
          ) : null}
        </dl>
        {state.entries.length === 0 ? <p className="m-0 text-sm text-muted">{t("translationEditor.names.none")}</p> : null}
        <ul className="m-0 flex list-none flex-col gap-4 p-0">
          {state.entries.map((entry) => {
            const problem = problems.get(entry.languageCode);
            const attributes = langAttributes(entry.languageCode);
            const nameId = `${idPrefix}-${entry.languageCode}-name`;
            const descriptionId = `${idPrefix}-${entry.languageCode}-description`;
            return (
              <li key={entry.languageCode} className="flex flex-col gap-2 rounded-control border border-line p-3" data-name-translation={entry.languageCode}>
                <h3 className="m-0 flex flex-wrap items-center gap-2 text-base font-semibold">
                  <LanguageName code={entry.languageCode} />
                  {isDisabled(entry.languageCode) ? <Badge tone="warning">{availabilityStatusText("DisabledByOrganization")}</Badge> : null}
                </h3>
                {entry.languageCode === state.nameSourceLanguage ? <p className={`m-0 ${helpTextClass}`}>{t("translationEditor.names.sameAsSource")}</p> : null}
                {entry.sourceChanged && !entry.refreshSourceDigest ? (
                  <div className="flex flex-wrap items-center gap-2">
                    <span className="text-sm">{t("translationEditor.names.sourceChanged")}</span>
                    {canEdit ? (
                      <Button size="sm" variant="secondary" onClick={() => update(entry.languageCode, { refreshSourceDigest: true })}>
                        {t("translationEditor.names.markReviewed")}
                      </Button>
                    ) : null}
                  </div>
                ) : null}
                <div className="flex flex-col gap-1">
                  <label htmlFor={nameId} className={fieldLabelClass}>
                    {t("translationEditor.names.name")}
                  </label>
                  <input id={nameId} className={inputClass} {...attributes} value={entry.formDefinitionName} maxLength={200} readOnly={!canEdit || isDisabled(entry.languageCode)} aria-invalid={problem?.name ? true : undefined} aria-describedby={problem?.name ? `${nameId}-error` : undefined} onChange={(event) => update(entry.languageCode, { formDefinitionName: event.target.value })} />
                  {problem?.name ? (
                    <p id={`${nameId}-error`} className={errorTextClass}>
                      {problemText(problem.name, 200)}
                    </p>
                  ) : null}
                </div>
                <div className="flex flex-col gap-1">
                  <label htmlFor={descriptionId} className={fieldLabelClass}>
                    {t("translationEditor.names.description")}
                  </label>
                  <textarea id={descriptionId} className={`${inputClass} min-h-20`} {...attributes} value={entry.formDefinitionDescription} maxLength={2000} readOnly={!canEdit || isDisabled(entry.languageCode)} aria-invalid={problem?.description ? true : undefined} aria-describedby={problem?.description ? `${descriptionId}-error` : undefined} onChange={(event) => update(entry.languageCode, { formDefinitionDescription: event.target.value })} />
                  {problem?.description ? (
                    <p id={`${descriptionId}-error`} className={errorTextClass}>
                      {problemText(problem.description, 2000)}
                    </p>
                  ) : null}
                </div>
                {canEdit ? (
                  <div>
                    <Button
                      size="sm"
                      variant="ghost"
                      onClick={() => {
                        setSaved(false);
                        setState({ ...state, entries: state.entries.filter((candidate) => candidate.languageCode !== entry.languageCode) });
                      }}
                    >
                      {t("translationEditor.names.remove")}
                    </Button>
                  </div>
                ) : null}
              </li>
            );
          })}
        </ul>
        {canEdit && addable.length > 0 ? (
          <div className="flex flex-wrap items-end gap-2">
            <div className="flex flex-col gap-1">
              <label htmlFor={`${idPrefix}-add`} className={fieldLabelClass}>
                {t("translationEditor.names.add")}
              </label>
              <select id={`${idPrefix}-add`} className={`${inputClass} w-auto`} value={adding} onChange={(event) => setAdding(event.target.value as FormLanguage | "")}>
                <option value="" />
                {addable.map((code) => (
                  <option key={code} value={code} {...langAttributes(code)}>
                    {languageNameText(code)}
                  </option>
                ))}
              </select>
            </div>
            <Button
              variant="secondary"
              disabled={adding === ""}
              onClick={() => {
                if (adding !== "") {
                  setSaved(false);
                  setState({ ...state, entries: [...state.entries, { languageCode: adding, formDefinitionName: "", formDefinitionDescription: "", sourceChanged: false, refreshSourceDigest: false }] });
                  setAdding("");
                }
              }}
            >
              {t("translationEditor.names.addButton")}
            </Button>
          </div>
        ) : null}
        {conflict !== null ? (
          <StatusMessage
            tone="warning"
            title={conflict === 412 ? t("translationEditor.names.stale") : t("translationEditor.names.preconditionRequired")}
            actions={
              <Button size="sm" variant="secondary" onClick={reload}>
                {t("translationEditor.names.reload")}
              </Button>
            }
          />
        ) : save.isError ? (
          <ErrorPanel error={save.error} />
        ) : null}
        {saved ? (
          <p className="m-0 text-sm" role="status">
            {t("translationEditor.names.saved")}
          </p>
        ) : null}
        {canEdit ? (
          <div>
            <Button disabled={problems.size > 0 || save.isPending} onClick={() => save.mutate(state)}>
              {t("translationEditor.names.save")}
            </Button>
          </div>
        ) : null}
      </div>
    </Card>
  );
}
