import { useApi, useSession } from "@enterpriseforms/app-runtime";
import type { SecurityOverviewSection, SecurityOverviewSectionResponse } from "@enterpriseforms/api-client";
import { ActionIcons, Badge, Button, Card, DescriptionList, EmptyState, KpiTile, LoadingBlock, PageHeader, StatusMessage, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery, type UseQueryResult } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import type { ReactNode } from "react";
import { ErrorPanel } from "../../support";
import {
  approvalTotals,
  attestationBadge,
  commandKindLabel,
  commandStateLabel,
  completeWhenAttestedDetail,
  coverageStateOf,
  formatAge,
  gateStateOf,
  streamLabel,
  widgetFailure,
} from "../components/securityHomeModel";
import { FormName } from "../i18n/formName";
import { CommandsListStatement, Statement } from "../components/Statement";
import { lookup, useText } from "../i18n";

/**
 * Security Home (PG-052, C8 M4-4; AC-8.4, AC-8.5). Six widgets, each authorized by the server on its own and refreshed on its own
 * (PB-07); none depends on another and no permission is cached here.
 * <ul>
 *   <li>Gate, commands, archive and coverage come from the Authorization Authority's committed state under its Effective-edge rule,
 *   so they work while the organization gate is closed. Gate, commands and coverage are for Security Administrators; archive also
 *   for Security Auditors (D8-70). A refusal is shown as "not available to your role".</li>
 *   <li>Search approvals and incidents keep their existing live permission check (OD-6). Without that capability, or when the check
 *   cannot run, they show an unavailable state and request nothing.</li>
 * </ul>
 * Counts, codes, kinds, revisions and times only. Nothing on this page is independently verified evidence or a compliance result.
 */
export function SecurityHomePage() {
  useFormatter();
  const t = useText();
  return (
    <>
      <PageHeader title={t("securityOperations.home.title")} lead={t("securityOperations.home.lead")} />
      <div className="flex flex-col gap-4">
        <StatusMessage tone="info" title={t("securityOperations.home.whatTitle")}>
          {t("securityOperations.home.overviewStatement")} {t("securityOperations.home.sectionsAuthorized")}
        </StatusMessage>
        <div className="grid grid-cols-1 gap-4 lg:grid-cols-2">
          <GateWidget />
          <ArchiveWidget />
        </div>
        <CommandsWidget />
        <CoverageWidget />
        <div className="grid grid-cols-1 gap-4 lg:grid-cols-2">
          <SearchApprovalsWidget />
          <IncidentsWidget />
        </div>
      </div>
    </>
  );
}

function useSection(section: SecurityOverviewSection) {
  const api = useApi();
  return useQuery({
    queryKey: ["security", "overview", section],
    queryFn: ({ signal }) => api.security.overview(section, signal).then((r) => r.result),
    staleTime: 0,
  });
}

/** `section` is the section's name in running text (lower case in English), as the catalog's `…sectionName` entries give it. */
function RefreshButton({ section, query }: { section: string; query: Pick<UseQueryResult, "isFetching" | "refetch"> }) {
  const t = useText();
  return (
    <Button variant="secondary" size="sm" icon={ActionIcons.refresh} disabled={query.isFetching} aria-label={t("securityOperations.home.refreshSection", { section })} onClick={() => void query.refetch()}>
      {t("securityOperations.common.refresh")}
    </Button>
  );
}

