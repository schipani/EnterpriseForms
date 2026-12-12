import type { Catalog } from "@enterpriseforms/i18n";

/** Interface text of the teams feature (Phase C14 §3.1): team directory (PG-048), team detail and roster (PG-049). */
export const en = {
  // Shared
  "teams.common.refresh": "Refresh",
  "teams.common.cancel": "Cancel",
  "teams.common.active": "Active",
  "teams.common.inactive": "Inactive",
  "teams.common.pending": "Pending",
  "teams.common.teamName": "Team name",
  "teams.common.created": "Created",
  "teams.common.members": "Members",
  "teams.common.source": "Source",
  "teams.common.sourceStatement": "business projection of Authority team commands (RegisterTeam, AddTeamMember, RemoveTeamMember); confers nothing",

  // Directory (PG-048)
  "teams.directory.title": "Teams",
  "teams.directory.lead": "Teams group people for record ownership and form access. Membership that confers access lives only in the Authorization Authority; this directory is its projection.",
  "teams.directory.refresh": "Refresh Teams",
  "teams.directory.create": "Create team",
  "teams.directory.loading": "Loading teams",
  "teams.directory.cardTitle": { one: "Teams ({count})", other: "Teams ({count})" },
  "teams.directory.source": "Source: {source}.",
  "teams.directory.sourceDisclosure": "Where this list comes from",
  "teams.directory.caption": "Teams",
  "teams.directory.emptyManage": "No team yet. Create one to group people for ownership and form access.",
  "teams.directory.empty": "No team yet.",
  "teams.directory.team": "Team",
  "teams.directory.status": "Status",
  "teams.directory.createdPending":
    "The Authorization Authority committed the team but has not made it effective yet. It appears once the Authority reports it effective; refresh to check.",
  "teams.create.title": "Create team",
  "teams.create.description": "Registers the team with the Authorization Authority (a recorded security command). Members are added afterwards from the team page.",

  // Detail (PG-049)
  "teams.detail.fallbackTitle": "Team",
  "teams.detail.allTeams": "All teams",
  "teams.detail.refresh": "Refresh team",
  "teams.detail.rename": "Rename",
  "teams.detail.addMember": "Add member",
  "teams.detail.loading": "Loading the team",
  "teams.detail.cardTeam": "Team",
  "teams.detail.cardMembers": { one: "Members ({count})", other: "Members ({count})" },
  "teams.detail.ownerNote": "Members of a team-owned record's owning team hold the record's owner permissions. Adding someone here is an Authority security command; it never grants form design rights.",
  "teams.detail.rosterNote": "This roster is the organization's display copy. Access is always decided by the Authorization Authority, and a change made elsewhere can take a moment to appear here.",
  "teams.detail.manageNote": "Only an organization owner or Security Administrator can add or remove members.",

  // Operations in running text
  "teams.operation.adding": "adding {name} to the team",
  "teams.operation.removing": "removing {name} from the team",
  "teams.operation.fallbackName": "the member",

  // Pending operations
  "teams.pending.checkNow": "Check now",
  "teams.pending.local": "The Authorization Authority has not yet confirmed {action}.",
  "teams.pending.checksStopped": "Automatic status checks stopped; use Check now.",
  "teams.pending.checksAutomatic": "This page checks the status automatically.",
  "teams.pending.localTail": "The roster changes only after the Authority reports it effective, and the server completes the change even if you close this page.",
  "teams.pending.server": "The Authorization Authority has not yet confirmed {action}. The server completes it without anyone repeating it.",
  "teams.pending.serverSlow": "The Authorization Authority has not yet confirmed {action} (taking longer than expected). The server completes it without anyone repeating it.",

  // Outcomes
  "teams.outcome.effective": "Effective",
  "teams.outcome.rejected": "Rejected",
  "teams.outcome.attention": "Needs attention",
  "teams.outcome.failed": "Failed",
  "teams.outcome.effectiveText": "The Authorization Authority confirmed {action}; the roster below is read from the server.",
  "teams.outcome.attentionText": "{detail} ({action}). An administrator can check it again below.",
  "teams.outcome.failedText": "{detail} ({action}). Nothing was changed.",
  "teams.outcome.authorityRefused": "The Authorization Authority refused the change ({code})",
  "teams.outcome.authorityRefusedNoCode": "rejected",
  "teams.outcome.authorityFailed": "The Authorization Authority could not complete the change; an operator must investigate",
  "teams.outcome.notCommitted": "The Authorization Authority never received the change; it is not sent again — start a new change if it is still wanted",
  "teams.outcome.unconfirmed": "The server could not confirm the change ({code}); nothing was changed on the roster",
  "teams.outcome.checkFailed": "check failed",
  "teams.outcome.neverReached": "The request never reached the server; nothing was sent or changed",
  "teams.outcome.serverError": "{title} ({code})",

  // Needs attention (server operations)
  "teams.attention.item": "{action}: {reason}",
  "teams.attention.lateCommit": "the Authority accepted it after it was declared not received; the roster may differ from the Authority until the next change of this person.",
  "teams.attention.authorityFailed": "the Authority could not complete it; an operator must investigate.",
  "teams.attention.notCommitted": "the Authority never received it; it is not sent again.",
  "teams.attention.unconfirmed": "the server could not confirm it ({code}); the roster was not changed.",
  "teams.attention.checkAgain": "Check again",
  "teams.attention.markReviewed": "Mark reviewed",

  // Dialogs
  "teams.add.title": "Add a member",
  "teams.add.description": "Choose a person seen in this organization. The membership is a recorded Authorization Authority command and takes effect once the Authority reports it effective.",
  "teams.add.person": "Person",
  "teams.add.choose": "Choose a person",
  "teams.remove.title": "Remove {name} from {team}",
  "teams.remove.description": "They lose every permission this team conveys on their next request. Their own grants and ownership are unchanged.",
  "teams.remove.keep": "Keep member",
  "teams.remove.confirm": "Remove member",
  "teams.rename.title": "Rename team",
  "teams.rename.description": "Changes the team's display name only. Membership and permissions in the Authorization Authority are unchanged. The change is audited.",
  "teams.rename.save": "Save name",

  // Roster
  "teams.roster.caption": "Team members",
  "teams.roster.empty": "This team has no members yet.",
  "teams.roster.name": "Name",
  "teams.roster.presence": "Presence",
  "teams.roster.memberSince": "Member since",
  "teams.roster.command": "Authority command",
  "teams.roster.effective": "Effective",
  "teams.roster.unverified": "Unverified projection row",
  "teams.roster.actions": "Actions",
  "teams.roster.remove": "Remove",
  "teams.roster.removeMember": "Remove {name} from the team",
} as const satisfies Catalog;
