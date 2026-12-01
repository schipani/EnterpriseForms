import { Button, Card, Checkbox, LoadingBlock, Select, StatusMessage, TextArea, TextInput } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { useEffect, useMemo, useRef, useState } from "react";
import { consoleApi, type RecoveryCreateInput, type RecoveryCreateResponse, type RecoveryMemberItem } from "../api/client";
import { consoleFailure, describeError } from "../app/errors";
import { ErrorText } from "../app/ErrorText";
import { formatNumber, identitySummary, unavailabilityReasonOptions, verificationMethodOptions } from "../app/format";
import { navigate, recoveryPath } from "../app/router";
import { useConsoleSession } from "../app/session";
import { useText } from "../i18n";
import { ErrorStatus } from "./DecisionParts";
import { CheckOutcome, outOfRange } from "./OnboardingNewPage";
import { memberIdentityKey, RecoveryMemberPicker } from "./RecoveryMemberPicker";

export const MIN_REPLACEMENTS = 1;
export const MAX_REPLACEMENTS = 3;
const REFERENCE_MIN = 3;
const REFERENCE_MAX = 100;
const SUMMARY_MIN = 10;
const SUMMARY_MAX = 500;
const JUSTIFICATION_MIN = 10;
const JUSTIFICATION_MAX = 500;
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

interface DeclaredRow {
  declared: boolean;
  reason: string;
  evidenceReference: string;
  evidenceSummary: string;
}
interface ReplacementRow {
  rowKey: number;
  source: "existing" | "new";
  existingAuthorityUserId: string;
  /** Display name of the member or the proposed new identity. */
  memberName: string;
  issuerUri: string;
  subjectIdentifier: string;
  displayNameHint: string;
  verificationMethod: string;
  verificationReference: string;
}

const identityKey = (r: { issuerUri: string; subjectIdentifier: string }) => memberIdentityKey(r.issuerUri, r.subjectIdentifier);
const blankDeclared = (): DeclaredRow => ({ declared: false, reason: "", evidenceReference: "", evidenceSummary: "" });
const newKey = () => `rec-${crypto.randomUUID()}`;

/** Why a proposed new identity cannot be added (a catalog key, rendered at display time). */
type ProposalProblem = "issuer" | "subject" | "subjectEmail" | "displayName" | "alreadySelected" | "existingMember" | "full";

const PROPOSAL_PROBLEM_KEYS = {
  issuer: "console.recoveryNew.problem.issuer",
  subject: "console.owner.error.subject",
  subjectEmail: "console.owner.error.subjectEmail",
  displayName: "console.owner.error.displayName",
  alreadySelected: "console.recoveryNew.problem.alreadySelected",
  existingMember: "console.recoveryNew.problem.existingMember",
  full: "console.recoveryNew.problem.full",
} as const satisfies Record<ProposalProblem, string>;

