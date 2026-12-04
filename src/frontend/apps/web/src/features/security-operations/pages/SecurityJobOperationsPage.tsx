import { useSession } from "@enterpriseforms/app-runtime";
import { ActionIcons, Button, Card, DataTable, LoadingBlock, PageHeader, StatusMessage, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { ErrorPanel } from "../../support";
import { JOB_QUEUES, useSecurityOperationsApi, type JobQueueName } from "../api/securityOperationsApi";
import { ArchiveWidget, CommandsWidget } from "../components/OverviewWidgets";
import { formatAge, widgetFailure } from "../components/securityHomeModel";
import { lookup, useText } from "../i18n";

/**
 * PG-059 Job and queue operations (Phase C16, OD-AI-13). Read-only and count-only: per-state counts of the organization's durable
 * document-processing, export and import jobs, Authority journal archive delivery and the security-command projection backlog. Each
 * card is authorized by the server on its own (Security Administrators) and refreshes on its own. No retry, cancel or quarantine
 * action exists here: a job is never retried in a way that bypasses its feature's authorization or preconditions, and no payload,
 * file, record id or error text is shown.
 */
export function SecurityJobOperationsPage() {
  useFormatter();
  const t = useText();
  const session = useSession();
  if (!session.hasCapability("security.administer")) {
    return (
      <>
        <PageHeader title={t("securityOperations.jobs.title")} />
        <StatusMessage tone="info" title={t("securityOperations.common.noPermission")}>
          {t("securityOperations.jobs.noPermissionBody")}
        </StatusMessage>
      </>
    );
  }
  return (
    <>
      <PageHeader title={t("securityOperations.jobs.title")} lead={t("securityOperations.jobs.lead")} />
      <div className="flex flex-col gap-4">
        <StatusMessage tone="info" title={t("securityOperations.home.whatTitle")}>
          {t("securityOperations.jobs.statement")}
        </StatusMessage>
        <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
          {JOB_QUEUES.map((queue) => (
            <JobQueueWidget key={queue} queue={queue} />
          ))}
        </div>
        <ArchiveWidget />
        <CommandsWidget />
      </div>
    </>
  );
}

function JobQueueWidget({ queue }: { queue: JobQueueName }) {
  const t = useText();
  const api = useSecurityOperationsApi();
  const query = useQuery({ queryKey: ["security", "job-queue", queue], queryFn: ({ signal }) => api.jobQueue(queue, signal), staleTime: 0 });
  const title = lookup(`securityOperations.jobs.queue.${queue}`) ?? queue;
  const failure = query.isError ? widgetFailure(query.error) : null;
  return (
    <Card
      title={title}
      aria-busy={query.isFetching || undefined}
      actions={
        <Button variant="secondary" size="sm" icon={ActionIcons.refresh} disabled={query.isFetching} aria-label={t("securityOperations.home.refreshSection", { section: title })} onClick={() => void query.refetch()}>
          {t("securityOperations.common.refresh")}
        </Button>
      }
    >
      {query.isPending ? (
        <LoadingBlock label={t("securityOperations.home.loadingSection", { section: title })} />
      ) : failure === "forbidden" ? (
        <p className="text-sm text-muted">{t("securityOperations.home.notAvailableToRole")}</p>
      ) : query.isError ? (
        <ErrorPanel error={query.error} onRetry={() => void query.refetch()} />
      ) : (
        <div className="flex flex-col gap-3">
          <p className="text-sm">{t("securityOperations.jobs.total", { count: Number(query.data.totalJobCount) })}</p>
          <DataTable
            caption={t("securityOperations.jobs.caption", { queue: title })}
            rows={[...query.data.states]}
            rowKey={(row) => row.jobStateName}
            emptyMessage={t("securityOperations.jobs.empty")}
            columns={[
              { key: "state", header: t("securityOperations.jobs.stateColumn"), isRowHeader: true, render: (row) => lookup(`securityOperations.jobs.state.${row.jobStateName}`) ?? row.jobStateName },
              { key: "count", header: t("securityOperations.jobs.count"), render: (row) => getActiveFormatter().number(row.jobCount) },
              { key: "oldest", header: t("securityOperations.jobs.oldest"), render: (row) => formatAge(row.oldestAgeSeconds) },
              { key: "retried", header: t("securityOperations.jobs.retried"), render: (row) => (row.retriedJobCount === null || row.retriedJobCount === undefined ? "—" : getActiveFormatter().number(row.retriedJobCount)) },
            ]}
          />
          <p className="text-xs text-muted">{t("securityOperations.common.asOf", { time: getActiveFormatter().instant(query.data.computedOn) })}</p>
        </div>
      )}
    </Card>
  );
}
