import type { ApprovalQuery, MembershipRequestResponse, OwnerProposalResponse } from "@enterpriseforms/api-client";
import { presentError, useApi } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, LoadingBlock, OverflowMenu, Pager, Select, StatusMessage, TextInput, useDebouncedValue, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { useEffect, useState, type ReactNode } from "react";
import { ErrorPanel } from "../../support";
import { lookup, useText, type IdentityText } from "../i18n";
import { CancelRequestDialog, EditRequestDialog, RequestDetailsDialog, requestStatusLabel, requestStatusTone } from "./MembershipRequestDialogs";

/** Approval lists are paged five rows at a time on the server, newest first. */
export const APPROVAL_PAGE_SIZE = 5;

/** Short label of an owner-change code ("Make Owner"); an unknown code is shown as the code itself. */
function proposalLabel(change: string): string {
  const key = `identity.proposal.${change}`;
  return lookup(key) ?? change;
}

const RESTART_CODES = new Set(["CURSOR_INVALID", "CURSOR_SCOPE_MISMATCH"]);

const stateTone = (state: string) => (state === "Pending" ? "warning" : state === "Approved" || state === "Consumed" ? "success" : state === "Rejected" ? "danger" : "neutral");

/** Label of a proposal state code (Consumed reads as Approved); an unknown code is shown as the code itself. */
function stateLabel(state: string): string {
  const key = `identity.state.${state === "Consumed" ? "Approved" : state}`;
  return lookup(key) ?? state;
}

const PROPOSAL_STATES = ["all", "Pending", "Approved", "Rejected", "Expired"] as const;
const REQUEST_STATES = [...PROPOSAL_STATES, "Cancelled", "Replaced"] as const;

const statusOptions = (text: IdentityText, states: readonly (typeof REQUEST_STATES)[number][]) => states.map((value) => ({ value, label: text(`identity.state.${value}`) }));

const date = (value: string) => getActiveFormatter().date(value);

interface Column<T> {
  key: string;
  header: string;
  render: (row: T) => ReactNode;
  /** Grid track on wide containers. */
  width: string;
  right?: boolean;
}

/** Compact rows on wide containers, labelled cards on narrow ones (container query; the same markup, so reading order never changes). */
function ResponsiveRows<T>({ caption, rows, rowKey, columns, emptyMessage }: { caption: string; rows: T[]; rowKey: (row: T) => string; columns: Column<T>[]; emptyMessage: string }) {
  const template = columns.map((c) => c.width).join("_");
  return (
    <div className="@container w-full">
      <div role="table" aria-label={caption} className="w-full overflow-hidden text-sm @3xl:rounded-control @3xl:border @3xl:border-line">
        <div role="rowgroup" className="sr-only @3xl:not-sr-only">
          <div
            role="row"
            className={`grid gap-3 border-b border-line bg-page px-3 py-2 text-label font-semibold @3xl:[grid-template-columns:var(--cols)]`}
            style={{ "--cols": template.replaceAll("_", " ") } as React.CSSProperties}
          >
            {columns.map((c) => (
              <div key={c.key} role="columnheader" className={c.right ? "text-right" : ""}>
                {c.header}
              </div>
            ))}
          </div>
        </div>
        <div role="rowgroup" className="flex flex-col gap-3 @3xl:gap-0">
          {rows.length === 0 ? (
            <div role="row" className="px-3 py-4 text-muted">
              <div role="cell">{emptyMessage}</div>
            </div>
          ) : (
            rows.map((row) => (
              <div
                key={rowKey(row)}
                role="row"
                className="grid grid-cols-1 gap-x-3 gap-y-2 rounded-panel border border-line bg-surface p-4 @xl:grid-cols-2 @3xl:items-center @3xl:rounded-none @3xl:border-0 @3xl:border-b @3xl:px-3 @3xl:py-2 @3xl:[grid-template-columns:var(--cols)] @3xl:last:border-b-0"
                style={{ "--cols": template.replaceAll("_", " ") } as React.CSSProperties}
              >
                {columns.map((c, index) =>
                  index === 0 ? (
                    <div key={c.key} role="rowheader" className="min-w-0 font-normal @xl:col-span-2 @3xl:col-span-1">
                      {c.render(row)}
                    </div>
                  ) : (
                    <div
                      key={c.key}
                      role="cell"
                      data-label={c.header}
                      className={`min-w-0 before:mb-0.5 before:block before:text-help before:text-muted before:content-[attr(data-label)] @3xl:before:hidden ${c.right ? "@3xl:text-right" : ""}`}
                    >
                      {c.render(row)}
                    </div>
                  ),
                )}
              </div>
            ))
          )}
        </div>
      </div>
    </div>
  );
}

