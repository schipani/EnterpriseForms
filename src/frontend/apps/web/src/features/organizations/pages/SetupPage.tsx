import type { OrganizationOverviewResponse } from "@enterpriseforms/api-client";
import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, LoadingBlock, PageHeader, StatusMessage } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { ErrorPanel } from "../../support";
import { OrganizationLayout } from "../components/OrganizationLayout";
import { useText } from "../i18n";

export type SetupState = "done" | "todo" | "unknown" | "none";
export interface SetupStep {
  key: "branding" | "regional" | "catalogues" | "dataProtection" | "securityAdministrators" | "teams" | "people";
  to: string;
  state: SetupState;
}

/** Completion of each step, derived only from what the existing overview and regional-settings reads already return. */
export function setupSteps(overview: OrganizationOverviewResponse, regionalIsDefault: boolean | undefined): SetupStep[] {
  const count = (value: number | string | null | undefined) => (value === null || value === undefined ? null : Number(value));
  const state = (available: boolean, done: boolean | null): SetupState => (!available || done === null ? "unknown" : done ? "done" : "todo");
  return [
    { key: "branding", to: "/app/organization/branding", state: state(overview.organization.status.available, overview.organization.hasLogo) },
    { key: "regional", to: "/app/organization/regional", state: regionalIsDefault === undefined ? "unknown" : regionalIsDefault ? "todo" : "done" },
    { key: "catalogues", to: "/app/organization/catalogs", state: "none" },
    { key: "dataProtection", to: "/app/organization/data-protection", state: state(overview.dataProtection.status.available, overview.dataProtection.isUnreviewedDefault === null ? null : !overview.dataProtection.isUnreviewedDefault) },
    { key: "securityAdministrators", to: "/app/organization/security-administrators", state: state(overview.members.status.available, count(overview.members.securityAdministratorCount) === null ? null : (count(overview.members.securityAdministratorCount) ?? 0) > 0) },
    { key: "teams", to: "/app/organization/teams", state: state(overview.teams.status.available, count(overview.teams.teamCount) === null ? null : (count(overview.teams.teamCount) ?? 0) > 0) },
    { key: "people", to: "/app/organization/users", state: state(overview.members.status.available, count(overview.members.projectedMemberCount) === null ? null : (count(overview.members.projectedMemberCount) ?? 0) > 1) },
  ];
}

/**
 * PG-064 organization initial configuration: an owner-only checklist linking to the existing settings pages. It adds no backend and
 * changes nothing; each state comes from the organization overview and regional-settings reads that those pages already use.
 */
export function SetupPage() {
  const t = useText();
  const api = useApi();
  const session = useSession();
  const allowed = session.hasCapability("organization.manage");
  const overview = useQuery({ queryKey: ["organization", "overview"], queryFn: ({ signal }) => api.organization.overview(signal).then((r) => r.result), enabled: allowed });
  const regional = useQuery({ queryKey: ["organization", "settings"], queryFn: ({ signal }) => api.regional.settings(signal).then((r) => r.result), enabled: allowed });
  if (!allowed) {
    return (
      <>
        <PageHeader title={t("organizations.setup.title")} />
        <StatusMessage tone="info" title={t("organizations.layout.noPermission.title")}>
          {t("organizations.setup.noPermission")}
        </StatusMessage>
      </>
    );
  }
  const steps = overview.data ? setupSteps(overview.data, regional.isError ? undefined : regional.data?.isSystemDefault) : [];
  const countable = steps.filter((step) => step.state !== "none");
  const done = countable.filter((step) => step.state === "done").length;
  const label = (key: SetupStep["key"]) => ({ branding: t("organizations.setup.step.branding"), regional: t("organizations.setup.step.regional"), catalogues: t("organizations.setup.step.catalogues"), dataProtection: t("organizations.setup.step.dataProtection"), securityAdministrators: t("organizations.setup.step.securityAdministrators"), teams: t("organizations.setup.step.teams"), people: t("organizations.setup.step.people") })[key];
  const help = (key: SetupStep["key"]) => ({ branding: t("organizations.setup.step.branding.help"), regional: t("organizations.setup.step.regional.help"), catalogues: t("organizations.setup.step.catalogues.help"), dataProtection: t("organizations.setup.step.dataProtection.help"), securityAdministrators: t("organizations.setup.step.securityAdministrators.help"), teams: t("organizations.setup.step.teams.help"), people: t("organizations.setup.step.people.help") })[key];
  return (
    <OrganizationLayout title={t("organizations.setup.title")} lead={t("organizations.setup.lead")}>
      {overview.isPending ? <LoadingBlock label={t("organizations.setup.loading")} /> : null}
      {overview.isError ? <ErrorPanel error={overview.error} onRetry={() => void overview.refetch()} /> : null}
      {overview.data ? (
        <Card title={t("organizations.setup.progress", { done: String(done), total: String(countable.length) })}>
          <ol aria-label={t("organizations.setup.listLabel")} className="m-0 flex list-none flex-col gap-3 p-0">
            {steps.map((step) => (
              <li key={step.key} className="flex flex-wrap items-center justify-between gap-3 border-b border-line pb-3 last:border-b-0 last:pb-0">
                <div className="min-w-0 flex-1">
                  <p className="m-0 font-semibold">{label(step.key)}</p>
                  <p className="m-0 text-sm text-muted">{help(step.key)}</p>
                </div>
                {step.state === "none" ? null : <Badge tone={step.state === "done" ? "success" : step.state === "todo" ? "warning" : "neutral"}>{step.state === "done" ? t("organizations.setup.done") : step.state === "todo" ? t("organizations.setup.todo") : t("organizations.setup.unknown")}</Badge>}
                <Link to={step.to}>
                  <Button size="sm" variant="secondary">
                    {t("organizations.setup.open")}
                    <span className="sr-only"> {label(step.key)}</span>
                  </Button>
                </Link>
              </li>
            ))}
          </ol>
        </Card>
      ) : null}
    </OrganizationLayout>
  );
}
