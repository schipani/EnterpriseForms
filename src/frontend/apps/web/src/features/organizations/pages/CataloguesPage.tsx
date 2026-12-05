import { StatusMessage } from "@enterpriseforms/ui";
import { OrganizationLayout } from "../components/OrganizationLayout";
import { CountryPolicyCard, SubdivisionPolicyCard } from "../components/catalogues/CatalogueCards";
import { ListDependencyEditor } from "../components/catalogues/ListDependencyEditor";
import { OwnerOnly, canManageCatalogues } from "../components/catalogues/OwnerOnly";
import { useText } from "../i18n";

export { canManageCatalogues };

/*
 * PG-044 Organization Catalogues and Availability is the workspace in components/catalogues/workspace (BL-UX-02): one section per
 * catalogue type under /app/organization/catalogs/<section>, the base path redirecting to the default section.
 */

/**
 * PG-045 Catalogue dependencies (WP-0 §3.11): the built-in region → country and country → subdivision associations (read-only; only
 * availability can change) and the organization's own list dependencies with a dependent-picker preview.
 */
export function CatalogueDependenciesPage() {
  const t = useText();
  return (
    <OrganizationLayout title={t("organizations.pages.dependencies.title")} lead={t("organizations.pages.dependencies.lead")}>
      <OwnerOnly>
        <div className="flex min-w-0 flex-col gap-4">
          <StatusMessage tone="info" title={t("organizations.dependencies.builtIn.title")} announce={false}>
            <p className="m-0">{t("organizations.dependencies.builtIn.body")}</p>
          </StatusMessage>
          <CountryPolicyCard title={t("organizations.dependencies.regionCountry.title")} requireRegion />
          <SubdivisionPolicyCard title={t("organizations.dependencies.countrySubdivision.title")} requireCountry />
          <ListDependencyEditor />
        </div>
      </OwnerOnly>
    </OrganizationLayout>
  );
}
