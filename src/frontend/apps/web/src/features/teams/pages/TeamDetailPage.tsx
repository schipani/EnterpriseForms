import type { TeamMemberResponse, TeamMembershipOperationResponse } from "@enterpriseforms/api-client";
import { useApi, usePresence, useSession } from "@enterpriseforms/app-runtime";
import { ActionIcons, Badge, Button, Card, DescriptionList, Dialog, LoadingBlock, PresenceIndicator, Select, StatusMessage, TextInput, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useParams } from "@tanstack/react-router";
import { useEffect, useRef, useState } from "react";
import { OrganizationLayout } from "../../organizations";
import { ErrorPanel } from "../../support";
import { classifyError, classifyOperation, classifyReadError, classifyResponse, loadPending, MAXIMUM_AUTOMATIC_ATTEMPTS, nextDelayMs, outcomeDetailText, savePending, type MembershipOutcome, type PendingMembershipOperation } from "../components/membershipOutcome";
import { TeamRoster } from "../components/TeamRoster";
import { useText, type TeamsText } from "../i18n";
import { teamDirectoryKey } from "./TeamsPage";

/**
 * PG-049 team detail (Phase C8): roster from the projection, add/remove through the existing AddTeamMember and
 * RemoveTeamMember Authority commands (organization owner or Security Administrator, who is never offered themself: G25),
 * and the display-only rename of D8-8. Each change is sent ONCE. The server records it as a durable operation before
 * submitting it, and its Worker projects the roster from the Authority's confirmed state — also after this page or the
 * browser is closed (C8-M1-01, Design R). This page only reads the operation's status (R-4): it never re-sends a command.
 * The roster is always re-read from the server; it is never updated optimistically. The team's open operations come from
 * the server, so every administrator sees them.
 */
