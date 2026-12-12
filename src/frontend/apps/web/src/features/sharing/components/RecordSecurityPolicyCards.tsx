import { Badge, Button, Card, Checkbox, DescriptionList, LoadingBlock, Select, StatusMessage } from "@enterpriseforms/ui";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { ErrorPanel } from "../../support";
import {
  formSecurityPolicyQueryKey,
  organizationRecordSecurityPolicyQueryKey,
  useRecordSecurityPolicyApi,
  type ChallengeRequirement,
  type DiscoveryMode,
} from "../api/recordSecurityPolicyApi";
import { useText } from "../i18n";
import { errorCodeOf } from "./recordChallenge";

const REQUIREMENTS: readonly ChallengeRequirement[] = ["Optional", "Required"];
const DISCOVERY_MODES: readonly DiscoveryMode[] = ["AuthorizedListing", "Concealed"];

/** Policy as the editor sees it: the value being edited and the organization minimum it may not go below (absent for the organization itself). */
interface PolicyEditorProps {
  title: string;
  intro: string;
  idPrefix: string;
  requirement: ChallengeRequirement;
  discoveryMode: DiscoveryMode;
  revision: number | string;
  canManage: boolean;
  floor?: { requirement: ChallengeRequirement; discoveryMode: DiscoveryMode; effectiveRequirement: ChallengeRequirement; effectiveDiscoveryMode: DiscoveryMode };
  onSave: (request: { challengeRequirement: ChallengeRequirement; discoveryMode: DiscoveryMode; expectedPolicyRevision: number; useDevelopmentStepUp: true }) => Promise<void>;
}

function PolicyEditor({ title, intro, idPrefix, requirement, discoveryMode, revision, canManage, floor, onSave }: PolicyEditorProps) {
  const t = useText();
  const [requirementValue, setRequirementValue] = useState<ChallengeRequirement>(requirement);
  const [discoveryValue, setDiscoveryValue] = useState<DiscoveryMode>(discoveryMode);
  const [stepUp, setStepUp] = useState(false);
  const [busy, setBusy] = useState(false);
  const [saved, setSaved] = useState(false);
  const [conflict, setConflict] = useState(false);
  const [error, setError] = useState<unknown>(null);
  // A reload after a save or conflict brings new server values: edit those.
  useEffect(() => {
    setRequirementValue(requirement);
    setDiscoveryValue(discoveryMode);
  }, [requirement, discoveryMode, revision]);

  const weakerRequirement = floor?.requirement === "Required" && requirementValue === "Optional";
  const weakerDiscovery = floor?.discoveryMode === "Concealed" && discoveryValue === "AuthorizedListing";
  const unchanged = requirementValue === requirement && discoveryValue === discoveryMode;
  const requirementLabel = (value: ChallengeRequirement) => t(`sharing.policy.requirementShort.${value}`);
  const discoveryLabel = (value: DiscoveryMode) => t(`sharing.policy.discoveryShort.${value}`);

  const submit = async () => {
    setBusy(true);
    setSaved(false);
    setConflict(false);
    setError(null);
    try {
      await onSave({ challengeRequirement: requirementValue, discoveryMode: discoveryValue, expectedPolicyRevision: Number(revision), useDevelopmentStepUp: true });
      setSaved(true);
      setStepUp(false);
    } catch (failure) {
      if (errorCodeOf(failure) === "RECORD_SECURITY_POLICY_VERSION_CONFLICT") {
        setConflict(true);
      } else {
        setError(failure);
      }
    } finally {
      setBusy(false);
    }
  };

  return (
    <Card title={<span id={`${idPrefix}-heading`}>{title}</span>} aria-labelledby={`${idPrefix}-heading`}>
      <div className="flex flex-wrap gap-2">
        <Badge tone="neutral">{t("sharing.policy.revision", { revision: String(revision) })}</Badge>
      </div>
      <p className="text-sm text-muted">{intro}</p>
      {floor ? (
        <DescriptionList
          items={[
            { term: t("sharing.policy.termOrganization"), detail: t("sharing.policy.summary", { requirement: requirementLabel(floor.requirement), discovery: discoveryLabel(floor.discoveryMode) }) },
            { term: t("sharing.policy.termEffective"), detail: t("sharing.policy.summary", { requirement: requirementLabel(floor.effectiveRequirement), discovery: discoveryLabel(floor.effectiveDiscoveryMode) }) },
          ]}
        />
      ) : null}
      <Select
        label={t("sharing.policy.requirementLabel")}
        value={requirementValue}
        disabled={!canManage || busy}
        options={REQUIREMENTS.map((value) => ({ value, label: t(`sharing.policy.requirement.${value}`) }))}
        onValueChange={(value) => setRequirementValue(value as ChallengeRequirement)}
      />
      <Select
        label={t("sharing.policy.discoveryLabel")}
        value={discoveryValue}
        disabled={!canManage || busy}
        options={DISCOVERY_MODES.map((value) => ({ value, label: t(`sharing.policy.discovery.${value}`) }))}
        onValueChange={(value) => setDiscoveryValue(value as DiscoveryMode)}
        helpText={t("sharing.policy.discoveryHelp")}
      />
      {weakerRequirement ? <StatusMessage tone="warning" title={t("sharing.policy.weakerBlocked")} /> : null}
      {weakerDiscovery ? <StatusMessage tone="warning" title={t("sharing.policy.concealedBlocked")} /> : null}
      {!canManage ? <StatusMessage tone="info" title={t("sharing.policy.readOnly")} /> : null}
      {conflict ? <StatusMessage tone="warning" title={t("sharing.policy.conflict")} /> : null}
      {saved ? <StatusMessage tone="success" title={t("sharing.policy.saved")} /> : null}
      {error ? <ErrorPanel error={error} /> : null}
      {canManage ? (
        <>
          <Checkbox label={t("sharing.stepUp.label")} checked={stepUp} onCheckedChange={(checked) => setStepUp(checked === true)} helpText={t("sharing.stepUp.helpChallenge")} />
          <div>
            {/* Secondary so the Data protection page keeps one primary action, the data-protection floor Save (UX P1 G1, G0 row 8, A5). */}
            <Button variant="secondary" busy={busy} disabled={!stepUp || unchanged || weakerRequirement || weakerDiscovery} onClick={() => void submit()}>
              {t("sharing.policy.save")}
            </Button>
          </div>
        </>
      ) : null}
    </Card>
  );
}

