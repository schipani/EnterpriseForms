import { useSession } from "@enterpriseforms/app-runtime";
import { NavigationIcons, PageHeader, StatusMessage, type NavigationIconComponent } from "@enterpriseforms/ui";
import { SideNavLayout } from "../../support";
import type { PropsWithChildren, ReactNode } from "react";
import { DEFAULT_DEPENDENCY_SECTION, DEPENDENCY_SECTIONS, dependencyPath } from "./catalogues/dependencies/dependencySections";
import { CATALOGUE_SECTIONS, DEFAULT_CATALOGUE_SECTION, cataloguePath } from "./catalogues/workspace/catalogueSections";
import { t as currentText, useText, type OrganizationsText, type OrganizationsTextKey } from "../i18n";

export type OrganizationNavChild = { to: string; label: string; exact?: boolean };
export type OrganizationNavItem = { to: string; label: string; icon: NavigationIconComponent; exact?: boolean; children?: OrganizationNavChild[] };
export type OrganizationNavGroup = { id: string; title: string; icon: NavigationIconComponent; items: OrganizationNavItem[] };

type Capabilities = { manage: boolean; security: boolean; administrator: boolean; catalog: boolean };

/** One item of the declarative configuration: where it goes, how it is labelled and which capability shows it. */
/** Labels are catalog keys, resolved in the rendered interface language when the navigation is built (never frozen at load). */
type NavigationTextKey = Extract<OrganizationsTextKey, `organizations.layout.${"group" | "item"}.${string}`>;
/** The labels of the sections listed beneath an expandable item. */
type ChildTextKey = Extract<OrganizationsTextKey, `organizations.${"catalogs" | "dependencies"}.section.${string}`>;
type ConfiguredItem = Omit<OrganizationNavItem, "label" | "children"> & { labelKey: NavigationTextKey; visible: (c: Capabilities) => boolean; children?: readonly { to: string; labelKey: ChildTextKey }[] };
type ConfiguredGroup = Omit<OrganizationNavGroup, "items" | "title"> & { titleKey: NavigationTextKey; items: ConfiguredItem[] };

/**
 * The Organization administration navigation: three groups with their icons, items in the specified order. Visibility is decided
 * per item from the capabilities the server projected from the Authority (navigation hints only: every page and action is
 * authorized again by the server on each request). A group with no visible item is not shown at all. An item may carry `children`
 * (Catalogues and Availability lists its catalogue sections): the shared navigation shows them indented beneath it while one is open.
 * `showPageHeader={false}` lets a page that has its own heading (the catalogue sections) supply the page's only h1.
 */