/** Loading, refusal and failure states shared by the four Authority-backed sections. */
function SectionWidget({ title, section, query, children }: { title: string; section: string; query: UseQueryResult<SecurityOverviewSectionResponse>; children: (data: SecurityOverviewSectionResponse) => ReactNode }) {
  const t = useText();
  const failure = query.isError ? widgetFailure(query.error) : null;
  return (
    <Card title={title} actions={<RefreshButton section={section} query={query} />} aria-busy={query.isFetching || undefined}>
      {query.isPending ? (
        <LoadingBlock label={t("securityOperations.home.loadingSection", { section })} />
      ) : failure === "forbidden" ? (
        <p className="text-sm text-muted">{t("securityOperations.home.notAvailableToRole")}</p>
      ) : query.isError ? (
        <ErrorPanel error={query.error} onRetry={() => void query.refetch()} />
      ) : (
        <div className="flex flex-col gap-3">
          {children(query.data)}
          <p className="text-xs text-muted">{t("securityOperations.common.asOf", { time: getActiveFormatter().instant(query.data.computedOn) })}</p>
        </div>
      )}
    </Card>
  );
}

function GateWidget() {
  const t = useText();
  const query = useSection("gate");
  return (
    <SectionWidget title={t("securityOperations.gate.title")} section={t("securityOperations.gate.sectionName")} query={query}>
      {(data) => {
        const gate = data.gate!;
        const state = gateStateOf(gate.gateState);
        return (
          <>
            <div className="flex flex-wrap items-center gap-2">
              <Badge tone={state.tone}>{state.label}</Badge>
              {gate.integrityQuarantined ? <Badge tone="danger">{t("securityOperations.gate.integrityQuarantine")}</Badge> : null}
            </div>
            <p className="text-sm">{state.explanation}</p>
            <DescriptionList
              items={[
                { term: t("securityOperations.gate.authorizationRevision"), detail: String(gate.authorizationRevision) },
                { term: t("securityOperations.gate.appliedRevision"), detail: String(gate.projectionAppliedRevision) },
                { term: t("securityOperations.gate.contentIntegrityRevision"), detail: String(gate.contentIntegrityRevision) },
              ]}
            />
          </>
        );
      }}
    </SectionWidget>
  );
}

