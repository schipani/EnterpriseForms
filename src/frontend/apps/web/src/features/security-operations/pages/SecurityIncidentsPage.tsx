import { useSession } from "@enterpriseforms/app-runtime";
import { Card, PageHeader, StatusMessage } from "@enterpriseforms/ui";
import { IncidentList } from "../components/IncidentList";
import { useText } from "../i18n";

/** PG-056 Security incidents. Navigation is a hint; the server refuses every incident request without administer_security. */
export function SecurityIncidentsPage() {
  const session = useSession();
  const t = useText();
  if (!session.hasCapability("security.administer")) {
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
      </div>
    </>
  );
}
