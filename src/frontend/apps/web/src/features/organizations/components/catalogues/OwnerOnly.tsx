import { useSession } from "@enterpriseforms/app-runtime";
import { StatusMessage } from "@enterpriseforms/ui";
import type { ReactNode } from "react";
import { useText } from "../../i18n";

/** Navigation hint only: the Authority decides every read and write (manage_organization_catalog / manage_organization_localization). */
export function canManageCatalogues(hasCapability: (capability: string) => boolean): boolean {
  return hasCapability("organization.manage") || hasCapability("organization.catalog.manage") || hasCapability("organization.localization.manage");
}

/** Shows `children` to a session that may manage the organization's catalogues, and a plain notice (loading nothing) to anyone else. */
export function OwnerOnly({ children }: { children: ReactNode }) {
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
