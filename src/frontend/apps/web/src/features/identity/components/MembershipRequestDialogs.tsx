import type { MembershipRequestResponse } from "@enterpriseforms/api-client";
import { presentError, useApi } from "@enterpriseforms/app-runtime";
import { Badge, Button, Checkbox, DescriptionList, Dialog, Select, StatusMessage, TextInput, errorTextClass, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { lookup, useText, type IdentityText } from "../i18n";
import { providerName } from "./MemberTable";

const STALE_CODES = new Set(["MEMBERSHIP_REQUEST_CHANGED", "STALE_AUTHORIZATION_REVISION", "MEMBERSHIP_REQUEST_NOT_PENDING"]);

const date = (value: string | null | undefined) => (value ? getActiveFormatter().instant(value) : "—");

/** Label of a membership request state code (Pending reads "Awaiting operators"); an unknown code is shown as the code itself. */
export function requestStatusLabel(text: IdentityText, state: string): string {
  if (state === "Pending") {
    return text("identity.requestState.Pending");
  }
  const key = `identity.state.${state}`;
  return lookup(key) ?? state;
}

export const requestStatusTone = (state: string) => (state === "Pending" ? "warning" : state === "Approved" ? "success" : state === "Rejected" ? "danger" : "neutral");

/** Names the problem when the request moved on since the list was read; the person reloads instead of overwriting. */
function StaleNotice({ error }: { error: unknown }) {
  useFormatter();
  const text = useText();
  return (
    <StatusMessage tone="warning" title={text("identity.request.changedTitle")}>
      {presentError(error).code === "MEMBERSHIP_REQUEST_NOT_PENDING" ? text("identity.request.notPending") : text("identity.request.changedBody")}
    </StatusMessage>
  );
}

function StepUp({ operational, stepUp, setStepUp, touched }: { operational: boolean; stepUp: boolean; setStepUp: (value: boolean) => void; touched: boolean }) {
  useFormatter();
  const text = useText();
  return operational ? (
    <>
      <Checkbox label={text("identity.common.stepUpLabel")} checked={stepUp} onCheckedChange={(checked) => setStepUp(checked === true)} helpText={text("identity.common.stepUpHelp")} />
      {touched && !stepUp ? <p className={errorTextClass}>{text("identity.common.stepUpMissing")}</p> : null}
    </>
  ) : (
    <StatusMessage tone="info" title={text("identity.common.notAvailableTitle")}>
      {text("identity.request.stepUpUnavailable")}
    </StatusMessage>
  );
}

/**
 * Edit request (AC-7.5). Display name, initial role and the request reason can change; the verified identity (object ID, issuer) and the
 * organization are shown read-only and cannot be edited: a wrong identity is cancelled and requested again. Saving replaces the request
 * with a new one (new ID, fresh seven-day expiry, no operator approval carried over); nothing is granted.
 */
export function EditRequestDialog({
  request,
  operational,
  onClose,
  onDone,
}: {
  request: MembershipRequestResponse | null;
  operational: boolean;
  onClose: () => void;
  onDone: (message: string) => void;
}) {
  useFormatter();
  return request ? <EditRequestForm key={request.requestId + request.requestDigest} request={request} operational={operational} onClose={onClose} onDone={onDone} /> : null;
}

function EditRequestForm({ request, operational, onClose, onDone }: { request: MembershipRequestResponse; operational: boolean; onClose: () => void; onDone: (message: string) => void }) {
  useFormatter();
  const text = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const [name, setName] = useState(request.displayNameHint);
  const [role, setRole] = useState(request.initialRoleName === "Designer" ? "Designer" : "none");
  const [reason, setReason] = useState(request.reason);
  const [stepUp, setStepUp] = useState(false);
  const [touched, setTouched] = useState(false);
  const mutation = useMutation({
    mutationFn: () =>
      api.organization
        .replaceMembershipRequest(request.requestId, {
          expectedRequestDigest: request.requestDigest,
          displayNameHint: name.trim(),
          initialRoleName: role === "Designer" ? "Designer" : null,
          reason: reason.trim(),
          useDevelopmentStepUp: stepUp,
        })
        .then((r) => r.result),
    onSuccess: async () => {
      onDone(text("identity.request.updated", { name: name.trim() }));
      onClose();
      await queryClient.invalidateQueries({ queryKey: ["organization"] });
    },
  });
  const nameProblem = name.trim().length === 0 ? text("identity.common.nameMissing") : null;
  const reasonProblem = reason.trim().length < 3 ? text("identity.common.reasonMissingRange") : null;
  const changed = name.trim() !== request.displayNameHint || (role === "Designer" ? "Designer" : null) !== (request.initialRoleName ?? null) || reason.trim() !== request.reason;
  const stale = mutation.isError && STALE_CODES.has(presentError(mutation.error).code);
  return (
    <Dialog
      open
      onOpenChange={(open) => (open ? undefined : onClose())}
      title={text("identity.request.editTitle", { name: request.displayNameHint || request.subjectIdentifier })}
      description={text("identity.request.editDescription")}
      locked={mutation.isPending}
      footer={
        <>
          <Button variant="secondary" onClick={onClose} disabled={mutation.isPending}>
            {text("identity.common.close")}
          </Button>
          <Button
            busy={mutation.isPending}
            disabled={!operational || stale}
            onClick={() => {
              setTouched(true);
              if (!nameProblem && !reasonProblem && changed && stepUp) {
                mutation.mutate();
              }
            }}
          >
            {text("identity.request.saveChanges")}
          </Button>
        </>
      }
    >
      <TextInput label={text("identity.common.identityProvider")} value={providerName(request.issuerUri)} readOnly helpText={text("identity.request.cannotChange")} />
      <TextInput label={text("identity.common.objectId")} value={request.subjectIdentifier} readOnly spellCheck={false} helpText={text("identity.request.objectIdReadOnlyHelp")} />
      <TextInput
        label={text("identity.common.name")}
        value={name}
        required
        maxLength={200}
        error={touched && nameProblem ? nameProblem : undefined}
        helpText={text("identity.common.nameHelp")}
        onChange={(event) => setName(event.target.value)}
      />
      <Select
        label={text("identity.common.initialRole")}
        value={role}
        options={[
          { value: "none", label: text("identity.common.noRole") },
          { value: "Designer", label: text("identity.role.full.Designer") },
        ]}
        onValueChange={setRole}
      />
      <TextInput
        label={text("identity.common.reason")}
        value={reason}
        required
        maxLength={500}
        error={touched && reasonProblem ? reasonProblem : undefined}
        helpText={text("identity.common.requestReasonHelp")}
        onChange={(event) => setReason(event.target.value)}
      />
      {touched && !changed ? <p className={errorTextClass}>{text("identity.request.nothingChanged")}</p> : null}
      <StepUp operational={operational} stepUp={stepUp} setStepUp={setStepUp} touched={touched} />
      {stale ? <StaleNotice error={mutation.error} /> : mutation.isError ? <ErrorPanel error={mutation.error} /> : null}
    </Dialog>
  );
}

/** Cancel request (AC-7.5): confirmation with a reason; a cancelled request can never be approved. Nothing is granted or removed. */
export function CancelRequestDialog({
  request,
  operational,
  onClose,
  onDone,
}: {
  request: MembershipRequestResponse | null;
  operational: boolean;
  onClose: () => void;
  onDone: (message: string) => void;
}) {
  useFormatter();
  return request ? <CancelRequestForm key={request.requestId + request.requestDigest} request={request} operational={operational} onClose={onClose} onDone={onDone} /> : null;
}

function CancelRequestForm({ request, operational, onClose, onDone }: { request: MembershipRequestResponse; operational: boolean; onClose: () => void; onDone: (message: string) => void }) {
  useFormatter();
  const text = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const [reason, setReason] = useState("");
  const [stepUp, setStepUp] = useState(false);
  const [touched, setTouched] = useState(false);
  const name = request.displayNameHint || request.subjectIdentifier;
  const mutation = useMutation({
    mutationFn: () =>
      api.organization.cancelMembershipRequest(request.requestId, { expectedRequestDigest: request.requestDigest, reason: reason.trim(), useDevelopmentStepUp: stepUp }).then((r) => r.result),
    onSuccess: async () => {
      onDone(text("identity.request.cancelled", { name }));
      onClose();
      await queryClient.invalidateQueries({ queryKey: ["organization"] });
    },
  });
  const stale = mutation.isError && STALE_CODES.has(presentError(mutation.error).code);
  return (
    <Dialog
      open
      onOpenChange={(open) => (open ? undefined : onClose())}
      title={text("identity.request.cancelTitle", { name })}
      description={text("identity.request.cancelDescription")}
      locked={mutation.isPending}
      footer={
        <>
          <Button variant="secondary" onClick={onClose} disabled={mutation.isPending}>
            {text("identity.request.keep")}
          </Button>
          <Button
            variant="danger"
            busy={mutation.isPending}
            disabled={!operational || stale}
            onClick={() => {
              setTouched(true);
              if (reason.trim().length >= 3 && stepUp) {
                mutation.mutate();
              }
            }}
          >
            {text("identity.request.cancelConfirm")}
          </Button>
        </>
      }
    >
      <TextInput
        label={text("identity.common.reason")}
        value={reason}
        required
        maxLength={500}
        error={touched && reason.trim().length < 3 ? text("identity.common.reasonMissingRange") : undefined}
        helpText={text("identity.request.cancelReasonHelp")}
        onChange={(event) => setReason(event.target.value)}
      />
      <StepUp operational={operational} stepUp={stepUp} setStepUp={setStepUp} touched={touched} />
      {stale ? <StaleNotice error={mutation.error} /> : mutation.isError ? <ErrorPanel error={mutation.error} /> : null}
    </Dialog>
  );
}

/** Read-only details of a request in any status, including its replacement lineage. */
export function RequestDetailsDialog({ request, onClose }: { request: MembershipRequestResponse | null; onClose: () => void }) {
  useFormatter();
  const text = useText();
  return (
    <Dialog
      open={request !== null}
      onOpenChange={(open) => (open ? undefined : onClose())}
      title={request ? text("identity.request.detailsTitle", { name: request.displayNameHint || request.subjectIdentifier }) : ""}
      footer={
        <Button variant="secondary" onClick={onClose}>
          {text("identity.common.close")}
        </Button>
      }
    >
      {request ? (
        <DescriptionList
          items={[
            { term: text("identity.common.status"), detail: <Badge tone={requestStatusTone(request.requestState)}>{requestStatusLabel(text, request.requestState)}</Badge> },
            { term: text("identity.common.name"), detail: request.displayNameHint },
            { term: text("identity.common.objectId"), detail: <span className="break-all">{request.subjectIdentifier}</span> },
            { term: text("identity.common.identityProvider"), detail: <span title={request.issuerUri}>{providerName(request.issuerUri)}</span> },
            { term: text("identity.common.initialRole"), detail: request.initialRoleName === "Designer" ? text("identity.role.full.Designer") : (request.initialRoleName ?? text("identity.common.none")) },
            { term: text("identity.request.requestedBy"), detail: request.requestedByDisplayName },
            { term: text("identity.common.reason"), detail: request.reason },
            { term: text("identity.request.requested"), detail: date(request.requestedOn) },
            { term: text("identity.request.expires"), detail: date(request.expiresOn) },
            ...(request.cancelledOn ? [{ term: request.requestState === "Replaced" ? text("identity.request.replaced") : text("identity.request.cancelled.term"), detail: date(request.cancelledOn) }] : []),
            ...(request.decidedOn && !request.cancelledOn
              ? [{ term: text("identity.request.decided"), detail: request.decisionReason ? text("identity.request.decidedWithReason", { date: date(request.decidedOn), reason: request.decisionReason }) : date(request.decidedOn) }]
              : []),
            ...(request.replacesRequestId ? [{ term: text("identity.request.replaces"), detail: <span className="break-all">{text("identity.request.replacesValue", { id: request.replacesRequestId })}</span> }] : []),
            ...(request.replacedByRequestId ? [{ term: text("identity.request.replacedBy"), detail: <span className="break-all">{text("identity.request.replacedByValue", { id: request.replacedByRequestId })}</span> }] : []),
            { term: text("identity.request.requestId"), detail: <span className="break-all">{request.requestId}</span> },
          ]}
        />
      ) : null}
    </Dialog>
  );
}
