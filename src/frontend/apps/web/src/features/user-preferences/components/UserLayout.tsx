import { NavigationIcons, PageHeader } from "@enterpriseforms/ui";
import type { PropsWithChildren, ReactNode } from "react";
import { SideNavLayout, type SideNavGroup } from "../../support";
import { t as text, useText } from "../i18n";

/**
 * The signed-in person's own area (/app/user): My Profile, and the Experience & Preferences group (Regional Settings, Language,
 * Text Size). Every signed-in member sees every item, so there is no capability logic here: the pages only ever read and write
 * the caller's own profile and preferences, and the server enforces that.
 */
export function userNavigation(t: typeof text = text): SideNavGroup[] {
  return [
    {
      id: "user",
      title: t("userPreferences.nav.user"),
      icon: NavigationIcons.circleUserRound,
      items: [{ to: "/app/user", label: t("userPreferences.nav.myProfile"), icon: NavigationIcons.userRound, exact: true }],
    },
    {
      id: "experience",
      title: t("userPreferences.nav.experience"),
      icon: NavigationIcons.palette,
      items: [
        { to: "/app/user/regional", label: t("userPreferences.nav.regional"), icon: NavigationIcons.globe },
        { to: "/app/user/language", label: t("userPreferences.nav.language"), icon: NavigationIcons.languages },
        { to: "/app/user/text-size", label: t("userPreferences.nav.textSize"), icon: NavigationIcons.accessibility },
      ],
    },
  ];
}

/** Page header plus the User sidebar (same layout as the Organization pages). */
export function UserLayout({ title, lead, children }: PropsWithChildren<{ title: string; lead?: ReactNode }>) {
  const t = useText();
  return (
    <>
      <PageHeader title={title} lead={lead} />
      <SideNavLayout label={t("userPreferences.nav.label")} navId="user" groups={userNavigation(t)}>
        {children}
      </SideNavLayout>
    </>
  );
}
