import { StatusMessage } from "@enterpriseforms/ui";
import { useId } from "react";
import { useText } from "../../../i18n";
import { CountryPolicyCard, SubdivisionPolicyCard } from "../CatalogueCards";
import { ListDependencyEditor } from "../ListDependencyEditor";
import { dependencySectionByKey, type DependencySectionKey } from "./dependencySections";

/**
 * One section of Catalogue Dependencies: the page header (the same breadcrumb, h1 and description pattern as a Catalogues and
 * Availability section) and the existing editor of that association, unchanged in behaviour: the built-in associations are read-only
 * and only availability of the options can change; the organization's own dependent lists are edited, previewed and saved as before.
 */
export function DependencySectionPage({ sectionKey }: { sectionKey: DependencySectionKey }) {
  const t = useText();
  const section = dependencySectionByKey(sectionKey);
  const Icon = section.icon;
  const headingId = useId();
  const title = t(section.titleKey);

  return (
    <div className="flex min-w-0 flex-col gap-4" data-testid={`dependency-section-${section.path}`}>
      <header className="flex flex-col gap-2">
        <nav aria-label={t("organizations.catalogs.workspace.breadcrumb")}>
          <p className="m-0 text-help text-muted">{t("organizations.layout.item.catalogDependencies")}</p>
        </nav>
        <h1 id={headingId} className="m-0 flex items-center gap-2 text-2xl font-semibold leading-tight">
          <Icon aria-hidden="true" focusable="false" size={24} strokeWidth={2} className="shrink-0" />
          <span>{title}</span>
        </h1>
        <p className="m-0 max-w-prose text-control text-muted">{t(section.descriptionKey)}</p>
      </header>
      {section.builtIn ? (
        <StatusMessage tone="info" title={t("organizations.dependencies.builtIn.title")} announce={false}>
          <p className="m-0">{t("organizations.dependencies.builtIn.body")}</p>
        </StatusMessage>
      ) : null}
      {sectionKey === "region-country" ? <CountryPolicyCard requireRegion embedded /> : null}
      {sectionKey === "country-subdivision" ? <SubdivisionPolicyCard requireCountry embedded /> : null}
      {sectionKey === "dependent-lists" ? <ListDependencyEditor embedded /> : null}
    </div>
  );
}
