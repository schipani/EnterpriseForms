import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, CheckboxGroup, Checkbox, LoadingBlock, Select, StatusMessage, TextInput } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";

const LEVELS = ["Secured", "Protected"] as const;
type Level = (typeof LEVELS)[number];
const rank = (level: string) => LEVELS.indexOf(level as Level);

/**
 * BL-DOCSEC-01 DS-2b: the organization's document security policy: which document security levels forms may offer, and the minimum
 * level. Protected (a PIN-locked document) is offered only when the server reports it available (the deployment's safeguard is on and the
 * organization's PIN key is proven); otherwise the card says so honestly and Secured stays the only choice. The save carries the policy
 * revision as its precondition (a stale save re-reads), a reason and the step-up confirmation; "Preview the impact" counts the fields and
 * documents a change would affect without changing anything.
 */
export function DocumentSecurityPolicyCard() {
  const t = useText();
  const api = useApi();
  const session = useSession();
  const queryClient = useQueryClient();
  const policy = useQuery({ queryKey: ["organization", "document-security-policy"], queryFn: () => api.organization.documentSecurityPolicy().then((r) => r.result) });
  const [permitted, setPermitted] = useState<Level[]>(["Secured"]);
  const [minimum, setMinimum] = useState<Level>("Secured");
  const [reason, setReason] = useState("");
  const [stepUp, setStepUp] = useState(false);
  const [loaded, setLoaded] = useState(false);
  useEffect(() => {
    if (policy.data && !loaded) {
      setPermitted(policy.data.permittedDocumentSecurityLevels.filter((l): l is Level => rank(l) >= 0));
      setMinimum(rank(policy.data.minimumDocumentSecurityLevel) >= 0 ? (policy.data.minimumDocumentSecurityLevel as Level) : "Secured");
      setLoaded(true);
    }
  }, [policy.data, loaded]);
  const request = { permittedDocumentSecurityLevels: permitted, minimumDocumentSecurityLevel: minimum };
  const preview = useMutation({ mutationFn: () => api.organization.previewDocumentSecurityPolicyImpact(request).then((r) => r.result) });
  const save = useMutation({
    mutationFn: () => api.organization.updateDocumentSecurityPolicy({ ...request, ...(reason.trim() ? { changeReason: reason.trim() } : {}), useDevelopmentStepUp: true }, Number(policy.data!.documentSecurityPolicyRevision)).then((r) => r.result),
    onSuccess: async () => {
      setLoaded(false);
      setStepUp(false);
      preview.reset();
      await queryClient.invalidateQueries({ queryKey: ["organization", "document-security-policy"] });
    },
    onError: (error) => {
      // A stale revision (someone else saved) re-reads the policy so the next save carries the current revision.
      void queryClient.invalidateQueries({ queryKey: ["organization", "document-security-policy"] });
      void error;
    },
  });
  const canManage = session.hasCapability("organization.manage");
  if (policy.isPending) {
    return <LoadingBlock label={t("organizations.documentSecurity.loading")} />;
  }
  if (policy.isError) {
    return <ErrorPanel error={policy.error} onRetry={() => void policy.refetch()} />;
  }
  const available = policy.data.availableDocumentSecurityLevels;
  const protectedAvailable = available.includes("Protected");
  const levelLabel = (level: Level) => t(`organizations.documentSecurity.level.${level}`);
  const valid = permitted.length > 0 && permitted.every((l) => rank(l) >= rank(minimum)) && permitted.includes(minimum);
  const change = () => {
    preview.reset();
    save.reset();
  };
  const impact = preview.data;
  return (
    <Card variant="form" title={<span id="document-security-policy-heading">{t("organizations.documentSecurity.title")}</span>} aria-labelledby="document-security-policy-heading">
      <div className="flex flex-wrap gap-2">
        <Badge tone={policy.data.isDefaultPolicy ? "warning" : "success"}>{policy.data.isDefaultPolicy ? t("organizations.documentSecurity.default") : t("organizations.documentSecurity.configured")}</Badge>
        <Badge tone="neutral">{t("organizations.dataProtection.revision", { revision: String(policy.data.documentSecurityPolicyRevision) })}</Badge>
      </div>
      <p className="text-help text-muted">{t("organizations.documentSecurity.intro")}</p>
      <CheckboxGroup
        legend={t("organizations.documentSecurity.permitted")}
        columns={1}
        options={LEVELS.map((level) => ({
          value: level,
          label: levelLabel(level),
          checked: permitted.includes(level),
          disabled: !canManage || !available.includes(level),
          helpText: t(`organizations.documentSecurity.levelHelp.${level}`),
        }))}
        onCheckedChange={(value, checked) => {
          change();
          setPermitted((current) => (checked ? [...current.filter((l) => l !== value), value as Level] : current.filter((l) => l !== value)));
        }}
      />
      <Select
        label={t("organizations.documentSecurity.minimum")}
        value={minimum}
        disabled={!canManage}
        options={LEVELS.filter((level) => available.includes(level)).map((level) => ({ value: level, label: levelLabel(level) }))}
        onValueChange={(value) => {
          change();
          setMinimum(value as Level);
        }}
        helpText={t("organizations.documentSecurity.minimumHelp")}
      />
      {!protectedAvailable ? (
        <StatusMessage tone="info" title={t("organizations.documentSecurity.protectedUnavailableTitle")} announce={false}>
          <p>{t("organizations.documentSecurity.protectedUnavailableBody")}</p>
        </StatusMessage>
      ) : null}
      {!valid ? <StatusMessage tone="warning" title={t("organizations.documentSecurity.invalid")} /> : null}
      {impact ? (
        <StatusMessage tone={impact.proposalRefusalReasonCode ? "warning" : "info"} title={t("organizations.documentSecurity.impactTitle")}>
          {impact.proposalRefusalReasonCode ? (
            <p>{t("organizations.documentSecurity.impactRefused")}</p>
          ) : (
            <ul className="list-disc pl-5">
              <li>{t("organizations.documentSecurity.impactFields", { count: Number(impact.fieldsWithChangedEffectiveSettings) })}</li>
              <li>{t("organizations.documentSecurity.impactNoNew", { count: Number(impact.fieldsAcceptingNoNewDocuments) })}</li>
              <li>{t("organizations.documentSecurity.impactDocuments", { count: Number(impact.documentsBelowNewMinimum) })}</li>
            </ul>
          )}
          <p className="text-help">{t("organizations.documentSecurity.impactNote")}</p>
        </StatusMessage>
      ) : null}
      {preview.isError ? <ErrorPanel error={preview.error} /> : null}
      {!canManage ? <StatusMessage tone="info" title={t("organizations.dataProtection.readOnlyTitle")}>{t("organizations.dataProtection.readOnlyBody")}</StatusMessage> : null}
      {canManage ? (
        <>
          <TextInput label={t("organizations.documentSecurity.reason")} value={reason} maxLength={500} onChange={(event) => setReason(event.target.value)} helpText={t("organizations.documentSecurity.reasonHelp")} />
          <Checkbox label={t("organizations.documentSecurity.stepUpLabel")} checked={stepUp} onCheckedChange={(checked) => setStepUp(checked === true)} helpText={t("organizations.documentSecurity.stepUpHelp")} />
        </>
      ) : null}
      {save.isError ? <ErrorPanel error={save.error} /> : null}
      {save.isSuccess ? <StatusMessage tone="success" title={t("organizations.documentSecurity.saved")} /> : null}
      {canManage ? (
        <div className="flex flex-wrap gap-2">
          <Button variant="secondary" busy={preview.isPending} disabled={!valid} onClick={() => preview.mutate()}>
            {t("organizations.documentSecurity.preview")}
          </Button>
          {/* A5 (G0 row 8): the page keeps one primary Save (the data-protection floor above); this form's Save is secondary. */}
          <Button variant="secondary" busy={save.isPending} disabled={!valid || !stepUp} onClick={() => save.mutate()}>
            {t("organizations.documentSecurity.save")}
          </Button>
        </div>
      ) : null}
    </Card>
  );
}
