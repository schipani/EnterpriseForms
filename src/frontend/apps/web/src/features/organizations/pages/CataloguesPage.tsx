import { canManageCatalogues } from "../components/catalogues/OwnerOnly";

export { canManageCatalogues };

/*
 * PG-045 Catalogue Dependencies is the workspace in components/catalogues/dependencies (sections under /app/organization/catalogs/dependencies/<section>).
 * PG-044 Organization Catalogues and Availability is the workspace in components/catalogues/workspace (BL-UX-02): one section per
 * catalogue type under /app/organization/catalogs/<section>, the base path redirecting to the default section.
 */
