import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { languageDirection } from "@enterpriseforms/i18n";
import { ActionIcons, Badge, Button, Card, DataTable, LoadingBlock, PageHeader, RowActions, StatusMessage, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { RenameFormDialog, type RenameFormTarget } from "../../form-designer";
import { ErrorPanel } from "../../support";
import { FormName, formNameText, shownTextAttributes, usePreferenceLanguage, type ShownFormText } from "../formName";
import { useText } from "../i18n";

/** PG-012 form catalog: what the authority lets this user design or use. */
export function FormsPage() {
  useFormatter();
  const t = useText();
  const preference = usePreferenceLanguage();
  const api = useApi();
  const session = useSession();
  const forms = useQuery({ queryKey: ["forms"], queryFn: () => api.forms.list().then((r) => r.result) });
  const [renaming, setRenaming] = useState<RenameFormTarget | null>(null);
  // The new source name as the designer typed it, in the form's name source language.
  const [renamed, setRenamed] = useState<ShownFormText | null>(null);
  return (
    <>
      <PageHeader
        title={t("formCatalog.list.title")}
        lead={t("formCatalog.list.lead")}
        actions={
          <>
            <Button variant="secondary" busy={forms.isFetching} onClick={() => void forms.refetch()}>
              {t("formCatalog.list.refresh")}
            </Button>
            {session.hasCapability("forms.design") ? (
              <Link to="/app/forms/new">
                <Button>{t("formCatalog.list.newForm")}</Button>
              </Link>
            ) : null}
          </>
        }
      />
      {renamed !== null ? (
        <StatusMessage
          tone="success"
          title={t("formCatalog.renamed.title")}
          actions={
            <Button size="sm" variant="ghost" onClick={() => setRenamed(null)}>
              {t("formCatalog.renamed.dismiss")}
            </Button>
          }
        >
          {t("formCatalog.renamed.bodyBefore")}
          <bdi {...shownTextAttributes(renamed)}>{renamed.text}</bdi>
          {t("formCatalog.renamed.bodyAfter")}
        </StatusMessage>
      ) : null}
      <Card>
        {forms.isPending ? <LoadingBlock label={t("formCatalog.list.loading")} /> : null}
        {forms.isError ? <ErrorPanel error={forms.error} onRetry={() => void forms.refetch()} /> : null}
        {forms.data ? (
          <DataTable
            caption={t("formCatalog.list.caption")}
            rowKey={(row) => row.formDefinitionId}
            rows={forms.data}
            emptyMessage={t("formCatalog.list.empty")}
            columns={[
              {
                key: "name",
                header: t("formCatalog.column.form"),
                isRowHeader: true,
                render: (row) =>
                  row.canDesign ? (
                    <Link to="/app/forms/$formDefinitionId/design" params={{ formDefinitionId: row.formDefinitionId }} className="underline-offset-4 hover:underline">
                      <FormName form={row} />
                    </Link>
                  ) : (
                    <Link to="/app/forms/$formDefinitionId" params={{ formDefinitionId: row.formDefinitionId }} className="underline-offset-4 hover:underline">
                      <FormName form={row} />
                    </Link>
                  ),
              },
              { key: "version", header: t("formCatalog.column.published"), render: (row) => (row.currentVersionNumber === null ? <Badge tone="neutral">{t("formCatalog.status.notPublished")}</Badge> : <Badge tone="success">{t("formCatalog.status.publishedVersion", { version: String(row.currentVersionNumber) })}</Badge>) },
              { key: "draft", header: t("formCatalog.column.draft"), render: (row) => (row.hasDraft ? <Badge tone="warning">{t("formCatalog.status.draftPending")}</Badge> : <span className="text-muted">{t("formCatalog.status.noDraft")}</span>) },
              { key: "modified", header: t("formCatalog.column.modified"), render: (row) => getActiveFormatter().instant(row.modifiedOn) },
              {
                key: "actions",
                header: t("formCatalog.column.actions"),
                isActions: true,
                render: (row) => (
                  <RowActions
                    overflowLabel={t("formCatalog.actions.more", { name: formNameText(row, preference) })}
                    primary={
                      <>
                        {row.canDesign ? (
                          <Link to="/app/forms/$formDefinitionId/design" params={{ formDefinitionId: row.formDefinitionId }}>
                            <Button size="sm" variant="secondary">
                              {t("formCatalog.actions.design")}
                            </Button>
                          </Link>
                        ) : null}
                        {row.canCreateRecord && row.currentVersionNumber !== null ? (
                          <Link to="/app/forms/$formDefinitionId/records/new" params={{ formDefinitionId: row.formDefinitionId }}>
                            <Button size="sm" icon={ActionIcons.add}>
                              {t("formCatalog.actions.newRecord")}
                            </Button>
                          </Link>
                        ) : null}
                      </>
                    }
                    overflow={[
                      {
                        key: "details",
                        content: (
                          <Link to="/app/forms/$formDefinitionId" params={{ formDefinitionId: row.formDefinitionId }}>
                            {t("formCatalog.actions.details")}
                          </Link>
                        ),
                      },
                      ...(row.canDesign
                        ? [
                            {
                              key: "rename",
                              content: (
                                // The rename dialog edits the source name (the form's name in its name source language).
                                <button type="button" onClick={() => setRenaming({ formDefinitionId: row.formDefinitionId, formDefinitionName: row.formDefinitionName, formDefinitionRevision: row.formDefinitionRevision, formNameSourceLanguage: row.formNameSourceLanguage })}>
                                  {t("formCatalog.actions.rename")}
                                </button>
                              ),
                            },
                          ]
                        : []),
                      ...(row.currentVersionNumber !== null
                        ? [
                            {
                              key: "records",
                              content: (
                                <Link to="/app/records" search={{ form: row.formDefinitionId }}>
                                  {t("formCatalog.actions.records")}
                                </Link>
                              ),
                            },
                          ]
                        : []),
                    ]}
                  />
                ),
              },
            ]}
          />
        ) : null}
      </Card>
      <RenameFormDialog
        target={renaming}
        onClose={() => setRenaming(null)}
        onRenamed={(name) => {
          const language = renaming?.formNameSourceLanguage ?? null;
          setRenamed({ text: name, language, dir: language ? languageDirection(language) : "auto", fallback: false });
        }}
      />
    </>
  );
}
