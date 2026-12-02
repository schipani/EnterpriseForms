import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, buttonClass, Card, LoadingBlock, PageHeader, StatusMessage } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { ErrorPanel } from "../components/ErrorPanel";
import { useText } from "../i18n";

const WELCOME_KEY = ["preferences", "welcome"] as const;

/** C11 WP3 (PG-004): the caller's checklist dismissal state, persisted on the server so it follows the person across devices. */
export function useWelcomeState() {
  const api = useApi();
  const queryClient = useQueryClient();
  const state = useQuery({ queryKey: WELCOME_KEY, queryFn: ({ signal }) => api.preferences.welcome(signal).then((r) => r.result) });
  const update = useMutation({
    mutationFn: (dismissed: boolean) => api.preferences.updateWelcome(dismissed, Number(state.data?.preferenceRevision ?? 0)).then((r) => r.result),
    onSuccess: (result) => queryClient.setQueryData(WELCOME_KEY, result),
    onError: () => void queryClient.invalidateQueries({ queryKey: WELCOME_KEY }),
  });
  return { state, update };
}

function RoleOrientation() {
  const t = useText();
  const session = useSession();
  const abilities = [
    session.hasCapability("organization.manage") ? t("support.welcome.abilityManageOrganization") : null,
    session.hasCapability("security.administer") ? t("support.welcome.abilityAdministerSecurity") : null,
    session.hasCapability("audit.view") ? t("support.welcome.abilityReviewAudit") : null,
    session.hasCapability("forms.design") ? t("support.welcome.abilityDesignForms") : null,
  ].filter((ability): ability is string => ability !== null);
  return (
    <Card title={t("support.welcome.roleTitle")}>
      <p className="text-sm">
        {session.session?.organizationDisplayName ? t("support.welcome.signedInTo", { organization: session.session.organizationDisplayName }) : t("support.welcome.signedInToYours")}{" "}
        {abilities.length > 0 ? t("support.welcome.canDo", { abilities: abilities.join(t("support.welcome.abilitySeparator")) }) : t("support.welcome.canUseForms")}
      </p>
      <p className="mt-1 text-sm text-muted">{t("support.welcome.visibility")}</p>
    </Card>
  );
}

function PermittedForms() {
  const t = useText();
  const api = useApi();
  const forms = useQuery({ queryKey: ["welcome", "forms"], queryFn: ({ signal }) => api.dashboard.forms({ pageSize: 5 }, signal).then((r) => r.result) });
  return (
    <Card
      title={t("support.welcome.formsTitle")}
      actions={
        <Button size="sm" variant="secondary" busy={forms.isFetching} onClick={() => void forms.refetch()}>
          {t("support.welcome.refresh")}
        </Button>
      }
    >
      {forms.isPending ? <LoadingBlock label={t("support.welcome.loadingForms")} /> : null}
      {forms.isError ? <ErrorPanel error={forms.error} onRetry={() => void forms.refetch()} /> : null}
      {forms.data ? (
        forms.data.items.length === 0 ? (
          <p className="text-sm">{t("support.welcome.noForms")}</p>
        ) : (
          <>
            <p className="text-sm">{t("support.welcome.formsAvailable", { count: Number(forms.data.totalCount) })}</p>
            <Link to="/app/forms" className={`mt-2 ${buttonClass("secondary", "sm")}`}>
              {t("support.welcome.openForms")}
            </Link>
          </>
        )
      ) : null}
    </Card>
  );
}

/** The checklist items (each card loads and refreshes on its own); shared by PG-004 and the dashboard card. */
export function WelcomeChecklist() {
  const t = useText();
  return (
    <div className="grid grid-cols-1 gap-4 lg:grid-cols-2">
      <RoleOrientation />
      <PermittedForms />
      <Card title={t("support.welcome.regionalTitle")}>
        <p className="text-sm">{t("support.welcome.regionalBody")}</p>
        <Link to="/app/user/regional" className={`mt-2 ${buttonClass("secondary", "sm")}`}>
          {t("support.welcome.openRegional")}
        </Link>
      </Card>
      <Card title={t("support.welcome.textSizeTitle")}>
        <p className="text-sm">{t("support.welcome.textSizeBody")}</p>
        <Link to="/app/user/text-size" className={`mt-2 ${buttonClass("secondary", "sm")}`}>
          {t("support.welcome.openTextSize")}
        </Link>
      </Card>
      <Card title={t("support.welcome.passkeyTitle")}>
        <p className="text-sm">{t("support.welcome.passkeyBody")}</p>
      </Card>
    </div>
  );
}

/**
 * PG-004 welcome and first use (C11 WP3, WP-0 Section 3.5): capability-scoped orientation with no organization data and no automatic access.
 * Dismissing hides the dashboard card; this page stays available.
 */
export function WelcomePage() {
  const t = useText();
  const { state, update } = useWelcomeState();
  const dismissed = state.data?.checklistDismissed === true;
  return (
    <>
      <PageHeader
        title={t("support.welcome.title")}
        lead={t("support.welcome.lead")}
        actions={
          state.data ? (
            <Button variant="secondary" busy={update.isPending} onClick={() => update.mutate(!dismissed)}>
              {dismissed ? t("support.welcome.showGuide") : t("support.welcome.hideGuide")}
            </Button>
          ) : null
        }
      />
      {update.isError ? <ErrorPanel error={update.error} /> : null}
      <WelcomeChecklist />
      <div className="mt-4">
        <Link to="/app/dashboard" className={buttonClass("primary")}>
          {t("support.welcome.goToDashboard")}
        </Link>
      </div>
    </>
  );
}

/** Inline dashboard card shown until the person dismisses it (never a modal tour, CLAUDE-DESIGN Section 3.1). */
export function WelcomeDashboardCard() {
  const t = useText();
  const { state, update } = useWelcomeState();
  if (!state.data || state.data.checklistDismissed) {
    return null;
  }
  return (
    <StatusMessage
      tone="info"
      title={t("support.welcome.cardTitle")}
      actions={
        <>
          <Link to="/app/welcome" className={buttonClass("secondary", "sm")}>
            {t("support.welcome.openGuide")}
          </Link>
          <Button size="sm" variant="ghost" busy={update.isPending} onClick={() => update.mutate(true)}>
            {t("support.welcome.dismiss")}
          </Button>
        </>
      }
    >
      {t("support.welcome.cardBody")}
    </StatusMessage>
  );
}
