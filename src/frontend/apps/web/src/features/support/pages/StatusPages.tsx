import { Button, EmptyState, PageHeader } from "@enterpriseforms/ui";
import { Link } from "@tanstack/react-router";
import { useText } from "../i18n";

export function NotFoundPage() {
  const t = useText();
  return (
    <>
      <PageHeader title={t("support.status.notFoundTitle")} />
      <EmptyState
        title={t("support.status.notFoundHeading")}
        actions={
          <Link to="/app/dashboard">
            <Button variant="secondary">{t("support.status.goToDashboard")}</Button>
          </Link>
        }
      >
        {t("support.status.notFoundBody")}
      </EmptyState>
    </>
  );
}

export function NoPermissionPage() {
  const t = useText();
  return (
    <>
      <PageHeader title={t("support.status.noPermissionTitle")} />
      <EmptyState
        title={t("support.status.noPermissionHeading")}
        actions={
          <Link to="/app/dashboard">
            <Button variant="secondary">{t("support.status.goToDashboard")}</Button>
          </Link>
        }
      >
        {t("support.status.noPermissionBody")}
      </EmptyState>
    </>
  );
}
