import { Badge, Button, Card, DataTable, DescriptionList, EmptyState, LoadingBlock, Pager, Select, TextInput, useDebouncedValue, type DataTableColumn } from "@enterpriseforms/ui";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";
import { consoleApi, type DirectoryItem } from "../api/client";
import { formatList, formatNumber, identitySummary, type StateTone as StatusTone } from "../app/format";
import { stateNode } from "../app/labels";
import { navigate, onboardingPath, organizationPath } from "../app/router";
import { useConsoleSession } from "../app/session";
import { useText } from "../i18n";
import { PAGE_SIZE, useNarrowViewport } from "./ApprovalsPage";
import { ErrorStatus } from "./DecisionParts";
import { OrganizationLanguagesCard } from "./OrganizationLanguagesCard";

/** The directory filters (values are the Authority's filter codes). */
export const ORGANIZATION_FILTERS = ["all", "needs_owners"] as const;

const lifecycleTone = (lifecycle: string): StatusTone => (lifecycle === "Active" ? "success" : lifecycle === "Activating" ? "info" : "danger");

/** Owner coverage in words: the warning and the advisory never rely on colour alone. */
export function OwnerCoverage({ item }: { item: DirectoryItem }) {
  const t = useText();
  const owners = Number(item.enabledOwnerCount);
  return (
    <div>
      <p>{formatNumber(owners)}</p>
      {item.needsOwners ? <Badge tone="danger">{t("console.organizations.fewerThanTwoOwners")}</Badge> : owners === 2 ? <span className="text-help text-muted">{t("console.organizations.twoOwnersAdvice")}</span> : null}
    </div>
  );
}

function OrganizationCard({ o }: { o: DirectoryItem }) {
  const t = useText();
  return (
    <li>
      <Card as="article" aria-label={o.organizationDisplayName}>
        <div className="flex flex-wrap items-start justify-between gap-2">
          <p className="min-w-0 break-words font-semibold">{o.organizationDisplayName}</p>
          <Badge tone={lifecycleTone(o.lifecycle)}>{stateNode(o.lifecycle)}</Badge>
        </div>
        <dl className="grid grid-cols-[fit-content(50%)_minmax(0,1fr)] gap-x-4 gap-y-1 text-sm">
          <dt className="break-words text-muted">{t("console.organizations.enabledOwners")}</dt>
          <dd>
            <OwnerCoverage item={o} />
          </dd>
          <dt className="break-words text-muted">{t("console.organizations.securityAdministrators")}</dt>
          <dd>{formatNumber(o.securityAdministratorCount)}</dd>
          <dt className="break-words text-muted">{t("console.organizations.members")}</dt>
          <dd>{formatNumber(o.memberCount)}</dd>
        </dl>
        <Button variant="secondary" size="sm" className="self-start" aria-label={t("console.common.detailsFor", { name: o.organizationDisplayName })} onClick={() => navigate(organizationPath(o.organizationId))}>
          {t("console.common.details")}
        </Button>
      </Card>
    </li>
  );
}

