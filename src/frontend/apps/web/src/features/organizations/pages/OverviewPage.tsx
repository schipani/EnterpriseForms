import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, LoadingBlock } from "@enterpriseforms/ui";
import { Link } from "@tanstack/react-router";
import { useQuery } from "@tanstack/react-query";
import { ErrorPanel } from "../../support";
import { OrganizationLayout } from "../components/OrganizationLayout";
import { OwnerRecoveryNotice } from "../components/OwnerRecoveryNotice";
import { DataProtectionOverviewCard, OverviewAggregateCards, SecurityAdministratorsOverviewCard } from "../components/OverviewCards";
import { useText } from "../i18n";

export const overviewKey = ["organization", "overview"];

/**
 * PG-041 organization overview (Phase C8 M1). The aggregate endpoint returns independently computed parts, so one lagging
 * projection or an unreachable Authority marks a card "Unavailable" instead of failing the page. The data-protection and
 * Security Administrators cards use their own queries. Nothing here shows record content.
 */
export function OverviewPage() {
  const api = useApi();
  const session = useSession();
  const t = useText();
  const allowed = session.hasCapability("organization.manage") || session.hasCapability("security.administer");
  const overview = useQuery({ queryKey: overviewKey, queryFn: ({ signal }) => api.organization.overview(signal).then((r) => r.result), enabled: allowed });
  const policy = useQuery({ queryKey: ["organization", "security-policy"], queryFn: ({ signal }) => api.organization.securityPolicy(signal).then((r) => r.result), enabled: allowed });
  const roster = useQuery({ queryKey: ["organization", "security-administrators"], queryFn: ({ signal }) => api.organization.securityAdministrators(signal).then((r) => r.result), enabled: allowed });
  const unavailable = (query: { isError: boolean }) => (query.isError ? t("organizations.pages.overview.cardUnreadable") : null);

  return (
    <OrganizationLayout title={t("organizations.pages.overview.title")} lead={t("organizations.pages.overview.lead")} actions={session.hasCapability("organization.manage") ? <Link to="/app/organization/setup"><Button variant="secondary">{t("organizations.setup.title")}</Button></Link> : undefined}>
      {allowed ? <OwnerRecoveryNotice /> : null}
      {overview.isPending ? <LoadingBlock label={t("organizations.pages.overview.loading")} /> : null}
      {overview.isError ? <ErrorPanel error={overview.error} onRetry={() => void overview.refetch()} /> : null}
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-2">
        {overview.data ? <OverviewAggregateCards overview={overview.data} /> : null}
        {overview.data ? (
          <>
            <DataProtectionOverviewCard policy={policy.data} unavailableReason={unavailable(policy)} />
            <SecurityAdministratorsOverviewCard roster={roster.data} unavailableReason={unavailable(roster)} />
          </>
        ) : null}
      </div>
    </OrganizationLayout>
  );
}
