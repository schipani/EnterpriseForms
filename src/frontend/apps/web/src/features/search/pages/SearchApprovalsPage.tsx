import { usePreferenceLanguage } from "@enterpriseforms/form-renderer";
import type { FieldSearchAdministrationFormResponse } from "@enterpriseforms/api-client";
import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Badge, Button, DataTable, EmptyState, LoadingBlock, Section, StatusMessage, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { RecordImportersCard } from "../../imports";
import { OrganizationLayout } from "../../organizations";
import { ErrorPanel } from "../../support";
import { FieldSearchersCard } from "../components/FieldSearchersCard";
import { RecordExportersCard } from "../components/RecordExportersCard";
import { FieldSearchSection, fieldSearchKey } from "../components/FieldSearchSection";
import { useText } from "../i18n";
import { FormName, formNameText, withElement } from "../i18n/formName";

export const searchApprovalsKey = ["organization", "search-approvals"];

/**
 * Phase C7 M3: search-approval administration for security administrators (administer_security). Everything listed comes
 * from the Authorization Authority — the forms with a registered published version, the field facts recorded at
 * registration, the approvals — so a security administrator can approve or withdraw field search and grant search access
 * without Designer permission and without any access to records. Ordinary designers inspect a field's status in
 * Configure Field → Search instead.
 * C14: form titles and field labels are user content, shown as given and bidi-isolated (form names through `FormName`).
 */
export function SearchApprovalsPage() {
  // Phase C14: subscribes to the language preference so form names in accessible names follow a change.
  const preference = usePreferenceLanguage();
  const t = useText();
  const formatter = useFormatter();
  const api = useApi();
  const session = useSession();
  const allowed = session.hasCapability("security.administer");
  const administration = useQuery({ queryKey: searchApprovalsKey, queryFn: ({ signal }) => api.organization.searchApprovals(signal).then((r) => r.result), enabled: allowed });
  const [selected, setSelected] = useState<FieldSearchAdministrationFormResponse | null>(null);

  if (!allowed) {
    return (
      <OrganizationLayout title={t("search.approvals.title")}>
        {/* P1 (G0 row 14, G7): a role that cannot approve sees the empty-state presentation, not a banner that asks for nothing. */}
        <EmptyState title={t("search.approvals.adminsOnlyTitle")}>{t("search.approvals.adminsOnlyBody")}</EmptyState>
      </OrganizationLayout>
    );
  }

  const count = (value: number | string | null | undefined) => formatter.number(Number(value ?? 0));
  return (
    <OrganizationLayout title={t("search.approvals.title")} lead={t("search.approvals.lead")}>
      {administration.isPending ? <LoadingBlock label={t("search.approvals.loading")} /> : null}
      {administration.isError ? <ErrorPanel error={administration.error} onRetry={() => void administration.refetch()} /> : null}
      {administration.data ? (
        <div className="flex flex-col gap-4">
          {!administration.data.plaintextSearchPermitted ? (
            <StatusMessage tone="warning" title={t("search.approvals.notPermittedTitle")}>
              {t("search.approvals.notPermittedBody")}
            </StatusMessage>
          ) : null}
          {!administration.data.approvalOperational ? (
            <StatusMessage tone="info" title={t("search.approvals.unavailableTitle")}>
              {t("search.approvals.unavailableBody")}
            </StatusMessage>
          ) : null}
          <Section title={t("search.approvals.formsTitle", { count: count(administration.data.forms.length) })}>
            <DataTable
              caption={t("search.approvals.formsCaption")}
              rowKey={(row) => row.formDefinitionId}
              rows={administration.data.forms}
              emptyMessage={t("search.approvals.formsEmpty")}
              stickyActions
              columns={[
                { key: "form", header: t("search.approvals.columnForm"), isRowHeader: true, render: (row) => (row.formTitleRegistered ? <FormName name={row.formTitle} /> : <span className="text-muted"><FormName name={row.formTitle} /></span>) },
                { key: "version", header: t("search.approvals.columnVersion"), render: (row) => count(row.registeredFormVersionNumber) },
                { key: "eligible", header: t("search.approvals.columnEligible"), render: (row) => t("search.approvals.eligibleOf", { eligible: count(row.eligibleFieldCount), total: count(row.fieldCount) }) },
                { key: "approved", header: t("search.approvals.columnApproved"), render: (row) => (Number(row.activeApprovalCount) > 0 ? <Badge tone="success">{count(row.activeApprovalCount)}</Badge> : count(0)) },
                { key: "invalidated", header: t("search.approvals.columnInvalidated"), render: (row) => (Number(row.invalidatedApprovalCount) > 0 ? <Badge tone="warning">{count(row.invalidatedApprovalCount)}</Badge> : count(0)) },
                // C-188 (D-H8): active approvals of fields that are no longer in the form, for periodic review.
                { key: "retained", header: t("search.approvals.columnRetained"), render: (row) => (Number(row.retainedApprovalCount ?? 0) > 0 ? <Badge tone="info">{count(row.retainedApprovalCount)}</Badge> : count(0)) },
                {
                  key: "actions",
                  header: t("search.approvals.columnActions"),
                  isActions: true,
                  render: (row) => (
                    <Button size="sm" variant="secondary" aria-label={t("search.approvals.reviewLabel", { form: formNameText(row.formTitle, undefined, undefined, preference) })} onClick={() => setSelected(row)}>
                      {t("search.approvals.review")}
                    </Button>
                  ),
                },
              ]}
            />
          </Section>
          {selected ? <FormApprovals key={selected.formDefinitionId} form={selected} onClose={() => setSelected(null)} /> : null}
        </div>
      ) : null}
    </OrganizationLayout>
  );
}