/** PG-072 Organizations: the platform directory. Metadata and owner identities only. */
export function OrganizationsPage() {
  const t = useText();
  const { touch, handleError } = useConsoleSession();
  const initial = new URLSearchParams(window.location.search);
  const [search, setSearch] = useState(initial.get("q") ?? "");
  const [filter, setFilter] = useState<string>((ORGANIZATION_FILTERS as readonly string[]).includes(initial.get("filter") ?? "") ? initial.get("filter")! : "all");
  const [cursors, setCursors] = useState<Array<string | undefined>>([undefined]);
  const q = useDebouncedValue(search.trim());
  const headingRef = useRef<HTMLHeadingElement>(null);
  const narrow = useNarrowViewport();

  useEffect(() => headingRef.current?.focus(), []);
  useEffect(() => {
    const params = new URLSearchParams();
    if (q) params.set("q", q);
    if (filter !== "all") params.set("filter", filter);
    window.history.replaceState(null, "", window.location.pathname + (params.size ? `?${params.toString()}` : ""));
    setCursors([undefined]);
  }, [q, filter]);

  const cursor = cursors[cursors.length - 1];
  const directory = useQuery({
    queryKey: ["organizations", q, filter, cursor ?? ""],
    queryFn: () => consoleApi.organizations({ q, filter, cursor, limit: PAGE_SIZE }),
    placeholderData: keepPreviousData,
  });

  useEffect(() => {
    if (directory.isSuccess && !directory.isPlaceholderData) {
      touch();
    }
  }, [directory.isSuccess, directory.isPlaceholderData, directory.dataUpdatedAt, touch]);
  useEffect(() => {
    if (directory.isError) {
      handleError(directory.error);
    }
  }, [directory.isError, directory.error, handleError]);

  const columns: Array<DataTableColumn<DirectoryItem>> = [
    { key: "name", header: t("console.common.organization"), isRowHeader: true, render: (o) => o.organizationDisplayName },
    { key: "lifecycle", header: t("console.organizations.lifecycle"), render: (o) => <Badge tone={lifecycleTone(o.lifecycle)}>{stateNode(o.lifecycle)}</Badge> },
    { key: "owners", header: t("console.organizations.enabledOwners"), render: (o) => <OwnerCoverage item={o} /> },
    { key: "admins", header: t("console.organizations.securityAdministrators"), render: (o) => formatNumber(o.securityAdministratorCount) },
    { key: "members", header: t("console.organizations.members"), render: (o) => formatNumber(o.memberCount) },
    {
      key: "actions",
      header: t("console.common.actions"),
      isActions: true,
      render: (o) => (
        <Button variant="secondary" size="sm" aria-label={t("console.common.detailsFor", { name: o.organizationDisplayName })} onClick={() => navigate(organizationPath(o.organizationId))}>
          {t("console.common.details")}
        </Button>
      ),
    },
  ];

  const page = directory.data;
  const total = page ? Number(page.totalCount) : 0;
  const pageStart = (cursors.length - 1) * PAGE_SIZE + 1;
  return (
    <div className="flex flex-col gap-4">
      <div>
        <h1 ref={headingRef} tabIndex={-1} className="text-2xl font-semibold">
          {t("console.organizations.heading")}
        </h1>
        <p className="mt-1 text-sm text-muted">{t("console.organizations.metadataOnly")}</p>
      </div>
      <div className="grid gap-3 rounded-panel border border-line bg-surface p-4 sm:grid-cols-[minmax(0,2fr)_minmax(0,1fr)]">
        <TextInput label={t("console.common.search")} type="search" value={search} onChange={(event) => setSearch(event.target.value)} placeholder={t("console.common.organizationName")} maxLength={200} autoComplete="off" />
        <Select label={t("console.organizations.show")} value={filter} onValueChange={setFilter} options={ORGANIZATION_FILTERS.map((value) => ({ value, label: value === "all" ? t("console.organizations.filter.all") : t("console.organizations.filter.needsOwners") }))} />
      </div>
      {directory.isError ? (
        <ErrorStatus
          error={directory.error}
          action={(view) =>
            view.retryable || view.reload ? (
              <Button variant="secondary" size="sm" onClick={() => void directory.refetch()}>
                {t("console.common.tryAgain")}
              </Button>
            ) : undefined
          }
        />
      ) : null}
      {directory.isLoading ? <LoadingBlock label={t("console.organizations.loading")} /> : null}
      {page ? (
        <div className="flex flex-col gap-3" aria-busy={directory.isFetching}>
          {page.items.length === 0 ? (
            <EmptyState title={t("console.organizations.empty.title")}>{t("console.organizations.empty.hint")}</EmptyState>
          ) : narrow ? (
            <ul aria-label={t("console.organizations.heading")} className="flex list-none flex-col gap-3 p-0">
              {page.items.map((o) => (
                <OrganizationCard key={o.organizationId} o={o} />
              ))}
            </ul>
          ) : (
            <DataTable caption={t("console.organizations.heading")} columns={columns} rows={page.items} rowKey={(o) => o.organizationId} />
          )}
          <Pager
            label={t("console.organizations.pagerLabel")}
            noun={t("console.organizations.pagerNoun")}
            pageStart={page.items.length === 0 ? 0 : pageStart}
            itemCount={page.items.length}
            totalCount={total}
            pageSize={PAGE_SIZE}
            hasPrevious={cursors.length > 1}
            hasNext={Boolean(page.nextCursor)}
            busy={directory.isFetching}
            onPrevious={() => setCursors((c) => c.slice(0, -1))}
            onNext={() => setCursors((c) => (page.nextCursor ? [...c, page.nextCursor] : c))}
          />
        </div>
      ) : null}
    </div>
  );
}

