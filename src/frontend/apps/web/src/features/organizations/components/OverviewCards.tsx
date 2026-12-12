import type { OrganizationOverviewResponse, OrganizationSecurityPolicyResponse, SecurityAdministratorsResponse } from "@enterpriseforms/api-client";
import { Badge, KeyValueList, LinkButton, Section, StatusMessage, useFormatter, type KeyValueItem } from "@enterpriseforms/ui";
import { Link } from "@tanstack/react-router";
import type { ReactNode } from "react";
import { has, lookup, useText, type OrganizationsText } from "../i18n";

/**
 * Why a card is unavailable. A `server` reason is the server's English diagnostic sentence (not yet a code): it is shown under
 * a localized explanation and marked `lang="en"`, never presented as interface text of another language.
 */
export type UnavailableReason = { text: string; source: "client" | "server" } | null | undefined;

/**
 * One overview group (G1, G0 row 3): a `Section` on the open frame with its "Open ..." link among the section actions, and either its
 * content or its unavailable notice. Data is read when the page opens and again on a page reload. The heading keeps its stable id
 * (`overview-<id>-heading`) and the section is still the region named by it.
 */
export function OverviewCard({ id, title, to, openLabel, unavailableReason, children }: { id: string; title: string; to?: string | undefined; openLabel?: string | undefined; unavailableReason?: UnavailableReason; children: ReactNode }) {
  const t = useText();
  return (
    <Section
      id={`overview-${id}`}
      title={title}
      actions={
        to ? (
          <LinkButton as={Link} to={to} variant="ghost" size="sm">
            {openLabel ?? t("organizations.overview.open", { title })}
          </LinkButton>
        ) : undefined
      }
    >
      {unavailableReason ? (
        <StatusMessage tone="warning" title={t("organizations.overview.unavailable.title")}>
          {unavailableReason.source === "client" ? (
            t("organizations.overview.unavailable.body", { reason: unavailableReason.text })
          ) : (
            <>
              {t("organizations.overview.unavailable.generic")}
              <span className="mt-1 block text-help" lang="en" dir="ltr">
                {unavailableReason.text}
              </span>
            </>
          )}
        </StatusMessage>
      ) : (
        children
      )}
    </Section>
  );
}

/** Key-value pairs of one overview group: label-style terms over body-copy details, up to three columns from 640px. */
function Values({ items }: { items: KeyValueItem[] }) {
  return <KeyValueList items={items} columns={3} />;
}

/** An unavailable part by its `unavailableReasonCode` (catalog sentence); a missing or unknown code keeps the server's English reason, marked. */
const serverReason = (status: { available: boolean; unavailableReason?: string | null | undefined; unavailableReasonCode?: string | null | undefined }): UnavailableReason => {
  if (status.available) {
    return null;
  }
  const known = status.unavailableReasonCode ? overviewCodeText(status.unavailableReasonCode) : undefined;
  return known !== undefined ? { text: known, source: "client" } : { text: status.unavailableReason ?? "", source: "server" };
};

/** Organization overview statement codes (`organizations.overview.code.<CODE>`); undefined for a code the client does not know. */
function overviewCodeText(code: string): string | undefined {
  const key = `organizations.overview.code.${code}`;
  return has(key) ? lookup(key) : undefined;
}

/** A server code rendered from the catalog; an unknown code is shown as the code itself (never a key path). */
function codeText(prefix: string, code: string): string {
  const key = `${prefix}.${code}`;
  return has(key) ? (lookup(key) ?? code) : code;
}

/** Classification codes (`Public`, `Internal`, `Confidential`, `Restricted`) in the rendered language. */
export function classificationText(code: string | null | undefined): string {
  return code ? codeText("organizations.common.classification", code) : "";
}

function countOrUnavailable(t: OrganizationsText, format: (value: number) => string, value: number | string | null | undefined): string {
  return value === null || value === undefined ? t("organizations.overview.unavailableValue") : format(Number(value));
}

