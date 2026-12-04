import { useApi } from "@enterpriseforms/app-runtime";
import type { SecurityOverviewSection, SecurityOverviewSectionResponse } from "@enterpriseforms/api-client";
import { ActionIcons, Badge, Button, Card, DescriptionList, EmptyState, KpiTile, LoadingBlock, getActiveFormatter } from "@enterpriseforms/ui";
import { useQuery, type UseQueryResult } from "@tanstack/react-query";
import type { ReactNode } from "react";
import { ErrorPanel } from "../../support";
import { commandKindLabel, commandStateLabel, formatAge, gateStateOf, streamLabel, widgetFailure } from "./securityHomeModel";
import { CommandsListStatement, Statement } from "./Statement";
import { useText } from "../i18n";

/*
 * The Authority overview widgets (C8 M4-4, AC-8.4) shared by Security Home (PG-052) and, since Phase C16, the Authority consistency
 * and trust health page (PG-057) and the job and queue operations page (PG-059). Each widget is authorized and refreshed on its own.
 */

export function useSection(section: SecurityOverviewSection) {
  const api = useApi();
  return useQuery({
    queryKey: ["security", "overview", section],
    queryFn: ({ signal }) => api.security.overview(section, signal).then((r) => r.result),
    staleTime: 0,
  });
}

/** `section` is the section's name in running text (lower case in English), as the catalog's `…sectionName` entries give it. */
export function RefreshButton({ section, query }: { section: string; query: Pick<UseQueryResult, "isFetching" | "refetch"> }) {
  const t = useText();
  return (
    <Button variant="secondary" size="sm" icon={ActionIcons.refresh} disabled={query.isFetching} aria-label={t("securityOperations.home.refreshSection", { section })} onClick={() => void query.refetch()}>
      {t("securityOperations.common.refresh")}
    </Button>
  );
}

/** Loading, refusal and failure states shared by the four Authority-backed sections. */
export function SectionWidget({ title, section, query, children }: { title: string; section: string; query: UseQueryResult<SecurityOverviewSectionResponse>; children: (data: SecurityOverviewSectionResponse) => ReactNode }) {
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

export function GateWidget() {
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

export function CommandsWidget() {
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

export function ArchiveWidget() {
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
