import type { MemberCommandRequest, OrganizationMemberResponse, OwnerProposalResponse } from "@enterpriseforms/api-client";
import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Button, Checkbox, Dialog, FieldShell, StatusMessage, TextArea, TextInput, getActiveFormatter, inputClass, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { lookup, useText, type IdentityText } from "../i18n";
import { memberActionLabel, memberName, type MemberAction } from "./MemberTable";

export type MemberChange = { kind: "member"; member: OrganizationMemberResponse; action: MemberAction } | { kind: "proposal"; proposal: OwnerProposalResponse };

const PROPOSALS: Partial<Record<MemberAction, string>> = {
  ProposeOwnerGrant: "GrantOwner",
  ProposeOwnerRevoke: "RevokeOwner",
  ProposeOwnerDisable: "DisableOwner",
  ProposeOwnerEnable: "EnableOwner",
};

/** The phrase for an owner-change code ("make them an Organization Owner"); an unknown code is shown as the code itself. */
function changeLabel(change: string): string {
  const key = `identity.change.${change}`;
  return lookup(key) ?? change;
}

/** The development-only step-up gate's reason code (the Authority returns codes, never English text). */
const STEP_UP_UNAVAILABLE = "PB08_STEP_UP_NOT_AVAILABLE";

function describe(text: IdentityText, change: MemberChange): { title: string; description: string; confirm: string; danger: boolean } {
  if (change.kind === "proposal") {
    const p = change.proposal;
    return {
      title: text("identity.change.approveTitle", { change: changeLabel(p.proposedChange), name: p.targetDisplayName }),
      description: text("identity.change.approveDescription", { proposer: p.proposedByDisplayName }),
      confirm: text("identity.change.approveConfirm"),
      danger: p.proposedChange === "RevokeOwner" || p.proposedChange === "DisableOwner",
    };
  }
  const name = memberName(change.member);
  switch (change.action) {
    case "GrantDesigner":
      return { title: text("identity.change.grantDesignerTitle", { name }), description: text("identity.change.grantDesignerDescription"), confirm: memberActionLabel(text, "GrantDesigner"), danger: false };
    case "RevokeDesigner":
      return { title: text("identity.change.revokeDesignerTitle", { name }), description: text("identity.change.revokeDesignerDescription"), confirm: memberActionLabel(text, "RevokeDesigner"), danger: true };
    case "DisableMembership":
      return { title: text("identity.change.disableTitle", { name }), description: text("identity.change.disableDescription"), confirm: memberActionLabel(text, "DisableMembership"), danger: true };
    case "EnableMembership":
      return { title: text("identity.change.enableTitle", { name }), description: text("identity.change.enableDescription"), confirm: memberActionLabel(text, "EnableMembership"), danger: false };
    case "AppointSecurityAdministrator":
      return { title: text("identity.change.appointAdministratorTitle", { name }), description: text("identity.change.appointAdministratorDescription"), confirm: text("identity.change.appoint"), danger: false };
    case "RemoveSecurityAdministrator":
      return { title: text("identity.change.removeAdministratorTitle", { name }), description: text("identity.change.removeAdministratorDescription"), confirm: text("identity.change.removeAdministratorConfirm"), danger: true };
    case "AppointSecurityAuditor":
      return { title: text("identity.change.appointAuditorTitle", { name }), description: text("identity.change.appointAuditorDescription"), confirm: text("identity.change.appoint"), danger: false };
    case "RemoveSecurityAuditor":
      return { title: text("identity.change.removeAuditorTitle", { name }), description: text("identity.change.removeAuditorDescription"), confirm: text("identity.change.removeAuditorConfirm"), danger: true };
    default: {
      const proposal = PROPOSALS[change.action];
      return {
        title: text("identity.change.proposeTitle", { change: proposal ? changeLabel(proposal) : memberActionLabel(text, change.action), name }),
        description: text("identity.change.proposeDescription"),
        confirm: text("identity.change.proposeConfirm"),
        danger: false,
      };
    }
  }
}

