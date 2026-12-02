import type { ReactNode } from "react";
import { useSession } from "@enterpriseforms/app-runtime";
import { StatusMessage } from "@enterpriseforms/ui";
import { OrganizationLayout } from "../components/OrganizationLayout";
import {
  CountryPolicyCard,
  DateFormatPolicyCard,
  FieldOptionPolicyCard,
  LanguagePolicyCard,
  ListOptionPolicyCard,
  NumberFormatPolicyCard,
  RegionPolicyCard,
  SubdivisionPolicyCard,
  TimeZonePolicyCard,
} from "../components/catalogues/CatalogueCards";
import { ListConfigurationCard } from "../components/catalogues/ListConfigurationCard";
import { ListDependencyEditor } from "../components/catalogues/ListDependencyEditor";
import { useText } from "../i18n";

/** Navigation hint only: the Authority decides every read and write (manage_organization_catalog / manage_organization_localization). */
export function canManageCatalogues(hasCapability: (capability: string) => boolean): boolean {
  return hasCapability("organization.manage") || hasCapability("organization.catalog.manage") || hasCapability("organization.localization.manage");
}

function OwnerOnly({ children }: { children: ReactNode }) {
  const session = useSession();
  const t = useText();
  return canManageCatalogues(session.hasCapability) ? (
    <>{children}</>
  ) : (
    <StatusMessage tone="info" title={t("organizations.catalogs.ownerOnly.title")}>
      <p className="m-0">{t("organizations.catalogs.ownerOnly.body")}</p>
    </StatusMessage>
  );
}

/**
 * PG-044 Organization Catalogues and Availability (WP-0 §3.11): one independently loading and refreshing card per catalogue type.
 * Disabling is never deleting; stored values, published versions and history are untouched.
 */
export function CataloguesPage() {
  const t = useText();
  return (
    <OrganizationLayout title={t("organizations.pages.catalogs.title")} lead={t("organizations.pages.catalogs.lead")}>
      <OwnerOnly>
        <div className="flex min-w-0 flex-col gap-4">
          <RegionPolicyCard />
          <CountryPolicyCard />
          <SubdivisionPolicyCard />
          <TimeZonePolicyCard />
          <LanguagePolicyCard />
          <DateFormatPolicyCard />
          <NumberFormatPolicyCard />
          <ListConfigurationCard />
          <ListOptionPolicyCard />
          <FieldOptionPolicyCard />
        </div>
      </OwnerOnly>
    </OrganizationLayout>
  );
}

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