/** Second line of a request status: when it expires, or when and how it ended. */
function requestDetail(text: IdentityText, row: MembershipRequestResponse): string {
  switch (row.requestState) {
    case "Pending":
      return text("identity.approvals.expires", { date: date(row.expiresOn) });
    case "Replaced":
      return text("identity.approvals.detailReplaced");
    case "Cancelled":
      return text("identity.approvals.detailCancelled", { date: date(row.cancelledOn ?? row.expiresOn) });
    case "Approved":
      return text("identity.approvals.detailApproved", { date: date(row.decidedOn ?? row.expiresOn) });
    case "Rejected":
      return text("identity.approvals.detailRejected", { date: date(row.decidedOn ?? row.expiresOn) });
    default:
      return text("identity.approvals.detailExpired", { date: date(row.expiresOn) });
  }
}

/** Name with a short muted second line; the full text is the tooltip. */
function TwoLine({ primary, secondary }: { primary: string; secondary?: string | undefined }) {
  useFormatter();
  return (
    <>
      <div className="truncate font-semibold" title={primary}>
        {primary}
      </div>
      {secondary ? (
        <div className="truncate text-help text-muted" title={secondary}>
          {secondary}
        </div>
      ) : null}
    </>
  );
}

/** Filters and paging state of one list; changing a filter always returns to the first page. */
function useApprovalList() {
  const [text, setText] = useState("");
  const [status, setStatus] = useState("all");
  const [cursor, setCursor] = useState<string | undefined>(undefined);
  const settled = useDebouncedValue(text);
  const query: ApprovalQuery = {
    pageSize: APPROVAL_PAGE_SIZE,
    ...(settled.trim() ? { q: settled.trim() } : {}),
    ...(status !== "all" ? { status: status as NonNullable<ApprovalQuery["status"]> } : {}),
  };
  return {
    text,
    status,
    cursor,
    setCursor,
    query,
    filtered: text !== "" || status !== "all",
    changeText: (value: string) => (setText(value), setCursor(undefined)),
    changeStatus: (value: string) => (setStatus(value), setCursor(undefined)),
    clear: () => (setText(""), setStatus("all"), setCursor(undefined)),
  };
}

function Filters({ list, idPrefix, searchLabel, options }: { list: ReturnType<typeof useApprovalList>; idPrefix: string; searchLabel: string; options: { value: string; label: string }[] }) {
  useFormatter();
  const text = useText();
  return (
    <div className="grid items-start gap-x-3 gap-y-2 sm:grid-cols-[minmax(0,2fr)_minmax(0,1fr)_auto]">
      <TextInput
        label={searchLabel}
        placeholder={text("identity.approvals.searchPlaceholder")}
        value={list.text}
        autoComplete="off"
        name={`${idPrefix}-search`}
        onChange={(event) => list.changeText(event.target.value)}
      />
      <Select label={text("identity.common.status")} value={list.status} options={options} onValueChange={list.changeStatus} />
      {list.filtered ? (
        <div className="sm:pt-6">
          <Button size="sm" variant="ghost" onClick={list.clear}>
            {text("identity.common.clearFilters")}
          </Button>
        </div>
      ) : null}
    </div>
  );
}

/**
 * Actions of one membership request, by status: a pending request (and an owner viewing it) can be edited or cancelled; an approved or
 * replaced one shows details; a rejected, expired or cancelled one also offers "Create new request". Copy ID is always there. The
 * Authority decides every change; these are its rules mirrored for this person.
 */
