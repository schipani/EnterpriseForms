import { useSession } from "@enterpriseforms/app-runtime";
import { Button, Dialog } from "@enterpriseforms/ui";
import { Outlet, useBlocker } from "@tanstack/react-router";
import { useCallback, useRef, useState } from "react";
import { useText } from "../../../i18n";
import { OrganizationLayout } from "../../OrganizationLayout";
import { OwnerOnly, canManageCatalogues } from "../OwnerOnly";
import { UnsavedChangesProvider } from "../unsavedChanges";

/**
 * PG-045 Catalogue Dependencies, the frame of its sections (BL-UX-02 follow-up): the Organization navigation with the sections beneath
 * Catalogue Dependencies, and the selected section in the content. Each section keeps its own unsaved draft and its own save, as the page
 * did before; because moving to another section (or page) now unmounts the draft, the owner is asked first when something is unsaved.
 */
export function DependenciesLayout() {
  const t = useText();
  const session = useSession();
  const allowed = canManageCatalogues(session.hasCapability);
  return (
    <OrganizationLayout title={t("organizations.pages.dependencies.title")} lead={allowed ? undefined : t("organizations.pages.dependencies.lead")} showPageHeader={!allowed}>
      <OwnerOnly>
        <DependenciesFrame />
      </OwnerOnly>
    </OrganizationLayout>
  );
}

function DependenciesFrame() {
  const t = useText();
  const [counts, setCounts] = useState<ReadonlyMap<string, number>>(new Map());
  const report = useCallback((source: string, count: number) => {
    setCounts((current) => {
      if ((current.get(source) ?? 0) === count) {
        return current;
      }
      const next = new Map(current);
      if (count === 0) {
        next.delete(source);
      } else {
        next.set(source, count);
      }
      return next;
    });
  }, []);
  const total = [...counts.values()].reduce((sum, count) => sum + count, 0);

  const dirtyRef = useRef(false);
  dirtyRef.current = total > 0;
  const blocker = useBlocker({
    shouldBlockFn: ({ current, next }) => dirtyRef.current && current.pathname !== next.pathname,
    enableBeforeUnload: () => dirtyRef.current,
    withResolver: true,
  });

  return (
    <UnsavedChangesProvider report={report}>
      <Outlet />
      <Dialog
        open={blocker.status === "blocked"}
        onOpenChange={(open) => (open ? undefined : blocker.reset?.())}
        title={t("organizations.catalogs.workspace.leave.title")}
        description={t("organizations.catalogs.workspace.leave.body", { count: total })}
        footer={
          <>
            <Button variant="secondary" onClick={() => blocker.reset?.()}>
              {t("organizations.catalogs.workspace.leave.stay")}
            </Button>
            <Button variant="danger" onClick={() => blocker.proceed?.()}>
              {t("organizations.catalogs.workspace.leave.leave")}
            </Button>
          </>
        }
      >
        <p className="m-0 text-control text-muted">{t("organizations.dependencies.leave.detail")}</p>
      </Dialog>
    </UnsavedChangesProvider>
  );
}
