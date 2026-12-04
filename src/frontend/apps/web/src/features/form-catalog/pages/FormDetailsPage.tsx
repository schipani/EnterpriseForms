import { useApi } from "@enterpriseforms/app-runtime";
import { ActionIcons, Badge, Button, Card, DataTable, LoadingBlock, PageHeader, StatusMessage } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Link, useParams } from "@tanstack/react-router";
import { ErrorPanel } from "../../support";
import { FormName, resolveFormDescription, shownTextAttributes, usePreferenceLanguage } from "../formName";
import { lookup, useText } from "../i18n";

/**
 * PG-013 published form details: the form's purpose, what to know before starting and the fields of the published version the caller
 * may use, then the create action. The detail endpoint is authorized by the Authority; nothing here widens what it returns.
 */
export function FormDetailsPage() {
  const t = useText();
  const api = useApi();
  const preference = usePreferenceLanguage();
  const { formDefinitionId } = useParams({ from: "/app/forms/$formDefinitionId" });
  const form = useQuery({ queryKey: ["forms", formDefinitionId], queryFn: () => api.forms.get(formDefinitionId).then((r) => r.result) });
  if (form.isPending) {
    return <LoadingBlock label={t("formCatalog.details.loading")} />;
  }
  if (form.isError) {
    return <ErrorPanel error={form.error} onRetry={() => void form.refetch()} />;
  }
  const { summary, fields } = form.data;
  const description = resolveFormDescription(summary, preference);
  const published = summary.currentVersionNumber !== null && form.data.currentVersion !== null;
  const available = fields.filter((field) => field.lifecycleStatus === "Available");
  const behaviour = lookup(`formCatalog.details.behaviour.${summary.versionBehavior}`);
  return (
    <>
      <PageHeader
        title={<FormName form={summary} />}
        lead={t("formCatalog.details.title")}
        actions={
          <>
            <Link to="/app/forms">
              <Button variant="secondary">{t("formCatalog.details.back")}</Button>
            </Link>
            {summary.canCreateRecord && published ? (
              <Link to="/app/forms/$formDefinitionId/records/new" params={{ formDefinitionId }}>
                <Button icon={ActionIcons.add}>{t("formCatalog.details.createRecord")}</Button>
              </Link>
            ) : null}
          </>
        }
      />
      <div className="flex flex-col gap-4">
        <Card title={t("formCatalog.details.purpose")}>
          {description && description.text.trim() !== "" ? (
            <p {...shownTextAttributes(description)}>{description.text}</p>
          ) : (
            <p className="text-muted">{t("formCatalog.details.noDescription")}</p>
          )}
        </Card>
        <Card title={t("formCatalog.details.requirements")}>
          {!published ? <StatusMessage tone="warning" title={t("formCatalog.status.notPublished")}>{t("formCatalog.details.notPublished")}</StatusMessage> : null}
          {published && !summary.canCreateRecord ? <StatusMessage tone="info" title={t("formCatalog.status.publishedVersion", { version: String(summary.currentVersionNumber) })}>{t("formCatalog.details.cannotCreate")}</StatusMessage> : null}
          <ul className="list-disc ps-5 text-sm">
            {published ? <li>{t("formCatalog.details.requirementPublished", { version: String(summary.currentVersionNumber) })}</li> : null}
            <li>{t("formCatalog.details.requirementOwner")}</li>
            <li>{t("formCatalog.details.requirementFiles")}</li>
            {behaviour ? (
              <li>
                {t("formCatalog.details.behaviour")}: {behaviour}
              </li>
            ) : null}
          </ul>
        </Card>
        <Card title={t("formCatalog.details.fieldsTitle")}>
          <DataTable
            caption={t("formCatalog.details.fieldsCaption")}
            rowKey={(row) => row.fieldDefinitionId}
            rows={available}
            emptyMessage={t("formCatalog.details.fieldsEmpty")}
            columns={[
              // The field name is the designer's own text; it is isolated so its direction never reorders the cell.
              { key: "name", header: t("formCatalog.details.fieldName"), isRowHeader: true, render: (row) => <bdi dir="auto">{row.fieldDisplayName}</bdi> },
              { key: "type", header: t("formCatalog.details.fieldType"), render: (row) => <Badge tone="neutral">{lookup(`formCatalog.details.type.${row.fieldDataType}`) ?? row.fieldDataType}</Badge> },
            ]}
          />
        </Card>
      </div>
    </>
  );
}
