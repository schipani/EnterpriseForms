import { useApi } from "@enterpriseforms/app-runtime";
import { Button, Checkbox, Dialog, Select, StatusMessage, TextInput, errorTextClass, getActiveFormatter, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { t, useText, type IdentityText } from "../i18n";

const ENTRA_ISSUER = /^https:\/\/(login\.microsoftonline\.com|sts\.windows\.net)\//i;
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const SUBJECT = /^[A-Za-z0-9][A-Za-z0-9._:-]{0,127}$/;

/** Same rule as the Authority: the identity provider's immutable subject (a GUID object id for Microsoft Entra), never an email. */
export function subjectProblem(issuer: string, subject: string, text: IdentityText = t): string | null {
  const value = subject.trim();
  if (value.length === 0) {
    return text("identity.addUser.subjectMissing");
  }
  if (value.includes("@")) {
    return text("identity.addUser.subjectEmail");
  }
  if (ENTRA_ISSUER.test(issuer)) {
    return GUID.test(value) ? null : text("identity.addUser.subjectEntra");
  }
  return SUBJECT.test(value) ? null : text("identity.addUser.subjectCharacters");
}

/**
 * Add user (C8 M2, AC-7.4). Records an owner's request for a person of the organization's identity provider tenant; it
 * grants nothing. Two operator approvals (development and test environments only, until production privileged access
 * exists) create the membership. Membership is not sign-in: a real Microsoft Entra account can sign in only once the Entra
 * integration (PB-08) exists. No password is ever created.
 */
export function AddUserDialog({
  open,
  issuer,
  operational,
  operatorApprovalOperational,
  initial,
  onClose,
  onDone,
}: {
  open: boolean;
  issuer: string | null | undefined;
  operational: boolean;
  operatorApprovalOperational: boolean;
  /** Pre-filled values for "Create new request" after a rejected, expired or cancelled request (still editable; a new request, nothing is carried over). */
  initial?: { subject: string; name: string; role: string | null } | undefined;
  onClose: () => void;
  onDone: (message: string) => void;
}) {
  useFormatter();
  const text = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const [subject, setSubject] = useState(initial?.subject ?? "");
  const [name, setName] = useState(initial?.name ?? "");
  const [role, setRole] = useState(initial?.role === "Designer" ? "Designer" : "none");
  const [reason, setReason] = useState("");
  const [stepUp, setStepUp] = useState(false);
  const [touched, setTouched] = useState(false);
  const mutation = useMutation({
    mutationFn: () =>
      api.organization
        .requestMembership({
          subjectIdentifier: subject.trim(),
          displayNameHint: name.trim(),
          initialRoleName: role === "Designer" ? "Designer" : null,
          reason: reason.trim(),
          useDevelopmentStepUp: stepUp,
        })
        .then((r) => r.result),
    onSuccess: async (outcome) => {
      onDone(text("identity.addUser.done", { name: name.trim(), date: getActiveFormatter().date(outcome.expiresOn ?? Date.now()) }));
      close();
      await queryClient.invalidateQueries({ queryKey: ["organization"] });
    },
  });
  const close = () => {
    setSubject(initial?.subject ?? "");
    setName(initial?.name ?? "");
    setRole(initial?.role === "Designer" ? "Designer" : "none");
    setReason("");
    setStepUp(false);
    setTouched(false);
    mutation.reset();
    onClose();
  };
  const problem = subjectProblem(issuer ?? "", subject, text);
  const nameProblem = name.trim().length === 0 ? text("identity.common.nameMissing") : null;
  const ready = !problem && !nameProblem && reason.trim().length >= 3 && operational && stepUp && !!issuer;
  return (
    <Dialog
      open={open}
      onOpenChange={(next) => (next ? undefined : close())}
      title={text("identity.addUser.title")}
      description={text("identity.addUser.description")}
      locked={mutation.isPending}
      footer={
        <>
          <Button variant="secondary" onClick={close} disabled={mutation.isPending}>
            {text("identity.common.cancel")}
          </Button>
          <Button
            busy={mutation.isPending}
            disabled={!operational || !issuer}
            onClick={() => {
              setTouched(true);
              if (ready) {
                mutation.mutate();
              }
            }}
          >
            {text("identity.addUser.submit")}
          </Button>
        </>
      }
    >
      <TextInput label={text("identity.common.identityProvider")} value={issuer ?? text("identity.addUser.notConfigured")} readOnly helpText={text("identity.addUser.providerHelp")} />
      <TextInput
        label={text("identity.common.objectId")}
        value={subject}
        required
        autoComplete="off"
        spellCheck={false}
        helpText={text("identity.addUser.objectIdHelp")}
        error={touched && problem ? problem : undefined}
        onChange={(event) => setSubject(event.target.value)}
      />
      <TextInput
        label={text("identity.common.name")}
        value={name}
        required
        maxLength={200}
        helpText={text("identity.common.nameHelp")}
        error={touched && nameProblem ? nameProblem : undefined}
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
        helpText={text("identity.common.requestReasonHelp")}
        error={touched && reason.trim().length < 3 ? text("identity.common.reasonMissing") : undefined}
        onChange={(event) => setReason(event.target.value)}
      />
      <StatusMessage tone="info" title={text("identity.addUser.notSignInTitle")}>
        {text("identity.addUser.notSignInBody")} {operatorApprovalOperational ? text("identity.addUser.operatorAvailable") : text("identity.addUser.operatorUnavailable")}
      </StatusMessage>
      {operational ? (
        <Checkbox
          label={text("identity.common.stepUpLabel")}
          checked={stepUp}
          onCheckedChange={(checked) => setStepUp(checked === true)}
          helpText={text("identity.common.stepUpHelp")}
        />
      ) : (
        <StatusMessage tone="info" title={text("identity.common.notAvailableTitle")}>
          {text("identity.addUser.stepUpUnavailable")}
        </StatusMessage>
      )}
      {touched && operational && !stepUp ? <p className={errorTextClass}>{text("identity.common.stepUpMissing")}</p> : null}
      {mutation.isError ? <ErrorPanel error={mutation.error} /> : null}
    </Dialog>
  );
}
