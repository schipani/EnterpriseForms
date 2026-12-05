import { NavigationIcons, type NavigationIconComponent } from "@enterpriseforms/ui";
import type { OrganizationsTextKey } from "../../../i18n";

/** The base path of Catalogue Dependencies (PG-045); the base path itself redirects to the default section. */
export const DEPENDENCIES_BASE_PATH = "/app/organization/catalogs/dependencies";

export type DependencySectionKey = "region-country" | "country-subdivision" | "dependent-lists";

export interface DependencySection {
  key: DependencySectionKey;
  /** The last path segment: `/app/organization/catalogs/dependencies/<path>`. */
  path: string;
  /** Navigation label and page title. */
  titleKey: Extract<OrganizationsTextKey, `organizations.dependencies.section.${string}`>;
  descriptionKey: Extract<OrganizationsTextKey, `organizations.dependencies.${string}.description`>;
  icon: NavigationIconComponent;
  /** Whether the section shows the notice that the built-in associations cannot be changed. */
  builtIn: boolean;
}

/**
 * The sections of Catalogue Dependencies in the order the page showed them (BL-UX-02 follow-up): the two built-in associations
 * (region → country, country → subdivision) and the organization's own dependent lists. Only the selected section is shown at a time.
 */
export const DEPENDENCY_SECTIONS: readonly DependencySection[] = [
  { key: "region-country", path: "countries-by-region", titleKey: "organizations.dependencies.section.regionCountry", descriptionKey: "organizations.dependencies.regionCountry.description", icon: NavigationIcons.map, builtIn: true },
  { key: "country-subdivision", path: "subdivisions-by-country", titleKey: "organizations.dependencies.section.countrySubdivision", descriptionKey: "organizations.dependencies.countrySubdivision.description", icon: NavigationIcons.mapPin, builtIn: true },
  { key: "dependent-lists", path: "dependent-lists", titleKey: "organizations.dependencies.section.dependentLists", descriptionKey: "organizations.dependencies.editor.description", icon: NavigationIcons.listChecks, builtIn: false },
];

export const DEFAULT_DEPENDENCY_SECTION: DependencySection = DEPENDENCY_SECTIONS[0]!;

export const dependencyPath = (section: DependencySection): string => `${DEPENDENCIES_BASE_PATH}/${section.path}`;

export function dependencySectionByKey(key: DependencySectionKey): DependencySection {
  return DEPENDENCY_SECTIONS.find((section) => section.key === key) ?? DEFAULT_DEPENDENCY_SECTION;
}
