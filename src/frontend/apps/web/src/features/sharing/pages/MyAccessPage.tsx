import type { MyAccessEntryResponse } from "@enterpriseforms/api-client";
import { useApi } from "@enterpriseforms/app-runtime";
import { Badge, Button, buttonClass, DataTable, EmptyState, LoadingBlock, PageHeader, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { ErrorPanel } from "../../support";
import { codeText, useText } from "../i18n";
import { FormName } from "../i18n/formName";

/**
 * PG-066 My access and shared-with-me (C10 M3, WP-0 Section 3.5): the records you can reach and why, as the authorization authority
 * decides now. Expired shares are not listed; shares expiring within the authority's warning window are marked. No other person's
 * access is shown.
 */
export function MyAccessPage() {
  useFormatter();
  const t = useText();
  const api = useApi();
  const access = useQuery({ queryKey: ["me", "access"], queryFn: ({ signal }) => api.shares.mine(signal).then((r) => r.result), refetchOnMount: "always" });
  const formatter = getActiveFormatter();
  return (
    <>
      <PageHeader
        title={t("sharing.myAccess.title")}
        lead={t("sharing.myAccess.lead")}
        actions={
          <>
            <Link to="/app/access-requests" className={buttonClass("secondary")}>
              {t("sharing.myAccess.accessRequests")}
            </Link>
            <Button variant="secondary" busy={access.isFetching} onClick={() => void access.refetch()}>
              {t("sharing.common.refresh")}
            </Button>
          </>
        }
      />
      {access.isPending ? <LoadingBlock label={t("sharing.myAccess.loading")} /> : null}
      {access.isError ? <ErrorPanel error={access.error} onRetry={() => void access.refetch()} /> : null}
      {access.data ? (
        access.data.entries.length === 0 ? (
          <EmptyState title={t("sharing.myAccess.emptyTitle")}>{t("sharing.myAccess.emptyBody")}</EmptyState>
        ) : (
          <DataTable<MyAccessEntryResponse>
            caption={t("sharing.myAccess.caption")}
            rowKey={(row) => `${row.formRecordId}:${row.accessSource}:${row.recordShareId ?? ""}:${row.teamId ?? ""}`}
            rows={access.data.entries}
            columns={[
              {
                key: "record",
                header: t("sharing.myAccess.columnRecord"),
                isRowHeader: true,
                render: (row) => (
                  <Link to="/app/records/$formRecordId" params={{ formRecordId: row.formRecordId }}>
                    {row.formDefinitionName ? <FormName name={row.formDefinitionName} sourceLanguage={row.formNameSourceLanguage} translations={row.formNameTranslations} /> : t("sharing.common.record")}
                  </Link>
                ),
              },
              { key: "source", header: t("sharing.myAccess.columnWhy"), render: (row) => codeText("sharing.myAccess.source", row.accessSource) },
              { key: "role", header: t("sharing.myAccess.columnRole"), render: (row) => codeText("sharing.role", row.recipientRole ?? "Owner") },
              {
                key: "expires",
                header: t("sharing.myAccess.columnExpires"),
                render: (row) =>
                  row.effectiveExpiresOn ? (
                    <span className="flex flex-wrap items-center gap-2">
                      {formatter.instant(row.effectiveExpiresOn)}
                      {row.expiringSoon ? <Badge tone="warning">{t("sharing.myAccess.expiringSoon")}</Badge> : null}
                    </span>
                  ) : (
                    t("sharing.common.noExpiry")
                  ),
              },
            ]}
          />
        )
      ) : null}
      {access.data?.truncated ? <p className="mt-2 text-sm text-muted">{t("sharing.myAccess.truncated")}</p> : null}
    </>
  );
}
