import { presentError, useApi } from "@enterpriseforms/app-runtime";
import { Badge, Button, buttonClass, Card, DataTable, DescriptionList, LoadingBlock, PageHeader, StatusMessage, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Link, useParams } from "@tanstack/react-router";
import { ErrorPanel } from "../../support";
import { codeText, lookup, useText } from "../i18n";

/**
 * PG-023 Share details and effective permissions (C10 M3, WP-0 Section 3.5): one share as the authorization authority committed it, and
 * what its recipient can do through it now (derived scope, upstream chain, expiry, latest revision). Readers are the record's owner and a
 * Manager on the share's lineage; anyone else sees the same "not available" answer as for an unknown share.
 */
export function ShareDetailsPage() {
  useFormatter();
  const t = useText();
  const { formRecordId, recordShareId } = useParams({ from: "/app/records/$formRecordId/sharing/$recordShareId" });
  const api = useApi();
  const details = useQuery({ queryKey: ["share-details", formRecordId, recordShareId], queryFn: ({ signal }) => api.shares.get(formRecordId, recordShareId, signal).then((r) => r.result), refetchOnMount: "always" });
  const scope = useQuery({ queryKey: ["share-effective-scope", formRecordId, recordShareId], queryFn: ({ signal }) => api.shares.effectiveScope(formRecordId, recordShareId, signal).then((r) => r.result), refetchOnMount: "always" });
  const back = (
    <Link to="/app/records/$formRecordId/sharing" params={{ formRecordId }} className={buttonClass("secondary")}>
      {t("sharing.details.backToSharing")}
    </Link>
  );

  if (details.isPending) {
    return <LoadingBlock label={t("sharing.details.reading")} />;
  }

  if (details.isError) {
    const notAvailable = presentError(details.error).status === 404;
    return (
      <>
        <PageHeader title={t("sharing.details.title")} actions={back} />
        {notAvailable ? (
          <StatusMessage tone="info" title={t("sharing.details.notAvailableTitle")}>
            {t("sharing.details.notAvailableBody")}
          </StatusMessage>
        ) : (
          <ErrorPanel error={details.error} onRetry={() => void details.refetch()} />
        )}
      </>
    );
  }

  const share = details.data;
  const formatter = getActiveFormatter();
  const lineageText = (step: { delegationDepth: number | string; shareExpiresOn?: string | null }, current: boolean) => {
    const level = String(step.delegationDepth);
    if (step.shareExpiresOn) {
      const expires = formatter.instant(step.shareExpiresOn);
      return current ? t("sharing.details.levelExpiresThis", { level, expires }) : t("sharing.details.levelExpires", { level, expires });
    }
    return current ? t("sharing.details.levelNoExpiryThis", { level }) : t("sharing.details.levelNoExpiry", { level });
  };
  return (
    <>
      <PageHeader
        title={t("sharing.details.title")}
        lead={share.recipientDisplayName ?? share.recipientUserId ?? share.recipientTeamId ?? t("sharing.details.leadFallback")}
        actions={
          <>
            {back}
            <Button variant="secondary" busy={details.isFetching || scope.isFetching} onClick={() => void Promise.all([details.refetch(), scope.refetch()])}>
              {t("sharing.common.refresh")}
            </Button>
          </>
        }
      />
      <div className="flex flex-col gap-4">
        <Card title={t("sharing.details.shareCard")}>
          <DescriptionList
            items={[
              { term: t("sharing.details.termState"), detail: <Badge tone={share.shareStatus === "Active" ? "success" : "neutral"}>{codeText("sharing.shareStatus", share.shareStatus)}</Badge> },
              { term: t("sharing.details.termRecipient"), detail: share.recipientDisplayName ?? share.recipientUserId ?? (share.recipientTeamId ? t("sharing.common.teamRecipient", { teamId: share.recipientTeamId }) : t("sharing.common.none")) },
              { term: t("sharing.details.termRole"), detail: share.recipientRole ? codeText("sharing.role", share.recipientRole) : t("sharing.common.none") },
              { term: t("sharing.details.termGrantedBy"), detail: share.grantorDisplayName ?? share.grantorUserId ?? t("sharing.common.unknown") },
              { term: t("sharing.details.termDelegation"), detail: share.parentRecordShareId ? t("sharing.edit.delegatedLevel", { level: String(share.delegationDepth) }) : share.legacyLineageUnresolved ? t("sharing.edit.legacyLineage") : t("sharing.edit.grantedByOwner") },
              { term: t("sharing.details.termExpires"), detail: share.shareExpiresOn ? formatter.instant(share.shareExpiresOn) : t("sharing.common.noExpiry") },
              { term: t("sharing.details.termEffectiveExpiry"), detail: share.effectiveExpiresOn ? formatter.instant(share.effectiveExpiresOn) : t("sharing.common.none") },
              { term: t("sharing.details.termShareRevision"), detail: String(share.shareRevision) },
              { term: t("sharing.details.termFields"), detail: share.fieldKeys.length > 0 ? share.fieldKeys.join(", ") : t("sharing.common.none") },
            ]}
          />
          {share.invalidationReasonCode ? <StatusMessage tone="info" title={t("sharing.details.ended", { reason: lookup(`sharing.endReason.${share.invalidationReasonCode}`) ?? share.invalidationReasonCode })} /> : null}
        </Card>
        {share.documents.length > 0 ? (
          <Card title={t("sharing.details.documentsCard")}>
            <DataTable
              caption={t("sharing.details.documentsCaption")}
              rowKey={(row) => row.fileAttachmentId}
              rows={share.documents}
              columns={[
                { key: "document", header: t("sharing.details.columnDocument"), isRowHeader: true, render: (row) => row.fileAttachmentId },
                { key: "download", header: t("sharing.details.columnDownload"), render: (row) => (row.canDownloadDocument ? t("sharing.details.downloadAllowed") : t("sharing.details.viewOnly")) },
                { key: "versions", header: t("sharing.details.columnVersions"), render: (row) => t("sharing.details.upToVersion", { version: String(row.sharedThroughVersionNumber) }) },
              ]}
            />
          </Card>
        ) : null}
        <Card title={t("sharing.details.scopeCard")}>
          {scope.isPending ? <LoadingBlock label={t("sharing.details.readingScope")} /> : null}
          {scope.isError ? <ErrorPanel error={scope.error} onRetry={() => void scope.refetch()} /> : null}
          {scope.data ? (
            <>
              <DescriptionList
                items={[
                  { term: t("sharing.details.termStatus"), detail: <Badge tone={scope.data.status === "Active" ? "success" : "neutral"}>{codeText("sharing.details.scopeStatus", scope.data.status)}</Badge> },
                  { term: t("sharing.details.termSharedValues"), detail: formatter.number(scope.data.fieldValueItemIds.length) },
                  { term: t("sharing.details.termDocuments"), detail: t("sharing.details.documentsCount", { count: scope.data.documents.length, downloadable: formatter.number(scope.data.documents.filter((d) => d.canDownloadDocument).length) }) },
                  { term: t("sharing.details.termCanShareFurther"), detail: scope.data.canDelegate ? t("sharing.common.yes") : t("sharing.common.no") },
                ]}
              />
              <h3 className="mt-3 text-sm font-semibold">{t("sharing.details.delegationChain")}</h3>
              <ol className="list-decimal pl-5 text-sm" aria-label={t("sharing.details.delegationChainLabel")}>
                {scope.data.lineage.map((step) => (
                  <li key={step.recordShareId}>{lineageText(step, step.recordShareId === recordShareId)}</li>
                ))}
              </ol>
            </>
          ) : null}
          <p className="mt-2 text-sm text-muted">{t("sharing.details.note")}</p>
        </Card>
      </div>
    </>
  );
}