const NOTE_LIMIT = 500;

/** A Security Auditor reason, by its code; the server's English label is only the fallback for a code this client does not know. */
function auditorReasonLabel(option: { reasonCode: string; reasonLabel: string }): string {
  const key = `identity.auditorReason.${option.reasonCode}`;
  return lookup(key) ?? option.reasonLabel;
}

/**
 * One dialog for every People change (C8 M2): reason (recorded with the Authority command), the development-only step-up,
 * and the server's answer. Pending is never shown as done; refusals show the Authority's reason (for example a record
 * count when the person still owns records).
 */
export function MemberChangeDialog({
  change,
  operational,
  unavailableReason,
  onClose,
  onDone,
}: {
  change: MemberChange | null;
  operational: boolean;
  unavailableReason: string | null | undefined;
  onClose: () => void;
  onDone: (message: string) => void;
}) {
  useFormatter();
  const text = useText();
  const api = useApi();
  const session = useSession();
  const queryClient = useQueryClient();
  const [reason, setReason] = useState("");
  const [stepUp, setStepUp] = useState(false);
  const [reasonCode, setReasonCode] = useState("");
  const [reasonTouched, setReasonTouched] = useState(false);
  const [note, setNote] = useState("");
  const auditorAction = change?.kind === "member" && (change.action === "AppointSecurityAuditor" || change.action === "RemoveSecurityAuditor") ? change.action : null;
  const reasonCodes = useQuery({
    queryKey: ["organization", "security-auditors", "reason-codes"],
    queryFn: async ({ signal }) => (await api.organization.securityAuditorReasonCodes(signal)).result,
    enabled: auditorAction !== null,
  });
  const reasonOptions = (auditorAction === "RemoveSecurityAuditor" ? reasonCodes.data?.removal : reasonCodes.data?.appointment) ?? [];
  const mutation = useMutation({
    mutationFn: async (target: MemberChange): Promise<string> => {
      const request: MemberCommandRequest = { reason: reason.trim(), useDevelopmentStepUp: stepUp };
      if (target.kind === "proposal") {
        await api.organization.approveOwnerProposal(target.proposal.proposalId, request);
        return text("identity.change.doneApproved", { change: changeLabel(target.proposal.proposedChange), name: target.proposal.targetDisplayName });
      }
      const { member, action } = target;
      const name = memberName(member);
      switch (action) {
        case "GrantDesigner":
          await api.organization.grantMemberRole(member.userId, { roleName: "Designer", ...request });
          return text("identity.change.doneGrantDesigner", { name });
        case "RevokeDesigner":
          await api.organization.revokeMemberRole(member.userId, "Designer", request);
          return text("identity.change.doneRevokeDesigner", { name });
        case "DisableMembership":
          await api.organization.disableMember(member.userId, request);
          return text("identity.change.doneDisable", { name });
        case "EnableMembership":
          await api.organization.enableMember(member.userId, request);
          return text("identity.change.doneEnable", { name });
        case "AppointSecurityAdministrator":
          await api.organization.appointSecurityAdministrator({ userId: member.userId, reason: request.reason, useDevelopmentStepUp: stepUp });
          return text("identity.change.doneAppointAdministrator", { name });
        case "RemoveSecurityAdministrator":
          await api.organization.removeSecurityAdministrator(member.userId, { reason: request.reason, useDevelopmentStepUp: stepUp });
          return text("identity.change.doneRemoveAdministrator", { name });
        case "AppointSecurityAuditor":
          await api.organization.appointSecurityAuditor({ userId: member.userId, reasonCode, reasonNote: note.trim() || null, useDevelopmentStepUp: stepUp });
          return text("identity.change.doneAppointAuditor", { name });
        case "RemoveSecurityAuditor":
          await api.organization.removeSecurityAuditor(member.userId, { reasonCode, reasonNote: note.trim() || null, useDevelopmentStepUp: stepUp });
          return text("identity.change.doneRemoveAuditor", { name });
        default: {
          const proposal = (await api.organization.proposeOwnerChange(member.userId, { change: PROPOSALS[action]!, ...request })).result;
          return text("identity.change.doneProposal", { name, time: getActiveFormatter().instant(proposal.expiresOn ?? Date.now()) });
        }
      }
    },
    onSuccess: async (message) => {
      onDone(message);
      close();
      await queryClient.invalidateQueries({ queryKey: ["organization"] });
      await session.refresh();
    },
  });
  const close = () => {
    setReason("");
    setStepUp(false);
    setReasonCode("");
    setReasonTouched(false);
    setNote("");
    mutation.reset();
    onClose();
  };
  const described = change ? describe(text, change) : null;
  const reasonValid = auditorAction ? reasonCode !== "" : reason.trim().length >= 3;
  return (
    <Dialog
      open={change !== null}
      onOpenChange={(open) => (open ? undefined : close())}
      title={described?.title ?? ""}
      description={described?.description}
      locked={mutation.isPending}
      footer={
        <>
          <Button variant="secondary" onClick={close} disabled={mutation.isPending}>
            {text("identity.common.cancel")}
          </Button>
          <Button variant={described?.danger ? "danger" : "primary"} busy={mutation.isPending} disabled={!reasonValid || !operational || !stepUp} onClick={() => change && mutation.mutate(change)}>
            {described?.confirm ?? text("identity.change.confirm")}
          </Button>
        </>
      }
    >
      {auditorAction ? (
        <>
          <FieldShell
            label={text("identity.common.reason")}
            required
            helpText={text("identity.change.reasonChooseHelp")}
            error={reasonCodes.isError ? text("identity.change.reasonsLoadFailed") : reasonTouched && reasonCode === "" ? text("identity.change.reasonChooseMissing") : undefined}
          >
            {({ inputId, describedBy, invalid }) => (
              <select
                id={inputId}
                aria-describedby={describedBy}
                aria-invalid={invalid || undefined}
                aria-required="true"
                required
                className={inputClass}
                value={reasonCode}
                onChange={(event) => setReasonCode(event.target.value)}
                onBlur={() => setReasonTouched(true)}
              >
                <option value="">{text("identity.change.reasonSelect")}</option>
                {reasonOptions.map((option) => (
                  <option key={option.reasonCode} value={option.reasonCode}>
                    {auditorReasonLabel(option)}
                  </option>
                ))}
              </select>
            )}
          </FieldShell>
          <TextArea
            label={text("identity.change.note")}
            value={note}
            maxLength={NOTE_LIMIT}
            rows={3}
            helpText={text("identity.change.auditorNoteHelp")}
            note={text("identity.change.noteCount", { length: note.length, limit: NOTE_LIMIT })}
            onChange={(event) => setNote(event.target.value.slice(0, NOTE_LIMIT))}
          />
        </>
      ) : (
        <TextInput label={text("identity.common.reason")} value={reason} required maxLength={500} helpText={text("identity.change.reasonHelp")} onChange={(event) => setReason(event.target.value)} />
      )}
      {change?.kind === "member" && change.action === "DisableMembership" ? (
        <p className="text-sm">
          <Link to="/app/members/$memberUserId/reassign" params={{ memberUserId: change.member.userId }}>
            {text("identity.change.reassignRecords", { name: memberName(change.member) })}
          </Link>
        </p>
      ) : null}
      {operational ? (
        <Checkbox label={text("identity.common.stepUpLabel")} checked={stepUp} onCheckedChange={(checked) => setStepUp(checked === true)} helpText={text("identity.change.stepUpHelp")} />
      ) : (
        <StatusMessage tone="info" title={text("identity.common.notAvailableTitle")}>
          {unavailableReason === STEP_UP_UNAVAILABLE || !unavailableReason ? text("identity.change.stepUpUnavailable") : text("identity.change.unavailableOther")}
        </StatusMessage>
      )}
      {mutation.isError ? <ErrorPanel error={mutation.error} /> : null}
    </Dialog>
  );
}
