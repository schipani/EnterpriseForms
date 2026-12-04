import type { RelationshipDefinitionResponse } from "@enterpriseforms/api-client";
import { useApi } from "@enterpriseforms/app-runtime";
import { ActionIcons, Badge, Button, Card, DataTable, Dialog, LoadingBlock, RowActions, Select, TextInput } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { FORM_NAME_SLOT, FormName, FormNameMessage, childFormNameSource, useFormNameText } from "../../form-catalog";
import { recordStatusLabel } from "../../form-records";
import { ErrorPanel } from "../../support";
import { lookup, useText } from "../i18n";

/** `lang`/`dir` of the list label when it is form content in a known language (the form display language). */
export type ListLabelAttributes = { lang?: string | undefined; dir?: "ltr" | "rtl" | "auto" | undefined };

/**
 * Reusable child-record list (PG-018): each item is an independent FormRecord linked through the relationship.
 * Add navigates to the child editor; view/edit open the child record; unlink keeps the child's data and history.
 */
export function ChildRecordList({ parentFormRecordId, relationship, label, labelAttributes, canEdit, summaryFieldKeys, pageSize }: { parentFormRecordId: string; relationship: RelationshipDefinitionResponse; label: string; labelAttributes?: ListLabelAttributes | undefined; canEdit: boolean; summaryFieldKeys: readonly string[]; pageSize?: number | undefined }) {
  const t = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const list = useQuery({ queryKey: ["related", parentFormRecordId, relationship.formRelationshipDefinitionId], queryFn: () => api.related.list(parentFormRecordId, relationship.formRelationshipDefinitionId).then((r) => r.result) });
  const [unlinkTarget, setUnlinkTarget] = useState<string | null>(null);
  const [reason, setReason] = useState("");
  // PG-018 full list (pageSize given): the loaded list is sorted and paged in the browser; the tab on the record shows it whole, with a link to the full list.
  const [sort, setSort] = useState("position");
  const [page, setPage] = useState(0);
  const unlink = useMutation({
    mutationFn: (childId: string) => api.related.unlink(parentFormRecordId, childId, { removalReason: reason.trim() }).then((r) => r.result),
    onSuccess: async () => {
      setUnlinkTarget(null);
      setReason("");
      await queryClient.invalidateQueries({ queryKey: ["related", parentFormRecordId] });
    },
  });
  const childForm = childFormNameSource(relationship);
  // Plain text of the child form name for string-only places (table header, empty message, dialog title, aria labels).
  const childName = useFormNameText(childForm).text;
  // The list label (form content, already in the form display language) falls back to the relationship's catalog name.
  const title = label || relationship.relationshipDisplayName;
  const titleAttributes = label ? labelAttributes : undefined;
  const allItems = list.data?.items ?? [];
  const sorted = pageSize === undefined || sort === "position" ? allItems : [...allItems].sort((a, b) => (sort === "status" ? a.recordStatus.localeCompare(b.recordStatus) : sort === "integrity" ? a.integrityStatus.localeCompare(b.integrityStatus) : 0));
  const pageCount = pageSize === undefined ? 1 : Math.max(1, Math.ceil(sorted.length / pageSize));
  const currentPage = Math.min(page, pageCount - 1);
  const shownItems = pageSize === undefined ? sorted : sorted.slice(currentPage * pageSize, (currentPage + 1) * pageSize);
  const keys = summaryFieldKeys.length > 0 ? summaryFieldKeys : undefined;
  const [titleBefore, titleAfter] = t("relatedForms.list.title", { label: FORM_NAME_SLOT, count: list.data?.items.length ?? 0 }).split(FORM_NAME_SLOT) as [string, string | undefined];
  return (
    <Card
      title={
        <>
          {titleBefore}
          <bdi {...(titleAttributes?.lang ? { lang: titleAttributes.lang } : {})} dir={titleAttributes?.dir ?? "auto"}>
            {title}
          </bdi>
          {titleAfter ?? ""}
        </>
      }
      actions={
        <>
          <Button size="sm" variant="secondary" busy={list.isFetching} onClick={() => void list.refetch()}>
            {t("relatedForms.list.refresh")}
          </Button>
          {pageSize === undefined ? (
            <Link to="/app/records/$formRecordId/related/$formRelationshipDefinitionId" params={{ formRecordId: parentFormRecordId, formRelationshipDefinitionId: relationship.formRelationshipDefinitionId }}>
              <Button size="sm" variant="secondary">
                {t("relatedForms.list.openFull")}
              </Button>
            </Link>
          ) : null}
          {canEdit && (list.data?.items.length ?? 0) < Number(relationship.maximumChildCount) ? (
            <Link to="/app/records/$formRecordId/related/$formRelationshipDefinitionId/new" params={{ formRecordId: parentFormRecordId, formRelationshipDefinitionId: relationship.formRelationshipDefinitionId }}>
              <Button size="sm">
                <FormNameMessage message={t("relatedForms.list.add", { name: FORM_NAME_SLOT })} form={childForm} />
              </Button>
            </Link>
          ) : null}
        </>
      }
    >
      {list.isPending ? <LoadingBlock label={t("relatedForms.list.loading", { label: title })} /> : null}
      {list.isError ? <ErrorPanel error={list.error} onRetry={() => void list.refetch()} /> : null}
      {list.data && pageSize !== undefined ? (
        <div className="mb-3 max-w-xs">
          <Select
            label={t("relatedForms.list.sortBy")}
            value={sort}
            onValueChange={(value) => {
              setSort(value);
              setPage(0);
            }}
            options={[
              { value: "position", label: t("relatedForms.list.sortPosition") },
              { value: "status", label: t("relatedForms.column.status") },
              { value: "integrity", label: t("relatedForms.column.integrity") },
            ]}
          />
        </div>
      ) : null}
      {list.data ? (
        <DataTable
          caption={
            <bdi {...(titleAttributes?.lang ? { lang: titleAttributes.lang } : {})} dir={titleAttributes?.dir ?? "auto"}>
              {title}
            </bdi>
          }
          rowKey={(row) => row.formRecordId}
          rows={shownItems}
          emptyMessage={t("relatedForms.list.empty", { name: childName })}
          columns={[
            { key: "order", header: t("relatedForms.column.position"), render: (row) => String(row.listSortOrder) },
            {
              key: "summary",
              header: <FormName form={childForm} />,
              isRowHeader: true,
              render: (row) => {
                const shown = row.summaryValues.filter((value) => !keys || keys.includes(value.fieldKey));
                const text = (shown.length > 0 ? shown : row.summaryValues).map((value) => value.stringValue).filter(Boolean).join(", ");
                return (
                  <Link to="/app/records/$formRecordId" params={{ formRecordId: row.formRecordId }} className="underline-offset-4 hover:underline">
                    {/* Summary values are user data: shown as stored, isolated so their direction never reorders the cell. */}
                    {text ? <bdi dir="auto">{text}</bdi> : <FormNameMessage message={t("relatedForms.list.unnamedItem", { name: FORM_NAME_SLOT, position: String(row.listSortOrder) })} form={childForm} />}
                  </Link>
                );
              },
            },
            { key: "status", header: t("relatedForms.column.status"), render: (row) => <Badge tone="neutral">{recordStatusLabel(row.recordStatus)}</Badge> },
            { key: "integrity", header: t("relatedForms.column.integrity"), render: (row) => <Badge tone={row.integrityStatus === "Verified" ? "success" : "danger"}>{lookup(`relatedForms.integrity.${row.integrityStatus}`) ?? row.integrityStatus}</Badge> },
            {
              key: "actions",
              header: t("relatedForms.column.actions"),
              isActions: true,
              render: (row) => (
                <RowActions
                  overflowLabel={t("relatedForms.actions.more", { position: String(row.listSortOrder) })}
                  primary={
                    canEdit ? (
                      <Link to="/app/records/$formRecordId/edit" params={{ formRecordId: row.formRecordId }}>
                        <Button size="sm" variant="secondary">
                          {t("relatedForms.actions.edit")}
                        </Button>
                      </Link>
                    ) : (
                      <Link to="/app/records/$formRecordId" params={{ formRecordId: row.formRecordId }}>
                        <Button size="sm" variant="secondary">
                          {t("relatedForms.actions.view")}
                        </Button>
                      </Link>
                    )
                  }
                  overflow={
                    canEdit
                      ? [
                          {
                            key: "view",
                            content: (
                              <Link to="/app/records/$formRecordId" params={{ formRecordId: row.formRecordId }}>
                                {t("relatedForms.actions.view")}
                              </Link>
                            ),
                          },
                          { key: "remove", content: <button type="button" className="w-full text-left" onClick={() => setUnlinkTarget(row.formRecordId)}>{t("relatedForms.actions.remove")}</button> },
                        ]
                      : []
                  }
                />
              ),
            },
          ]}
        />
      ) : null}
      {pageSize !== undefined && pageCount > 1 ? (
        <nav aria-label={t("relatedForms.list.paging")} className="mt-3 flex items-center justify-between gap-2">
          <Button size="sm" variant="secondary" disabled={currentPage === 0} onClick={() => setPage(currentPage - 1)}>
            {t("relatedForms.list.previous")}
          </Button>
          <span role="status" className="text-sm text-muted">
            {t("relatedForms.list.pageOf", { page: String(currentPage + 1), pages: String(pageCount) })}
          </span>
          <Button size="sm" variant="secondary" disabled={currentPage >= pageCount - 1} onClick={() => setPage(currentPage + 1)}>
            {t("relatedForms.list.next")}
          </Button>
        </nav>
      ) : null}
      <Dialog
        open={unlinkTarget !== null}
        onOpenChange={(open) => (open ? undefined : setUnlinkTarget(null))}
        title={<FormNameMessage message={t("relatedForms.unlink.title", { name: FORM_NAME_SLOT })} form={childForm} />}
        description={t("relatedForms.unlink.description")}
        locked={unlink.isPending}
        footer={
          <>
            <Button variant="secondary" onClick={() => setUnlinkTarget(null)} disabled={unlink.isPending}>
              {t("relatedForms.unlink.cancel")}
            </Button>
            <Button variant="danger" icon={ActionIcons.delete} busy={unlink.isPending} disabled={reason.trim().length < 3} onClick={() => unlinkTarget && unlink.mutate(unlinkTarget)}>
              {t("relatedForms.unlink.confirm")}
            </Button>
          </>
        }
      >
        <TextInput label={t("relatedForms.unlink.reason")} value={reason} required maxLength={500} onChange={(event) => setReason(event.target.value)} />
        {unlink.isError ? <ErrorPanel error={unlink.error} /> : null}
      </Dialog>
    </Card>
  );
}
