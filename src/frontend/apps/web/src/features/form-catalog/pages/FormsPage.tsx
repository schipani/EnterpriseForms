import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { languageDirection } from "@enterpriseforms/i18n";
import { ActionIcons, Badge, Button, Checkbox, DataTable, LinkButton, LoadingBlock, PageHeader, RowActions, StatusMessage, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { ARCHIVED_FORM_STATUS, ArchiveFormDialog, RenameFormDialog, useFormLifecycleApi, type ArchiveFormTarget, type RenameFormTarget } from "../../form-designer";
import { ErrorPanel } from "../../support";
import { FormName, formNameText, shownTextAttributes, usePreferenceLanguage, type ShownFormText } from "../formName";
import { useText } from "../i18n";

/** Router targets of the form-scoped routes, spread onto a `LinkButton as={Link}`: each keeps its `to` literal correlated with its `params`. `LinkButton`'s generic `Link` props type `params` as an unresolved router reducer, so the (correct, route-checked-by-`to`) params object is narrowed with `as never`. */
const designLink = (formDefinitionId: string) => ({ to: "/app/forms/$formDefinitionId/design" as const, params: { formDefinitionId } as never });
const newRecordLink = (formDefinitionId: string) => ({ to: "/app/forms/$formDefinitionId/records/new" as const, params: { formDefinitionId } as never });

/** PG-012 form catalog: what the authority lets this user design or use. */
export function FormsPage() {
  useFormatter();
  const t = useText();
  const preference = usePreferenceLanguage();
  const api = useApi();
  const session = useSession();
  const lifecycle = useFormLifecycleApi();
  const designer = session.hasCapability("forms.design");
  // Phase C16 (OD-AI-7): archived forms are hidden unless a designer asks for them (the server lists only forms the caller may design).
  const [showArchived, setShowArchived] = useState(false);
  const forms = useQuery({
    queryKey: showArchived ? ["forms", "with-archived"] : ["forms"],
    queryFn: ({ signal }) => (showArchived ? lifecycle.list(true, signal) : api.forms.list(signal).then((r) => r.result)),
  });
  const [renaming, setRenaming] = useState<RenameFormTarget | null>(null);
  const [archiving, setArchiving] = useState<ArchiveFormTarget | null>(null);
  const [archiveDone, setArchiveDone] = useState<boolean | null>(null);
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
            {designer ? (
              <LinkButton as={Link} to="/app/forms/new" variant="primary">
                {t("formCatalog.list.newForm")}
              </LinkButton>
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
      {archiveDone !== null ? (
        <StatusMessage
          tone="success"
          title={t(archiveDone ? "formCatalog.archived.title" : "formCatalog.unarchived.title")}
          actions={
            <Button size="sm" variant="ghost" onClick={() => setArchiveDone(null)}>
              {t("formCatalog.renamed.dismiss")}
            </Button>
          }
        >
          {t(archiveDone ? "formCatalog.archived.body" : "formCatalog.unarchived.body")}
        </StatusMessage>
      ) : null}
      {/* P1 (G0 row 17): the list sits on the open page frame; the shared table is the only bordered container. */}
      <div className="flex min-w-0 flex-col gap-4">
        {designer ? <Checkbox label={t("formCatalog.list.showArchived")} checked={showArchived} onCheckedChange={(checked) => setShowArchived(checked === true)} helpText={t("formCatalog.list.showArchivedHelp")} /> : null}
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
                render: (row) => (
                  <span className="inline-flex flex-wrap items-center gap-2">
                    {row.canDesign ? (
                      <Link {...designLink(row.formDefinitionId)} className="underline-offset-4 hover:underline">
                        <FormName form={row} />
                      </Link>
                    ) : (
                      <Link to="/app/forms/$formDefinitionId" params={{ formDefinitionId: row.formDefinitionId }} className="underline-offset-4 hover:underline">
                        <FormName form={row} />
                      </Link>
                    )}
                    {row.lifecycleStatus === ARCHIVED_FORM_STATUS ? <Badge tone="neutral">{t("formCatalog.status.archived")}</Badge> : null}
                  </span>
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
                          <LinkButton as={Link} {...designLink(row.formDefinitionId)} size="sm" variant="secondary">
                            {t("formCatalog.actions.design")}
                          </LinkButton>
                        ) : null}
                        {/* A5: the page's one primary action is "New form"; a row's "New record" is a secondary action. */}
                        {row.canCreateRecord && row.currentVersionNumber !== null ? (
                          <LinkButton as={Link} {...newRecordLink(row.formDefinitionId)} size="sm" variant="secondary" icon={ActionIcons.add}>
                            {t("formCatalog.actions.newRecord")}
                          </LinkButton>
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
                            {
                              // Phase C16: the server also requires the organization owner and the step-up; the dialog shows its refusal.
                              key: "archive",
                              content: (
                                <button
                                  type="button"
                                  onClick={() =>
                                    setArchiving({ formDefinitionId: row.formDefinitionId, formDefinitionName: row.formDefinitionName, formDefinitionRevision: row.formDefinitionRevision, formNameSourceLanguage: row.formNameSourceLanguage, archived: row.lifecycleStatus === ARCHIVED_FORM_STATUS })
                                  }
                                >
                                  {t(row.lifecycleStatus === ARCHIVED_FORM_STATUS ? "formCatalog.actions.unarchive" : "formCatalog.actions.archive")}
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
      </div>
      <ArchiveFormDialog target={archiving} onClose={() => setArchiving(null)} onDone={setArchiveDone} />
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