/** Designer "Record security" form settings: the form's passphrase and discovery policy, held by the Authority and shown with the organization minimum. */
export function FormRecordSecurityPolicyCard({ formDefinitionId }: { formDefinitionId: string }) {
  const t = useText();
  const api = useRecordSecurityPolicyApi();
  const queryClient = useQueryClient();
  const policy = useQuery({ queryKey: formSecurityPolicyQueryKey(formDefinitionId), queryFn: ({ signal }) => api.getFormPolicy(formDefinitionId, signal), retry: false });
  if (policy.isPending) {
    return <LoadingBlock label={t("sharing.policy.loading")} />;
  }
  if (policy.isError) {
    return <ErrorPanel error={policy.error} onRetry={() => void policy.refetch()} />;
  }
  const state = policy.data;
  return (
    <PolicyEditor
      title={t("sharing.policy.formTitle")}
      intro={t("sharing.policy.formIntro")}
      idPrefix="form-record-security"
      requirement={state.formChallengeRequirement}
      discoveryMode={state.formDiscoveryMode}
      revision={state.formPolicyRevision}
      canManage={state.canManagePolicy}
      floor={{ requirement: state.organizationChallengeRequirement, discoveryMode: state.organizationDiscoveryMode, effectiveRequirement: state.effectiveChallengeRequirement, effectiveDiscoveryMode: state.effectiveDiscoveryMode }}
      onSave={async (request) => {
        try {
          queryClient.setQueryData(formSecurityPolicyQueryKey(formDefinitionId), await api.putFormPolicy(formDefinitionId, request));
        } catch (failure) {
          if (errorCodeOf(failure) === "RECORD_SECURITY_POLICY_VERSION_CONFLICT") {
            await queryClient.invalidateQueries({ queryKey: formSecurityPolicyQueryKey(formDefinitionId) });
          }
          throw failure;
        }
      }}
    />
  );
}

/** Organization record-security policy (OrganizationOwner edits; others read). The organization minimum every form's policy builds on. */
export function OrganizationRecordSecurityPolicyCard() {
  const t = useText();
  const api = useRecordSecurityPolicyApi();
  const queryClient = useQueryClient();
  const policy = useQuery({ queryKey: organizationRecordSecurityPolicyQueryKey, queryFn: ({ signal }) => api.getOrganizationPolicy(signal), retry: false });
  if (policy.isPending) {
    return <LoadingBlock label={t("sharing.policy.loading")} />;
  }
  if (policy.isError) {
    return <ErrorPanel error={policy.error} onRetry={() => void policy.refetch()} />;
  }
  const state = policy.data;
  return (
    <PolicyEditor
      title={t("sharing.policy.organizationTitle")}
      intro={t("sharing.policy.organizationIntro")}
      idPrefix="organization-record-security"
      requirement={state.challengeRequirement}
      discoveryMode={state.discoveryMode}
      revision={state.policyRevision}
      canManage={state.canManagePolicy}
      onSave={async (request) => {
        try {
          queryClient.setQueryData(organizationRecordSecurityPolicyQueryKey, await api.putOrganizationPolicy(request));
          // Every form's effective policy and every record's state may have changed.
          await queryClient.invalidateQueries({ queryKey: ["form-security-policy"] });
        } catch (failure) {
          if (errorCodeOf(failure) === "RECORD_SECURITY_POLICY_VERSION_CONFLICT") {
            await queryClient.invalidateQueries({ queryKey: organizationRecordSecurityPolicyQueryKey });
          }
          throw failure;
        }
      }}
    />
  );
}