/** PG-072 details. The Authority audits each view, so the page reads once per visit and again only on an explicit refresh. */
export function OrganizationDetailPage({ organizationId }: { organizationId: string }) {
  const t = useText();
  const { touch, handleError } = useConsoleSession();
  const detail = useQuery({ queryKey: ["organization", organizationId], queryFn: () => consoleApi.organization(organizationId), staleTime: Infinity, gcTime: 0 });
  const headingRef = useRef<HTMLHeadingElement>(null);
  useEffect(() => headingRef.current?.focus(), []);
  useEffect(() => {
    if (detail.isSuccess) {
      touch();
    }
  }, [detail.isSuccess, detail.dataUpdatedAt, touch]);
  useEffect(() => {
    if (detail.isError) {
      handleError(detail.error);
    }
  }, [detail.isError, detail.error, handleError]);

  const data = detail.data;
  const summary = data?.summary;
  return (
    <div className="flex flex-col gap-4">
      <div>
        <Button variant="ghost" size="sm" onClick={() => navigate("/platform/organizations")}>
          {t("console.organizations.back")}
        </Button>
        <h1 ref={headingRef} tabIndex={-1} className="mt-1 text-2xl font-semibold">
          {summary ? summary.organizationDisplayName : t("console.common.organization")}
        </h1>
        <p className="mt-1 text-sm text-muted">{t("console.organizations.metadataOnly")}</p>
      </div>
      {detail.isLoading ? <LoadingBlock label={t("console.common.loadingOrganization")} /> : null}
      {detail.isError ? (
        <ErrorStatus
          error={detail.error}
          action={(view) =>
            view.retryable || view.reload ? (
              <Button variant="secondary" size="sm" onClick={() => void detail.refetch()}>
                {t("console.organizations.reload")}
              </Button>
            ) : undefined
          }
        />
      ) : null}
      {data && summary ? (
        <>
          <div className="grid gap-4 lg:grid-cols-2">
            <Card
              title={t("console.organizations.summary")}
              actions={
                <Button variant="secondary" size="sm" busy={detail.isFetching} onClick={() => void detail.refetch()}>
                  {t("console.common.refresh")}
                </Button>
              }
            >
              <DescriptionList
                items={[
                  { term: t("console.organizations.lifecycle"), detail: <Badge tone={lifecycleTone(summary.lifecycle)}>{stateNode(summary.lifecycle)}</Badge> },
                  { term: t("console.organizations.enabledOwners"), detail: <OwnerCoverage item={summary} /> },
                  { term: t("console.organizations.securityAdministrators"), detail: formatNumber(summary.securityAdministratorCount) },
                  { term: t("console.organizations.members"), detail: formatNumber(summary.memberCount) },
                  { term: t("console.organizations.organizationId"), detail: <code className="break-all text-help">{summary.organizationId}</code> },
                ]}
              />
              {summary.needsOwners ? <p className="text-help text-muted">{t("console.organizations.recoveryNotAvailable")}</p> : null}
            </Card>
            <Card title={t("console.organizations.provenance")}>
              {summary.onboardingRequestId ? (
                <>
                  <p className="text-sm">
                    {data.onboardingApprovedBy.length > 0
                      ? t("console.organizations.createdThroughOnboardingApprovedBy", { approvers: formatList(data.onboardingApprovedBy) })
                      : t("console.organizations.createdThroughOnboarding")}
                  </p>
                  <Button variant="secondary" size="sm" className="self-start" onClick={() => navigate(onboardingPath(summary.onboardingRequestId!))}>
                    {t("console.organizations.viewOnboardingRequest")}
                  </Button>
                </>
              ) : (
                <p className="text-sm">{t("console.organizations.createdByFixture")}</p>
              )}
            </Card>
          </div>
          <Card title={t("console.common.owners")}>
            {data.owners.length === 0 ? (
              <p className="text-sm text-muted">{t("console.common.noOwners")}</p>
            ) : (
              <ul aria-label={t("console.common.owners")} className="flex list-none flex-col gap-2 p-0">
                {data.owners.map((owner) => {
                  const identity = identitySummary(owner);
                  return (
                    <li key={owner.authorityUserId} className="flex flex-wrap items-center justify-between gap-2 rounded-control border border-line p-3">
                      <div className="min-w-0">
                        <p className="break-words font-medium">{identity.subject}</p>
                        <p className="break-words text-help text-muted">{identity.issuer}</p>
                      </div>
                      <Badge tone={owner.enabled ? "success" : "neutral"}>{owner.enabled ? t("console.common.enabled") : t("console.common.disabled")}</Badge>
                    </li>
                  );
                })}
              </ul>
            )}
          </Card>
          <OrganizationLanguagesCard organizationId={organizationId} />
          <details className="rounded-panel border border-line bg-surface p-4">
            <summary className="cursor-pointer text-sm font-medium">{t("console.common.technicalDetails")}</summary>
            <div className="mt-3">
              <DescriptionList
                items={[
                  { term: t("console.common.authorizationRevision"), detail: String(data.authorizationRevision) },
                  { term: t("console.common.projectionAppliedRevision"), detail: String(data.projectionAppliedRevision) },
                ]}
              />
            </div>
          </details>
        </>
      ) : null}
    </div>
  );
}