function FormApprovals({ form, onClose }: { form: FieldSearchAdministrationFormResponse; onClose: () => void }) {
  const t = useText();
  const formatter = useFormatter();
  const api = useApi();
  const configuration = useQuery({ queryKey: fieldSearchKey(form.formDefinitionId), queryFn: ({ signal }) => api.forms.fieldSearch(form.formDefinitionId, signal).then((r) => r.result) });
  const users = useQuery({ queryKey: ["users"], queryFn: () => api.organization.users().then((r) => r.result) });
  const access = useQuery({ queryKey: ["forms", form.formDefinitionId, "access"], queryFn: () => api.forms.access(form.formDefinitionId).then((r) => r.result), retry: false });
  return (
    <section aria-labelledby="search-approvals-form" className="flex flex-col gap-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 id="search-approvals-form" className="m-0 text-section font-semibold">
          {withElement(t("search.approvals.formHeading", { form: "{form}", version: formatter.number(Number(form.registeredFormVersionNumber)) }), "form", <FormName name={form.formTitle} />)}
        </h2>
        <Button variant="secondary" size="sm" onClick={onClose}>
          {t("search.approvals.close")}
        </Button>
      </div>
      {configuration.isPending ? <LoadingBlock label={t("search.approvals.loadingFields")} /> : null}
      {configuration.isError ? <ErrorPanel error={configuration.error} onRetry={() => void configuration.refetch()} /> : null}
      {configuration.data
        ? configuration.data.fields.map((field) => (
            // The field label is the Authority's registered snapshot label (form content), shown as given and bidi-isolated.
            <Section
              key={field.fieldDefinitionId}
              level={3}
              title={field.inCurrentVersion === false ? withElement(t("search.field.titleNoLongerInForm", { field: "{field}" }), "field", <bdi dir="auto">{field.fieldLabel}</bdi>) : <bdi dir="auto">{field.fieldLabel}</bdi>}
            >
              <FieldSearchSection formDefinitionId={form.formDefinitionId} fieldDefinitionId={field.fieldDefinitionId} />
            </Section>
          ))
        : null}
      <FieldSearchersCard formDefinitionId={form.formDefinitionId} people={users.data ?? []} teams={access.data?.availableTeams ?? []} />
      <RecordExportersCard formDefinitionId={form.formDefinitionId} people={users.data ?? []} />
      <RecordImportersCard formDefinitionId={form.formDefinitionId} people={users.data ?? []} />
    </section>
  );
}
