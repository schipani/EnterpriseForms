import type { OrganizationMemberQuery } from "@enterpriseforms/api-client";
import { presentError, useApi, usePresence, useSession } from "@enterpriseforms/app-runtime";
import { ActionIcons, Button, Card, LoadingBlock, Pager, Select, StatusMessage, TextInput, useDebouncedValue, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState, type ReactNode } from "react";
import { OrganizationLayout } from "../../organizations";
import { ErrorPanel } from "../../support";
import type { OrganizationMemberResponse } from "@enterpriseforms/api-client";
import { AddUserDialog } from "../components/AddUserDialog";
import { ApprovalsPanel } from "../components/ApprovalsPanel";
import { EditProfileDialog } from "../components/EditProfileDialog";
import { MemberChangeDialog, type MemberChange } from "../components/MemberChangeDialog";
import { MemberTable, roleLabel } from "../components/MemberTable";
import { t, useText } from "../i18n";

export const membersKey = ["organization", "members"];

/** People are listed 15 per page (server-side), like every other list. */
export const PEOPLE_PAGE_SIZE = 15;

const RESTART_CODES = new Set(["CURSOR_INVALID", "CURSOR_SCOPE_MISMATCH", "LIST_CHANGED", "AUTHORIZATION_STATE_CHANGED"]);

const filterGrid = "grid items-start gap-x-3 gap-y-2 sm:grid-cols-3";

/**
 * PG-050 people directory (C8 M2). The Authorization Authority's complete roster — every member, enabled or disabled,
 * with organization roles — searchable and paged on the server. Organization owners add people (a request two operators
 * must approve), make or remove designers, disable and re-enable members, and propose or approve owner changes (two
 * distinct owners). Security Administrators appoint and remove Security Administrators. The Authority decides every change;
 * the actions shown are its rules mirrored for this person.
 */
/**
 * Member directory statements by code (Phase C14 §3.3): `sourceCode`, `coverageStatementCode` and `rolesUnavailableReasonCode`
 * select the catalog sentence. A response without codes (older server) keeps the previous behaviour (the sentence chosen by
 * `rolesAvailable`); an unknown code shows the server's English statement marked `lang="en"`. Nothing is classified by text.
 */
const DIRECTORY_STATEMENT_KEYS = {
  MEMBER_DIRECTORY_AUTHORITY_ROSTER: "identity.people.sourceComplete",
  MEMBER_DIRECTORY_BUSINESS_DIRECTORY_ONLY: "identity.people.sourceFallback",
  MEMBER_DIRECTORY_COMPLETE: "identity.people.coverageComplete",
  MEMBER_DIRECTORY_ROSTER_UNAVAILABLE: "identity.people.coverageFallback",
  MEMBER_DIRECTORY_ROLES_UNAVAILABLE: "identity.people.rolesUnavailableBody",
} as const;
type DirectoryStatementKey = (typeof DIRECTORY_STATEMENT_KEYS)[keyof typeof DIRECTORY_STATEMENT_KEYS];

function directoryStatement(code: string | null | undefined, english: string | null | undefined, withoutCode: DirectoryStatementKey): ReactNode {
  if (!code) {
    return t(withoutCode);
  }
  if (Object.prototype.hasOwnProperty.call(DIRECTORY_STATEMENT_KEYS, code)) {
    return t(DIRECTORY_STATEMENT_KEYS[code as keyof typeof DIRECTORY_STATEMENT_KEYS]);
  }
  return english ? <span lang="en">{english}</span> : t(withoutCode);
}

