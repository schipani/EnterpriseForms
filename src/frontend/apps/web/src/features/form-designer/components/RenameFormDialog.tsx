import { presentError, useApi } from "@enterpriseforms/app-runtime";
import { langAttributes } from "@enterpriseforms/i18n";
import { Button, Dialog, TextInput } from "@enterpriseforms/ui";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { ErrorPanel } from "../../support";
import { t as text, useText } from "../i18n";

/** Same rule as the server (FormDefinitionNameRules): trimmed, 1–200 characters, no control characters. */
export const FORM_NAME_MAXIMUM_LENGTH = 200;

/** The problem with a proposed form name, in the rendered interface language, or null when the name is acceptable. */
export function formNameProblem(name: string): string | null {
  const trimmed = name.trim();
  if (trimmed.length === 0) {
    return text("designer.rename.problemEmpty");
  }
  if (trimmed.length > FORM_NAME_MAXIMUM_LENGTH) {
    return text("designer.rename.problemTooLong", { maxLength: FORM_NAME_MAXIMUM_LENGTH });
  }
  if (/[\u0000-\u001f\u007f-\u009f]/.test(trimmed)) {
    return text("designer.rename.problemControl");
  }
  return null;
}

export interface RenameFormTarget {
  formDefinitionId: string;
  formDefinitionName: string;
  formDefinitionRevision: number | string;
  /** The language of `formDefinitionName` (the form's name source language), when the caller knows it (Phase C14 §3.5). */
  formNameSourceLanguage?: string | null | undefined;
}

/**
 * Rename a form (display name only). Used by the Forms list and the Form Designer. Published versions, records,
 * permissions, sharing and history are unchanged and no new version is created; the server checks the Authority's
 * design permission, the revision the dialog was opened with (a stale one is refused, never overwritten) and audits
 * the change. On success every cached list or page that shows form names is refreshed.
 */
export function RenameFormDialog({ target, onClose, onRenamed }: { target: RenameFormTarget | null; onClose: () => void; onRenamed: (name: string) => void }) {
  const t = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const [name, setName] = useState("");
  const [touched, setTouched] = useState(false);
  useEffect(() => {
    if (target) {
      setName(target.formDefinitionName);
      setTouched(false);
    }
  }, [target]);
  const rename = useMutation({
    mutationFn: (request: { formDefinitionId: string; formDefinitionName: string; expectedFormDefinitionRevision: number | string }) =>
      api.forms.rename(request.formDefinitionId, { formDefinitionName: request.formDefinitionName, expectedFormDefinitionRevision: request.expectedFormDefinitionRevision }).then((r) => r.result),
    onSuccess: async (detail) => {
      onRenamed(detail.summary.formDefinitionName);
      onClose();
      await Promise.all(["forms", "records", "dashboard", "search", "related"].map((root) => queryClient.invalidateQueries({ queryKey: [root] })));
    },
    onError: async (error) => {
      // A conflict means someone else renamed it: refresh so a retry starts from the current name and revision.
      if (presentError(error).kind === "conflict") {
        await queryClient.invalidateQueries({ queryKey: ["forms"] });
      }
    },
  });
  const close = () => {
    rename.reset();
    onClose();
  };
  const problem = formNameProblem(name);
  const unchanged = target !== null && name.trim() === target.formDefinitionName;
  const submit = () => {
    setTouched(true);
    if (!target || problem || unchanged) {
      return;
    }
    rename.mutate({ formDefinitionId: target.formDefinitionId, formDefinitionName: name.trim(), expectedFormDefinitionRevision: target.formDefinitionRevision });
  };
  return (
    <Dialog
      open={target !== null}
      onOpenChange={(open) => (open ? undefined : close())}
      title={t("designer.rename.title")}
      description={t("designer.rename.description")}
      locked={rename.isPending}
      footer={
        <>
          <Button variant="secondary" onClick={close} disabled={rename.isPending}>
            {t("designer.rename.cancel")}
          </Button>
          <Button busy={rename.isPending} disabled={unchanged} onClick={submit}>
            {t("designer.rename.save")}
          </Button>
        </>
      }
    >
      <p className="m-0 text-sm">
        <span className="font-medium">{t("designer.rename.currentName")}</span>{" "}
        {/* The source name, in the form's name source language (bidi-isolated). */}
        <bdi className="break-words" {...(target?.formNameSourceLanguage ? langAttributes(target.formNameSourceLanguage) : { dir: "auto" as const })}>
          {target?.formDefinitionName}
        </bdi>
      </p>
      <form
        onSubmit={(event) => {
          event.preventDefault();
          submit();
        }}
      >
        <TextInput
          label={t("designer.rename.newName")}
          value={name}
          required
          maxLength={FORM_NAME_MAXIMUM_LENGTH}
          helpText={t("designer.rename.help", { maxLength: FORM_NAME_MAXIMUM_LENGTH })}
          error={touched && problem ? problem : undefined}
          onChange={(event) => {
            setName(event.target.value);
            setTouched(true);
          }}
        />
      </form>
      {rename.isError ? <ErrorPanel error={rename.error} /> : null}
    </Dialog>
  );
}
