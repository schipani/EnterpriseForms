import { NavigationIcons, type NavigationIconComponent } from "@enterpriseforms/ui";
import type { CatalogTypeKey } from "../../../api/catalogueApi";
import type { OrganizationsTextKey } from "../../../i18n";

/** The base path of the Catalogues and Availability workspace (PG-044); the base path itself redirects to the default section. */
export const CATALOGUE_BASE_PATH = "/app/organization/catalogs";

export type CatalogueSectionKey = "countries" | "languages" | "subdivisions" | "time-zones" | "regions" | "date-formats" | "number-formats" | "lists" | "form-options";

/** What narrows a section before its own search: a region or country filter, a list or a form (the section needs the choice to load). */
export type CatalogueSectionFilter = "none" | "region" | "country" | "list" | "form";

export interface CatalogueSection {
  key: CatalogueSectionKey;
  /** The last path segment: `/app/organization/catalogs/<path>`. */
  path: string;
  catalogTypeKey: CatalogTypeKey;
  /** Navigation label and page title. */
  titleKey: Extract<OrganizationsTextKey, `organizations.catalogs.section.${string}`>;
  descriptionKey: Extract<OrganizationsTextKey, `organizations.catalogs.${string}.description`>;
  icon: NavigationIconComponent;
  filter: CatalogueSectionFilter;
}

/**
 * The sections of Catalogues and Availability in navigation order: the four catalogues the owner named first, then the remaining
 * catalogue types that already exist (one section per `catalog_type_key`). Only the selected section is shown at a time.
 */
export const CATALOGUE_SECTIONS: readonly CatalogueSection[] = [
  { key: "countries", path: "countries", catalogTypeKey: "COUNTRY", titleKey: "organizations.catalogs.section.countries", descriptionKey: "organizations.catalogs.country.description", icon: NavigationIcons.globe, filter: "region" },
  { key: "languages", path: "languages", catalogTypeKey: "LANGUAGE", titleKey: "organizations.catalogs.section.languages", descriptionKey: "organizations.catalogs.language.description", icon: NavigationIcons.languages, filter: "none" },
  { key: "subdivisions", path: "provinces-territories", catalogTypeKey: "ADMINISTRATIVE_DIVISION", titleKey: "organizations.catalogs.section.subdivisions", descriptionKey: "organizations.catalogs.subdivision.description", icon: NavigationIcons.mapPin, filter: "country" },
  { key: "time-zones", path: "time-zones", catalogTypeKey: "TIME_ZONE", titleKey: "organizations.catalogs.section.timeZones", descriptionKey: "organizations.catalogs.timeZone.description", icon: NavigationIcons.clock, filter: "none" },
  { key: "regions", path: "regions", catalogTypeKey: "REGION", titleKey: "organizations.catalogs.section.regions", descriptionKey: "organizations.catalogs.region.description", icon: NavigationIcons.map, filter: "none" },
  { key: "date-formats", path: "date-formats", catalogTypeKey: "DATE_FORMAT", titleKey: "organizations.catalogs.section.dateFormats", descriptionKey: "organizations.catalogs.dateFormat.description", icon: NavigationIcons.calendarDays, filter: "none" },
  { key: "number-formats", path: "number-formats", catalogTypeKey: "NUMBER_FORMAT", titleKey: "organizations.catalogs.section.numberFormats", descriptionKey: "organizations.catalogs.numberFormat.description", icon: NavigationIcons.hash, filter: "none" },
  { key: "lists", path: "lists", catalogTypeKey: "LIST_OPTION", titleKey: "organizations.catalogs.section.lists", descriptionKey: "organizations.catalogs.list.description", icon: NavigationIcons.listChecks, filter: "list" },
  { key: "form-options", path: "form-options", catalogTypeKey: "FIELD_OPTION", titleKey: "organizations.catalogs.section.formOptions", descriptionKey: "organizations.catalogs.fieldOption.description", icon: NavigationIcons.clipboardCheck, filter: "form" },
];

export const DEFAULT_CATALOGUE_SECTION: CatalogueSection = CATALOGUE_SECTIONS[0]!;

export const cataloguePath = (section: CatalogueSection): string => `${CATALOGUE_BASE_PATH}/${section.path}`;

export function catalogueSectionByKey(key: CatalogueSectionKey): CatalogueSection {
  return CATALOGUE_SECTIONS.find((section) => section.key === key) ?? DEFAULT_CATALOGUE_SECTION;
}

/** Whether `pathname` is one of the workspace's own sections (so moving between them keeps the staged changes; anything else leaves the workspace). */
export function isCatalogueSectionPath(pathname: string): boolean {
  const trimmed = pathname.length > 1 && pathname.endsWith("/") ? pathname.slice(0, -1) : pathname;
  return CATALOGUE_SECTIONS.some((section) => trimmed === cataloguePath(section));
}
