import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { LinkButton, LoadingBlock } from "@enterpriseforms/ui";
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
 * projection or an unreachable Authority marks a part "Unavailable" instead of failing the page. The data-protection and
 * Security Administrators parts use their own queries. Nothing here shows record content.
 *
 * UX modernization P1 (G1, G0 row 3): the seven read-only groups are `Section`s with key-value lists on the open frame (headings and
 * hairlines, no grouping cards); every value, "Open ..." link and permission gate is unchanged.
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
    <OrganizationLayout
      title={t("organizations.pages.overview.title")}
      lead={t("organizations.pages.overview.lead")}
      actions={
        session.hasCapability("organization.manage") ? (
          <LinkButton as={Link} to="/app/organization/setup" variant="secondary">
            {t("organizations.setup.title")}
          </LinkButton>
        ) : undefined
      }
    >
      {allowed ? <OwnerRecoveryNotice /> : null}
      {overview.isPending ? <LoadingBlock label={t("organizations.pages.overview.loading")} /> : null}
      {overview.isError ? <ErrorPanel error={overview.error} onRetry={() => void overview.refetch()} /> : null}
      {overview.data ? (
        <div className="flex min-w-0 flex-col">
          <OverviewAggregateCards overview={overview.data} />
          <DataProtectionOverviewCard policy={policy.data} unavailableReason={unavailable(policy)} />
          <SecurityAdministratorsOverviewCard roster={roster.data} unavailableReason={unavailable(roster)} />
        </div>
      ) : null}
    </OrganizationLayout>
  );
}
