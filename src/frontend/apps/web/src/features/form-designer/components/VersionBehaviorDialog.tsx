import { presentError, useApi } from "@enterpriseforms/app-runtime";
import type { VersionBehavior, VersionBehaviorImpactResponse } from "@enterpriseforms/api-client";
import { Button, Dialog, LoadingBlock, RadioGroup, StatusMessage, TextInput } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { publishStatementText } from "@enterpriseforms/i18n";
import { ErrorPanel } from "../../support";
import { t as currentText, useText, type DesignerPageText } from "../i18n";
import type { PlainTextKey } from "./AddFieldDialog";

/** Same rule as the server (FormDesignerHandlers): trimmed, 3–500 characters, no control characters. */
export const VERSION_BEHAVIOR_REASON_MINIMUM = 3;
export const VERSION_BEHAVIOR_REASON_MAXIMUM = 500;

export const VERSION_BEHAVIORS: readonly VersionBehavior[] = ["Latest", "Historical", "Hybrid"];

/** Catalog keys of the plain-language label and summary of each version behaviour code (Phase C14: resolved at render). */
const VERSION_BEHAVIOR_TEXT: Record<VersionBehavior, { label: PlainTextKey; summary: PlainTextKey }> = {
  Latest: { label: "designer.behavior.label.Latest", summary: "designer.behavior.summary.Latest" },
  Historical: { label: "designer.behavior.label.Historical", summary: "designer.behavior.summary.Historical" },
  Hybrid: { label: "designer.behavior.label.Hybrid", summary: "designer.behavior.summary.Hybrid" },
};

/** The label and summary of a version behaviour in the interface language of `t`. */
export function versionBehaviorCopy(t: DesignerPageText, behavior: VersionBehavior): { label: string; summary: string } {
  const keys = VERSION_BEHAVIOR_TEXT[behavior];
  return { label: t(keys.label), summary: t(keys.summary) };
}

export function isVersionBehavior(value: string | null | undefined): value is VersionBehavior {
  return value === "Latest" || value === "Historical" || value === "Hybrid";
}

export function versionBehaviorReasonProblem(reason: string): string | null {
  const trimmed = reason.trim();
  if (trimmed.length < VERSION_BEHAVIOR_REASON_MINIMUM) {
    return currentText("designer.behavior.reasonTooShort", { minimum: VERSION_BEHAVIOR_REASON_MINIMUM });
  }
  if (trimmed.length > VERSION_BEHAVIOR_REASON_MAXIMUM) {
    return currentText("designer.behavior.reasonTooLong", { maximum: VERSION_BEHAVIOR_REASON_MAXIMUM });
  }
  if (/[\u0000-\u001f\u007f-\u009f]/.test(trimmed)) {
    return currentText("designer.behavior.reasonControl");
  }
  return null;
}

export interface VersionBehaviorTarget {
  formDefinitionId: string;
  formDefinitionName: string;
  formDefinitionRevision: number | string;
  versionBehavior: VersionBehavior;
}

/**
 * Phase C9 (CLAUDE.md §3; D9-2, D9-4, D9-7): choose which published layout the form's records are shown and edited
 * with. Before confirming, the dialog shows an approximate, record-level impact counted only over records the designer
 * can discover; no field values are inspected. The server checks the Authority's design permission and the form revision
 * the dialog was opened with (a stale one is refused, never overwritten), requires a reason, and audits the change.
 * Nothing about records, values, published versions or permissions changes.
 */