export function TeamDetailPage() {
  useFormatter();
  const t = useText();
  const { teamId } = useParams({ strict: false }) as { teamId: string };
  const api = useApi();
  const session = useSession();
  const queryClient = useQueryClient();
  const allowed = session.hasCapability("organization.manage") || session.hasCapability("security.administer");
  const key = ["organization", "teams", teamId];
  const team = useQuery({
    queryKey: key,
    queryFn: ({ signal }) => api.teams.get(teamId, signal).then((r) => r.result),
    enabled: allowed,
    // While the server reports an unfinished operation, re-read the team so every administrator sees Pending turn into the result.
    refetchInterval: (query) => (query.state.data?.membershipOperations.some((o) => !o.completed) ? 3_000 : false),
  });
  const presence = usePresence([...(team.data?.members ?? []).map((m) => m.userId), ...(team.data?.availableMembers ?? []).map((u) => u.userId)], allowed && !!team.data);
  const [adding, setAdding] = useState(false);
  const [renaming, setRenaming] = useState(false);
  const [removing, setRemoving] = useState<TeamMemberResponse | null>(null);
  const [userId, setUserId] = useState<string | undefined>(undefined);
  const [name, setName] = useState("");
  const [operations, setOperations] = useState<PendingMembershipOperation[]>(() => loadPending(teamId));
  const [notices, setNotices] = useState<{ id: string; outcome: MembershipOutcome; op: Pick<PendingMembershipOperation, "operation" | "displayName"> }[]>([]);
  const [exhausted, setExhausted] = useState(false);
  const checking = useRef(false);
  const operationsRef = useRef(operations);
  operationsRef.current = operations;
  const close = () => {
    setAdding(false);
    setRenaming(false);
    setRemoving(null);
    setUserId(undefined);
  };
  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: key });
    await queryClient.invalidateQueries({ queryKey: teamDirectoryKey });
    await queryClient.invalidateQueries({ queryKey: ["organization", "members"] });
  };
  const describe = (op: Pick<PendingMembershipOperation, "operation" | "displayName">) => describeOperation(op, t);
  const store = (next: PendingMembershipOperation[]) => {
    setOperations(next);
    savePending(teamId, next);
  };
  const finish = async (op: PendingMembershipOperation, outcome: MembershipOutcome) => {
    if (outcome.kind === "pending") {
      return;
    }
    store(operationsRef.current.filter((o) => o.idempotencyKey !== op.idempotencyKey));
    setNotices((current) => [{ id: op.idempotencyKey, outcome, op: { operation: op.operation, displayName: op.displayName } }, ...current.filter((n) => n.id !== op.idempotencyKey)].slice(0, 3));
    await refresh();
  };
  const remember = (op: PendingMembershipOperation, operation?: TeamMembershipOperationResponse) => {
    if (operation && op.operationId !== operation.operationId) {
      store(operationsRef.current.map((o) => (o.idempotencyKey === op.idempotencyKey ? { ...o, operationId: operation.operationId } : o)));
    }
  };
  /** Sends the change exactly once. */
  const send = async (op: PendingMembershipOperation): Promise<MembershipOutcome> => {
    try {
      const response = op.operation === "add" ? await api.teams.addMember(teamId, { userId: op.userId }, op.idempotencyKey) : await api.teams.removeMember(teamId, op.userId, op.idempotencyKey);
      remember(op, response.result?.operation);
      return classifyResponse(response);
    } catch (error) {
      return classifyError(error);
    }
  };
  /** Reads the server operation (by id, or by this browser's own key after a lost response). Never re-sends. */
  const read = async (op: PendingMembershipOperation): Promise<MembershipOutcome> => {
    const current = operationsRef.current.find((o) => o.idempotencyKey === op.idempotencyKey) ?? op;
    try {
      const response = current.operationId ? await api.teams.membershipOperation(teamId, current.operationId) : await api.teams.membershipOperationByKey(teamId, current.idempotencyKey);
      remember(current, response.result);
      return classifyOperation(response.result);
    } catch (error) {
      return classifyReadError(error, !current.operationId);
    }
  };
  const recheckAll = async () => {
    if (checking.current) {
      return;
    }
    checking.current = true;
    try {
      for (const op of [...operationsRef.current]) {
        await finish(op, await read(op));
      }
    } finally {
      checking.current = false;
    }
  };
  const start = async (operation: "add" | "remove", userIdentifier: string, displayName: string) => {
    const op: PendingMembershipOperation = { teamId, userId: userIdentifier, displayName, operation, idempotencyKey: crypto.randomUUID(), startedOn: Date.now() };
    // Recorded before the request so a lost response or a reload can still find the same operation on the server.
    store([...operationsRef.current, op]);
    setExhausted(false);
    close();
    await finish(op, await send(op));
    await refresh();
  };
  const add = useMutation({
    mutationFn: () => start("add", userId!, team.data?.availableMembers.find((u) => u.userId === userId)?.displayName ?? t("teams.operation.fallbackName")),
  });
  const remove = useMutation({
    mutationFn: (member: TeamMemberResponse) => start("remove", member.userId, member.displayName),
  });
  const recheck = useMutation({
    mutationFn: (operationId: string) => api.teams.recheckMembershipOperation(teamId, operationId).then((r) => r.result),
    onSuccess: refresh,
  });
  const review = useMutation({
    mutationFn: (operationId: string) => api.teams.reviewMembershipOperation(teamId, operationId).then((r) => r.result),
    onSuccess: refresh,
  });
  const waiting = operations.length;
  useEffect(() => {
    if (waiting === 0) {
      return undefined;
    }
    let cancelled = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let attempt = 0;
    const tick = async () => {
      await recheckAll();
      attempt += 1;
      if (cancelled) {
        return;
      }
      if (attempt >= MAXIMUM_AUTOMATIC_ATTEMPTS) {
        setExhausted(true);
        return;
      }
      timer = setTimeout(() => void tick(), nextDelayMs(attempt));
    };
    timer = setTimeout(() => void tick(), nextDelayMs(0));
    return () => {
      cancelled = true;
      if (timer) {
        clearTimeout(timer);
      }
    };
  }, [waiting, teamId]);
  const rename = useMutation({
    mutationFn: () => api.teams.rename(teamId, { teamName: name.trim(), expectedModifiedOn: team.data!.modifiedOn }).then((r) => r.result),
    onSuccess: async () => {
      close();
      await refresh();
    },
  });

  const localIds = new Set(operations.map((o) => o.operationId).filter(Boolean));
  const serverOpen = (team.data?.membershipOperations ?? []).filter((o) => !o.completed && o.operationState !== "ReconciliationError" && !localIds.has(o.operationId));
  const attention = (team.data?.membershipOperations ?? []).filter((o) => o.canMarkReviewed);
  const title = team.data?.teamName ?? t("teams.detail.fallbackTitle");
  return (
    <OrganizationLayout
      title={title}
      lead={
        <Link to="/app/organization/teams" className="underline underline-offset-4">
          {t("teams.detail.allTeams")}
        </Link>
      }
      actions={
        <div className="flex flex-wrap gap-2">
          <Button size="sm" variant="ghost" icon={ActionIcons.refresh} busy={team.isFetching} aria-label={t("teams.detail.refresh")} onClick={() => void team.refetch()}>
            {t("teams.common.refresh")}
          </Button>
          {team.data?.canManage ? (
            <>
              <Button
                size="sm"
                variant="secondary"
                icon={ActionIcons.edit}
                onClick={() => {
                  setName(team.data?.teamName ?? "");
                  setRenaming(true);
                }}
              >
                {t("teams.detail.rename")}
              </Button>
              <Button size="sm" icon={ActionIcons.add} onClick={() => setAdding(true)} disabled={(team.data?.availableMembers.length ?? 0) === 0}>
                {t("teams.detail.addMember")}
              </Button>
            </>
          ) : null}
        </div>
      }
    >
      {team.isPending ? <LoadingBlock label={t("teams.detail.loading")} /> : null}
      {team.isError ? <ErrorPanel error={team.error} onRetry={() => void team.refetch()} /> : null}
      {operations.length > 0 || serverOpen.length > 0 ? (
        <StatusMessage
          tone="warning"
          title={t("teams.common.pending")}
          actions={
            exhausted ? (
              <Button size="sm" variant="secondary" onClick={() => void recheckAll()}>
                {t("teams.pending.checkNow")}
              </Button>
            ) : undefined
          }
        >
          <ul className="m-0 list-none p-0">
            {operations.map((op) => (
              <li key={op.idempotencyKey}>
                {t("teams.pending.local", { action: describe(op) })} {exhausted ? t("teams.pending.checksStopped") : t("teams.pending.checksAutomatic")} {t("teams.pending.localTail")}
              </li>
            ))}
            {serverOpen.map((op) => (
              <li key={op.operationId}>
                {t(op.needsAttention ? "teams.pending.serverSlow" : "teams.pending.server", { action: describe({ operation: op.direction === "add" ? "add" : "remove", displayName: op.memberDisplayName }) })}
              </li>
            ))}
          </ul>
        </StatusMessage>
      ) : null}
      {notices.map((n) => (
        <StatusMessage key={n.id} tone={n.outcome.kind === "effective" ? "success" : "danger"} title={n.outcome.kind === "effective" ? t("teams.outcome.effective") : n.outcome.kind === "rejected" ? t("teams.outcome.rejected") : n.outcome.kind === "attention" ? t("teams.outcome.attention") : t("teams.outcome.failed")}>
          {noticeText(n.outcome, n.op, t)}
        </StatusMessage>
      ))}
      {team.data?.canManage && attention.length > 0 ? (
        <StatusMessage tone="danger" title={t("teams.outcome.attention")}>
          <ul className="m-0 flex list-none flex-col gap-2 p-0">
            {attention.map((op) => (
              <li key={op.operationId} className="flex flex-wrap items-center gap-2">
                <span>
                  {t("teams.attention.item", { action: describe({ operation: op.direction === "add" ? "add" : "remove", displayName: op.memberDisplayName }), reason: attentionText(op, t) })}
                </span>
                {op.canRecheck ? (
                  <Button size="sm" variant="secondary" busy={recheck.isPending && recheck.variables === op.operationId} onClick={() => recheck.mutate(op.operationId)}>
                    {t("teams.attention.checkAgain")}
                  </Button>
                ) : null}
                <Button size="sm" variant="ghost" busy={review.isPending && review.variables === op.operationId} onClick={() => review.mutate(op.operationId)}>
                  {t("teams.attention.markReviewed")}
                </Button>
              </li>
            ))}
          </ul>
          {recheck.isError ? <ErrorPanel error={recheck.error} /> : null}
          {review.isError ? <ErrorPanel error={review.error} /> : null}
        </StatusMessage>
      ) : null}
      {team.data ? (
        <div className="flex flex-col gap-4">
          <Card title={t("teams.detail.cardTeam")}>
            <div className="flex flex-wrap gap-2">{team.data.isActive ? <Badge tone="success">{t("teams.common.active")}</Badge> : <Badge tone="neutral">{t("teams.common.inactive")}</Badge>}</div>
            <DescriptionList
              items={[
                { term: t("teams.common.members"), detail: getActiveFormatter().number(team.data.members.length) },
                { term: t("teams.common.created"), detail: getActiveFormatter().date(team.data.createdOn) },
                { term: t("teams.common.source"), detail: team.data.sourceCode === "TEAM_DIRECTORY_BUSINESS_PROJECTION" ? t("teams.common.sourceStatement") : <span lang="en">{team.data.source}</span> },
              ]}
            />
            <p className="m-0 text-sm text-muted">{t("teams.detail.ownerNote")}</p>
          </Card>
          <Card title={t("teams.detail.cardMembers", { count: team.data.members.length })}>
            <TeamRoster presence={presence} members={team.data.members} canManage={team.data.canManage} onRemove={(member) => setRemoving(member)} removingUserId={remove.isPending ? remove.variables?.userId : null} />
            <p className="m-0 text-sm text-muted">{t("teams.detail.rosterNote")}</p>
            {!team.data.canManage ? <p className="m-0 text-sm text-muted">{t("teams.detail.manageNote")}</p> : null}
          </Card>
        </div>
      ) : null}

      <Dialog
        open={adding}
        onOpenChange={(open) => (open ? undefined : close())}
        title={t("teams.add.title")}
        description={t("teams.add.description")}
        locked={add.isPending}
        footer={
          <>
            <Button variant="secondary" onClick={close} disabled={add.isPending}>
              {t("teams.common.cancel")}
            </Button>
            <Button busy={add.isPending} disabled={!userId} onClick={() => add.mutate()}>
              {t("teams.detail.addMember")}
            </Button>
          </>
        }
      >
        <Select label={t("teams.add.person")} value={userId} placeholder={t("teams.add.choose")} options={(team.data?.availableMembers ?? []).map((u) => ({ value: u.userId, label: u.displayName, trailing: <PresenceIndicator state={presence[u.userId] ?? "Unknown"} /> }))} onValueChange={setUserId} />
      </Dialog>

      <Dialog
        open={removing !== null}
        onOpenChange={(open) => (open ? undefined : close())}
        title={t("teams.remove.title", { name: removing?.displayName ?? "", team: title })}
        description={t("teams.remove.description")}
        locked={remove.isPending}
        footer={
          <>
            <Button variant="secondary" onClick={close} disabled={remove.isPending}>
              {t("teams.remove.keep")}
            </Button>
            <Button variant="danger" busy={remove.isPending} onClick={() => removing && remove.mutate(removing)}>
              {t("teams.remove.confirm")}
            </Button>
          </>
        }
      >
        <></>
      </Dialog>

      <Dialog
        open={renaming}
        onOpenChange={(open) => (open ? undefined : close())}
        title={t("teams.rename.title")}
        description={t("teams.rename.description")}
        locked={rename.isPending}
        footer={
          <>
            <Button variant="secondary" onClick={close} disabled={rename.isPending}>
              {t("teams.common.cancel")}
            </Button>
            <Button busy={rename.isPending} disabled={name.trim().length === 0 || name.trim() === team.data?.teamName} onClick={() => rename.mutate()}>
              {t("teams.rename.save")}
            </Button>
          </>
        }
      >
        <TextInput label={t("teams.common.teamName")} value={name} required maxLength={200} onChange={(event) => setName(event.target.value)} />
        {rename.isError ? <ErrorPanel error={rename.error} /> : null}
      </Dialog>
    </OrganizationLayout>
  );
}

