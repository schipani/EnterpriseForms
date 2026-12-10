import { Outlet, createRootRoute, createRoute, createRouter, lazyRouteComponent, redirect, type RouterHistory } from "@tanstack/react-router";
import { parseHelpSearch } from "../features/support/help/routeSearch";
import { parseConflictSearch, parseUnavailableSearch } from "../features/support/routeSearch";
import { parseNewExportSearch } from "../features/exports/routeSearch";
import { parseImportCenterSearch } from "../features/imports/routeSearch";
import { parseRecordCompareSearch, parseRecordsSearch, parseRecordTabSearch } from "../features/form-records/routeSearch";
import { AppShellLayout, AuthenticatedLayout, LandingRedirect } from "./AppShellLayout";

/**
 * Code-based route tree. Every feature route lazy-loads the feature's public entrypoint; the shell never imports
 * feature internals. Route data privilege comes only from the backend (ADR-ARCH-001 §4U.4).
 */
const rootRoute = createRootRoute({
  component: () => (
    <AppShellLayout>
      <Outlet />
    </AppShellLayout>
  ),
  notFoundComponent: lazyRouteComponent(() => import("../features/support"), "NotFoundPage"),
});

// Phase C18 (PG-011): the Help Centre; the public route serves the same static articles without a session.
const publicHelpRoute = createRoute({ getParentRoute: () => rootRoute, path: "/help", component: lazyRouteComponent(() => import("../features/support"), "PublicHelpPage"), validateSearch: parseHelpSearch });
const indexRoute = createRoute({ getParentRoute: () => rootRoute, path: "/", component: LandingRedirect });
const loginRoute = createRoute({ getParentRoute: () => rootRoute, path: "/login", component: lazyRouteComponent(() => import("../features/identity"), "LoginPage") });

const appRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: "/app",
  component: () => (
    <AuthenticatedLayout>
      <Outlet />
    </AuthenticatedLayout>
  ),
});

