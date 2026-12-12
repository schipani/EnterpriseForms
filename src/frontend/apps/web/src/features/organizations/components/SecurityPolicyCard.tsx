import { useApi, useSession } from "@enterpriseforms/app-runtime";
import { Badge, Button, Card, Checkbox, LoadingBlock, Select, StatusMessage, TextArea, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";
import { classificationText } from "./OverviewCards";

const CLASSIFICATIONS = ["Public", "Internal", "Confidential", "Restricted"] as const;

/**
 * Organization data-protection policy (ADR-PB-004): the minimum classification designers may assign and whether
 * Public/Internal fields may be stored as plaintext at all. Until the owner saves it, it is the documented development
 * default and says so. Changing it is audited; it never changes how stored values are protected.
 */
export function SecurityPolicyCard() {
  const formatter = useFormatter();
  const t = useText();
  const api = useApi();
  const session = useSession();
  const queryClient = useQueryClient();
  const policy = useQuery({ queryKey: ["organization", "security-policy"], queryFn: () => api.organization.securityPolicy().then((r) => r.result) });
  const [minimum, setMinimum] = useState("Internal");
  const [plaintext, setPlaintext] = useState(true);
  const [downgrade, setDowngrade] = useState(false);
  const [searchable, setSearchable] = useState(false);
  const [statement, setStatement] = useState("");
  const [loaded, setLoaded] = useState(false);
  useEffect(() => {
    if (policy.data && !loaded) {
      setMinimum(policy.data.minimumFieldClassification);
      setPlaintext(policy.data.plaintextInternalFieldsPermitted);
      setDowngrade(policy.data.plaintextDowngradePermitted);
      setSearchable(policy.data.plaintextSearchPermitted);
      setStatement(policy.data.isUnreviewedDefault ? "" : policy.data.policyStatementText);
      setLoaded(true);
    }
  }, [policy.data, loaded]);
  const save = useMutation({
    mutationFn: () => api.organization.updateSecurityPolicy({ minimumFieldClassification: minimum, plaintextInternalFieldsPermitted: plaintext, plaintextDowngradePermitted: downgrade, plaintextSearchPermitted: searchable, policyStatementText: statement.trim(), expectedPolicyRevision: Number(policy.data!.securityPolicyRevision) }).then((r) => r.result),
    onSuccess: async () => {
      setLoaded(false);
      await queryClient.invalidateQueries({ queryKey: ["organization", "security-policy"] });
    },
  });
  const canManage = session.hasCapability("organization.manage");
  if (policy.isPending) {
    return <LoadingBlock label={t("organizations.dataProtection.loading")} />;
  }
  if (policy.isError) {
    return <ErrorPanel error={policy.error} onRetry={() => void policy.refetch()} />;
  }
  return (
    <Card variant="form" title={<span id="data-protection-policy-heading">{t("organizations.dataProtection.title")}</span>} aria-labelledby="data-protection-policy-heading">
      <div className="flex flex-wrap gap-2">
        <Badge tone={policy.data.isUnreviewedDefault ? "warning" : "success"}>{policy.data.isUnreviewedDefault ? t("organizations.dataProtection.unreviewed") : t("organizations.dataProtection.reviewedOn", { date: formatter.date(policy.data.policyReviewedOn!) })}</Badge>
        <Badge tone="neutral">{t("organizations.dataProtection.revision", { revision: String(policy.data.securityPolicyRevision) })}</Badge>
      </div>
      <p className="text-help text-muted">{t("organizations.dataProtection.intro")}</p>
      <Select label={t("organizations.dataProtection.minimum")} value={minimum} disabled={!canManage} options={CLASSIFICATIONS.map((value) => ({ value, label: classificationText(value) }))} onValueChange={setMinimum} helpText={t("organizations.dataProtection.minimumHelp")} />
      <Checkbox label={t("organizations.dataProtection.plaintext")} checked={plaintext} disabled={!canManage} onCheckedChange={(checked) => setPlaintext(checked === true)} helpText={t("organizations.dataProtection.plaintextHelp")} />
      <Checkbox label={t("organizations.dataProtection.downgrade")} checked={downgrade} disabled={!canManage || !plaintext} onCheckedChange={(checked) => setDowngrade(checked === true)} helpText={t("organizations.dataProtection.downgradeHelp")} />
      <Checkbox label={t("organizations.dataProtection.searchable")} checked={searchable} disabled={!canManage || !plaintext} onCheckedChange={(checked) => setSearchable(checked === true)} helpText={t("organizations.dataProtection.searchableHelp")} />
      <TextArea label={t("organizations.dataProtection.statement")} value={statement} rows={3} maxLength={2000} disabled={!canManage} required helpText={t("organizations.dataProtection.statementHelp")} onChange={(event) => setStatement(event.target.value)} />
      {!canManage ? <StatusMessage tone="info" title={t("organizations.dataProtection.readOnlyTitle")}>{t("organizations.dataProtection.readOnlyBody")}</StatusMessage> : null}
      {save.isError ? <ErrorPanel error={save.error} /> : null}
      {save.isSuccess ? <StatusMessage tone="success" title={t("organizations.dataProtection.saved")} /> : null}
      {canManage ? (
        <div>
          <Button busy={save.isPending} disabled={statement.trim().length < 10} onClick={() => save.mutate()}>
            {t("organizations.dataProtection.save")}
          </Button>
        </div>
      ) : null}
    </Card>
  );
}
