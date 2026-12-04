import type { FieldDefinitionResponse } from "@enterpriseforms/api-client";
import { Badge, Button, StatusMessage, TextInput } from "@enterpriseforms/ui";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";
import { useFormLifecycleApi, type FieldLifecycleStatus } from "./formLifecycleApi";

/** The badge tone of a field lifecycle code (Deprecated warns, Retired is a hard stop for new versions). */
export function fieldLifecycleTone(status: string): "neutral" | "warning" | "danger" {
  return status === "Retired" ? "danger" : status === "Deprecated" ? "warning" : "neutral";
}

const WARNING_KEY = {
  Available: "designer.lifecycle.reinstateWarning",
  Deprecated: "designer.lifecycle.deprecateWarning",
  Retired: "designer.lifecycle.retireWarning",
} as const satisfies Record<FieldLifecycleStatus, string>;

const ACTION_KEY = {
  Available: "designer.lifecycle.reinstate",
  Deprecated: "designer.lifecycle.deprecate",
  Retired: "designer.lifecycle.retire",
} as const satisfies Record<FieldLifecycleStatus, string>;

/**
 * Phase C16 (OD-AI-8, CLAUDE.md §2.2): the field's lifecycle and the designer's Deprecate / Retire / Reinstate actions. Each action is
 * confirmed after its warning; values, attachments and history are never touched. A retired field still placed in the draft blocks the
 * next publish (the server lists it), so the warning says so.
 */
export function FieldLifecycleSection({ formDefinitionId, field, canDesign, placed }: { formDefinitionId: string; field: FieldDefinitionResponse; canDesign: boolean; placed: boolean }) {
  const t = useText();
  const api = useFormLifecycleApi();
  const queryClient = useQueryClient();
  const [pending, setPending] = useState<FieldLifecycleStatus | null>(null);
  const [reason, setReason] = useState("");
  const change = useMutation({
    mutationFn: (target: FieldLifecycleStatus) => api.changeFieldLifecycle(formDefinitionId, field.fieldDefinitionId, { lifecycleStatus: target, expectedFieldRevision: Number(field.fieldDefinitionRevision), changeReason: reason.trim() || null }),
    onSuccess: async () => {
      setPending(null);
      setReason("");
      await queryClient.invalidateQueries({ queryKey: ["forms", formDefinitionId] });
    },
  });
  const current = field.lifecycleStatus;
  const targets = (["Available", "Deprecated", "Retired"] as const).filter((status) => status !== current);
  return (
    <section aria-labelledby={`field-lifecycle-${field.fieldDefinitionId}`} className="flex flex-col gap-3 border-t border-line pt-3">
      <h3 id={`field-lifecycle-${field.fieldDefinitionId}`} className="m-0 text-sm font-semibold">
        {t("designer.lifecycle.fieldHeading")}
      </h3>
      <p className="m-0 flex flex-wrap items-center gap-2 text-sm">
        <Badge tone={fieldLifecycleTone(current)}>{current === "Retired" ? t("designer.fields.lifecycle.Retired") : current === "Deprecated" ? t("designer.fields.lifecycle.Deprecated") : current === "Available" ? t("designer.fields.lifecycle.Available") : current}</Badge>
        <span className="text-muted">{t(current === "Retired" ? "designer.lifecycle.retiredNow" : current === "Deprecated" ? "designer.lifecycle.deprecatedNow" : "designer.lifecycle.availableNow")}</span>
      </p>
      {current === "Retired" && placed ? (
        <StatusMessage tone="danger" title={t("designer.lifecycle.retiredPlacedTitle")}>
          {t("designer.lifecycle.retiredPlaced")}
        </StatusMessage>
      ) : null}
      {canDesign && pending === null ? (
        <div className="flex flex-wrap gap-2">
          {targets.map((target) => (
            <Button key={target} size="sm" variant={target === "Retired" ? "danger" : "secondary"} onClick={() => setPending(target)}>
              {t(ACTION_KEY[target])}
            </Button>
          ))}
        </div>
      ) : null}
      {pending !== null ? (
        <div className="flex flex-col gap-3">
          <StatusMessage tone={pending === "Available" ? "info" : "warning"} title={t(ACTION_KEY[pending])}>
            {t(WARNING_KEY[pending])}
          </StatusMessage>
          <TextInput label={t("designer.lifecycle.fieldReason")} value={reason} maxLength={500} helpText={t("designer.lifecycle.fieldReasonHelp")} onChange={(event) => setReason(event.target.value)} />
          <div className="flex flex-wrap gap-2">
            <Button size="sm" variant={pending === "Retired" ? "danger" : "primary"} busy={change.isPending} onClick={() => change.mutate(pending)}>
              {t("designer.lifecycle.confirm", { action: t(ACTION_KEY[pending]) })}
            </Button>
            <Button
              size="sm"
              variant="secondary"
              disabled={change.isPending}
              onClick={() => {
                change.reset();
                setPending(null);
              }}
            >
              {t("designer.rename.cancel")}
            </Button>
          </div>
        </div>
      ) : null}
      {change.isError ? <ErrorPanel error={change.error} /> : null}
    </section>
  );
}