const dashboardRoute = createRoute({ getParentRoute: () => appRoute, path: "/dashboard", component: lazyRouteComponent(() => import("../features/dashboard"), "DashboardPage") });
const formsRoute = createRoute({ getParentRoute: () => appRoute, path: "/forms", component: lazyRouteComponent(() => import("../features/form-catalog"), "FormsPage") });
const newFormRoute = createRoute({ getParentRoute: () => appRoute, path: "/forms/new", component: lazyRouteComponent(() => import("../features/form-catalog"), "NewFormPage") });
// C16: PG-013 published form details; PG-014 /forms/:id/new is the address of the new-record flow (an alias, not a second page).
const formDetailsRoute = createRoute({ getParentRoute: () => appRoute, path: "/forms/$formDefinitionId", component: lazyRouteComponent(() => import("../features/form-catalog"), "FormDetailsPage") });
const newRecordAliasRoute = createRoute({
  getParentRoute: () => appRoute,
  path: "/forms/$formDefinitionId/new",
  beforeLoad: ({ params }) => {
    throw redirect({ to: "/app/forms/$formDefinitionId/records/new", params: { formDefinitionId: params.formDefinitionId }, replace: true });
  },
});
const designerRoute = createRoute({ getParentRoute: () => appRoute, path: "/forms/$formDefinitionId/design", component: lazyRouteComponent(() => import("../features/form-designer"), "DesignerPage") });
// C14 PG-036 (R-PG036-1): form translations, beside the designer.
const translationsRoute = createRoute({ getParentRoute: () => appRoute, path: "/forms/$formDefinitionId/translations", component: lazyRouteComponent(() => import("../features/form-designer"), "TranslationsPage") });
const recordsRoute = createRoute({ getParentRoute: () => appRoute, path: "/records", component: lazyRouteComponent(() => import("../features/form-records"), "RecordsPage"), validateSearch: parseRecordsSearch });
const newRecordRoute = createRoute({ getParentRoute: () => appRoute, path: "/forms/$formDefinitionId/records/new", component: lazyRouteComponent(() => import("../features/form-records"), "NewRecordPage") });
const recordRoute = createRoute({ getParentRoute: () => appRoute, path: "/records/$formRecordId", component: lazyRouteComponent(() => import("../features/form-records"), "RecordPage"), validateSearch: parseRecordTabSearch });
const editRecordRoute = createRoute({ getParentRoute: () => appRoute, path: "/records/$formRecordId/edit", component: lazyRouteComponent(() => import("../features/form-records"), "EditRecordPage") });
const recordVersionRoute = createRoute({ getParentRoute: () => appRoute, path: "/records/$formRecordId/versions/$contentRevision", component: lazyRouteComponent(() => import("../features/form-records"), "RecordVersionPage") });
// Phase C16 FR-C6-06: two versions of a record side by side.
const recordCompareRoute = createRoute({ getParentRoute: () => appRoute, path: "/records/$formRecordId/compare", component: lazyRouteComponent(() => import("../features/form-records"), "RecordComparePage"), validateSearch: parseRecordCompareSearch });
const recordSharingRoute = createRoute({ getParentRoute: () => appRoute, path: "/records/$formRecordId/sharing", component: lazyRouteComponent(() => import("../features/sharing"), "RecordSharingPage") });
const shareDetailsRoute = createRoute({ getParentRoute: () => appRoute, path: "/records/$formRecordId/sharing/$recordShareId", component: lazyRouteComponent(() => import("../features/sharing"), "ShareDetailsPage") });
const ownershipTransferRoute = createRoute({ getParentRoute: () => appRoute, path: "/records/$formRecordId/ownership", component: lazyRouteComponent(() => import("../features/sharing"), "OwnershipTransferPage") });
const memberReassignRoute = createRoute({ getParentRoute: () => appRoute, path: "/members/$memberUserId/reassign", component: lazyRouteComponent(() => import("../features/sharing"), "MemberReassignPage") });
// C11 (WP-0 Sections 3.1-3.5): PG-065 access requests (sharing), PG-009 notifications and tasks, PG-004 welcome (support).
const accessRequestsRoute = createRoute({ getParentRoute: () => appRoute, path: "/access-requests", component: lazyRouteComponent(() => import("../features/sharing"), "AccessRequestsPage") });
const notificationsRoute = createRoute({ getParentRoute: () => appRoute, path: "/notifications", component: lazyRouteComponent(() => import("../features/support"), "NotificationsPage") });
const helpRoute = createRoute({ getParentRoute: () => appRoute, path: "/help", component: lazyRouteComponent(() => import("../features/support"), "HelpPage"), validateSearch: parseHelpSearch });
const welcomeRoute = createRoute({ getParentRoute: () => appRoute, path: "/welcome", component: lazyRouteComponent(() => import("../features/support"), "WelcomePage") });
const myAccessRoute = createRoute({ getParentRoute: () => appRoute, path: "/me/access", component: lazyRouteComponent(() => import("../features/sharing"), "MyAccessPage") });
const newChildRoute = createRoute({ getParentRoute: () => appRoute, path: "/records/$formRecordId/related/$formRelationshipDefinitionId/new", component: lazyRouteComponent(() => import("../features/related-forms"), "NewChildRecordPage") });
// C16: PG-018 full related-records list; PG-062 service degraded / quarantine; PG-063 concurrent edit conflict; PG-064 organization setup.
const relatedCollectionRoute = createRoute({ getParentRoute: () => appRoute, path: "/records/$formRecordId/related/$formRelationshipDefinitionId", component: lazyRouteComponent(() => import("../features/related-forms"), "RelatedCollectionPage") });
const unavailableRoute = createRoute({ getParentRoute: () => appRoute, path: "/unavailable", component: lazyRouteComponent(() => import("../features/support"), "UnavailableRoutePage"), validateSearch: parseUnavailableSearch });
const conflictRoute = createRoute({ getParentRoute: () => appRoute, path: "/conflict", component: lazyRouteComponent(() => import("../features/support"), "ConflictRoutePage"), validateSearch: parseConflictSearch });
const organizationSetupRoute = createRoute({ getParentRoute: () => appRoute, path: "/organization/setup", component: lazyRouteComponent(() => import("../features/organizations"), "SetupPage") });
const uploadsRoute = createRoute({ getParentRoute: () => appRoute, path: "/uploads", component: lazyRouteComponent(() => import("../features/jobs"), "UploadCenterPage") });
// Phase C12 (WP-0 §5 "Pages"): PG-068 authorized export builder (exports) and PG-026 personal exports and jobs (jobs).
const newExportRoute = createRoute({ getParentRoute: () => appRoute, path: "/exports/new", component: lazyRouteComponent(() => import("../features/exports"), "NewExportPage"), validateSearch: parseNewExportSearch });
// Phase C17 (OD-AI-15): data-governance approvals of the FullTenantAuthorized and MigrationPackage export intents.
const dataGovernanceRoute = createRoute({ getParentRoute: () => appRoute, path: "/exports/governance", component: lazyRouteComponent(() => import("../features/exports"), "DataGovernancePage") });
// Phase C13 (WP-0 §3.2, OD-C13-6 A): PG-076 Import Center (imports); import cards on PG-026 (jobs).
const importCenterRoute = createRoute({ getParentRoute: () => appRoute, path: "/imports/new", component: lazyRouteComponent(() => import("../features/imports"), "ImportCenterPage"), validateSearch: parseImportCenterSearch });
// Phase C16 (C13 WP-0 §18 R4, R14): the import operator page of Security Administrators and Organization Owners (part of PG-076).
const importOperationsRoute = createRoute({ getParentRoute: () => appRoute, path: "/imports/operations", component: lazyRouteComponent(() => import("../features/imports"), "ImportOperationsPage") });
const jobsRoute = createRoute({ getParentRoute: () => appRoute, path: "/jobs", component: lazyRouteComponent(() => import("../features/jobs"), "JobsPage") });
const activityRoute = createRoute({ getParentRoute: () => appRoute, path: "/activity", component: lazyRouteComponent(() => import("../features/audit"), "MyActivityPage") });
const brandingRoute = createRoute({ getParentRoute: () => appRoute, path: "/organization/branding", component: lazyRouteComponent(() => import("../features/organizations"), "BrandingPage") });
// Phase C8 M1: administration shell (PG-041 overview, PG-050 people, PG-048/049 teams, PG-046 data protection, Security Administrators).
const organizationOverviewRoute = createRoute({ getParentRoute: () => appRoute, path: "/organization", component: lazyRouteComponent(() => import("../features/organizations"), "OverviewPage") });
const organizationRegionalRoute = createRoute({ getParentRoute: () => appRoute, path: "/organization/regional", component: lazyRouteComponent(() => import("../features/organizations"), "RegionalSettingsPage") });
const organizationLanguageRoute = createRoute({ getParentRoute: () => appRoute, path: "/organization/language", component: lazyRouteComponent(() => import("../features/organizations"), "LanguageSettingsPage") });
// BL-UX-02: PG-044 is a workspace. The base path redirects to the default section; each catalogue section is its own route beneath one
// layout route, which keeps the unsaved changes while the owner moves between sections. The paths repeat the feature's section list
// (features/organizations/components/catalogues/workspace/catalogueSections.ts); organizationCatalogueRoutes.test.ts opens each one.
const organizationCataloguesRoute = createRoute({
  getParentRoute: () => appRoute,
  path: "/organization/catalogs",
  component: lazyRouteComponent(() => import("../features/organizations"), "CatalogueWorkspaceLayout"),
});
const organizationCataloguesIndexRoute = createRoute({
  getParentRoute: () => organizationCataloguesRoute,
  path: "/",
  beforeLoad: () => {
    throw redirect({ to: "/app/organization/catalogs/countries", replace: true });
  },
});
const catalogueSectionRoutes = [
  createRoute({ getParentRoute: () => organizationCataloguesRoute, path: "countries", component: lazyRouteComponent(() => import("../features/organizations"), "CountriesCataloguePage") }),
  createRoute({ getParentRoute: () => organizationCataloguesRoute, path: "languages", component: lazyRouteComponent(() => import("../features/organizations"), "LanguagesCataloguePage") }),
  createRoute({ getParentRoute: () => organizationCataloguesRoute, path: "provinces-territories", component: lazyRouteComponent(() => import("../features/organizations"), "SubdivisionsCataloguePage") }),
  createRoute({ getParentRoute: () => organizationCataloguesRoute, path: "time-zones", component: lazyRouteComponent(() => import("../features/organizations"), "TimeZonesCataloguePage") }),
  createRoute({ getParentRoute: () => organizationCataloguesRoute, path: "regions", component: lazyRouteComponent(() => import("../features/organizations"), "RegionsCataloguePage") }),
  createRoute({ getParentRoute: () => organizationCataloguesRoute, path: "date-formats", component: lazyRouteComponent(() => import("../features/organizations"), "DateFormatsCataloguePage") }),
  createRoute({ getParentRoute: () => organizationCataloguesRoute, path: "number-formats", component: lazyRouteComponent(() => import("../features/organizations"), "NumberFormatsCataloguePage") }),
  createRoute({ getParentRoute: () => organizationCataloguesRoute, path: "lists", component: lazyRouteComponent(() => import("../features/organizations"), "ListsCataloguePage") }),
  createRoute({ getParentRoute: () => organizationCataloguesRoute, path: "form-options", component: lazyRouteComponent(() => import("../features/organizations"), "FormOptionsCataloguePage") }),
];
// PG-045 Catalogue Dependencies is a workspace in the same way (BL-UX-02 follow-up): the base path redirects to the first section, and
// each section is its own route beneath one layout. The section list is features/organizations/components/catalogues/dependencies/
// dependencySections.ts; organizationCatalogueRoutes.test.ts opens each one.
const organizationCatalogueDependenciesRoute = createRoute({ getParentRoute: () => appRoute, path: "/organization/catalogs/dependencies", component: lazyRouteComponent(() => import("../features/organizations"), "DependenciesLayout") });
const organizationCatalogueDependenciesIndexRoute = createRoute({
  getParentRoute: () => organizationCatalogueDependenciesRoute,
  path: "/",
  beforeLoad: () => {
    throw redirect({ to: "/app/organization/catalogs/dependencies/countries-by-region", replace: true });
  },
});
const catalogueDependencySectionRoutes = [
  createRoute({ getParentRoute: () => organizationCatalogueDependenciesRoute, path: "countries-by-region", component: lazyRouteComponent(() => import("../features/organizations"), "RegionCountryDependenciesPage") }),
  createRoute({ getParentRoute: () => organizationCatalogueDependenciesRoute, path: "subdivisions-by-country", component: lazyRouteComponent(() => import("../features/organizations"), "CountrySubdivisionDependenciesPage") }),
  createRoute({ getParentRoute: () => organizationCatalogueDependenciesRoute, path: "dependent-lists", component: lazyRouteComponent(() => import("../features/organizations"), "DependentListsPage") }),
];
const organizationTextSizeRoute = createRoute({ getParentRoute: () => appRoute, path: "/organization/text-size", component: lazyRouteComponent(() => import("../features/organizations"), "TextSizeSettingsPage") });
const organizationDataProtectionRoute = createRoute({ getParentRoute: () => appRoute, path: "/organization/data-protection", component: lazyRouteComponent(() => import("../features/organizations"), "DataProtectionPage") });
const organizationRetentionRoute = createRoute({ getParentRoute: () => appRoute, path: "/organization/security/retention", component: lazyRouteComponent(() => import("../features/organizations"), "RetentionPage") }); // Phase C16 (PG-067)
const organizationSecurityAdministratorsRoute = createRoute({ getParentRoute: () => appRoute, path: "/organization/security-administrators", component: lazyRouteComponent(() => import("../features/organizations"), "SecurityAdministratorsPage") });
// C17 (PB-13): organization offboarding, the owners' request, status and closure receipt (organization-offboarding; the Authority decides).
const organizationOffboardingRoute = createRoute({ getParentRoute: () => appRoute, path: "/organization/offboarding", component: lazyRouteComponent(() => import("../features/organization-offboarding"), "OrganizationOffboardingPage") });
const organizationPeopleRoute = createRoute({ getParentRoute: () => appRoute, path: "/organization/users", component: lazyRouteComponent(() => import("../features/identity"), "PeopleDirectoryPage") });
const organizationTeamsRoute = createRoute({ getParentRoute: () => appRoute, path: "/organization/teams", component: lazyRouteComponent(() => import("../features/teams"), "TeamsPage") });
const organizationTeamRoute = createRoute({ getParentRoute: () => appRoute, path: "/organization/teams/$teamId", component: lazyRouteComponent(() => import("../features/teams"), "TeamDetailPage") });
// C15 outstanding: passphrase recovery requests (dual control): owners and Security Administrators decide; the server authorizes each request.
const passphraseRecoveryRoute = createRoute({ getParentRoute: () => appRoute, path: "/organization/passphrase-recovery", component: lazyRouteComponent(() => import("../features/organizations"), "PassphraseRecoveryPage") });
const searchApprovalsRoute = createRoute({ getParentRoute: () => appRoute, path: "/organization/search-approvals", component: lazyRouteComponent(() => import("../features/search"), "SearchApprovalsPage") });
// PG-056 security incidents (security-operations): Security Administrators only; every request is authorized again by the server.
// PG-052 Security Home (C8 M4-4): widgets authorize themselves; the route grants nothing.
const securityHomeRoute = createRoute({ getParentRoute: () => appRoute, path: "/security", component: lazyRouteComponent(() => import("../features/security-operations"), "SecurityHomePage") });
const securityIncidentsRoute = createRoute({ getParentRoute: () => appRoute, path: "/security/incidents", component: lazyRouteComponent(() => import("../features/security-operations"), "SecurityIncidentsPage") });
const securityIncidentRoute = createRoute({ getParentRoute: () => appRoute, path: "/security/incidents/$securityIncidentId", component: lazyRouteComponent(() => import("../features/security-operations"), "SecurityIncidentPage") });
// Phase C16: PG-057 Authority consistency and trust health, PG-059 job and queue operations (read-only; Security Administrators).
const securityAuthorityRoute = createRoute({ getParentRoute: () => appRoute, path: "/security/authority", component: lazyRouteComponent(() => import("../features/security-operations"), "SecurityAuthorityPage") });
const securityOperationsRoute = createRoute({ getParentRoute: () => appRoute, path: "/security/operations", component: lazyRouteComponent(() => import("../features/security-operations"), "SecurityJobOperationsPage") });
// PG-054/PG-055 audit explorer and event detail (audit, C8 M4-2): Security Auditors only; every page is authorized and recorded by the Authority.
const auditExplorerRoute = createRoute({ getParentRoute: () => appRoute, path: "/security/audit", component: lazyRouteComponent(() => import("../features/audit"), "AuditExplorerPage") });
const auditEventRoute = createRoute({ getParentRoute: () => appRoute, path: "/security/audit/$auditEventId", component: lazyRouteComponent(() => import("../features/audit"), "AuditEventPage") });
// AC-8.2 security-command timeline (audit, C8 M4-3): a tab of PG-054; read and served by the Authority, Security Auditors only.
const securityCommandTimelineRoute = createRoute({ getParentRoute: () => appRoute, path: "/security/audit/commands", component: lazyRouteComponent(() => import("../features/audit"), "SecurityCommandTimelinePage") });
// The signed-in person's own area (/app/user): My Profile, then Regional Settings, Language and Text Size under Experience & Preferences.
const userProfileRoute = createRoute({ getParentRoute: () => appRoute, path: "/user", component: lazyRouteComponent(() => import("../features/identity"), "MyProfilePage") });
const userRegionalRoute = createRoute({ getParentRoute: () => appRoute, path: "/user/regional", component: lazyRouteComponent(() => import("../features/user-preferences"), "PreferencesPage") });
const userLanguageRoute = createRoute({ getParentRoute: () => appRoute, path: "/user/language", component: lazyRouteComponent(() => import("../features/user-preferences"), "LanguagePreferencePage") });
const userTextSizeRoute = createRoute({ getParentRoute: () => appRoute, path: "/user/text-size", component: lazyRouteComponent(() => import("../features/user-preferences"), "TextSizePreferencePage") });
/**
 * Earlier addresses of those pages stay valid as redirects to the canonical route (no duplicate page implementations). The query
 * string and hash travel with the redirect; each target differs from its source, so a loop is impossible.
 */