function CommandsWidget() {
  const t = useText();
  const query = useSection("commands");
  return (
    <SectionWidget title={t("securityOperations.commands.title")} section={t("securityOperations.commands.sectionName")} query={query}>
      {(data) => {
        const commands = data.commands!;
        return (
          <>
            <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
              {commands.stateCounts.map((s) => (
                <KpiTile key={s.commandState} label={commandStateLabel(s.commandState)} value={getActiveFormatter().number(s.commandCount)} />
              ))}
            </div>
            <p className="text-sm">{t("securityOperations.commands.oldestUnresolved", { age: commands.oldestUnresolvedCreatedOn ? t("securityOperations.commands.ageOld", { age: formatAge(commands.oldestUnresolvedAgeSeconds) }) : t("securityOperations.common.none") })}</p>
            {commands.commands.length === 0 ? (
              <EmptyState title={t("securityOperations.commands.empty")} />
            ) : (
              <div className="overflow-x-auto">
                <table className="w-full text-left text-sm">
                  <caption className="sr-only">{t("securityOperations.commands.caption", { limit: getActiveFormatter().number(commands.listLimit) })}</caption>
                  <thead>
                    <tr className="border-b border-input">
                      <th scope="col" className="py-2 pr-3 font-semibold">{t("securityOperations.commands.kind")}</th>
                      <th scope="col" className="py-2 pr-3 font-semibold">{t("securityOperations.commands.state")}</th>
                      <th scope="col" className="py-2 pr-3 font-semibold">{t("securityOperations.commands.revision")}</th>
                      <th scope="col" className="py-2 pr-3 font-semibold">{t("securityOperations.commands.created")}</th>
                      <th scope="col" className="py-2 font-semibold">{t("securityOperations.commands.age")}</th>
                    </tr>
                  </thead>
                  <tbody>
                    {commands.commands.map((c, index) => (
                      <tr key={`${c.createdOn}-${index}`} className="border-b border-input last:border-0">
                        <td className="py-2 pr-3">{commandKindLabel(c.commandKind)}</td>
                        <td className="py-2 pr-3">{commandStateLabel(c.commandState)}</td>
                        <td className="py-2 pr-3">{c.committedAuthorizationRevision === null || c.committedAuthorizationRevision === undefined ? "—" : String(c.committedAuthorizationRevision)}</td>
                        <td className="py-2 pr-3">{getActiveFormatter().instant(c.createdOn)}</td>
                        <td className="py-2">{formatAge(c.ageSeconds)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
            <p className="text-xs text-muted"><CommandsListStatement code={commands.listStatementCode} parameters={commands.listStatementParameters} listLimit={commands.listLimit} fallback={commands.listStatement} /></p>
          </>
        );
      }}
    </SectionWidget>
  );
}

function ArchiveWidget() {
  const t = useText();
  const query = useSection("archive");
  return (
    <SectionWidget title={t("securityOperations.archive.title")} section={t("securityOperations.archive.sectionName")} query={query}>
      {(data) => {
        const archive = data.archive!;
        return (
          <>
            <ul className="flex flex-col gap-3">
              {archive.streams.map((s) => (
                <li key={s.streamName} className="flex flex-col gap-1">
                  <div className="flex flex-wrap items-center gap-2">
                    <span className="font-semibold">{streamLabel(s.streamName)}</span>
                    {Number(s.verificationFailedCount) > 0 ? <Badge tone="danger">{t("securityOperations.archive.verificationFailed", { count: Number(s.verificationFailedCount) })}</Badge> : null}
                    {Number(s.pendingCount) > 0 ? <Badge tone="warning">{t("securityOperations.archive.pending", { count: Number(s.pendingCount) })}</Badge> : <Badge tone="neutral">{t("securityOperations.archive.nonePending")}</Badge>}
                  </div>
                  <p className="text-sm text-muted">
                    {t("securityOperations.archive.anchoredSummary", { count: Number(s.anchoredCount), lastAnchored: s.lastAnchoredOn ? getActiveFormatter().instant(s.lastAnchoredOn) : t("securityOperations.common.never") })}
                    {s.oldestPendingCreatedOn ? t("securityOperations.archive.oldestPending", { age: formatAge(s.oldestPendingAgeSeconds) }) : ""}
                  </p>
                </li>
              ))}
            </ul>
            <p className="text-xs text-muted"><Statement code={archive.archiveStatementCode} fallback={archive.archiveStatement} /></p>
          </>
        );
      }}
    </SectionWidget>
  );
}

function CoverageWidget() {
  const t = useText();
  const query = useSection("coverage");
  return (
    <SectionWidget title={t("securityOperations.coverage.title")} section={t("securityOperations.coverage.sectionName")} query={query}>
      {(data) => {
        const coverage = data.coverage!;
        const n = (value: number | string) => getActiveFormatter().number(value);
        return (
          <>
            <div className="grid grid-cols-2 gap-3 md:grid-cols-4">
              <KpiTile label={t("securityOperations.coverage.decisions")} value={getActiveFormatter().number(coverage.decisionCount)} />
              <KpiTile label={t("securityOperations.coverage.completeWhenAttested")} value={getActiveFormatter().number(coverage.attestedCompleteDecisionCount)} detail={completeWhenAttestedDetail(coverage.decisions)} />
              <KpiTile label={t("securityOperations.coverage.noAttestation")} value={getActiveFormatter().number(coverage.missingDecisionCount)} />
              <KpiTile label={t("securityOperations.coverage.possiblyStale")} value={getActiveFormatter().number(coverage.staleDecisionCount)} detail={t("securityOperations.coverage.organizationWideComparison")} />
            </div>
            <StatusMessage tone="info" title={t("securityOperations.coverage.howToReadStaleness")}>
              <Statement code={coverage.stalenessStatementCode} fallback={coverage.stalenessStatement} />
            </StatusMessage>
            {coverage.decisions.length === 0 ? (
              <EmptyState title={t("securityOperations.coverage.empty")} />
            ) : (
              <ul className="flex flex-col divide-y divide-input">
                {coverage.decisions.map((d) => {
                  const state = coverageStateOf(d.attestationState);
                  const a = d.attestation;
                  return (
                    <li key={d.securityCommandId} className="flex flex-col gap-1 py-3">
                      <div className="flex flex-wrap items-center gap-2">
                        <span className="font-semibold">{d.formDisplayName ? <FormName source={{ name: d.formDisplayName, sourceLanguage: d.formNameSourceLanguage, translations: d.formNameTranslations }} /> : t("securityOperations.coverage.unnamedForm")}</span>
                        <span className="text-sm text-muted">
                          {t("securityOperations.coverage.field")} <code>{d.fieldDefinitionId}</code> · {d.protectionDirection === "Encrypt" ? t("securityOperations.coverage.encryptionRequired") : t("securityOperations.coverage.encryptionReleased")}
                        </span>
                        <Badge tone={state.tone}>{state.label}</Badge>
                        {a ? <Badge tone={attestationBadge(a.attestationComplete).tone}>{attestationBadge(a.attestationComplete).label}</Badge> : null}
                      </div>
                      <p className="text-sm text-muted">{state.explanation}</p>
                      {a ? (
                        <details className="text-sm">
                          <summary className="cursor-pointer underline underline-offset-4">{t("securityOperations.coverage.attestationCounts")}</summary>
                          <DescriptionList
                            items={[
                              { term: t("securityOperations.coverage.attested"), detail: t("securityOperations.coverage.attestedDetail", { time: getActiveFormatter().instant(a.attestedOn), revision: String(a.auditJournalRevision) }) },
                              { term: t("securityOperations.coverage.expectedRecords"), detail: n(a.expectedRecordCount) },
                              { term: t("securityOperations.coverage.acceptedCompliant"), detail: `${n(a.acceptedRecordCount)} / ${n(a.compliantRecordCount)}` },
                              { term: t("securityOperations.coverage.pendingQuarantined"), detail: `${n(a.pendingCreationRecordCount)} / ${n(a.quarantinedRecordCount)}` },
                              { term: t("securityOperations.coverage.unverifiedNotCensused"), detail: `${n(a.unverifiedRecordCount)} / ${n(a.notYetCensusedRecordCount)}` },
                              { term: t("securityOperations.coverage.retiredRetained"), detail: `${n(a.retiredRecordCount)} / ${n(a.retainedHistoryRevisionCount)}` },
                              ...(a.attestationIncompleteReasonCode ? [{ term: t("securityOperations.coverage.incompleteBecause"), detail: <code>{a.attestationIncompleteReasonCode}</code> }] : []),
                            ]}
                          />
                        </details>
                      ) : null}
                    </li>
                  );
                })}
              </ul>
            )}
            <p className="text-xs text-muted">
              <Statement code={coverage.coverageStatementCode} fallback={coverage.coverageStatement} /> <Statement code={coverage.formNameStatementCode} fallback={coverage.formNameStatement} />
            </p>
          </>
        );
      }}
    </SectionWidget>
  );
}

/** Existing search-approval endpoint and its existing live check (OD-6). */
function SearchApprovalsWidget() {
  const t = useText();
  const session = useSession();
  const api = useApi();
  const allowed = session.hasCapability("security.administer");
  const query = useQuery({
    queryKey: ["organization", "search-approvals"],
    queryFn: ({ signal }) => api.organization.searchApprovals(signal).then((r) => r.result),
    enabled: allowed,
  });
  const totals = query.data ? approvalTotals(query.data.forms) : null;
  return (
    <Card title={t("securityOperations.approvals.title")} actions={allowed ? <RefreshButton section={t("securityOperations.approvals.sectionName")} query={query} /> : undefined}>
      {!allowed ? (
        <p className="text-sm text-muted">{t("securityOperations.home.liveCheckUnavailable")}</p>
      ) : query.isPending ? (
        <LoadingBlock label={t("securityOperations.home.loadingSection", { section: t("securityOperations.approvals.sectionName") })} />
      ) : query.isError ? (
        widgetFailure(query.error) === "forbidden" ? <p className="text-sm text-muted">{t("securityOperations.home.liveCheckUnavailable")}</p> : <ErrorPanel error={query.error} onRetry={() => void query.refetch()} />
      ) : (
        <div className="flex flex-col gap-3">
          <div className="grid grid-cols-2 gap-3">
            <KpiTile label={t("securityOperations.approvals.active")} value={getActiveFormatter().number(totals!.active)} detail={t("securityOperations.approvals.forms", { count: totals!.forms })} />
            <KpiTile label={t("securityOperations.approvals.invalidated")} value={getActiveFormatter().number(totals!.invalidated)} />
          </div>
          {!query.data.approvalOperational ? <StatusMessage tone="warning" title={t("securityOperations.approvals.notOperational")}>{approvalUnavailableText(query.data.approvalUnavailableReason)}</StatusMessage> : null}
          <Link to="/app/organization/search-approvals" className="underline underline-offset-4">
            {t("securityOperations.approvals.manage")}
          </Link>
        </div>
      )}
    </Card>
  );
}

/** Existing incident summary endpoint and its existing live check (OD-6). */
function IncidentsWidget() {
  const t = useText();
  const session = useSession();
  const api = useApi();
  const allowed = session.hasCapability("security.administer");
  const query = useQuery({
    queryKey: ["security", "incident-summary", "security-home"],
    queryFn: ({ signal }) => api.security.incidentSummary({ periodDays: 30 }, signal).then((r) => r.result),
    enabled: allowed,
  });
  const data = query.data;
  return (
    <Card title={t("securityOperations.incidentSummary.title")} actions={allowed ? <RefreshButton section={t("securityOperations.incidentSummary.sectionName")} query={query} /> : undefined}>
      {!allowed ? (
        <p className="text-sm text-muted">{t("securityOperations.home.liveCheckUnavailable")}</p>
      ) : query.isPending ? (
        <LoadingBlock label={t("securityOperations.home.loadingSection", { section: t("securityOperations.incidentSummary.sectionName") })} />
      ) : query.isError ? (
        widgetFailure(query.error) === "forbidden" ? <p className="text-sm text-muted">{t("securityOperations.home.liveCheckUnavailable")}</p> : <ErrorPanel error={query.error} onRetry={() => void query.refetch()} />
      ) : (
        <div className="flex flex-col gap-3">
          <div className="grid grid-cols-2 gap-3">
            <KpiTile label={t("securityOperations.incidentSummary.open")} value={getActiveFormatter().number(data!.openIncidentCount)} />
            <KpiTile label={t("securityOperations.incidentSummary.investigating")} value={getActiveFormatter().number(data!.investigatingIncidentCount)} />
            <KpiTile label={t("securityOperations.incidentSummary.critical")} value={getActiveFormatter().number(data!.criticalIncidentCount)} />
            <KpiTile label={t("securityOperations.incidentSummary.last30Days")} value={getActiveFormatter().number(data!.recentIncidentCount)} />
          </div>
          <p className="text-xs text-muted">{t("securityOperations.incidentSummary.note")}</p>
          <Link to="/app/security/incidents" className="underline underline-offset-4">
            {t("securityOperations.common.allIncidents")}
          </Link>
        </div>
      )}
    </Card>
  );
}

/**
 * Why new search approvals cannot be recorded. The Authority answers with a code (e.g. `PB08_STEP_UP_NOT_AVAILABLE`); a catalogued
 * code is explained in the interface language, an uncatalogued one is named, and a missing one gets the generic sentence.
 */
function approvalUnavailableText(code: string | null | undefined): string {
  if (!code) {
    return lookup("securityOperations.approvals.cannotRecord") ?? "";
  }
  return lookup(`securityOperations.approvals.unavailable.${code}`) ?? lookup("securityOperations.approvals.cannotRecordWithCode", { code }) ?? code;
}