export function VersionBehaviorDialog({ target, onClose, onChanged }: { target: VersionBehaviorTarget | null; onClose: () => void; onChanged: (behavior: VersionBehavior) => void }) {
  const t = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const [selected, setSelected] = useState<VersionBehavior>("Latest");
  const [reason, setReason] = useState("");
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (target) {
      setSelected(target.versionBehavior);
      setReason("");
      setTouched(false);
    }
  }, [target]);
  const changing = target !== null && selected !== target.versionBehavior;
  const impact = useQuery<VersionBehaviorImpactResponse>({
    queryKey: ["forms", "version-behavior-impact", target?.formDefinitionId, selected],
    queryFn: ({ signal }) => api.forms.versionBehaviorImpact(target!.formDefinitionId, selected, signal).then((r) => r.result),
    enabled: changing,
    retry: false,
    staleTime: 0,
  });
  const change = useMutation({
    mutationFn: (request: { formDefinitionId: string; versionBehavior: VersionBehavior; expectedFormDefinitionRevision: number | string; changeReason: string }) =>
      api.forms.changeVersionBehavior(request.formDefinitionId, { versionBehavior: request.versionBehavior, expectedFormDefinitionRevision: request.expectedFormDefinitionRevision, changeReason: request.changeReason }).then((r) => r.result),
    onSuccess: async (detail) => {
      onChanged(isVersionBehavior(detail.summary.versionBehavior) ? detail.summary.versionBehavior : selected);
      onClose();
      await Promise.all(["forms", "records"].map((root) => queryClient.invalidateQueries({ queryKey: [root] })));
    },
    onError: async (error) => {
      // Someone else changed the form's settings: refresh so a retry starts from the current behaviour and revision.
      if (presentError(error).kind === "conflict") {
        await queryClient.invalidateQueries({ queryKey: ["forms"] });
      }
    },
  });
  const close = () => {
    change.reset();
    onClose();
  };
  const problem = versionBehaviorReasonProblem(reason);
  const submit = () => {
    setTouched(true);
    if (!target || !changing || problem) {
      return;
    }
    change.mutate({ formDefinitionId: target.formDefinitionId, versionBehavior: selected, expectedFormDefinitionRevision: target.formDefinitionRevision, changeReason: reason.trim() });
  };
  return (
    <Dialog
      open={target !== null}
      onOpenChange={(open) => (open ? undefined : close())}
      title={t("designer.behavior.title")}
      description={t("designer.behavior.description")}
      locked={change.isPending}
      footer={
        <>
          <Button variant="secondary" onClick={close} disabled={change.isPending}>
            {t("designer.behavior.cancel")}
          </Button>
          <Button busy={change.isPending} disabled={!changing} onClick={submit}>
            {t("designer.behavior.submit")}
          </Button>
        </>
      }
    >
      <form
        className="flex flex-col gap-4"
        onSubmit={(event) => {
          event.preventDefault();
          submit();
        }}
      >
        <RadioGroup
          legend={t("designer.behavior.legend")}
          name="version-behavior"
          value={selected}
          onValueChange={(value) => {
            if (isVersionBehavior(value)) {
              setSelected(value);
            }
          }}
          options={VERSION_BEHAVIORS.map((behavior) => ({
            value: behavior,
            label: (
              <span>
                {versionBehaviorCopy(t, behavior).label}
                {target?.versionBehavior === behavior ? ` ${t("designer.behavior.currentSetting")}` : ""}
                <span className="block text-sm font-normal text-muted">{versionBehaviorCopy(t, behavior).summary}</span>
              </span>
            ),
          }))}
        />
        {changing ? <ImpactSummary impact={impact.data} pending={impact.isPending} error={impact.isError ? impact.error : null} /> : null}
        {changing ? (
          <TextInput
            label={t("designer.behavior.reasonLabel")}
            value={reason}
            required
            maxLength={VERSION_BEHAVIOR_REASON_MAXIMUM}
            helpText={t("designer.behavior.reasonHelp", { minimum: VERSION_BEHAVIOR_REASON_MINIMUM, maximum: VERSION_BEHAVIOR_REASON_MAXIMUM })}
            error={touched && problem ? problem : undefined}
            onChange={(event) => {
              setReason(event.target.value);
              setTouched(true);
            }}
          />
        ) : null}
      </form>
      {change.isError ? <ErrorPanel error={change.error} /> : null}
    </Dialog>
  );
}

function ImpactSummary({ impact, pending, error }: { impact: VersionBehaviorImpactResponse | undefined; pending: boolean; error: unknown }) {
  const t = useText();
  if (error) {
    return <ErrorPanel error={error} />;
  }
  if (pending || !impact) {
    return <LoadingBlock label={t("designer.behavior.checkingImpact")} />;
  }
  const visible = Number(impact.visibleRecordCount);
  const viewChanges = Number(impact.viewLayoutChangeCount);
  const editChanges = Number(impact.editLayoutChangeCount);
  const unavailable = Number(impact.unavailableRecordCount);
  return (
    <StatusMessage tone="info" title={t("designer.behavior.impactTitle")}>
      <ul className="m-0 flex list-disc flex-col gap-1 pl-5" aria-label={t("designer.behavior.impactLabel")}>
        <li>{visible === 0 ? t("designer.behavior.noneVisible") : t("designer.behavior.visible", { count: visible })}</li>
        {visible > 0 ? <li>{viewChanges === 0 ? t("designer.behavior.viewNone") : t("designer.behavior.viewChanges", { count: viewChanges })}</li> : null}
        {visible > 0 ? <li>{editChanges === 0 ? t("designer.behavior.editNone") : t("designer.behavior.editChanges", { count: editChanges })}</li> : null}
        {impact.recordsByCreatedVersion.map((group) => (
          <li key={group.versionNumber ?? "unknown"}>
            {group.versionNumber === null || group.versionNumber === undefined
              ? t("designer.behavior.createdMissing", { count: Number(group.recordCount) })
              : t("designer.behavior.createdWith", { version: String(group.versionNumber), count: Number(group.recordCount) })}
          </li>
        ))}
        {unavailable > 0 ? <li>{t("designer.behavior.unavailable", { count: unavailable })}</li> : null}
      </ul>
      {/* Phase C14: rendered from `scopeStatementCode`; the server's English only for an unknown code, marked as English. */}
      <p className="mt-2 text-sm">{(impact.scopeStatementCode ? publishStatementText(impact.scopeStatementCode) : undefined) ?? <span lang="en">{impact.scopeStatement}</span>}</p>
    </StatusMessage>
  );
}