/** PG-075 new recovery case: the operator proposes replacement owners; creating only opens the case for three-operator approval. */
export function RecoveryNewPage() {
  const t = useText();
  const { touch, handleError } = useConsoleSession();
  const organizationId = new URLSearchParams(window.location.search).get("organizationId") ?? "";
  const validId = UUID.test(organizationId);
  const organization = useQuery({
    queryKey: ["recovery-organization", organizationId],
    queryFn: () => consoleApi.organization(organizationId),
    enabled: validId,
    staleTime: Infinity,
    gcTime: 0,
  });
  const owners = useMemo(() => organization.data?.owners ?? [], [organization.data]);
  const enabledOwners = owners.filter((o) => o.enabled);
  const issuerList = useMemo(() => [...new Set(owners.map((o) => o.issuerUri))], [owners]);
  const nextRow = useRef(1);
  const [incident, setIncident] = useState("");
  const [justification, setJustification] = useState("");
  const [declared, setDeclared] = useState<Record<string, DeclaredRow>>({});
  const [replacements, setReplacements] = useState<ReplacementRow[]>([]);
  const [capacity, setCapacity] = useState<{ active: number; maximum: number } | null>(null);
  const [listedKeys, setListedKeys] = useState<ReadonlySet<string>>(new Set());
  const [proposeOpen, setProposeOpen] = useState(false);
  const [proposal, setProposal] = useState({ issuerUri: "", subjectIdentifier: "", displayName: "" });
  const [proposalError, setProposalError] = useState<ProposalProblem | null>(null);
  const [showErrors, setShowErrors] = useState(false);
  const [busy, setBusy] = useState<"check" | "create" | null>(null);
  const [check, setCheck] = useState<RecoveryCreateResponse | null>(null);
  const [failure, setFailure] = useState<unknown>(null);
  // One idempotency key per form content: a retry of the same submission replays, an edited form gets a fresh key.
  const keyRef = useRef(newKey());
  const headingRef = useRef<HTMLHeadingElement>(null);

  useEffect(() => headingRef.current?.focus(), []);
  useEffect(() => {
    if (organization.isSuccess) {
      touch();
    }
  }, [organization.isSuccess, organization.dataUpdatedAt, touch]);
  useEffect(() => {
    if (organization.isError) {
      handleError(organization.error);
    }
  }, [organization.isError, organization.error, handleError]);
  // A single issuer is the obvious default for a proposed new identity.
  useEffect(() => {
    if (issuerList.length === 1) {
      setProposal((p) => (p.issuerUri ? p : { ...p, issuerUri: issuerList[0]! }));
    }
  }, [issuerList]);

  const changed = () => {
    keyRef.current = newKey();
    setCheck(null);
    setFailure(null);
  };
  const declaredOf = (id: string): DeclaredRow => declared[id] ?? blankDeclared();
  const updateDeclared = (id: string, patch: Partial<DeclaredRow>) => {
    changed();
    setDeclared((current) => ({ ...current, [id]: { ...declaredOf(id), ...patch } }));
  };
  const updateReplacement = (rowKey: number, patch: Partial<ReplacementRow>) => {
    changed();
    setReplacements((rows) => rows.map((r) => (r.rowKey === rowKey ? { ...r, ...patch } : r)));
  };

  const range = (min: number, max: number) => t("console.common.lengthRange", { min: formatNumber(min), max: formatNumber(max) });
  const lengthError = (value: string, min: number, max: number): string | undefined => (outOfRange(value, min, max) ? range(min, max) : undefined);
  const incidentError = lengthError(incident, REFERENCE_MIN, REFERENCE_MAX);
  const justificationError = lengthError(justification, JUSTIFICATION_MIN, JUSTIFICATION_MAX);
  const declaredErrors = enabledOwners.map((o) => {
    const d = declaredOf(o.authorityUserId);
    return d.declared
      ? { reason: d.reason ? undefined : t("console.recoveryNew.error.reason"), reference: lengthError(d.evidenceReference, REFERENCE_MIN, REFERENCE_MAX), summary: lengthError(d.evidenceSummary, SUMMARY_MIN, SUMMARY_MAX) }
      : {};
  });
  const selectedUserIds = useMemo(() => replacements.filter((r) => r.source === "existing").map((r) => r.existingAuthorityUserId), [replacements]);
  const proposedIdentities = useMemo(() => new Set(replacements.map((r) => identityKey(r))), [replacements]);
  const full = replacements.length >= MAX_REPLACEMENTS;
  const overCapacity = capacity !== null && capacity.active + replacements.length > capacity.maximum;
  const pickMember = (member: RecoveryMemberItem) => {
    changed();
    setReplacements((rows) => {
      if (rows.length >= MAX_REPLACEMENTS || rows.some((r) => identityKey(r) === memberIdentityKey(member.issuerUri, member.subjectIdentifier))) {
        return rows;
      }
      return [
        ...rows,
        {
          rowKey: nextRow.current++,
          source: "existing",
          existingAuthorityUserId: member.authorityUserId,
          memberName: member.displayName,
          issuerUri: member.issuerUri,
          subjectIdentifier: member.subjectIdentifier,
          displayNameHint: "",
          verificationMethod: "",
          verificationReference: "",
        },
      ];
    });
  };
  const addIdentity = () => {
    const issuerUri = proposal.issuerUri.trim();
    const subjectIdentifier = proposal.subjectIdentifier.trim();
    const displayName = proposal.displayName.trim();
    const key = memberIdentityKey(issuerUri, subjectIdentifier);
    const problemText: ProposalProblem | null = !issuerUri
      ? "issuer"
      : !subjectIdentifier
        ? "subject"
        : subjectIdentifier.includes("@")
          ? "subjectEmail"
          : !displayName
            ? "displayName"
            : proposedIdentities.has(key)
              ? "alreadySelected"
              : listedKeys.has(key)
                ? "existingMember"
                : full
                  ? "full"
                  : null;
    setProposalError(problemText);
    if (problemText) {
      return;
    }
    changed();
    setReplacements((rows) => [
      ...rows,
      { rowKey: nextRow.current++, source: "new", existingAuthorityUserId: "", memberName: displayName, issuerUri, subjectIdentifier, displayNameHint: displayName, verificationMethod: "", verificationReference: "" },
    ]);
    setProposal((p) => ({ issuerUri: p.issuerUri, subjectIdentifier: "", displayName: "" }));
    setProposeOpen(false);
  };
  const replacementErrors = replacements.map((r) => ({
    method: r.verificationMethod ? undefined : t("console.owner.error.method"),
    reference: lengthError(r.verificationReference, REFERENCE_MIN, REFERENCE_MAX),
  }));
  const valid =
    validId &&
    !incidentError &&
    !justificationError &&
    replacements.length >= MIN_REPLACEMENTS &&
    declaredErrors.every((e) => Object.values(e).every((v) => !v)) &&
    !overCapacity &&
    replacementErrors.every((e) => Object.values(e).every((v) => !v));

  const send = async (dryRun: boolean) => {
    setShowErrors(true);
    setFailure(null);
    if (!valid || !organization.isSuccess) {
      return;
    }
    setBusy(dryRun ? "check" : "create");
    const body: RecoveryCreateInput = {
      idempotencyKey: keyRef.current,
      organizationId,
      incidentReference: incident.trim(),
      justification: justification.trim(),
      declaredUnavailable: enabledOwners
        .filter((o) => declaredOf(o.authorityUserId).declared)
        .map((o) => {
          const d = declaredOf(o.authorityUserId);
          return { authorityUserId: o.authorityUserId, reason: d.reason, evidenceReference: d.evidenceReference.trim(), evidenceSummary: d.evidenceSummary.trim() };
        }),
      replacements: replacements.map((r) =>
        r.source === "existing"
          ? { existingAuthorityUserId: r.existingAuthorityUserId.trim(), issuerUri: null, subjectIdentifier: null, displayNameHint: null, verificationMethod: r.verificationMethod, verificationReference: r.verificationReference.trim() }
          : {
              existingAuthorityUserId: null,
              issuerUri: r.issuerUri.trim(),
              subjectIdentifier: r.subjectIdentifier.trim(),
              displayNameHint: r.displayNameHint.trim(),
              verificationMethod: r.verificationMethod,
              verificationReference: r.verificationReference.trim(),
            },
      ),
      dryRun,
    };
    try {
      const response = await consoleApi.createRecovery(body);
      touch();
      if (dryRun) {
        setCheck(response);
      } else if (response.case) {
        navigate(recoveryPath(response.case.caseId));
      } else if (!response.eligible) {
        setCheck(response);
      } else {
        setFailure(consoleFailure("CONSOLE_CASE_NOT_CONFIRMED"));
      }
    } catch (error) {
      if (!handleError(error)) {
        setFailure(error);
      }
    } finally {
      setBusy(null);
    }
  };

  const disabled = !validId || !organization.isSuccess;
  return (
    <div className="flex flex-col gap-4">
      <div>
        <Button variant="ghost" size="sm" onClick={() => navigate("/platform/recovery")}>
          {t("console.recovery.back")}
        </Button>
        <h1 ref={headingRef} tabIndex={-1} className="mt-1 text-2xl font-semibold">
          {t("console.recoveryNew.heading")}
        </h1>
        <p className="mt-1 text-sm text-muted">{t("console.recoveryNew.intro")}</p>
      </div>
      {!validId ? (
        <StatusMessage tone="warning" title={t("console.recoveryNew.chooseOrganizationTitle")}>
          {t("console.recoveryNew.chooseOrganizationMessage")}
        </StatusMessage>
      ) : null}
      {organization.isLoading ? <LoadingBlock label={t("console.common.loadingOrganization")} /> : null}
      {organization.isError ? <ErrorStatus error={organization.error} /> : null}
      <form
        noValidate
        className="flex flex-col gap-4"
        onSubmit={(event) => {
          event.preventDefault();
          void send(false);
        }}
      >
        <Card title={t("console.recoveryNew.organizationAndIncident")}>
          {organization.data ? (
            <p className="text-sm">
              {t("console.recoveryNew.organizationLabel")} <strong className="break-words">{organization.data.summary.organizationDisplayName}</strong> ·{" "}
              {t("console.common.enabledOwnerCount", { count: Number(organization.data.summary.enabledOwnerCount) })}
            </p>
          ) : null}
          <TextInput
            label={t("console.recoveryNew.incidentReference")}
            required
            value={incident}
            maxLength={REFERENCE_MAX + 50}
            onChange={(event) => {
              changed();
              setIncident(event.target.value);
            }}
            error={showErrors || incident.length > 0 ? incidentError : undefined}
            helpText={t("console.recoveryNew.incidentHelp", { min: formatNumber(REFERENCE_MIN), max: formatNumber(REFERENCE_MAX) })}
            disabled={disabled}
            autoComplete="off"
          />
          <TextArea
            label={t("console.common.yourJustification")}
            required
            rows={3}
            value={justification}
            maxLength={JUSTIFICATION_MAX + 100}
            onChange={(event) => {
              changed();
              setJustification(event.target.value);
            }}
            error={showErrors || justification.length > 0 ? justificationError : undefined}
            helpText={t("console.recoveryNew.justificationHelp", { length: formatNumber(justification.trim().length), max: formatNumber(JUSTIFICATION_MAX) })}
            disabled={disabled}
          />
        </Card>
        <Card title={t("console.recovery.currentOwners")}>
          {owners.length === 0 && organization.isSuccess ? <p className="text-sm text-muted">{t("console.common.noOwners")}</p> : null}
          <ul aria-label={t("console.recovery.currentOwners")} className="flex list-none flex-col gap-3 p-0">
            {owners.map((owner) => {
              const identity = identitySummary(owner);
              const d = declaredOf(owner.authorityUserId);
              const index = enabledOwners.findIndex((o) => o.authorityUserId === owner.authorityUserId);
              const errors = index >= 0 ? declaredErrors[index]! : {};
              return (
                <li key={owner.authorityUserId} className="flex flex-col gap-3 rounded-control border border-line p-3">
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <div className="min-w-0">
                      <p className="break-words font-medium">{identity.subject}</p>
                      <p className="break-words text-help text-muted">{identity.issuer}</p>
                    </div>
                    <span className="text-help">{owner.enabled ? t("console.common.enabled") : t("console.common.disabled")}</span>
                  </div>
                  {owner.enabled ? (
                    <>
                      <Checkbox
                        label={t("console.recoveryNew.declareUnavailable", { subject: identity.subject })}
                        checked={d.declared}
                        onCheckedChange={(checked) => updateDeclared(owner.authorityUserId, { declared: checked })}
                        disabled={disabled}
                      />
                      {d.declared ? (
                        <div className="grid gap-3 sm:grid-cols-2">
                          <Select
                            label={t("console.recoveryNew.reasonFor", { subject: identity.subject })}
                            required
                            value={d.reason || undefined}
                            onValueChange={(value) => updateDeclared(owner.authorityUserId, { reason: value })}
                            options={unavailabilityReasonOptions()}
                            error={showErrors ? errors.reason : undefined}
                          />
                          <TextInput
                            label={t("console.recoveryNew.evidenceReferenceFor", { subject: identity.subject })}
                            required
                            value={d.evidenceReference}
                            maxLength={REFERENCE_MAX + 50}
                            onChange={(event) => updateDeclared(owner.authorityUserId, { evidenceReference: event.target.value })}
                            error={showErrors || d.evidenceReference.length > 0 ? errors.reference : undefined}
                            helpText={t("console.common.charactersRange", { min: formatNumber(REFERENCE_MIN), max: formatNumber(REFERENCE_MAX) })}
                            autoComplete="off"
                          />
                          <TextArea
                            label={t("console.recoveryNew.evidenceSummaryFor", { subject: identity.subject })}
                            required
                            rows={2}
                            value={d.evidenceSummary}
                            maxLength={SUMMARY_MAX + 100}
                            onChange={(event) => updateDeclared(owner.authorityUserId, { evidenceSummary: event.target.value })}
                            error={showErrors || d.evidenceSummary.length > 0 ? errors.summary : undefined}
                            helpText={t("console.recoveryNew.evidenceSummaryHelp", { min: formatNumber(SUMMARY_MIN), max: formatNumber(SUMMARY_MAX) })}
                            className="sm:col-span-2"
                          />
                        </div>
                      ) : null}
                    </>
                  ) : null}
                </li>
              );
            })}
          </ul>
        </Card>
        <Card title={t("console.recoveryNew.replacementsTitle", { selected: formatNumber(replacements.length), max: formatNumber(MAX_REPLACEMENTS) })}>
          <p className="text-sm text-muted">{t("console.recoveryNew.replacementsIntro", { min: formatNumber(MIN_REPLACEMENTS), max: formatNumber(MAX_REPLACEMENTS) })}</p>
          <p aria-live="polite" className="text-sm">
            <strong>{t("console.recoveryNew.selectedCount", { selected: formatNumber(replacements.length), max: formatNumber(MAX_REPLACEMENTS) })}</strong>
            {capacity ? (
              <>
                {" · "}
                {t("console.recoveryNew.capacity", {
                  active: formatNumber(capacity.active),
                  maximum: formatNumber(capacity.maximum),
                  adds: formatNumber(replacements.length),
                  after: formatNumber(capacity.active + replacements.length),
                })}
              </>
            ) : null}
          </p>
          {overCapacity ? (
            <StatusMessage tone="danger" title={t("console.error.ownerLimit.title")}>
              {t("console.recoveryNew.overCapacity", { maximum: formatNumber(capacity!.maximum) })}
            </StatusMessage>
          ) : null}
          {replacements.length > 0 ? (
            <ul aria-label={t("console.recoveryNew.selectedList")} className="flex list-none flex-col gap-3 p-0">
              {replacements.map((row, index) => {
                const errors = replacementErrors[index]!;
                const n = formatNumber(index + 1);
                const identity = identitySummary(row);
                return (
                  <li key={row.rowKey} className="flex flex-col gap-3 rounded-control border border-line p-3">
                    <div className="flex flex-wrap items-center justify-between gap-2">
                      <div className="min-w-0">
                        <p className="break-words font-medium">{row.memberName}</p>
                        <p className="break-words text-help text-muted">
                          {identity.subject} · {identity.issuer}
                        </p>
                      </div>
                      <span className="text-help">{row.source === "existing" ? t("console.recovery.existingMember") : t("console.recovery.newIdentity")}</span>
                    </div>
                    <div className="grid gap-3 sm:grid-cols-2">
                      <Select
                        label={t("console.recoveryNew.replacementMethod", { n })}
                        required
                        value={row.verificationMethod || undefined}
                        onValueChange={(value) => updateReplacement(row.rowKey, { verificationMethod: value })}
                        options={verificationMethodOptions()}
                        error={showErrors ? errors.method : undefined}
                        disabled={disabled}
                      />
                      <TextInput
                        label={t("console.recoveryNew.replacementReference", { n })}
                        required
                        value={row.verificationReference}
                        maxLength={REFERENCE_MAX + 50}
                        onChange={(event) => updateReplacement(row.rowKey, { verificationReference: event.target.value })}
                        error={showErrors || row.verificationReference.length > 0 ? errors.reference : undefined}
                        helpText={t("console.owner.referenceHelp", { min: formatNumber(REFERENCE_MIN), max: formatNumber(REFERENCE_MAX) })}
                        disabled={disabled}
                        autoComplete="off"
                      />
                    </div>
                    <Button
                      type="button"
                      variant="ghost"
                      size="sm"
                      className="self-start"
                      onClick={() => {
                        changed();
                        setReplacements((rows) => rows.filter((r) => r.rowKey !== row.rowKey));
                      }}
                    >
                      {t("console.recoveryNew.removeReplacement", { n })}
                    </Button>
                  </li>
                );
              })}
            </ul>
          ) : (
            <p className="text-sm text-muted">{t("console.recoveryNew.noneSelected")}</p>
          )}
          {validId ? (
            <RecoveryMemberPicker
              organizationId={organizationId}
              selectedUserIds={selectedUserIds}
              proposedIdentities={proposedIdentities}
              full={full}
              onPick={pickMember}
              onCapacity={setCapacity}
              onListed={setListedKeys}
            />
          ) : null}
          <div className="flex flex-col gap-3">
            <Button
              type="button"
              variant="secondary"
              size="sm"
              className="self-start"
              aria-expanded={proposeOpen}
              aria-controls="propose-identity"
              disabled={full || disabled}
              onClick={() => {
                setProposeOpen((open) => !open);
                setProposalError(null);
              }}
            >
              {t("console.recoveryNew.proposeIdentity")}
            </Button>
            {proposeOpen && !full ? (
              <div
                id="propose-identity"
                role="group"
                aria-label={t("console.recoveryNew.newIdentityGroup")}
                className="flex flex-col gap-3 rounded-control border border-line p-3"
                onKeyDown={(event) => {
                  if (event.key === "Enter" && (event.target as HTMLElement).tagName === "INPUT") {
                    event.preventDefault();
                    addIdentity();
                  }
                }}
              >
                <div className="grid gap-3 sm:grid-cols-2">
                  {issuerList.length > 0 ? (
                    <Select
                      label={t("console.common.identityIssuer")}
                      required
                      value={proposal.issuerUri || undefined}
                      onValueChange={(value) => value && setProposal((p) => ({ ...p, issuerUri: value }))}
                      options={issuerList.map((i) => ({ value: i, label: i }))}
                    />
                  ) : (
                    <TextInput label={t("console.common.identityIssuer")} required value={proposal.issuerUri} onChange={(event) => setProposal((p) => ({ ...p, issuerUri: event.target.value }))} autoComplete="off" />
                  )}
                  <TextInput
                    label={t("console.common.subjectIdentifier")}
                    required
                    value={proposal.subjectIdentifier}
                    onChange={(event) => setProposal((p) => ({ ...p, subjectIdentifier: event.target.value }))}
                    helpText={t("console.owner.subjectHelp")}
                    autoComplete="off"
                  />
                  <TextInput
                    label={t("console.common.displayName")}
                    required
                    value={proposal.displayName}
                    maxLength={200}
                    onChange={(event) => setProposal((p) => ({ ...p, displayName: event.target.value }))}
                    autoComplete="off"
                  />
                </div>
                {proposalError ? (
                  <StatusMessage tone="danger" title={t("console.recoveryNew.proposalRefused")}>
                    {t(PROPOSAL_PROBLEM_KEYS[proposalError])}
                  </StatusMessage>
                ) : null}
                <Button type="button" variant="secondary" size="sm" className="self-start" onClick={addIdentity}>
                  {t("console.recoveryNew.addIdentity")}
                </Button>
              </div>
            ) : null}
          </div>
        </Card>
        <div aria-live="polite" className="flex flex-col gap-3">
          {check ? <CheckOutcome check={check} passedNoWarnings={t("console.recoveryNew.canBeCreated")} /> : null}
          {failure ? (
            <StatusMessage tone={describeError(failure).tone} title={describeError(failure).title}>
              <ErrorText error={describeError(failure)} />
            </StatusMessage>
          ) : null}
          {showErrors && !valid && validId ? (
            <StatusMessage tone="danger" title={t("console.common.fixFields.title")}>
              {t("console.common.fixFields.message")}
            </StatusMessage>
          ) : null}
        </div>
        <div className="flex flex-wrap gap-2">
          <Button type="button" variant="secondary" busy={busy === "check"} disabled={disabled || busy !== null} onClick={() => void send(true)}>
            {t("console.recoveryNew.validate")}
          </Button>
          <Button type="submit" variant="primary" busy={busy === "create"} disabled={disabled || busy !== null}>
            {t("console.recoveryNew.createCase")}
          </Button>
        </div>
        <Card title={t("console.common.whatHappensNext")}>
          <p className="text-sm">{t("console.recoveryNew.whatNext")}</p>
        </Card>
      </form>
    </div>
  );
}
