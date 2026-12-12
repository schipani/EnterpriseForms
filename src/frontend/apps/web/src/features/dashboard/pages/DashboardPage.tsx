import { useSession } from "@enterpriseforms/app-runtime";
import { PageHeader, Select, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useState } from "react";
import { SecurityMonitoringSection, SecuritySummarySection } from "../../security-operations";
import { WelcomeDashboardCard } from "../../support";
import { DashboardAnalytics, usePeriodOptions, type DashboardPeriod } from "../components/DashboardAnalytics";
import { ActivitySection, FormsSection, RecordsSection, UploadsSection } from "../components/DashboardSections";
import { useText } from "../i18n";

/**
 * PG-006 dashboard: summary KPIs and charts, then independently loading, searchable, server-paged sections (15 rows),
 * then security monitoring for Security Administrators only. Sections load on open and whenever their own page or
 * filters change; there is no polling. Every dashboard-owned widget (the KPI strip, each chart panel and each list section)
 * has its own refresh control that refetches only that widget's queries (owner decision 2026-12-12); there is no page-wide
 * "Refresh all". What a session sees is decided by the server: capabilities only choose which sections to ask for.
 */
export function DashboardPage() {
  useFormatter();
  const t = useText();
  const session = useSession();
  const periodOptions = usePeriodOptions();
  const [period, setPeriod] = useState<DashboardPeriod>(30);
  const today = getActiveFormatter().longDate(new Date());
  return (
    <>
      <PageHeader
        title={t("dashboard.page.welcome", { name: session.session?.displayName ?? "" })}
        lead={session.session?.organizationDisplayName ? t("dashboard.page.leadWithOrganization", { organization: session.session.organizationDisplayName, date: today }) : today}
        actions={
          <div className="w-44">
            <Select label={t("dashboard.page.period")} value={String(period)} options={periodOptions} helpText={t("dashboard.page.periodHelp")} onValueChange={(value) => setPeriod(Number(value) as DashboardPeriod)} />
          </div>
        }
      />
      <div className="flex flex-col gap-6">
        <WelcomeDashboardCard />
        <DashboardAnalytics period={period} />
        <div className="grid grid-cols-1 gap-x-8 gap-y-6 xl:grid-cols-2">
          {session.hasCapability("records.discover") ? <RecordsSection /> : null}
          <UploadsSection />
          <ActivitySection />
          <FormsSection />
        </div>
        {session.hasCapability("security.administer") ? <SecurityMonitoringSection /> : session.hasCapability("security.summary.view") ? <SecuritySummarySection /> : null}
      </div>
    </>
  );
}
