import { useApi } from "@enterpriseforms/app-runtime";
import { FormLanguageSelector, FormRenderer, groupPayload, initialGroups, initialValues, tryParseLayout, useFormDisplayLanguageState, validateAll, type GroupValueMap, type RecordGroupPayload, type ValueMap } from "@enterpriseforms/form-renderer";
import { Button, LoadingBlock, PageHeader, StatusMessage } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useNavigate, useParams } from "@tanstack/react-router";
import { useEffect, useMemo, useState } from "react";
import { FORM_NAME_SLOT, FormNameMessage, childFormNameSource } from "../../form-catalog";
import { layoutValues, toGroupInfos, toRendererFields } from "../../form-records";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";

/** Creates a child record (e.g. AccusedAddress) under a parent through the relationship; ownership follows the parent in the authority. */
export function NewChildRecordPage() {
  const t = useText();
  const { formRecordId, formRelationshipDefinitionId } = useParams({ from: "/app/records/$formRecordId/related/$formRelationshipDefinitionId/new" });
  const api = useApi();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const parent = useQuery({ queryKey: ["records", "projection", formRecordId], queryFn: () => api.records.projection(formRecordId).then((r) => r.result) });
  const relationship = parent.data?.relationships.find((candidate) => candidate.formRelationshipDefinitionId === formRelationshipDefinitionId);
  const childForm = useQuery({ queryKey: ["forms", relationship?.childFormDefinitionId], queryFn: () => api.forms.get(relationship!.childFormDefinitionId).then((r) => r.result), enabled: Boolean(relationship) });
  const [values, setValues] = useState<ValueMap | null>(null);
  const [groups, setGroups] = useState<GroupValueMap | null>(null);
  const [errors, setErrors] = useState<Record<string, string>>({});
  // The form display language the validation messages were written in (C14 M1): re-worded when the viewer switches it.
  const [errorsLanguage, setErrorsLanguage] = useState<string | null>(null);
  const parsedLayout = useMemo(() => (childForm.data?.currentVersion ? tryParseLayout(childForm.data.currentVersion.layoutJson) : null), [childForm.data]);
  const rendererFields = useMemo(() => (childForm.data ? toRendererFields(childForm.data.fields) : undefined), [childForm.data]);
  // Phase C14 (OD-C14-15 B): the form display language of this view, offered from the published layout this page received.
  const display = useFormDisplayLanguageState(parsedLayout?.ok ? parsedLayout.layout : null, rendererFields);
  useEffect(() => {
    if (groups === null && childForm.data && parsedLayout?.ok) {
      setGroups(initialGroups(parsedLayout.layout, toRendererFields(childForm.data.fields), toGroupInfos(childForm.data.groups)));
    }
  }, [childForm.data, groups, parsedLayout]);
  const create = useMutation({
    mutationFn: (payload: { values: Record<string, string>; groups: RecordGroupPayload[] }) => api.related.create(formRecordId, { formRelationshipDefinitionId, values: payload.values, groups: payload.groups }).then((r) => r.result),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ["related", formRecordId] });
      await queryClient.invalidateQueries({ queryKey: ["records"] });
      await navigate({ to: "/app/records/$formRecordId", params: { formRecordId }, search: { tab: "related" } });
    },
  });
  if (parent.isPending || (relationship && childForm.isPending)) {
    return <LoadingBlock label={t("relatedForms.newChild.loading")} />;
  }
  if (parent.isError) {
    return <ErrorPanel error={parent.error} onRetry={() => void parent.refetch()} />;
  }
  if (!relationship) {
    return <StatusMessage tone="danger" title={t("relatedForms.newChild.unknownRelationship")} />;
  }
  if (childForm.isError) {
    return <ErrorPanel error={childForm.error} onRetry={() => void childForm.refetch()} />;
  }
  const child = childForm.data!;
  if (!child.currentVersion) {
    return <StatusMessage tone="warning" title={t("relatedForms.newChild.noVersion")} />;
  }
  const parsed = tryParseLayout(child.currentVersion.layoutJson);
  if (!parsed.ok) {
    // The parser's message is a technical English diagnostic (no code).
    return (
      <StatusMessage tone="danger" title={t("relatedForms.newChild.layoutError")}>
        <span lang="en">{parsed.error}</span>
      </StatusMessage>
    );
  }
  const fields = toRendererFields(child.fields);
  // A new child starts with each dropdown's default selection; the server re-validates whatever is sent.
  const starting = initialValues(parsed.layout, fields);
  const current = values ?? starting;
  const infos = toGroupInfos(child.groups);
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
  return (
    <>
      <PageHeader title={<FormNameMessage message={t("relatedForms.newChild.title", { name: FORM_NAME_SLOT })} form={childFormNameSource(relationship)} />} lead={<FormNameMessage message={t("relatedForms.newChild.lead", { relationship: relationship.relationshipDisplayName, parent: FORM_NAME_SLOT })} form={parent.data} />} />
      <FormLanguageSelector className="mb-4" offered={display.offered} value={display.language} onChange={display.choose} />
      <form
        noValidate
        className="flex flex-col gap-4"
        onSubmit={(event) => {
          event.preventDefault();
          submit();
        }}
      >
        <FormRenderer layout={parsed.layout} fields={fields} values={current} errors={shownErrors} displayLanguage={display.language} groups={currentGroups} groupInfos={infos} onGroupsChange={setGroups} onChange={(key, value) => setValues((previous) => ({ ...(previous ?? starting), [key]: value }))} />
        {create.isError ? <ErrorPanel error={create.error} /> : null}
        <div className="flex gap-2">
          <Button type="submit" busy={create.isPending}>
            <FormNameMessage message={t("relatedForms.newChild.submit", { name: FORM_NAME_SLOT })} form={childFormNameSource(relationship)} />
          </Button>
          <Link to="/app/records/$formRecordId" params={{ formRecordId }} search={{ tab: "related" }}>
            <Button variant="secondary">{t("relatedForms.newChild.cancel")}</Button>
          </Link>
        </div>
      </form>
    </>
  );
}