/** "adding Casey to the team" in the interface language (running text inside the pending, outcome and attention messages). */
function describeOperation(op: Pick<PendingMembershipOperation, "operation" | "displayName">, t: TeamsText): string {
  return op.operation === "add" ? t("teams.operation.adding", { name: op.displayName }) : t("teams.operation.removing", { name: op.displayName });
}

/** A finished operation's notice, rendered from its outcome codes at display time (so it follows a language change). */
function noticeText(outcome: MembershipOutcome, op: Pick<PendingMembershipOperation, "operation" | "displayName">, t: TeamsText): string {
  const action = describeOperation(op, t);
  if (outcome.kind === "effective") {
    return t("teams.outcome.effectiveText", { action });
  }
  if (outcome.kind === "pending") {
    return "";
  }
  const detail = outcomeDetailText(outcome.detail, t);
  return outcome.kind === "attention" ? t("teams.outcome.attentionText", { detail, action }) : t("teams.outcome.failedText", { detail, action });
}

/** Why a server operation needs attention; the state and error are codes, the wording comes from the catalog. */
function attentionText(op: TeamMembershipOperationResponse, t: TeamsText): string {
  if (op.lateCommitDetected) {
    return t("teams.attention.lateCommit");
  }
  switch (op.operationState) {
    case "AuthorityFailed":
      return t("teams.attention.authorityFailed");
    case "NotCommitted":
      return t("teams.attention.notCommitted");
    default:
      return t("teams.attention.unconfirmed", { code: op.errorCode ?? t("teams.outcome.checkFailed") });
  }
}
