import { presentError } from "@enterpriseforms/app-runtime";
import { langAttributes } from "@enterpriseforms/i18n";
import { Button, Checkbox, Dialog, StatusMessage, TextInput } from "@enterpriseforms/ui";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { ErrorPanel } from "../../support";
import { useText } from "./i18n";
import { useFormLifecycleApi } from "./formLifecycleApi";

export interface ArchiveFormTarget {
  formDefinitionId: string;
  formDefinitionName: string;
  formDefinitionRevision: number | string;
  formNameSourceLanguage?: string | null | undefined;
  /** True: the form is archived now and the dialog unarchives it. */
  archived: boolean;
}

const REASON_MINIMUM = 3;
const REASON_MAXIMUM = 500;

/**
 * Phase C16 (OD-AI-7): archive or unarchive a form. Needs the design permission on the form and the organization owner, a reason and
 * the step-up confirmation (development-only stand-in for a passkey confirmation); the Authority decides. Archiving stops new records
 * (create, child create, import); existing records stay readable, editable and shareable and published versions are untouched.
 */
export function ArchiveFormDialog({ target, onClose, onDone }: { target: ArchiveFormTarget | null; onClose: () => void; onDone: (archived: boolean) => void }) {
  const t = useText();
  const api = useFormLifecycleApi();
  const queryClient = useQueryClient();
  const [reason, setReason] = useState("");
  const [stepUp, setStepUp] = useState(false);
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (target) {
      setReason("");
      setStepUp(false);
      setTouched(false);
    }
  }, [target]);
  const change = useMutation({
    mutationFn: (request: ArchiveFormTarget & { changeReason: string; useDevelopmentStepUp: boolean }) =>
      api.changeArchiveState(request.formDefinitionId, !request.archived, { expectedFormDefinitionRevision: Number(request.formDefinitionRevision), changeReason: request.changeReason, useDevelopmentStepUp: request.useDevelopmentStepUp }),
    onSuccess: async (_detail, request) => {
      onDone(!request.archived);
      onClose();
      await Promise.all(["forms", "records", "dashboard", "imports"].map((root) => queryClient.invalidateQueries({ queryKey: [root] })));
    },
    onError: async (error) => {
      if (presentError(error).kind === "conflict") {
        await queryClient.invalidateQueries({ queryKey: ["forms"] });
      }
    },
  });
  const close = () => {
    change.reset();
    onClose();
  };
  const trimmed = reason.trim();
  const reasonProblem = trimmed.length < REASON_MINIMUM || trimmed.length > REASON_MAXIMUM ? t("formLifecycle.form.reasonProblem", { minLength: REASON_MINIMUM, maxLength: REASON_MAXIMUM }) : null;
  const archiving = target ? !target.archived : true;
  const submit = () => {
    setTouched(true);
    if (!target || reasonProblem || !stepUp) {
      return;
    }
    change.mutate({ ...target, changeReason: trimmed, useDevelopmentStepUp: stepUp });
  };
  return (
    <Dialog
      open={target !== null}
      onOpenChange={(open) => (open ? undefined : close())}
      title={t(archiving ? "formLifecycle.form.archiveTitle" : "formLifecycle.form.unarchiveTitle")}
      description={t(archiving ? "formLifecycle.form.archiveDescription" : "formLifecycle.form.unarchiveDescription")}
      locked={change.isPending}
      footer={
        <>
          <Button variant="secondary" onClick={close} disabled={change.isPending}>
            {t("formLifecycle.common.cancel")}
          </Button>
          <Button variant={archiving ? "danger" : "primary"} busy={change.isPending} disabled={!stepUp} onClick={submit}>
            {t(archiving ? "formLifecycle.form.archiveConfirm" : "formLifecycle.form.unarchiveConfirm")}
          </Button>
        </>
      }
    >
      <p className="m-0 text-sm">
        <span className="font-medium">{t("formLifecycle.form.formLabel")}</span>{" "}
        <bdi className="break-words" {...(target?.formNameSourceLanguage ? langAttributes(target.formNameSourceLanguage) : { dir: "auto" as const })}>
          {target?.formDefinitionName}
        </bdi>
      </p>
      {archiving ? (
        <StatusMessage tone="warning" title={t("formLifecycle.form.archiveWarningTitle")}>
          {t("formLifecycle.form.archiveWarning")}
        </StatusMessage>
      ) : null}
      <form
        onSubmit={(event) => {
          event.preventDefault();
          submit();
        }}
      >
        <TextInput
          label={t("formLifecycle.form.reason")}
          value={reason}
          required
          maxLength={REASON_MAXIMUM}
          helpText={t("formLifecycle.form.reasonHelp", { minLength: REASON_MINIMUM, maxLength: REASON_MAXIMUM })}
          error={touched && reasonProblem ? reasonProblem : undefined}
          onChange={(event) => setReason(event.target.value)}
        />
      </form>
      <Checkbox label={t("formLifecycle.form.stepUpLabel")} checked={stepUp} onCheckedChange={(checked) => setStepUp(checked === true)} helpText={t("formLifecycle.form.stepUpHelp")} />
      {change.isError ? <ErrorPanel error={change.error} /> : null}
    </Dialog>
  );
}
