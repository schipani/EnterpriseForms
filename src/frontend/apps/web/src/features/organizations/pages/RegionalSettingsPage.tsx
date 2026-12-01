import { OrganizationLayout } from "../components/OrganizationLayout";
import { OrganizationTextSizeCard } from "../components/OrganizationTextSizeCard";
import { RegionalSettingsCard } from "../components/RegionalSettingsCard";
import { useText } from "../i18n";

/** PG-043 organization regional defaults (Phase C8 M3): owners edit, other administrators read. */
export function RegionalSettingsPage() {
  const t = useText();
  return (
    <OrganizationLayout title={t("organizations.pages.regional.title")} lead={t("organizations.pages.regional.lead")}>
      <RegionalSettingsCard area="regional" />
    </OrganizationLayout>
  );
}

/** The organization's default language (Phase C8 M3): owners edit, other administrators read. */
export function LanguageSettingsPage() {
  const t = useText();
  return (
    <OrganizationLayout title={t("organizations.pages.language.title")} lead={t("organizations.pages.language.lead")}>
      <RegionalSettingsCard area="language" />
    </OrganizationLayout>
  );
}

/** The organization's default text size (moved here from Branding): owners edit, other administrators read. */
export function TextSizeSettingsPage() {
  const t = useText();
  return (
    <OrganizationLayout title={t("organizations.pages.textSize.title")} lead={t("organizations.pages.textSize.lead")}>
      <OrganizationTextSizeCard />
    </OrganizationLayout>
  );
}