const CONFIGURATION: ConfiguredGroup[] = [
  {
    id: "organization",
    titleKey: "organizations.layout.group.organization",
    icon: NavigationIcons.building2,
    items: [
      { to: "/app/organization", labelKey: "organizations.layout.item.overview", icon: NavigationIcons.layoutDashboard, exact: true, visible: (c) => c.administrator },
      { to: "/app/organization/users", labelKey: "organizations.layout.item.people", icon: NavigationIcons.users, visible: (c) => c.administrator },
      { to: "/app/organization/teams", labelKey: "organizations.layout.item.teams", icon: NavigationIcons.usersRound, visible: (c) => c.administrator },
    ],
  },
  {
    id: "appearance",
    titleKey: "organizations.layout.group.appearance",
    icon: NavigationIcons.palette,
    items: [
      { to: "/app/organization/branding", labelKey: "organizations.layout.item.branding", icon: NavigationIcons.paintbrush, visible: (c) => c.manage },
      { to: "/app/organization/regional", labelKey: "organizations.layout.item.regional", icon: NavigationIcons.globe, visible: (c) => c.manage },
      { to: "/app/organization/language", labelKey: "organizations.layout.item.language", icon: NavigationIcons.languages, visible: (c) => c.manage },
      { to: "/app/organization/text-size", labelKey: "organizations.layout.item.textSize", icon: NavigationIcons.accessibility, visible: (c) => c.manage },
      // Phase C14b (PG-044/PG-045): organization catalogues and their dependencies (OrganizationOwner: manage_organization_catalog /
      // manage_organization_localization, projected as organization.manage or the finer catalogue capabilities when present).
      // BL-UX-02: the catalogue sections are links beneath this item (its own link opens the default section).
      { to: cataloguePath(DEFAULT_CATALOGUE_SECTION), labelKey: "organizations.layout.item.catalogs", icon: NavigationIcons.clipboardCheck, children: CATALOGUE_SECTIONS.map((section) => ({ to: cataloguePath(section), labelKey: section.titleKey })), visible: (c) => c.catalog },
      // BL-UX-02 follow-up: Catalogue Dependencies lists its sections the same way (its own link opens the first one).
      { to: dependencyPath(DEFAULT_DEPENDENCY_SECTION), labelKey: "organizations.layout.item.catalogDependencies", icon: NavigationIcons.globe, children: DEPENDENCY_SECTIONS.map((section) => ({ to: dependencyPath(section), labelKey: section.titleKey })), visible: (c) => c.catalog },
    ],
  },
  {
    id: "security",
    titleKey: "organizations.layout.group.security",
    icon: NavigationIcons.shieldCheck,
    items: [
      { to: "/app/organization/data-protection", labelKey: "organizations.layout.item.dataProtection", icon: NavigationIcons.lockKeyhole, visible: (c) => c.administrator },
      { to: "/app/organization/security-administrators", labelKey: "organizations.layout.item.securityAdministrators", icon: NavigationIcons.shieldUser, visible: (c) => c.administrator },
      // C15 outstanding: record passphrase recovery requests (dual control): organization owners and Security Administrators decide; the server re-checks.
      { to: "/app/organization/passphrase-recovery", labelKey: "organizations.layout.item.passphraseRecovery", icon: NavigationIcons.lockKeyhole, visible: (c) => c.administrator },
      { to: "/app/organization/search-approvals", labelKey: "organizations.layout.item.searchApprovals", icon: NavigationIcons.clipboardCheck, visible: (c) => c.security },
      // Phase C16 (PG-067): retention, legal holds and purges (owners and Security Administrators; the server decides every action).
      { to: "/app/organization/security/retention", labelKey: "organizations.layout.item.retention", icon: NavigationIcons.clipboardCheck, visible: (c) => c.administrator },
      // C17 (PB-13): organization offboarding (owners request it; the Authority decides who sees the case).
      { to: "/app/organization/offboarding", labelKey: "organizations.layout.item.offboarding", icon: NavigationIcons.lockKeyhole, visible: (c) => c.manage },
    ],
  },
];

/** The groups and items a session may see, in order. Pure, so it can be unit-tested without a router. */
export function organizationNavigation(hasCapability: (capability: string) => boolean, text: OrganizationsText = currentText): OrganizationNavGroup[] {
  const manage = hasCapability("organization.manage");
  const security = hasCapability("security.administer");
  const catalog = manage || hasCapability("organization.catalog.manage") || hasCapability("organization.localization.manage");
  const capabilities: Capabilities = { manage, security, administrator: manage || security, catalog };
  return CONFIGURATION.map((group) => ({
    id: group.id,
    title: text(group.titleKey),
    icon: group.icon,
    items: group.items
      .filter((item) => item.visible(capabilities))
      .map((item) => ({
        to: item.to,
        label: text(item.labelKey),
        icon: item.icon,
        ...(item.exact ? { exact: true } : {}),
        ...(item.children ? { children: item.children.map((child) => ({ to: child.to, label: text(child.labelKey) })) } : {}),
      })),
  })).filter((group) => group.items.length > 0);
}

/**
 * Phase C8 M1 administration shell (architecture §3.3): page header plus a left-hand "Organization" navigation of three labelled groups
 * (stacked above the page content below `lg`, never a horizontally scrolling strip). A session with neither organization.manage nor
 * security.administer sees a generic "no permission" message and no navigation, so the page itself hints at nothing.
 */
export function OrganizationLayout({ title, lead, actions, showPageHeader = true, children }: PropsWithChildren<{ title: string; lead?: ReactNode; actions?: ReactNode; showPageHeader?: boolean }>) {
  const session = useSession();
  const t = useText();
  const groups = organizationNavigation(session.hasCapability, t);
  if (groups.length === 0) {
    return (
      <>
        <PageHeader title={t("organizations.layout.noPermission.heading")} />
        <StatusMessage tone="info" title={t("organizations.layout.noPermission.title")}>
          {t("organizations.layout.noPermission.body")}
        </StatusMessage>
      </>
    );
  }
  return (
    <>
      {showPageHeader ? <PageHeader title={title} lead={lead} actions={actions} /> : null}
      <SideNavLayout label={t("organizations.layout.navigationLabel")} navId="organization" groups={groups}>
        {children}
      </SideNavLayout>
    </>
  );
}