/** Organization, members, teams and authentication cards from the overview aggregate (one query for the aggregate). */
export function OverviewAggregateCards({ overview }: { overview: OrganizationOverviewResponse }) {
  const t = useText();
  const formatter = useFormatter();
  const number = (value: number) => formatter.number(value);
  const o = overview.organization;
  const m = overview.members;
  const teams = overview.teams;
  const a = overview.authentication;
  const explanationKey = `organizations.overview.authentication.explanation.${a.authenticationRequirementName}.${a.authenticationRolloutStatus}`;
  return (
    <>
      <OverviewCard id="organization" title={t("organizations.overview.organization.title")} to={overview.canManageConfiguration ? "/app/organization/branding" : undefined} openLabel={t("organizations.overview.organization.open")} unavailableReason={serverReason(o.status)}>
        <Values
          items={[
            { term: t("organizations.overview.organization.displayName"), detail: <bdi dir="auto">{o.organizationDisplayName ?? ""}</bdi> },
            { term: t("organizations.overview.organization.logo"), detail: o.hasLogo ? t("organizations.overview.organization.logoSet") : t("organizations.overview.organization.logoNotSet") },
            { term: t("organizations.overview.organization.brandingRevision"), detail: o.brandingRevision === null || o.brandingRevision === undefined ? "—" : String(o.brandingRevision) },
          ]}
        />
      </OverviewCard>
      <OverviewCard id="members" title={t("organizations.overview.members.title")} to="/app/organization/users" openLabel={t("organizations.overview.members.open")} unavailableReason={serverReason(m.status)}>
        <Values
          items={[
            { term: t("organizations.overview.members.peopleSeen"), detail: countOrUnavailable(t, number, m.projectedMemberCount) },
            { term: t("organizations.overview.members.securityAdministrators"), detail: countOrUnavailable(t, number, m.securityAdministratorCount) },
          ]}
        />
        {/* The member-count source by its code (`memberCountSourceCode`); a missing or unknown code shows the server's English sentence, marked. */}
        <p className="m-0 text-help text-muted">{m.memberCountSourceCode && overviewCodeText(m.memberCountSourceCode) !== undefined ? t("organizations.overview.members.sourceFrame", { source: overviewCodeText(m.memberCountSourceCode)! }) : <span lang="en">{m.memberCountSource}</span>}</p>
      </OverviewCard>
      <OverviewCard id="teams" title={t("organizations.overview.teams.title")} to="/app/organization/teams" openLabel={t("organizations.overview.teams.open")} unavailableReason={serverReason(teams.status)}>
        <Values items={[{ term: t("organizations.overview.teams.active"), detail: countOrUnavailable(t, number, teams.teamCount) }]} />
      </OverviewCard>
      <OverviewCard id="authentication" title={t("organizations.overview.authentication.title")}>
        <div className="flex flex-wrap gap-2">
          <Badge tone="neutral">{codeText("organizations.overview.authentication.requirement", a.authenticationRequirementName)}</Badge>
          <Badge tone="warning">{codeText("organizations.overview.authentication.status", a.authenticationRolloutStatus)}</Badge>
        </div>
        {/* The explanation by its code (`statusExplanationCode`), else by the requirement and rollout codes; otherwise the server's English sentence, marked. */}
        {a.statusExplanationCode && overviewCodeText(a.statusExplanationCode) !== undefined ? (
          <p className="m-0 text-help text-muted">{overviewCodeText(a.statusExplanationCode)}</p>
        ) : has(explanationKey) ? (
          <p className="m-0 text-help text-muted">{lookup(explanationKey)}</p>
        ) : (
          <p className="m-0 text-help text-muted" lang="en" dir="ltr">
            {a.statusExplanation}
          </p>
        )}
      </OverviewCard>
    </>
  );
}

/** Data-protection floor summary (its own query, its own refresh). */
export function DataProtectionOverviewCard({ policy, unavailableReason }: { policy: OrganizationSecurityPolicyResponse | undefined; unavailableReason?: string | null | undefined }) {
  const t = useText();
  return (
    <OverviewCard id="data-protection" title={t("organizations.overview.dataProtection.title")} to="/app/organization/data-protection" openLabel={t("organizations.overview.dataProtection.open")} unavailableReason={unavailableReason ? { text: unavailableReason, source: "client" } : null}>
      {policy ? (
        <>
          <div className="flex flex-wrap gap-2">
            <Badge tone={policy.isUnreviewedDefault ? "warning" : "success"}>{policy.isUnreviewedDefault ? t("organizations.overview.dataProtection.unreviewed") : t("organizations.overview.dataProtection.reviewed")}</Badge>
            <Badge tone="neutral">{t("organizations.overview.dataProtection.revision", { revision: String(policy.securityPolicyRevision) })}</Badge>
          </div>
          <Values
            items={[
              { term: t("organizations.overview.dataProtection.minimum"), detail: classificationText(policy.minimumFieldClassification) },
              { term: t("organizations.overview.dataProtection.plaintext"), detail: policy.plaintextInternalFieldsPermitted ? t("organizations.overview.dataProtection.permitted") : t("organizations.overview.dataProtection.notPermitted") },
            ]}
          />
        </>
      ) : null}
    </OverviewCard>
  );
}

/** Security Administrators count (the roster query, its own refresh). */
export function SecurityAdministratorsOverviewCard({ roster, unavailableReason }: { roster: SecurityAdministratorsResponse | undefined; unavailableReason?: string | null | undefined }) {
  const t = useText();
  const formatter = useFormatter();
  return (
    <OverviewCard id="security-administrators" title={t("organizations.overview.securityAdministrators.title")} to="/app/organization/security-administrators" openLabel={t("organizations.overview.securityAdministrators.open")} unavailableReason={unavailableReason ? { text: unavailableReason, source: "client" } : null}>
      {roster ? (
        <>
          <Values items={[{ term: t("organizations.overview.securityAdministrators.appointed"), detail: formatter.number(roster.administrators.length) }]} />
          {roster.administrators.length === 0 ? <StatusMessage tone="warning" title={t("organizations.overview.securityAdministrators.noneTitle")}>{t("organizations.overview.securityAdministrators.noneBody")}</StatusMessage> : null}
          <p className="m-0 text-help text-muted">{roster.canManage ? t("organizations.overview.securityAdministrators.canManage") : t("organizations.overview.securityAdministrators.cannotManage")}</p>
        </>
      ) : null}
    </OverviewCard>
  );
}
