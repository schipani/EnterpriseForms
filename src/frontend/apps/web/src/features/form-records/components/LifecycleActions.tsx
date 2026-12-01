import { useApi, presentError } from "@enterpriseforms/app-runtime";
import type { RecordLifecycleTransition, RecordProjectionResponse } from "@enterpriseforms/api-client";
import { ActionIcons, Button, Dialog, TextInput } from "@enterpriseforms/ui";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { t, useText } from "../i18n";

/**
 * Submit, Reopen, Archive and Unarchive (Phase C6 M1). Which actions appear comes from the server's verified lifecycle
 * state (owner only); hiding a button is a convenience, never the control — every transition is decided again by the
 * server from the Authority-verified signed header. Each action confirms first; Reopen needs a reason.
 */

interface TransitionCopy {
  readonly transition: RecordLifecycleTransition;
  /** Key into ActionIcons for the header button. */
  readonly icon: keyof typeof ActionIcons;
  /** The server's transition name (what AllowedTransitions lists). */
  readonly name: string;
  readonly button: string;
  readonly title: string;
  readonly body: string;
  readonly confirm: string;
  readonly done: string;
  readonly variant: "primary" | "secondary";
  /** "required" asks for a reason before confirming; "optional" offers one. */
  readonly reason?: "required" | "optional";
}

type TransitionName = "Submit" | "Reopen" | "Archive" | "Unarchive";

/**
 * The copy of one transition, read from the catalog in the rendered interface language each time it is used (Phase C14): the
 * texts are getters, so a language change applies without rebuilding this list.
 */
function transition(name: TransitionName, rest: Pick<TransitionCopy, "transition" | "icon" | "variant" | "reason">): TransitionCopy {
  return {
    ...rest,
    name,
    get button() {
      return t(`formRecords.lifecycle.${name}.button`);
    },
    get title() {
      return t(`formRecords.lifecycle.${name}.title`);
    },
    get body() {
      return t(`formRecords.lifecycle.${name}.body`);
    },
    get confirm() {
      return t(`formRecords.lifecycle.${name}.confirm`);
    },
    get done() {
      return t(`formRecords.lifecycle.${name}.done`);
    },
  };
}

export const TRANSITIONS: readonly TransitionCopy[] = [
  transition("Submit", { transition: "submit", icon: "submit", variant: "primary" }),
  transition("Reopen", { transition: "reopen", icon: "reopen", variant: "secondary", reason: "required" }),
  transition("Archive", { transition: "archive", icon: "archive", variant: "secondary", reason: "optional" }),
  transition("Unarchive", { transition: "unarchive", icon: "unarchive", variant: "primary" }),
];

export function LifecycleActions({ formRecordId, data, onDone }: { formRecordId: string; data: RecordProjectionResponse; onDone: (message: string) => void }) {
  // Subscribes to the interface language: the transition texts below are read from the catalog when rendered.
  useText();
  const allowed = data.lifecycle?.allowedTransitions ?? [];
  const [active, setActive] = useState<TransitionCopy | null>(null);
  if (allowed.length === 0) {
    return null;
  }
  return (
    <>
      {TRANSITIONS.filter((copy) => allowed.includes(copy.name)).map((copy) => (
        <Button key={copy.name} variant={copy.variant} icon={ActionIcons[copy.icon]} onClick={() => setActive(copy)}>
          {copy.button}
        </Button>
      ))}
      {active ? <LifecycleDialog key={active.name} copy={active} formRecordId={formRecordId} data={data} onClose={() => setActive(null)} onDone={onDone} /> : null}
    </>
  );
}

function LifecycleDialog({ copy, formRecordId, data, onClose, onDone }: { copy: TransitionCopy; formRecordId: string; data: RecordProjectionResponse; onClose: () => void; onDone: (message: string) => void }) {
  const text = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const [reason, setReason] = useState("");
  const labelsByKey = new Map(data.fields.map((field) => [field.fieldKey, field.fieldDisplayName]));
  const mutation = useMutation({
    mutationFn: () =>
      api.records
        .lifecycle(copy.transition, formRecordId, {
          expectedContentRevision: Number(data.record.contentRevision),
          expectedStatus: data.lifecycle?.status ?? null,
          reason: reason.trim() === "" ? null : reason.trim(),
          // Phase C9 (D9-5): Submit validates against the record's edit layout; a newer one since this page loaded is refused.
          expectedLayoutVersionId: copy.transition === "submit" ? (data.editLayoutVersionId ?? null) : null,
        })
        .then((r) => r.result),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ["records"] });
      onClose();
      onDone(copy.done);
    },
    onError: async (error) => {
      // The layout changed under the page: refresh it so a retry validates against the current edit layout.
      if (presentError(error).code === "EDIT_LAYOUT_CHANGED") {
        await queryClient.invalidateQueries({ queryKey: ["records"] });
      }
    },
  });
  const presented = mutation.isError ? presentError(mutation.error) : null;
  const reasonMissing = copy.reason === "required" && reason.trim().length === 0;
  return (
    <Dialog
      open
      onOpenChange={(open) => (open ? undefined : onClose())}
      title={copy.title}
      description={copy.body}
      locked={mutation.isPending}
      footer={
        <>
          <Button variant="secondary" onClick={onClose} disabled={mutation.isPending}>
            {text("formRecords.common.cancel")}
          </Button>
          <Button busy={mutation.isPending} disabled={reasonMissing} onClick={() => mutation.mutate()}>
            {copy.confirm}
          </Button>
        </>
      }
    >
      {copy.reason ? <TextInput label={copy.reason === "required" ? text("formRecords.lifecycle.reason") : text("formRecords.lifecycle.reasonOptional")} value={reason} required={copy.reason === "required"} maxLength={500} helpText={text("formRecords.lifecycle.reasonHelp")} onChange={(event) => setReason(event.target.value)} /> : null}
      {mutation.isError ? (
        <div className="flex flex-col gap-2">
          <ErrorPanel error={mutation.error} />
          {presented && presented.fieldKeys.length > 0 ? (
            <div>
              <p className="text-sm font-medium">{text("formRecords.lifecycle.fixFields")}</p>
              <ul className="list-disc pl-5 text-sm">
                {presented.fieldKeys.map((key) => (
                  <li key={key}>{labelsByKey.get(key) ?? key}</li>
                ))}
              </ul>
            </div>
          ) : null}
        </div>
      ) : null}
    </Dialog>
  );
}
