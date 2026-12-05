import { CatalogueSectionPage } from "../components/catalogues/workspace/CatalogueSectionPage";

/*
 * The routes of the Catalogues and Availability workspace (BL-UX-02): one named export per section, because a route lazy-loads a
 * named export of the feature's public entrypoint. `CATALOGUE_SECTIONS` (components/catalogues/workspace/catalogueSections.ts) is the
 * single list of sections, their paths and their catalogue types; the route table in app/router.tsx repeats the paths and a test keeps
 * the two in step.
 */
export const CountriesCataloguePage = () => <CatalogueSectionPage sectionKey="countries" />;
export const LanguagesCataloguePage = () => <CatalogueSectionPage sectionKey="languages" />;
export const SubdivisionsCataloguePage = () => <CatalogueSectionPage sectionKey="subdivisions" />;
export const TimeZonesCataloguePage = () => <CatalogueSectionPage sectionKey="time-zones" />;
export const RegionsCataloguePage = () => <CatalogueSectionPage sectionKey="regions" />;
export const DateFormatsCataloguePage = () => <CatalogueSectionPage sectionKey="date-formats" />;
export const NumberFormatsCataloguePage = () => <CatalogueSectionPage sectionKey="number-formats" />;
export const ListsCataloguePage = () => <CatalogueSectionPage sectionKey="lists" />;
export const FormOptionsCataloguePage = () => <CatalogueSectionPage sectionKey="form-options" />;
