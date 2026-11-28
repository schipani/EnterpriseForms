import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, buttonClass, Card, LoadingBlock, PageHeader, StatusMessage } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { ErrorPanel } from "../components/ErrorPanel";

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
  const session = useSession();
  const roles = [
    session.hasCapability("organization.manage") ? "manage your organization's settings and people" : null,
    session.hasCapability("security.administer") ? "administer security for your organization" : null,
    session.hasCapability("audit.view") ? "review your organization's audit history" : null,
    session.hasCapability("forms.design") ? "design forms" : null,
  ].filter((role): role is string => role !== null);
  return (
    <Card title="1. Your organization and role">
      <p className="text-sm">
        You are signed in to {session.session?.organizationDisplayName ?? "your organization"}.{" "}
        {roles.length > 0 ? `You can ${roles.join(", ")}.` : "You can use the forms your organization makes available to you."}
      </p>
      <p className="mt-1 text-sm text-muted">Records are visible to you only when you own them or someone shares them with you. Nothing is shared automatically.</p>
    </Card>
  );
}

function PermittedForms() {
  const api = useApi();
  const forms = useQuery({ queryKey: ["welcome", "forms"], queryFn: ({ signal }) => api.dashboard.forms({ pageSize: 5 }, signal).then((r) => r.result) });
  return (
    <Card title="2. Forms you can use" actions={<Button size="sm" variant="secondary" busy={forms.isFetching} onClick={() => void forms.refetch()}>Refresh</Button>}>
      {forms.isPending ? <LoadingBlock label="Loading your forms" /> : null}
      {forms.isError ? <ErrorPanel error={forms.error} onRetry={() => void forms.refetch()} /> : null}
      {forms.data ? (
        forms.data.items.length === 0 ? (
          <p className="text-sm">No forms are available to you yet. Your organization decides who can use each form.</p>
        ) : (
          <>
            <p className="text-sm">{forms.data.totalCount === 1 ? "One form is available to you." : `${forms.data.totalCount} forms are available to you.`}</p>
            <Link to="/app/forms" className={`mt-2 ${buttonClass("secondary", "sm")}`}>Open forms</Link>
          </>
        )
      ) : null}
    </Card>
  );
}

/** The checklist items (each card loads and refreshes on its own); shared by PG-004 and the dashboard card. */
export function WelcomeChecklist() {
  return (
    <div className="grid grid-cols-1 gap-4 lg:grid-cols-2">
      <RoleOrientation />
      <PermittedForms />
      <Card title="3. Regional preferences">
        <p className="text-sm">Choose your time zone, date and number formats and language.</p>
        <Link to="/app/user/regional" className={`mt-2 ${buttonClass("secondary", "sm")}`}>Open regional preferences</Link>
      </Card>
      <Card title="4. Text size">
        <p className="text-sm">Make text larger if that is easier to read.</p>
        <Link to="/app/user/text-size" className={`mt-2 ${buttonClass("secondary", "sm")}`}>Open text size</Link>
      </Card>
      <Card title="5. Signing in with a passkey">
        <p className="text-sm">Passwordless sign-in is managed by your organization's identity provider. Ask your organization's administrator how to set up a passkey.</p>
      </Card>
    </div>
  );
}

/**
 * PG-004 welcome and first use (C11 WP3, WP-0 Section 3.5): capability-scoped orientation with no organization data and no automatic access.
 * Dismissing hides the dashboard card; this page stays available.
 */
export function WelcomePage() {
  const { state, update } = useWelcomeState();
  const dismissed = state.data?.checklistDismissed === true;
  return (
    <>
      <PageHeader
        title="Welcome"
        lead="A short guide to getting started"
        actions={
          state.data ? (
            <Button variant="secondary" busy={update.isPending} onClick={() => update.mutate(!dismissed)}>
              {dismissed ? "Show the guide on the dashboard" : "Hide the guide from the dashboard"}
            </Button>
          ) : null
        }
      />
      {update.isError ? <ErrorPanel error={update.error} /> : null}
      <WelcomeChecklist />
      <div className="mt-4">
        <Link to="/app/dashboard" className={buttonClass("primary")}>Go to the dashboard</Link>
      </div>
    </>
  );
}

/** Inline dashboard card shown until the person dismisses it (never a modal tour, CLAUDE-DESIGN Section 3.1). */
export function WelcomeDashboardCard() {
  const { state, update } = useWelcomeState();
  if (!state.data || state.data.checklistDismissed) {
    return null;
  }
  return (
    <StatusMessage
      tone="info"
      title="New here? Start with the welcome guide"
      actions={
        <>
          <Link to="/app/welcome" className={buttonClass("secondary", "sm")}>Open the guide</Link>
          <Button size="sm" variant="ghost" busy={update.isPending} onClick={() => update.mutate(true)}>Dismiss</Button>
        </>
      }
    >
      Find the forms you can use, set your regional preferences and learn how access works.
    </StatusMessage>
  );
}
