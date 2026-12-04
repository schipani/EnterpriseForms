import { useApi } from "@enterpriseforms/app-runtime";
import { Button, LoadingBlock, PageHeader, StatusMessage } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Link, useParams } from "@tanstack/react-router";
import { ErrorPanel } from "../../support";
import { ChildRecordList } from "../components/ChildRecordList";
import { useText } from "../i18n";

const PAGE_SIZE = 25;

/**
 * PG-018 full related-records list of one relationship of a record: the same list component as the record's Related tab, with sorting
 * and paging. The parent's verified projection decides whether the list exists for this caller and whether it can be edited.
 */
export function RelatedCollectionPage() {
  const t = useText();
  const { formRecordId, formRelationshipDefinitionId } = useParams({ from: "/app/records/$formRecordId/related/$formRelationshipDefinitionId" });
  const api = useApi();
  const parent = useQuery({ queryKey: ["records", "projection", formRecordId], queryFn: () => api.records.projection(formRecordId).then((r) => r.result) });
  const back = (
    <Link to="/app/records/$formRecordId" params={{ formRecordId }} search={{}}>
      <Button variant="secondary">{t("relatedForms.full.back")}</Button>
    </Link>
  );
  if (parent.isPending) {
    return <LoadingBlock label={t("relatedForms.full.loading")} />;
  }
  if (parent.isError) {
    return <ErrorPanel error={parent.error} onRetry={() => void parent.refetch()} />;
  }
  const relationship = parent.data.relationships.find((candidate) => candidate.formRelationshipDefinitionId === formRelationshipDefinitionId);
  const canEdit = parent.data.permissions.canEdit && parent.data.lifecycle?.contentEditable !== false;
  return (
    <>
      <PageHeader title={relationship?.relationshipDisplayName || t("relatedForms.full.title")} lead={t("relatedForms.full.lead")} actions={back} />
      {relationship ? (
        <ChildRecordList parentFormRecordId={formRecordId} relationship={relationship} label={relationship.relationshipDisplayName} canEdit={canEdit} summaryFieldKeys={[]} pageSize={PAGE_SIZE} />
      ) : (
        <StatusMessage tone="info" title={t("relatedForms.full.title")}>
          {t("relatedForms.full.unavailable")}
        </StatusMessage>
      )}
    </>
  );
}
