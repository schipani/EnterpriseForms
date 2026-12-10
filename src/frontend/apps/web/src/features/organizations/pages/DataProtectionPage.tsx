import { useSession } from "@enterpriseforms/app-runtime";
import { OrganizationRecordSecurityPolicyCard } from "../../sharing";
import { OrganizationLayout } from "../components/OrganizationLayout";
import { DocumentSecurityPolicyCard } from "../components/DocumentSecurityPolicyCard";
import { SecurityPolicyCard } from "../components/SecurityPolicyCard";
import { useText } from "../i18n";

/** PG-046 data-protection floor on its own page (Phase C8 M1; the card and its behaviour are unchanged: owners edit, Security Administrators read). */
export function DataProtectionPage() {
  const t = useText();
  const session = useSession();
  return (
    <OrganizationLayout title={t("organizations.pages.dataProtection.title")} lead={t("organizations.pages.dataProtection.lead")}>
      {/* The two policy cards are stacked with the standard section gap (the page had no spacing between them). */}
      <div className="flex min-w-0 flex-col gap-4">
        <SecurityPolicyCard />
        <DocumentSecurityPolicyCard />
        {/* C15: the record passphrase policy is an organization-owner setting (the server decides who may read or change it). */}
        {session.hasCapability("organization.manage") ? <OrganizationRecordSecurityPolicyCard /> : null}
      </div>
    </OrganizationLayout>
  );
}
