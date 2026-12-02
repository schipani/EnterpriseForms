import { useApi } from "@enterpriseforms/app-runtime";
import { FormLanguageSelector, FormRenderer, catalogInitialValues, groupPayload, initialGroups, initialValues, tryParseLayout, useFormDisplayLanguageState, validateAll, type GroupValueMap, type RecordGroupPayload, type ValueMap } from "@enterpriseforms/form-renderer";
import { Button, LoadingBlock, PageHeader, StatusMessage } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useNavigate, useParams } from "@tanstack/react-router";
import { useEffect, useMemo, useState } from "react";
import { FORM_NAME_SLOT, FormNameMessage } from "../../form-catalog";
import { ErrorPanel } from "../../support";
import { RegionMessage } from "../components/RegionMessage";
import { layoutValues, toGroupInfos, toRendererFields } from "../components/recordModel";
import { useRecordCatalog } from "../components/useRecordCatalog";
import { useText } from "../i18n";

/** PG-014 create record from the current published version; the creator becomes the owner in the authority. */
export function NewRecordPage() {
  const t = useText();
  const { formDefinitionId } = useParams({ from: "/app/forms/$formDefinitionId/records/new" });
  const api = useApi();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const form = useQuery({ queryKey: ["forms", formDefinitionId], queryFn: () => api.forms.get(formDefinitionId).then((r) => r.result) });
  const [values, setValues] = useState<ValueMap | null>(null);
  const [groups, setGroups] = useState<GroupValueMap | null>(null);
  const [errors, setErrors] = useState<Record<string, string>>({});
  // The form display language the validation messages were written in (C14 M1): re-worded when the viewer switches it.
  const [errorsLanguage, setErrorsLanguage] = useState<string | null>(null);
  const parsedLayout = useMemo(() => (form.data?.currentVersion ? tryParseLayout(form.data.currentVersion.layoutJson) : null), [form.data]);
  const rendererFields = useMemo(() => (form.data ? toRendererFields(form.data.fields) : undefined), [form.data]);
  // Phase C14 (OD-C14-15 B): the form display language of this view (offered from the published layout this page received).
  // Phase C14b: organization availability, list defaults and catalogue-dependent choices (presentation; the server enforces them).
  const startingValues = useMemo(() => (parsedLayout?.ok && rendererFields ? initialValues(parsedLayout.layout, rendererFields) : {}), [parsedLayout, rendererFields]);
  const { catalog, ready: catalogReady, enabledLanguages } = useRecordCatalog(parsedLayout?.ok ? parsedLayout.layout : null, rendererFields, values ?? startingValues, groups ?? {});
  // OD-C14b-6: a language the organization disabled is not offered as a new form display language.
  const display = useFormDisplayLanguageState(parsedLayout?.ok ? parsedLayout.layout : null, rendererFields, enabledLanguages);
  // Repeating sections start with their minimum number of entries (created once, so entries keep their identity while editing);
  // they wait for the organization's list defaults so new entries start with them (§4F precedence).
  useEffect(() => {
    if (groups === null && form.data && parsedLayout?.ok && catalogReady) {
      setGroups(initialGroups(parsedLayout.layout, toRendererFields(form.data.fields), toGroupInfos(form.data.groups), catalog, catalogInitialValues(parsedLayout.layout, toRendererFields(form.data.fields), catalog, initialValues(parsedLayout.layout, toRendererFields(form.data.fields)))));
    }
  }, [form.data, groups, parsedLayout, catalogReady, catalog]);
  const create = useMutation({
    mutationFn: (payload: { values: Record<string, string>; groups: RecordGroupPayload[] }) => api.records.create(formDefinitionId, { values: payload.values, ownerTeamId: null, groups: payload.groups }).then((r) => r.result),
    onSuccess: async (record) => {
      await queryClient.invalidateQueries({ queryKey: ["records"] });
      await navigate({ to: "/app/records/$formRecordId", params: { formRecordId: record.formRecordId } });
    },
  });
  if (form.isPending) {
    return <LoadingBlock label={t("formRecords.new.loading")} />;
  }
  if (form.isError) {
    return <ErrorPanel error={form.error} onRetry={() => void form.refetch()} />;
  }
  if (!form.data.currentVersion) {
    return <StatusMessage tone="warning" title={t("formRecords.new.noVersionTitle")}>{t("formRecords.new.noVersionBody")}</StatusMessage>;
  }
  const parsed = tryParseLayout(form.data.currentVersion.layoutJson);
  if (!parsed.ok) {
    // The parser's message is a technical English diagnostic (no code).
    return (
      <StatusMessage tone="danger" title={t("formRecords.new.layoutError")}>
        <span lang="en">{parsed.error}</span>
      </StatusMessage>
    );
  }
  const fields = toRendererFields(form.data.fields);
  // A new record starts with each dropdown's default — the organization's list default when available and parent-compatible, else
  // the form's (§4F, AC-C14b-26); nothing is stored until saved and the server re-validates whatever is sent.
  const starting = catalogInitialValues(parsed.layout, fields, catalog, initialValues(parsed.layout, fields));
  const current = values ?? starting;
  const infos = toGroupInfos(form.data.groups);
  const currentGroups = groups ?? {};
  const submit = () => {
    const validation = validateAll(parsed.layout, fields, current, currentGroups, infos, "create", true, display.language);
    setErrors(validation);
    setErrorsLanguage(display.language);
    if (Object.keys(validation).length === 0) {
      create.mutate({ values: layoutValues(parsed.layout, fields, current, starting), groups: groupPayload(parsed.layout, fields, current, currentGroups, infos) });
    }
  };
  // After a switch of the form display language the messages are produced again in the new language (never stale).
  const shownErrors = errorsLanguage !== null && errorsLanguage !== display.language && Object.keys(errors).length > 0 ? validateAll(parsed.layout, fields, current, currentGroups, infos, "create", true, display.language) : errors;
  const errorCount = Object.keys(shownErrors).length;
  return (
    <>
      <PageHeader title={<FormNameMessage message={t("formRecords.new.title", { name: FORM_NAME_SLOT })} form={form.data.summary} />} lead={t("formRecords.new.lead", { version: String(form.data.currentVersion.versionNumber) })} />
      <FormLanguageSelector className="mb-4" offered={display.offered} value={display.language} onChange={display.choose} />
      <form
        noValidate
        onSubmit={(event) => {
          event.preventDefault();
          submit();
        }}
        className="flex flex-col gap-4"
      >
        {errorCount > 0 ? (
          <StatusMessage tone="warning" title={t("formRecords.new.fixTitle")}>
            {t("formRecords.new.fixBody", { count: errorCount })}
          </StatusMessage>
        ) : null}
        <FormRenderer
          layout={parsed.layout}
          fields={fields}
          values={current}
          errors={shownErrors}
          displayLanguage={display.language}
          groups={currentGroups}
          groupInfos={infos}
          onGroupsChange={setGroups}
          catalog={catalog}
          onChange={(key, value) => setValues((previous) => ({ ...(previous ?? starting), [key]: value }))}
          renderRelatedList={(element, text) => (
            <p className="text-sm text-muted">
              <RegionMessage message={t("formRecords.new.relatedLater", { label: FORM_NAME_SLOT })} label={text.label(element)} fallbackLabel={t("formRecords.common.relatedRecords")} text={text} />
            </p>
          )}
          renderDocumentCollection={(element, _field, text) => (
            <p className="text-sm text-muted">
              <RegionMessage message={t("formRecords.new.documentsLater", { label: FORM_NAME_SLOT })} label={text.label(element)} fallbackLabel={t("formRecords.common.documents")} text={text} />
            </p>
          )}
        />
        {create.isError ? <ErrorPanel error={create.error} /> : null}
        <div className="flex gap-2">
          <Button type="submit" busy={create.isPending}>
            {t("formRecords.new.create")}
          </Button>
          <Button variant="secondary" onClick={() => void navigate({ to: "/app/records", search: {} })}>
            {t("formRecords.common.cancel")}
          </Button>
        </div>
      </form>
    </>
  );
}
