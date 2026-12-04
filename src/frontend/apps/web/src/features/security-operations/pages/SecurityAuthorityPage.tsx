import { useSession } from "@enterpriseforms/app-runtime";
import { Badge, DescriptionList, KpiTile, PageHeader, StatusMessage, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { useSecurityOperationsApi, type TrustSectionResponse } from "../api/securityOperationsApi";
import { ArchiveWidget, CommandsWidget, GateWidget, SectionWidget } from "../components/OverviewWidgets";
import { useText } from "../i18n";

/**
 * PG-057 Authority consistency and trust health (Phase C16, OD-AI-13). Read-only: the organization gate (authorization and SpiceDB
 * applied revisions), signing provider and key versions with quarantined-record and journaled integrity-failure counts, journal
 * archive delivery and unresolved security commands. Every card is authorized by the Authorization Authority on its own (Security
 * Administrators; the Effective-edge rule, so it answers while the gate is closed) and refreshes on its own. There is no signing,
 * repair, reconciliation or permission action here, and no key material, key name or record id is ever shown.
 */
export function SecurityAuthorityPage() {
  useFormatter();
  const t = useText();
  const session = useSession();
  if (!session.hasCapability("security.administer")) {
    return (
      <>
        <PageHeader title={t("securityOperations.authority.title")} />
        <StatusMessage tone="info" title={t("securityOperations.common.noPermission")}>
          {t("securityOperations.authority.noPermissionBody")}
        </StatusMessage>
      </>
    );
  }
  return (
    <>
      <PageHeader title={t("securityOperations.authority.title")} lead={t("securityOperations.authority.lead")} />
      <div className="flex flex-col gap-4">
        <StatusMessage tone="info" title={t("securityOperations.home.whatTitle")}>
          {t("securityOperations.authority.statement")}
        </StatusMessage>
        <div className="grid grid-cols-1 gap-4 lg:grid-cols-2">
          <GateWidget />
          <TrustWidget />
        </div>
        <ArchiveWidget />
        <CommandsWidget />
      </div>
    </>
  );
}

function TrustWidget() {
  const t = useText();
  const api = useSecurityOperationsApi();
  const query = useQuery({ queryKey: ["security", "overview", "trust"], queryFn: ({ signal }) => api.trust(signal), staleTime: 0 });
  return (
    <SectionWidget title={t("securityOperations.trust.title")} section={t("securityOperations.trust.sectionName")} query={query}>
      {(data) => {
        const trust = (data as TrustSectionResponse).trust;
        if (!trust) {
          return <p className="text-sm text-muted">{t("securityOperations.trust.unavailable")}</p>;
        }
        const n = (value: number) => getActiveFormatter().number(value);
        return (
          <>
            <div className="grid grid-cols-2 gap-3">
              <KpiTile label={t("securityOperations.trust.quarantinedRecords")} value={n(Number(trust.quarantinedRecordCount))} />
              <KpiTile
                label={t("securityOperations.trust.integrityFailures")}
                value={n(Number(trust.integrityIncidentCount))}
                detail={trust.latestIntegrityIncidentOn ? t("securityOperations.trust.latest", { time: getActiveFormatter().instant(trust.latestIntegrityIncidentOn) }) : undefined}
              />
            </div>
            {trust.signingProviderName ? (
              <DescriptionList
                items={[
                  { term: t("securityOperations.trust.provider"), detail: <code>{trust.signingProviderName}</code> },
                  { term: t("securityOperations.trust.signingVersion"), detail: String(trust.currentSigningKeyVersion ?? "—") },
                  { term: t("securityOperations.trust.minimumVersion"), detail: String(trust.minimumVerificationKeyVersion ?? "—") },
                  { term: t("securityOperations.trust.keyUsage"), detail: trust.keyUsagePaused ? <Badge tone="warning">{t("securityOperations.trust.paused")}</Badge> : <Badge tone="neutral">{t("securityOperations.trust.active")}</Badge> },
                ]}
              />
            ) : (
              <StatusMessage tone="warning" title={t("securityOperations.trust.noKeyTitle")}>
                {t("securityOperations.trust.noKeyBody")}
              </StatusMessage>
            )}
            <p className="text-xs text-muted">{t("securityOperations.trust.statement")}</p>
          </>
        );
      }}
    </SectionWidget>
  );
}
