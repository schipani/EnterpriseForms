import { OrganizationLayout } from "../components/OrganizationLayout";
import { SecurityAdministratorsCard } from "../components/SecurityAdministratorsCard";
import { useText } from "../i18n";

/** Security Administrators (C-70) on their own page in the administration shell (Phase C8 M1); the card and its Authority commands are unchanged. */
export function SecurityAdministratorsPage() {
  const t = useText();
  return (
    <OrganizationLayout title={t("organizations.pages.securityAdministrators.title")} lead={t("organizations.pages.securityAdministrators.lead")}>
      <SecurityAdministratorsCard />
    </OrganizationLayout>
  );
}
