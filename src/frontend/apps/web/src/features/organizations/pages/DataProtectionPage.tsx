import { OrganizationLayout } from "../components/OrganizationLayout";
import { SecurityPolicyCard } from "../components/SecurityPolicyCard";
import { useText } from "../i18n";

/** PG-046 data-protection floor on its own page (Phase C8 M1; the card and its behaviour are unchanged: owners edit, Security Administrators read). */
export function DataProtectionPage() {
  const t = useText();
  return (
    <OrganizationLayout title={t("organizations.pages.dataProtection.title")} lead={t("organizations.pages.dataProtection.lead")}>
      <SecurityPolicyCard />
    </OrganizationLayout>
  );
}
