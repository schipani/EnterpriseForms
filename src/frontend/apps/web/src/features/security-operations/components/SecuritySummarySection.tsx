import { ActionIcons, Button, Card, KpiTile, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { ErrorPanel } from "../../support";
import { useSecurityOperationsApi } from "../api/securityOperationsApi";
import { useText } from "../i18n";

/**
 * Phase C16 (SD-2): the organization's security summary for Organization Owners (shown on the dashboard with the
 * security.summary.view capability when the viewer is not a Security Administrator, who sees the full monitoring section instead).
 * Counts only: no incident list, record or investigator. The server checks view_security_summary on every request.
 */
export function SecuritySummarySection() {
  useFormatter();
  const t = useText();
  const api = useSecurityOperationsApi();
  const query = useQuery({ queryKey: ["security", "summary"], queryFn: ({ signal }) => api.summary(signal), staleTime: 0 });
  const data = query.data;
  const n = (value: number | string | undefined) => (value === undefined ? "" : getActiveFormatter().number(Number(value)));
  return (
    <Card
      title={t("securityOperations.summary.title")}
      aria-busy={query.isFetching || undefined}
      actions={
        <Button variant="secondary" size="sm" icon={ActionIcons.refresh} disabled={query.isFetching} aria-label={t("securityOperations.home.refreshSection", { section: t("securityOperations.summary.sectionName") })} onClick={() => void query.refetch()}>
          {t("securityOperations.common.refresh")}
        </Button>
      }
    >
      {query.isError ? <ErrorPanel error={query.error} onRetry={() => void query.refetch()} /> : null}
      <div className="grid grid-cols-2 gap-3 md:grid-cols-3">
        <KpiTile label={t("securityOperations.summary.open")} value={n(data?.openIncidentCount)} loading={query.isPending} failed={query.isError} />
        <KpiTile label={t("securityOperations.summary.investigating")} value={n(data?.investigatingIncidentCount)} loading={query.isPending} failed={query.isError} />
        <KpiTile label={t("securityOperations.summary.activeCritical")} value={n(data?.activeCriticalIncidentCount)} loading={query.isPending} failed={query.isError} />
        <KpiTile label={t("securityOperations.summary.activeHigh")} value={n(data?.activeHighIncidentCount)} loading={query.isPending} failed={query.isError} />
        <KpiTile label={t("securityOperations.summary.confirmedFailures")} value={n(data?.confirmedIntegrityFailureCount)} detail={t("securityOperations.monitoring.allTime")} loading={query.isPending} failed={query.isError} />
        <KpiTile label={t("securityOperations.summary.closed")} value={n(data?.closedIncidentCount)} loading={query.isPending} failed={query.isError} />
      </div>
      <p className="mt-3 text-xs text-muted">{t("securityOperations.summary.note")}</p>
    </Card>
  );
}