const redirectTo = (target: string) => ({ location }: { location: { searchStr: string; hash: string } }) => {
  throw redirect({ href: `${target}${location.searchStr}${location.hash ? `#${location.hash.replace(/^#/, "")}` : ""}`, replace: true });
};
const legacyRoutes = [
  ["/me/profile", "/app/user"],
  ["/me/preferences", "/app/user/regional"],
  ["/settings/preferences", "/app/user/regional"],
  ["/settings/preferences/language", "/app/user/language"],
  ["/settings/preferences/text-size", "/app/user/text-size"],
].map(([path, target]) => createRoute({ getParentRoute: () => appRoute, path: path!, beforeLoad: redirectTo(target!) }));
/**
 * PG-069 component gallery (ADR-PB-014: internal, never a production route). It exists only in development builds (the Vite
 * dev server, which the Playwright suites use) or when a build sets VITE_ENABLE_COMPONENT_GALLERY=true; it is not in any
 * navigation. Both conditions are replaced at build time, so a production bundle contains neither the route nor its chunk.
 */
const componentGalleryEnabled = import.meta.env.DEV || import.meta.env.VITE_ENABLE_COMPONENT_GALLERY === "true";
const developmentRoutes = componentGalleryEnabled
  ? [
      createRoute({ getParentRoute: () => appRoute, path: "/gallery", component: lazyRouteComponent(() => import("../features/support/developmentGallery"), "GalleryPage") }),
      // Documents section redesign prototype (synthetic data; docs/ui/DOCUMENTS_SECTION_REDESIGN.md).
      createRoute({ getParentRoute: () => appRoute, path: "/gallery/documents", component: lazyRouteComponent(() => import("../features/support/developmentGallery"), "DocumentsPrototypePage") }),
    ]
  : [];
const noPermissionRoute = createRoute({ getParentRoute: () => appRoute, path: "/no-permission", component: lazyRouteComponent(() => import("../features/support"), "NoPermissionPage") });

const routeTree = rootRoute.addChildren([
  indexRoute,
  loginRoute,
  publicHelpRoute,
  appRoute.addChildren([dashboardRoute, formsRoute, newFormRoute, formDetailsRoute, newRecordAliasRoute, designerRoute, translationsRoute, recordsRoute, newRecordRoute, recordRoute, editRecordRoute, recordVersionRoute, recordCompareRoute, recordSharingRoute, shareDetailsRoute, ownershipTransferRoute, myAccessRoute, accessRequestsRoute, notificationsRoute, welcomeRoute, helpRoute, memberReassignRoute, newChildRoute, relatedCollectionRoute, unavailableRoute, conflictRoute, organizationSetupRoute, uploadsRoute, jobsRoute, newExportRoute, dataGovernanceRoute, importCenterRoute, importOperationsRoute, activityRoute, brandingRoute, organizationOverviewRoute, organizationRegionalRoute, organizationLanguageRoute, organizationTextSizeRoute, organizationCataloguesRoute.addChildren([organizationCataloguesIndexRoute, ...catalogueSectionRoutes]), organizationCatalogueDependenciesRoute.addChildren([organizationCatalogueDependenciesIndexRoute, ...catalogueDependencySectionRoutes]), organizationDataProtectionRoute, organizationSecurityAdministratorsRoute, organizationRetentionRoute, organizationOffboardingRoute, organizationPeopleRoute, organizationTeamsRoute, organizationTeamRoute, searchApprovalsRoute, passphraseRecoveryRoute, securityHomeRoute, securityIncidentsRoute, securityIncidentRoute, securityAuthorityRoute, securityOperationsRoute, auditExplorerRoute, securityCommandTimelineRoute, auditEventRoute, userProfileRoute, userRegionalRoute, userLanguageRoute, userTextSizeRoute, ...legacyRoutes, ...developmentRoutes, noPermissionRoute]),
]);

export function createAppRouter(history?: RouterHistory) {
  return createRouter({ routeTree, defaultPreload: "intent", scrollRestoration: true, ...(history ? { history } : {}) });
}

declare module "@tanstack/react-router" {
  interface Register {
    router: ReturnType<typeof createAppRouter>;
  }
}
