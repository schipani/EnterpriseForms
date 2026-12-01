import type { FormAuthorityRegistrationResponse } from "@enterpriseforms/api-client";
import { useApi } from "@enterpriseforms/app-runtime";
import { Button, StatusMessage } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { ErrorPanel } from "../../support";
import { lookup, useText } from "../i18n";
import type { PlainTextKey } from "./AddFieldDialog";

export const authorityRegistrationKey = (formDefinitionId: string) => ["forms", formDefinitionId, "authority-registration"] as const;

/** Catalog keys of the recovery outcome codes; an unknown outcome gets the generic "available again" message. */
const OUTCOME_TEXT_KEY: Readonly<Record<string, PlainTextKey>> = {
  AlreadyRegistered: "designer.registration.outcome.AlreadyRegistered",
  Registered: "designer.registration.outcome.Registered",
  Abandoned: "designer.registration.outcome.Abandoned",
  NotRecoverable: "designer.registration.outcome.NotRecoverable",
};

/**
 * C-188 BF-1: shown to designers when the form's current published version is not registered with the Authorization Authority.
 * While a registration is pending, field search on the form is unavailable (the Authority fails closed); "Retry registration"
 * completes it without publishing again. Nothing is shown when the version is registered or the form is unpublished.
 * C-191: "RecoveryBlocked" (the published version no longer matches what the Authority staged) offers no retry: only an exceptional,
 * separately authorized repair can end it, so the notice says so and tells the designer whom to contact.
 */
export function AuthorityRegistrationNotice({ formDefinitionId }: { formDefinitionId: string }) {
  const t = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const status = useQuery<FormAuthorityRegistrationResponse>({
    queryKey: authorityRegistrationKey(formDefinitionId),
    queryFn: ({ signal }) => api.forms.authorityRegistration(formDefinitionId, signal).then((r) => r.result),
  });
  const recover = useMutation({
    mutationFn: () => api.forms.recoverAuthorityRegistration(formDefinitionId).then((r) => r.result),
    onSuccess: (result) => queryClient.setQueryData(authorityRegistrationKey(formDefinitionId), result),
  });

  const result = recover.data;
  const state = (result ?? status.data)?.registrationState;
  if (result?.outcome && result.registrationState === "Registered") {
    const outcomeKey = Object.prototype.hasOwnProperty.call(OUTCOME_TEXT_KEY, result.outcome) ? OUTCOME_TEXT_KEY[result.outcome] : undefined;
    return (
      <StatusMessage tone="success" title={t("designer.registration.completeTitle")} actions={<Button size="sm" variant="ghost" onClick={() => recover.reset()}>{t("designer.registration.dismiss")}</Button>}>
        {outcomeKey ? t(outcomeKey) : t("designer.registration.outcomeDefault")}
      </StatusMessage>
    );
  }

  if (state === "RecoveryBlocked" || result?.outcome === "RecoveryBlocked") {
    return (
      <StatusMessage tone="danger" title={t("designer.registration.blockedTitle")}>
        {t("designer.registration.blockedBody")}
      </StatusMessage>
    );
  }

  if (state !== "Pending" && state !== "NotRegistered") {
    return null;
  }

  const pending = state === "Pending";
  return (
    <StatusMessage
      tone="warning"
      title={pending ? t("designer.registration.pendingTitle") : t("designer.registration.neverTitle")}
      actions={
        pending ? (
          <Button size="sm" variant="secondary" busy={recover.isPending} onClick={() => recover.mutate()}>
            {t("designer.registration.retry")}
          </Button>
        ) : undefined
      }
    >
      {pending ? t("designer.registration.pendingBody") : t("designer.registration.neverBody")}
      {result?.outcome === "Refused" ? (
        <>
          {" "}
          <RefusalReason code={result.failureReason ?? null} />
        </>
      ) : null}
      {result?.outcome === "NotRecoverable" ? ` ${t("designer.registration.outcome.NotRecoverable")}` : null}
      {recover.isError ? <ErrorPanel error={recover.error} /> : null}
    </StatusMessage>
  );
}

/**
 * Why the Authority refused the registration recovery, by the server's reason code (Phase C14 §3.3). A code this client does not
 * know is shown as the code itself, marked as a technical identifier.
 */
function RefusalReason({ code }: { code: string | null }) {
  const t = useText();
  if (!code) {
    return <>{t("designer.registration.refused", { reason: t("designer.registration.noReason") })}</>;
  }
  const known = lookup(`designer.registration.reason.${code}`);
  if (known) {
    return <>{known}</>;
  }
  const [before = "", after = ""] = t("designer.registration.refused", { reason: "\u0000" }).split("\u0000");
  return (
    <>
      {before}
      <code lang="en">{code}</code>
      {after}
    </>
  );
}