function RequestActions({
  row,
  onEdit,
  onCancel,
  onDetails,
  onCreateNew,
  onCopied,
}: {
  row: MembershipRequestResponse;
  onEdit: () => void;
  onCancel: () => void;
  onDetails: () => void;
  onCreateNew: () => void;
  onCopied: () => void;
}) {
  useFormatter();
  const text = useText();
  const name = row.displayNameHint || row.subjectIdentifier;
  const item = (key: string, label: string, run: () => void) => ({
    key,
    content: (
      <button type="button" aria-label={text("identity.common.actionOn", { action: label, name })} onClick={run}>
        {label}
      </button>
    ),
  });
  const copy = item("copy", text("identity.approvals.copyId"), () => {
    void navigator.clipboard?.writeText(row.subjectIdentifier).then(onCopied);
  });
  const items =
    row.requestState === "Pending" && row.canChange
      ? [item("edit", text("identity.approvals.editRequest"), onEdit), item("cancel", text("identity.approvals.cancelRequest"), onCancel), copy]
      : row.requestState === "Rejected" || row.requestState === "Expired" || row.requestState === "Cancelled"
        ? [item("details", text("identity.approvals.viewDetails"), onDetails), item("new", text("identity.approvals.createNew"), onCreateNew), copy]
        : [item("details", text("identity.approvals.viewDetails"), onDetails), copy];
  return (
    <OverflowMenu
      label={text("identity.common.actionsFor", { name })}
      items={items}
      trigger={
        <Button size="sm" variant="secondary" aria-label={text("identity.common.actionsFor", { name })}>
          {text("identity.common.actions")} <span aria-hidden="true">&#9662;</span>
        </Button>
      }
    />
  );
}

/**
 * Owner proposals and membership requests (C8 M2) as two independent lists, each paged on the server (five rows, newest first)
 * with its own search, status filter and cursor. A proposal is approved by a different owner than the proposer and the person;
 * membership requests are decided by two operators, never from this page. Long object IDs are truncated; the tooltip and the
 * "Copy ID" action give the full value.
 */
