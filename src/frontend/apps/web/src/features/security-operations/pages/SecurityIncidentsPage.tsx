import { useSession } from "@enterpriseforms/app-runtime";
import { Card, PageHeader, StatusMessage } from "@enterpriseforms/ui";
import { IncidentList } from "../components/IncidentList";
import { JournalIncidentsCard } from "../components/JournalIncidentsCard";
import { useText } from "../i18n";

/**
 * PG-056 Security incidents. Navigation is a hint; the server refuses every incident read without view_security_incidents (Security
 * Administrators and Security Auditors, Phase C16 SD-3) and every change without administer_security. The Authority's journaled
 * integrity failures are listed below the triage list (SD-1).
 */
export function SecurityIncidentsPage() {
  const session = useSession();
  const t = useText();
  if (!session.hasCapability("security.administer") && !session.hasCapability("security.incidents.view")) {
    return (
      <>
        <PageHeader title={t("securityOperations.incidents.title")} />
        <StatusMessage tone="info" title={t("securityOperations.common.noPermission")}>
          {t("securityOperations.incidents.noPermissionBody")}
        </StatusMessage>
      </>
    );
  }
  return (
    <>
      <PageHeader title={t("securityOperations.incidents.title")} lead={t("securityOperations.incidents.lead")} />
      <div className="flex flex-col gap-4">
        <StatusMessage tone="info" title={t("securityOperations.incidents.limitsTitle")}>
          {t("securityOperations.incidents.limitsBody")}
        </StatusMessage>
        <Card title={t("securityOperations.incidents.cardTitle")}>
          <IncidentList caption={t("securityOperations.list.pageCaption")} />
        </Card>
        <JournalIncidentsCard />
      </div>
    </>
  );
}
