import { useApi } from "@enterpriseforms/app-runtime";
import { useRenderedLanguage } from "@enterpriseforms/i18n";
import { Button, Card, Checkbox, helpTextClass, legendClass, LoadingBlock, PageHeader, TextArea, TextInput } from "@enterpriseforms/ui";
import { useMutation, useQuery } from "@tanstack/react-query";
import { useNavigate } from "@tanstack/react-router";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { SourceLanguageSelect } from "../components/SourceLanguageSelect";
import { useText } from "../i18n";

/** Creates a form definition (authority command) and opens the designer. Form users are explicit grants, never implied. */
export function NewFormPage() {
  const t = useText();
  const api = useApi();
  const navigate = useNavigate();
  const [name, setName] = useState("");
  const [description, setDescription] = useState("");
  const [users, setUsers] = useState<Set<string>>(new Set());
  // Phase C14 §3.4: the form's source language (one of the ten); it defaults to the rendered interface language until chosen.
  const interfaceLanguage = useRenderedLanguage();
  const [chosenLanguage, setChosenLanguage] = useState<string | null>(null);
  const sourceLanguage = chosenLanguage ?? interfaceLanguage;
  const directory = useQuery({ queryKey: ["users"], queryFn: () => api.organization.users().then((r) => r.result) });
  const create = useMutation({
    mutationFn: () => api.forms.create({ formDefinitionName: name.trim(), formDefinitionDescription: description.trim(), formUserUserIds: [...users], formUserTeamIds: [], sourceLanguage }).then((r) => r.result),
    onSuccess: (detail) => void navigate({ to: "/app/forms/$formDefinitionId/design", params: { formDefinitionId: detail.summary.formDefinitionId } }),
  });
  return (
    <div className="mx-auto max-w-2xl">
      <PageHeader title={t("formCatalog.new.title")} lead={t("formCatalog.new.lead")} />
      <Card>
        <TextInput label={t("formCatalog.new.name")} value={name} required maxLength={200} onChange={(event) => setName(event.target.value)} />
        <TextArea label={t("formCatalog.new.description")} value={description} maxLength={1000} onChange={(event) => setDescription(event.target.value)} />
        <SourceLanguageSelect label={t("formCatalog.new.sourceLanguage")} helpText={t("formCatalog.new.sourceLanguageHelp")} value={sourceLanguage} onChange={setChosenLanguage} />
        <fieldset className="flex flex-col gap-1">
          <legend className={legendClass}>{t("formCatalog.new.usersLegend")}</legend>
          <p className={helpTextClass}>{t("formCatalog.new.usersHelp")}</p>
          {directory.isPending ? <LoadingBlock label={t("formCatalog.new.loadingUsers")} /> : null}
          {directory.isError ? <ErrorPanel error={directory.error} onRetry={() => void directory.refetch()} /> : null}
          {(directory.data ?? []).map((user) => (
            <Checkbox
              key={user.userId}
              label={user.displayName}
              checked={users.has(user.userId)}
              onCheckedChange={(checked) =>
                setUsers((current) => {
                  const next = new Set(current);
                  if (checked) {
                    next.add(user.userId);
                  } else {
                    next.delete(user.userId);
                  }
                  return next;
                })
              }
            />
          ))}
        </fieldset>
        {create.isError ? <ErrorPanel error={create.error} /> : null}
        <div className="flex gap-2">
          <Button busy={create.isPending} disabled={name.trim().length === 0} onClick={() => create.mutate()}>
            {t("formCatalog.new.create")}
          </Button>
          <Button variant="secondary" onClick={() => void navigate({ to: "/app/forms" })}>
            {t("formCatalog.new.cancel")}
          </Button>
        </div>
      </Card>
    </div>
  );
}
