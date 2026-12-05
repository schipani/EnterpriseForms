import { DependencySectionPage } from "../components/catalogues/dependencies/DependencySectionPage";

/*
 * The routes of Catalogue Dependencies (PG-045): one named export per section, because a route lazy-loads a named export of the
 * feature's public entrypoint. `DEPENDENCY_SECTIONS` (components/catalogues/dependencies/dependencySections.ts) is the single list of
 * sections and paths; the route table in app/router.tsx repeats the paths and a test keeps the two in step.
 */
export const RegionCountryDependenciesPage = () => <DependencySectionPage sectionKey="region-country" />;
export const CountrySubdivisionDependenciesPage = () => <DependencySectionPage sectionKey="country-subdivision" />;
export const DependentListsPage = () => <DependencySectionPage sectionKey="dependent-lists" />;