export function PeopleDirectoryPage() {
  useFormatter();
  const text = useText();
  const api = useApi();
  const session = useSession();
  const queryClient = useQueryClient();
  const allowed = session.hasCapability("organization.manage") || session.hasCapability("security.administer");
  const [search, setSearch] = useState("");
  const [role, setRole] = useState("all");
  const [signIn, setSignIn] = useState("all");
  const [membership, setMembership] = useState("all");
  const [cursor, setCursor] = useState<string | undefined>(undefined);
  const [change, setChange] = useState<MemberChange | null>(null);
  const [adding, setAdding] = useState(false);
  const [newRequest, setNewRequest] = useState<{ subject: string; name: string; role: string | null } | undefined>(undefined);
  const [editing, setEditing] = useState<OrganizationMemberResponse | null>(null);
  const [done, setDone] = useState<string | null>(null);
  const [refreshing, setRefreshing] = useState(false);
  const [refreshError, setRefreshError] = useState<string | null>(null);
  const [refreshedAt, setRefreshedAt] = useState<Date | null>(null);
  const settled = useDebouncedValue(search);
  const query: OrganizationMemberQuery = {
    pageSize: PEOPLE_PAGE_SIZE,
    ...(settled.trim() ? { q: settled.trim() } : {}),
    ...(role !== "all" ? { role: role as NonNullable<OrganizationMemberQuery["role"]> } : {}),
    ...(signIn !== "all" ? { signInStatus: signIn as NonNullable<OrganizationMemberQuery["signInStatus"]> } : {}),
    ...(membership !== "all" ? { membershipState: membership as NonNullable<OrganizationMemberQuery["membershipState"]> } : {}),
  };
  const directory = useQuery({
    queryKey: [...membersKey, query, cursor],
    queryFn: ({ signal }) => api.organization.members({ ...query, ...(cursor ? { continuationToken: cursor } : {}) }, signal).then((r) => r.result),
    enabled: allowed,
    placeholderData: (previous) => previous,
  });
  /**
   * Refresh re-reads everything on this page from the backend, not just the directory: every active "organization" query
   * (the People directory and both approval lists) is refetched with its current search, status filter and cursor. A request
   * decided elsewhere (the Platform Console) therefore shows its new status and the new member appears. TanStack Query cancels
   * a superseded in-flight fetch, so an older response can never overwrite a newer one. A failure is reported, and the data
   * on screen is not presented as current.
   */
  const refreshAll = async () => {
    setRefreshing(true);
    setRefreshError(null);
    try {
      await queryClient.refetchQueries({ queryKey: ["organization"], type: "active" }, { throwOnError: true });
      setRefreshedAt(new Date());
    } catch (error) {
      const presented = presentError(error);
      setRefreshError(text("identity.people.refreshProblem", { title: presented.title }));
    } finally {
      setRefreshing(false);
    }
  };
  const errorCode = directory.error ? presentError(directory.error).code : null;
  useEffect(() => {
    if (errorCode && RESTART_CODES.has(errorCode) && cursor) {
      setCursor(undefined);
    }
  }, [errorCode, cursor]);
  const restart = (apply: () => void) => {
    apply();
    setCursor(undefined);
  };
  const data = directory.data;
  const presence = usePresence(data?.members.map((m) => m.userId) ?? [], allowed && !!data);
  const filtered = search !== "" || role !== "all" || signIn !== "all" || membership !== "all";
  const canAdd = !!data?.canManageMembers && !!data.organizationIdentityIssuer;
  const operational = data?.canManageMembers ? !!data.membershipCommandsOperational : !!data?.securityAdministratorChangesOperational;

  return (
    <OrganizationLayout
      title={text("identity.people.title")}
      lead={text("identity.people.lead")}
      actions={
        <>
          {refreshedAt && !refreshError ? (
            <span className="self-center text-help text-muted" aria-live="polite">
              {text("identity.people.updatedAt", { time: getActiveFormatter().instant(refreshedAt, "time") })}
            </span>
          ) : null}
          <Button size="sm" variant="ghost" icon={ActionIcons.refresh} busy={refreshing} aria-label={text("identity.people.refreshLabel")} onClick={() => void refreshAll()}>
            {text("identity.people.refresh")}
          </Button>
          {data?.canManageMembers ? (
            <Button size="sm" icon={ActionIcons.add} disabled={!canAdd} onClick={() => setAdding(true)}>
              {text("identity.people.addUser")}
            </Button>
          ) : null}
        </>
      }
    >
      {refreshError ? (
        <StatusMessage
          tone="danger"
          title={text("identity.people.refreshFailedTitle")}
          actions={
            <Button size="sm" variant="secondary" onClick={() => void refreshAll()}>
              {text("identity.people.tryAgain")}
            </Button>
          }
        >
          {text("identity.people.refreshFailedBody", { problem: refreshError })}
        </StatusMessage>
      ) : null}
      {done !== null ? (
        <StatusMessage
          tone="success"
          title={text("identity.people.changeRecorded")}
          actions={
            <Button size="sm" variant="ghost" onClick={() => setDone(null)}>
              {text("identity.people.dismiss")}
            </Button>
          }
        >
          {done}
        </StatusMessage>
      ) : null}
      {data && data.canManageMembers && !data.membershipCommandsOperational ? (
        <StatusMessage tone="info" title={text("identity.people.changesUnavailableTitle")}>
          {text("identity.people.changesUnavailableBody")}
        </StatusMessage>
      ) : null}
      {directory.isPending && allowed ? <LoadingBlock label={text("identity.people.loading")} /> : null}
      {directory.isError ? <ErrorPanel error={directory.error} onRetry={() => void directory.refetch()} /> : null}
      {data ? (
        <div className="flex flex-col gap-6">
          <ApprovalsPanel
            onApprove={(proposal) => setChange({ kind: "proposal", proposal })}
            operational={!!data.membershipCommandsOperational}
            onCreateNew={(initial) => (setNewRequest(initial), setAdding(true))}
            onDone={setDone}
          />
          <Card title={text("identity.people.cardTitle", { count: getActiveFormatter().number(Number(data.totalCount)) })}>
            <p className="m-0 text-sm text-muted">{directoryStatement(data.coverageStatementCode, data.coverageStatement, data.rolesAvailable ? "identity.people.coverageComplete" : "identity.people.coverageFallback")}</p>
            {!data.rolesAvailable ? (
              <StatusMessage tone="warning" title={text("identity.people.rolesUnavailableTitle")}>
                {directoryStatement(data.rolesUnavailableReasonCode, data.rolesUnavailableReason, "identity.people.rolesUnavailableBody")}
              </StatusMessage>
            ) : null}
            <TextInput label={text("identity.people.searchLabel")} placeholder={text("identity.people.searchPlaceholder")} value={search} autoComplete="off" onChange={(event) => restart(() => setSearch(event.target.value))} />
            <div className={filterGrid}>
              <Select
                label={text("identity.people.roleFilter")}
                value={role}
                options={[
                  { value: "all", label: text("identity.people.allRoles") },
                  ...(["OrganizationOwner", "Designer", "SecurityAdministrator", "SecurityAuditor"] as const).map((code) => ({ value: code, label: roleLabel(code, "full") })),
                  { value: "None", label: text("identity.common.noRole") },
                ]}
                onValueChange={(value) => restart(() => setRole(value))}
              />
              <Select
                label={text("identity.people.membershipFilter")}
                value={membership}
                options={[
                  { value: "all", label: text("identity.people.membershipAll") },
                  { value: "Enabled", label: text("identity.people.membershipEnabled") },
                  { value: "Disabled", label: text("identity.people.membershipDisabled") },
                ]}
                onValueChange={(value) => restart(() => setMembership(value))}
              />
              <Select
                label={text("identity.people.signInFilter")}
                value={signIn}
                options={[
                  { value: "all", label: text("identity.people.signInAll") },
                  { value: "SignedIn", label: text("identity.people.signInSignedIn") },
                  { value: "NotRecorded", label: text("identity.people.signInNotRecorded") },
                  { value: "NeverSignedIn", label: text("identity.people.signInNever") },
                ]}
                onValueChange={(value) => restart(() => setSignIn(value))}
              />
            </div>
            {filtered ? (
              <div>
                <Button size="sm" variant="ghost" onClick={() => restart(() => (setSearch(""), setRole("all"), setSignIn("all"), setMembership("all")))}>
                  {text("identity.common.clearFilters")}
                </Button>
              </div>
            ) : null}
            <MemberTable
              members={[...data.members]}
              rolesAvailable={data.rolesAvailable}
              presence={presence}
              onAction={(member, action) => (action === "EditProfile" ? setEditing(member) : setChange({ kind: "member", member, action }))}
            />
            {Number(data.totalCount) > 0 ? (
              <Pager
                label={text("identity.people.pagesLabel")}
                noun={text("identity.people.pagerNoun")}
                pageStart={Number(data.pageStart)}
                itemCount={data.members.length}
                totalCount={Number(data.totalCount)}
                pageSize={Number(data.pageSize)}
                hasPrevious={!!data.previousToken}
                hasNext={!!data.nextToken}
                busy={directory.isFetching}
                onPrevious={() => setCursor(data.previousToken ?? undefined)}
                onNext={() => setCursor(data.nextToken ?? undefined)}
              />
            ) : null}
            <p className="m-0 text-xs text-muted">{directoryStatement(data.sourceCode, data.source, data.rolesAvailable ? "identity.people.sourceComplete" : "identity.people.sourceFallback")}</p>
          </Card>
        </div>
      ) : null}
      <MemberChangeDialog
        change={change}
        operational={operational}
        unavailableReason={data?.canManageMembers ? data.membershipCommandsUnavailableReason : data?.securityAdministratorChangesUnavailableReason}
        onClose={() => setChange(null)}
        onDone={setDone}
      />
      <EditProfileDialog member={editing} onClose={() => setEditing(null)} onDone={setDone} />
      <AddUserDialog
        key={newRequest ? `${newRequest.subject}:${adding}` : `fresh:${adding}`}
        initial={newRequest}
        open={adding}
        issuer={data?.organizationIdentityIssuer}
        operational={!!data?.membershipCommandsOperational}
        operatorApprovalOperational={!!data?.operatorApprovalOperational}
        onClose={() => (setAdding(false), setNewRequest(undefined))}
        onDone={setDone}
      />
    </OrganizationLayout>
  );
}