export function ApprovalsPanel({
  onApprove,
  operational,
  onCreateNew,
  onDone,
}: {
  onApprove: (proposal: OwnerProposalResponse) => void;
  /** Whether the Authority accepts membership commands here (development step-up available). */
  operational: boolean;
  /** "Create new request" after a rejected, expired or cancelled request: opens Add user with the person pre-filled. */
  onCreateNew: (initial: { subject: string; name: string; role: string | null }) => void;
  onDone: (message: string) => void;
}) {
  useFormatter();
  const text = useText();
  const api = useApi();
  const [editing, setEditing] = useState<MembershipRequestResponse | null>(null);
  const [cancelling, setCancelling] = useState<MembershipRequestResponse | null>(null);
  const [details, setDetails] = useState<MembershipRequestResponse | null>(null);
  const [copied, setCopied] = useState(false);
  const proposals = useApprovalList();
  const requests = useApprovalList();
  const proposalQuery = useQuery({
    queryKey: ["organization", "approvals", "proposals", proposals.query, proposals.cursor],
    queryFn: ({ signal }) => api.organization.ownerProposals({ ...proposals.query, ...(proposals.cursor ? { continuationToken: proposals.cursor } : {}) }, signal).then((r) => r.result),
    placeholderData: (previous) => previous,
  });
  const requestQuery = useQuery({
    queryKey: ["organization", "approvals", "requests", requests.query, requests.cursor],
    queryFn: ({ signal }) => api.organization.membershipRequests({ ...requests.query, ...(requests.cursor ? { continuationToken: requests.cursor } : {}) }, signal).then((r) => r.result),
    placeholderData: (previous) => previous,
  });
  const proposalError = proposalQuery.error ? presentError(proposalQuery.error).code : null;
  const requestError = requestQuery.error ? presentError(requestQuery.error).code : null;
  useEffect(() => {
    if (proposalError && RESTART_CODES.has(proposalError) && proposals.cursor) {
      proposals.setCursor(undefined);
    }
  }, [proposalError, proposals]);
  useEffect(() => {
    if (requestError && RESTART_CODES.has(requestError) && requests.cursor) {
      requests.setCursor(undefined);
    }
  }, [requestError, requests]);

  const proposalData = proposalQuery.data;
  const requestData = requestQuery.data;
  return (
    <Card title={text("identity.approvals.title")}>
      <p className="m-0 text-sm text-muted">{text("identity.approvals.lead")}</p>

      <section aria-labelledby="owner-proposals-heading" className="flex flex-col gap-3">
        <h3 id="owner-proposals-heading" className="m-0 text-base font-semibold">
          {proposalData ? text("identity.approvals.headingCount", { heading: text("identity.approvals.proposalsHeading"), count: getActiveFormatter().number(Number(proposalData.totalCount)) }) : text("identity.approvals.proposalsHeading")}
        </h3>
        <Filters list={proposals} idPrefix="proposals" searchLabel={text("identity.approvals.searchProposals")} options={statusOptions(text, PROPOSAL_STATES)} />
        {proposalQuery.isPending ? <LoadingBlock label={text("identity.approvals.loadingProposals")} /> : null}
        {proposalQuery.isError ? <ErrorPanel error={proposalQuery.error} onRetry={() => void proposalQuery.refetch()} /> : null}
        {proposalData ? (
          <>
            <ResponsiveRows<OwnerProposalResponse>
              caption={text("identity.approvals.proposalsTable")}
              rows={[...proposalData.items]}
              rowKey={(row) => row.proposalId}
              emptyMessage={proposals.filtered ? text("identity.approvals.noProposalsMatch") : text("identity.approvals.noProposals")}
              columns={[
                { key: "person", header: text("identity.common.person"), width: "minmax(0,1.8fr)", render: (row) => <TwoLine primary={row.targetDisplayName} secondary={row.reason} /> },
                { key: "change", header: text("identity.approvals.colChange"), width: "minmax(0,1.2fr)", render: (row) => <span className="whitespace-nowrap">{proposalLabel(row.proposedChange)}</span> },
                {
                  key: "by",
                  header: text("identity.approvals.colProposedBy"),
                  width: "minmax(0,1.3fr)",
                  render: (row) => (
                    <div className="truncate" title={row.proposedByDisplayName}>
                      {row.proposedByDisplayName}
                    </div>
                  ),
                },
                {
                  key: "state",
                  header: text("identity.common.status"),
                  width: "minmax(0,1.3fr)",
                  render: (row) => (
                    <>
                      <span className="whitespace-nowrap">
                        <Badge tone={stateTone(row.proposalState)}>{stateLabel(row.proposalState)}</Badge>
                      </span>
                      <div className="truncate text-help text-muted">{text("identity.approvals.expires", { date: date(row.expiresOn) })}</div>
                    </>
                  ),
                },
                {
                  key: "actions",
                  header: text("identity.common.actions"),
                  width: "9rem",
                  right: true,
                  render: (row) =>
                    row.canApprove ? (
                      <Button
                        size="sm"
                        variant="secondary"
                        aria-label={text("identity.approvals.approveLabel", { change: proposalLabel(row.proposedChange), name: row.targetDisplayName })}
                        onClick={() => onApprove(row)}
                      >
                        {text("identity.approvals.approve")}
                      </Button>
                    ) : row.proposalState === "Pending" ? (
                      <span className="text-help text-muted">{text("identity.approvals.anotherOwner")}</span>
                    ) : null,
                },
              ]}
            />
            {Number(proposalData.totalCount) > 0 ? (
              <Pager
                label={text("identity.approvals.proposalsPages")}
                noun={text("identity.approvals.proposalsNoun")}
                pageStart={Number(proposalData.pageStart)}
                itemCount={proposalData.items.length}
                totalCount={Number(proposalData.totalCount)}
                pageSize={Number(proposalData.pageSize)}
                hasPrevious={!!proposalData.previousToken}
                hasNext={!!proposalData.nextToken}
                busy={proposalQuery.isFetching}
                onPrevious={() => proposals.setCursor(proposalData.previousToken ?? undefined)}
                onNext={() => proposals.setCursor(proposalData.nextToken ?? undefined)}
              />
            ) : null}
          </>
        ) : null}
      </section>

      <section aria-labelledby="membership-requests-heading" className="flex flex-col gap-3">
        <h3 id="membership-requests-heading" className="m-0 text-base font-semibold">
          {requestData ? text("identity.approvals.headingCount", { heading: text("identity.approvals.requestsHeading"), count: getActiveFormatter().number(Number(requestData.totalCount)) }) : text("identity.approvals.requestsHeading")}
        </h3>
        <Filters list={requests} idPrefix="requests" searchLabel={text("identity.approvals.searchRequests")} options={statusOptions(text, REQUEST_STATES)} />
        {requestQuery.isPending ? <LoadingBlock label={text("identity.approvals.loadingRequests")} /> : null}
        {requestQuery.isError ? <ErrorPanel error={requestQuery.error} onRetry={() => void requestQuery.refetch()} /> : null}
        {requestData ? (
          <>
            <ResponsiveRows<MembershipRequestResponse>
              caption={text("identity.approvals.requestsTable")}
              rows={[...requestData.items]}
              rowKey={(row) => row.requestId}
              emptyMessage={requests.filtered ? text("identity.approvals.noRequestsMatch") : text("identity.approvals.noRequests")}
              columns={[
                {
                  key: "person",
                  header: text("identity.common.person"),
                  width: "minmax(0,1.8fr)",
                  render: (row) => (
                    <>
                      <TwoLine primary={row.displayNameHint} secondary={row.subjectIdentifier} />
                      {row.replacesRequestId ? (
                        <div className="truncate text-help text-muted" title={row.replacesRequestId}>
                          {text("identity.approvals.editedRequest")}
                        </div>
                      ) : null}
                    </>
                  ),
                },
                {
                  key: "role",
                  header: text("identity.common.initialRole"),
                  width: "6.5rem",
                  render: (row) => (row.initialRoleName === "Designer" ? text("identity.role.full.Designer") : (row.initialRoleName ?? <span className="text-muted">{text("identity.common.none")}</span>)),
                },
                {
                  key: "by",
                  header: text("identity.approvals.colRequestedBy"),
                  width: "minmax(0,1.3fr)",
                  render: (row) => (
                    <div className="truncate" title={row.requestedByDisplayName}>
                      {row.requestedByDisplayName}
                    </div>
                  ),
                },
                {
                  key: "state",
                  header: text("identity.common.status"),
                  width: "minmax(0,1.5fr)",
                  render: (row) => (
                    <>
                      <span className="whitespace-nowrap">
                        <Badge tone={requestStatusTone(row.requestState)}>{requestStatusLabel(text, row.requestState)}</Badge>
                      </span>
                      <div className="truncate text-help text-muted" title={row.replacedByRequestId ?? undefined}>
                        {requestDetail(text, row)}
                      </div>
                    </>
                  ),
                },
                {
                  key: "actions",
                  header: text("identity.common.actions"),
                  width: "7.5rem",
                  right: true,
                  render: (row) => (
                    <RequestActions
                      row={row}
                      onEdit={() => setEditing(row)}
                      onCancel={() => setCancelling(row)}
                      onDetails={() => setDetails(row)}
                      onCreateNew={() => onCreateNew({ subject: row.subjectIdentifier, name: row.displayNameHint, role: row.initialRoleName ?? null })}
                      onCopied={() => {
                        setCopied(true);
                        window.setTimeout(() => setCopied(false), 3000);
                      }}
                    />
                  ),
                },
              ]}
            />
            {Number(requestData.totalCount) > 0 ? (
              <Pager
                label={text("identity.approvals.requestsPages")}
                noun={text("identity.approvals.requestsNoun")}
                pageStart={Number(requestData.pageStart)}
                itemCount={requestData.items.length}
                totalCount={Number(requestData.totalCount)}
                pageSize={Number(requestData.pageSize)}
                hasPrevious={!!requestData.previousToken}
                hasNext={!!requestData.nextToken}
                busy={requestQuery.isFetching}
                onPrevious={() => requests.setCursor(requestData.previousToken ?? undefined)}
                onNext={() => requests.setCursor(requestData.nextToken ?? undefined)}
              />
            ) : null}
          </>
        ) : null}
      </section>
      {copied ? <StatusMessage tone="success" title={text("identity.approvals.copied")} /> : null}
      <EditRequestDialog request={editing} operational={operational} onClose={() => setEditing(null)} onDone={onDone} />
      <CancelRequestDialog request={cancelling} operational={operational} onClose={() => setCancelling(null)} onDone={onDone} />
      <RequestDetailsDialog request={details} onClose={() => setDetails(null)} />
    </Card>
  );
}
