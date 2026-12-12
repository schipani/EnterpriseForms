import { useApi } from "@enterpriseforms/app-runtime";
import type { LegalHoldResponse, RetentionEligibilityResponse, RetentionPolicyResponse, RetentionPurgeProposalResponse, RetentionPurgeRunResponse } from "@enterpriseforms/api-client";
import { Badge, Button, Checkbox, DataTable, Dialog, EmptyState, LoadingBlock, RowList, Section, Select, StatusMessage, TextArea, TextInput, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { OrganizationLayout } from "../components/OrganizationLayout";
import { has, lookup, useText } from "../i18n";

/** The configurable categories, in display order (stable identifiers from the server). */
const CATEGORIES = ["ArchivedRecords", "DeletedRecords", "SoftDeletedAttachmentVersions", "PreEncryptionPlaintextHistory", "ResolvedAccessRequests", "ImportJobMetadata", "ExportJobMetadata"] as const;
const QUERY_KEY = ["organization", "retention"] as const;
const RECORD_ID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** A server code rendered from the catalogue; an unknown code is shown as the code itself (never a key path). */
function codeText(prefix: string, code: string): string {
  const key = `${prefix}.${code}`;
  return has(key) ? (lookup(key) ?? code) : code;
}

function useCategoryText() {
  useText(); // re-render on a language change
  return (category: string) => codeText("organizations.retention.category", category);
}

/**
 * PG-067 (Phase C16, OD-AI-9): retention periods per category (owner), legal holds, eligibility preview, two-person purge proposals and the
 * runs' disposition reports. Every section loads from one server read and refreshes after each action; the server authorizes every request.
 *
 * UX modernization P1 (G1, A5; G0 row 9): the five groups are `Section`s on the open frame; the retention periods are a `RowList` whose
 * per-period Save stays an independent request (one policy, one revision) as a secondary button, so the page keeps a single primary
 * action, "Propose the purge". Validation, legal-hold rules and messages are unchanged.
 */
export function RetentionPage() {
  const t = useText();
  const api = useApi();
  const overview = useQuery({ queryKey: QUERY_KEY, queryFn: ({ signal }) => api.organization.retention(signal).then((r) => r.result) });
  return (
    <OrganizationLayout title={t("organizations.pages.retention.title")} lead={t("organizations.pages.retention.lead")}>
      {overview.isPending ? <LoadingBlock label={t("organizations.retention.loading")} /> : null}
      {overview.isError ? <ErrorPanel error={overview.error} onRetry={() => void overview.refetch()} /> : null}
      {overview.data ? (
        <div className="flex min-w-0 flex-col">
          <PoliciesCard policies={overview.data.policies} canManage={overview.data.canManagePolicies} />
          <HoldsCard holds={overview.data.holds} />
          <ProposeCard />
          <ProposalsCard proposals={overview.data.proposals} />
          <RunsCard runs={overview.data.runs} />
        </div>
      ) : null}
    </OrganizationLayout>
  );
}

function PoliciesCard({ policies, canManage }: { policies: RetentionPolicyResponse[]; canManage: boolean }) {
  const t = useText();
  const categoryText = useCategoryText();
  return (
    <Section id="retention-policies" title={t("organizations.retention.policies.title")} summary={t("organizations.retention.policies.intro")}>
      {!canManage ? <StatusMessage tone="info">{t("organizations.retention.policies.ownerOnly")}</StatusMessage> : null}
      <RowList
        items={policies}
        rowKey={(policy) => policy.retentionCategoryName}
        label={t("organizations.retention.policies.title")}
        emptyState={<EmptyState title={t("organizations.retention.policies.indefinite")} />}
        renderRow={(policy) => <PolicyRow policy={policy} canManage={canManage} label={categoryText(policy.retentionCategoryName)} />}
      />
    </Section>
  );
}

function PolicyRow({ policy, canManage, label }: { policy: RetentionPolicyResponse; canManage: boolean; label: string }) {
  const t = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const [enabled, setEnabled] = useState(policy.isPolicyEnabled);
  const [days, setDays] = useState(policy.retentionPeriodDays == null ? "" : String(policy.retentionPeriodDays));
  const parsed = Number.parseInt(days, 10);
  const valid = !enabled || (Number.isInteger(parsed) && parsed >= 1 && parsed <= 36500);
  const save = useMutation({
    mutationFn: () =>
      api.organization
        .updateRetentionPolicy(policy.retentionCategoryName, { retentionPeriodDays: enabled ? parsed : days === "" ? null : parsed, isPolicyEnabled: enabled, expectedPolicyRevision: Number(policy.policyRevision) })
        .then((r) => r.result),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: QUERY_KEY }),
  });
  if (!canManage) {
    return (
      <p className="m-0 min-w-0 flex-1">
        <span className="font-semibold">{label}</span>: {policy.isPolicyEnabled && policy.retentionPeriodDays != null ? t("organizations.retention.policies.days", { days: String(policy.retentionPeriodDays) }) : t("organizations.retention.policies.indefinite")}
      </p>
    );
  }
  return (
    // One period per row: its own enabled state, days and Save (one request, one policy revision), as before; the Save is secondary (A5).
    <fieldset className="flex min-w-0 flex-1 flex-col gap-2 py-1">
      <legend className="float-start mb-2 font-semibold">{label}</legend>
      <div className="flex flex-wrap items-start gap-x-4 gap-y-2">
        <div className="flex min-w-0 flex-1 basis-64 flex-col gap-2">
          <Checkbox label={t("organizations.retention.policies.enabledLabel", { category: label })} checked={enabled} onCheckedChange={(checked) => setEnabled(checked === true)} />
          {enabled ? (
            <TextInput label={t("organizations.retention.policies.daysLabel", { category: label })} inputMode="numeric" value={days} onChange={(event) => setDays(event.target.value)} required />
          ) : (
            <p className="m-0 text-help text-muted">{t("organizations.retention.policies.indefinite")}</p>
          )}
        </div>
        <Button variant="secondary" size="sm" busy={save.isPending} disabled={!valid} aria-label={t("organizations.retention.policies.saveNamed", { category: label })} onClick={() => save.mutate()}>
          {t("organizations.retention.policies.save")}
        </Button>
      </div>
      {save.isError ? <ErrorPanel error={save.error} /> : null}
      {save.isSuccess ? <StatusMessage tone="success" title={t("organizations.retention.policies.saved")} /> : null}
    </fieldset>
  );
}

function HoldsCard({ holds }: { holds: LegalHoldResponse[] }) {
  const t = useText();
  const api = useApi();
  const formatter = useFormatter();
  const queryClient = useQueryClient();
  const [scope, setScope] = useState("Organization");
  const [formId, setFormId] = useState("");
  const [recordId, setRecordId] = useState("");
  const [reason, setReason] = useState("");
  const [stepUp, setStepUp] = useState(false);
  const [releasing, setReleasing] = useState<LegalHoldResponse | null>(null);
  const place = useMutation({
    mutationFn: () =>
      api.organization
        .placeLegalHold({ holdScopeName: scope, formDefinitionId: scope === "Form" ? formId : null, formRecordId: scope === "Record" ? recordId.trim() : null, holdReasonText: reason.trim(), useDevelopmentStepUp: stepUp })
        .then((r) => r.result),
    onSuccess: async () => {
      setReason("");
      await queryClient.invalidateQueries({ queryKey: QUERY_KEY });
    },
  });
  // Form scope picks from the forms the caller can see; Record scope takes the record identifier (a UUID, validated before sending).
  const forms = useQuery({ queryKey: ["forms", "list"], queryFn: ({ signal }) => api.forms.list(signal).then((r) => r.result), enabled: scope === "Form" });
  const recordIdValid = RECORD_ID.test(recordId.trim());
  const targetReady = scope === "Organization" || (scope === "Form" ? formId.length > 0 : recordIdValid);
  const scopeText = (value: string) => codeText("organizations.retention.holds.scope", value);
  return (
    <Section id="retention-holds" title={t("organizations.retention.holds.title")} summary={t("organizations.retention.holds.intro")}>
      {holds.length === 0 ? (
        <EmptyState title={t("organizations.retention.holds.empty")} />
      ) : (
        <DataTable
          caption={t("organizations.retention.holds.caption")}
          rows={holds}
          rowKey={(hold) => hold.legalHoldId}
          columns={[
            { key: "scope", header: t("organizations.retention.holds.scope"), isRowHeader: true, render: (hold) => scopeText(hold.holdScopeName) },
            { key: "target", header: t("organizations.retention.holds.target"), render: (hold) => hold.formDefinitionName ?? hold.formRecordId ?? hold.formDefinitionId ?? "—" },
            {
              key: "reason",
              header: t("organizations.retention.holds.reason"),
              render: (hold) => (
                <div>
                  {/* C16-AIR-R07: the hold is the Authority's; its reason and placer come from a display copy that may be missing. */}
                  <p>{hold.businessDetailsMissing ? t("organizations.retention.holds.detailsMissing") : hold.holdReasonText}</p>
                  <p className="text-help text-muted">{t("organizations.retention.holds.placedBy", { name: hold.placedByDisplayName ?? "—", date: formatter.date(hold.placedOn) })}</p>
                </div>
              ),
            },
            { key: "status", header: t("organizations.retention.holds.status"), render: (hold) => <Badge tone={hold.holdStatusName === "Active" ? "warning" : "neutral"}>{codeText("organizations.retention.holds.status", hold.holdStatusName)}</Badge> },
            {
              key: "actions",
              header: <span className="sr-only">{t("organizations.retention.holds.release")}</span>,
              isActions: true,
              render: (hold) =>
                hold.holdStatusName === "Active" ? (
                  <Button variant="secondary" aria-label={t("organizations.retention.holds.releaseNamed", { reason: hold.businessDetailsMissing ? t("organizations.retention.holds.detailsMissing") : hold.holdReasonText })} onClick={() => setReleasing(hold)}>
                    {t("organizations.retention.holds.release")}
                  </Button>
                ) : null,
            },
          ]}
        />
      )}
      {/* The form that places a hold: a level-3 group under the holds section (hairline above, no card). */}
      <fieldset className="flex min-w-0 flex-col gap-3 border-t border-hairline pt-4">
        <legend className="float-start mb-3 text-body-copy font-semibold">{t("organizations.retention.holds.place")}</legend>
        <Select label={t("organizations.retention.holds.scope")} value={scope} onValueChange={setScope} options={["Organization", "Form", "Record"].map((value) => ({ value, label: scopeText(value) }))} />
        {scope === "Form" ? (
          forms.isError ? (
            <ErrorPanel error={forms.error} onRetry={() => void forms.refetch()} />
          ) : (
            <Select
              label={t("organizations.retention.holds.form")}
              value={formId}
              onValueChange={setFormId}
              placeholder={forms.isPending ? t("organizations.retention.holds.formsLoading") : t("organizations.retention.holds.formChoose")}
              options={(forms.data ?? []).map((form) => ({ value: form.formDefinitionId, label: form.formDefinitionName }))}
              required
            />
          )
        ) : null}
        {scope === "Record" ? (
          <TextInput
            label={t("organizations.retention.holds.recordId")}
            helpText={t("organizations.retention.holds.recordIdHelp")}
            error={recordId.trim().length > 0 && !recordIdValid ? t("organizations.retention.holds.recordIdInvalid") : undefined}
            value={recordId}
            onChange={(event) => setRecordId(event.target.value)}
            spellCheck={false}
            autoComplete="off"
            required
          />
        ) : null}
        <TextArea label={t("organizations.retention.holds.reasonLabel")} helpText={t("organizations.retention.holds.reasonHelp")} value={reason} rows={2} maxLength={500} required onChange={(event) => setReason(event.target.value)} />
        <Checkbox label={t("organizations.retention.holds.stepUp")} helpText={t("organizations.retention.holds.stepUpHelp")} checked={stepUp} onCheckedChange={(checked) => setStepUp(checked === true)} />
        {place.isError ? <ErrorPanel error={place.error} /> : null}
        {place.isSuccess ? <StatusMessage tone="success" title={t("organizations.retention.holds.placed")} /> : null}
        <div>
          <Button variant="secondary" busy={place.isPending} disabled={!targetReady || reason.trim().length < 10 || !stepUp} onClick={() => place.mutate()}>
            {t("organizations.retention.holds.place")}
          </Button>
        </div>
      </fieldset>
      {releasing ? <ReleaseHoldDialog hold={releasing} onClose={() => setReleasing(null)} /> : null}
    </Section>
  );
}

function ReleaseHoldDialog({ hold, onClose }: { hold: LegalHoldResponse; onClose: () => void }) {
  const t = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const [reason, setReason] = useState("");
  const [stepUp, setStepUp] = useState(false);
  const release = useMutation({
    mutationFn: () =>
      api.organization.releaseLegalHold(hold.legalHoldId, { releaseReasonText: reason.trim(), expectedHoldRevision: Number(hold.holdRevision), useDevelopmentStepUp: stepUp }).then((r) => r.result),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: QUERY_KEY });
      onClose();
    },
  });
  return (
    <Dialog
      open
      onOpenChange={(next) => (next ? undefined : onClose())}
      title={t("organizations.retention.holds.releaseTitle")}
      locked={release.isPending}
      footer={
        <Button busy={release.isPending} disabled={reason.trim().length < 10 || !stepUp} onClick={() => release.mutate()}>
          {t("organizations.retention.holds.release")}
        </Button>
      }
    >
      <p>{hold.holdReasonText}</p>
      <TextArea label={t("organizations.retention.holds.releaseReason")} helpText={t("organizations.retention.holds.reasonHelp")} value={reason} rows={2} maxLength={500} required onChange={(event) => setReason(event.target.value)} />
      <Checkbox label={t("organizations.retention.holds.stepUp")} helpText={t("organizations.retention.holds.stepUpHelp")} checked={stepUp} onCheckedChange={(checked) => setStepUp(checked === true)} />
      {release.isError ? <ErrorPanel error={release.error} /> : null}
    </Dialog>
  );
}

function ProposeCard() {
  const t = useText();
  const api = useApi();
  const formatter = useFormatter();
  const queryClient = useQueryClient();
  const categoryText = useCategoryText();
  const [selected, setSelected] = useState<string[]>(["ArchivedRecords"]);
  const [reason, setReason] = useState("");
  const [preview, setPreview] = useState<RetentionEligibilityResponse | null>(null);
  const check = useMutation({
    mutationFn: () => api.organization.retentionEligibility({ proposalScopeName: "Organization", formDefinitionId: null, categoryNames: selected }).then((r) => r.result),
    onSuccess: setPreview,
  });
  const propose = useMutation({
    mutationFn: () => api.organization.proposeRetentionPurge({ proposalScopeName: "Organization", formDefinitionId: null, categoryNames: selected, proposalReasonText: reason.trim() }).then((r) => r.result),
    onSuccess: async () => {
      setReason("");
      setPreview(null);
      await queryClient.invalidateQueries({ queryKey: QUERY_KEY });
    },
  });
  const toggle = (category: string, checked: boolean) => {
    setPreview(null);
    setSelected((current) => (checked ? [...current, category] : current.filter((c) => c !== category)));
  };
  return (
    <Section id="retention-propose" title={t("organizations.retention.purge.title")} summary={t("organizations.retention.purge.intro")}>
      <fieldset className="flex flex-col gap-2">
        <legend className="font-semibold">{t("organizations.retention.purge.categories")}</legend>
        {CATEGORIES.map((category) => (
          <Checkbox key={category} label={categoryText(category)} checked={selected.includes(category)} onCheckedChange={(checked) => toggle(category, checked === true)} />
        ))}
      </fieldset>
      <div>
        <Button variant="secondary" busy={check.isPending} disabled={selected.length === 0} onClick={() => check.mutate()}>
          {t("organizations.retention.purge.preview")}
        </Button>
      </div>
      {check.isError ? <ErrorPanel error={check.error} /> : null}
      {preview ? (
        <>
          <DataTable
            caption={t("organizations.retention.purge.previewCaption")}
            rows={preview.categories}
            rowKey={(row) => row.retentionCategoryName}
            columns={[
              { key: "category", header: t("organizations.retention.report.category"), isRowHeader: true, render: (row) => categoryText(row.retentionCategoryName) },
              {
                key: "eligible",
                header: t("organizations.retention.purge.eligible"),
                render: (row) =>
                  row.hasPolicy
                    ? row.countIsCapped
                      ? t("organizations.retention.purge.capped", { count: formatter.number(Number(row.eligibleCount)) })
                      : formatter.number(Number(row.eligibleCount))
                    : t("organizations.retention.purge.noPolicy"),
              },
              { key: "held", header: t("organizations.retention.purge.held"), render: (row) => formatter.number(Number(row.retainedByLegalHoldCount)) },
            ]}
          />
          <p className="text-help text-muted">{t("organizations.retention.purge.evidence", { count: formatter.number(Number(preview.retainedAuditEventCount)) })}</p>
        </>
      ) : null}
      <TextArea label={t("organizations.retention.purge.reason")} helpText={t("organizations.retention.purge.reasonHelp")} value={reason} rows={2} maxLength={500} required onChange={(event) => setReason(event.target.value)} />
      {propose.isError ? <ErrorPanel error={propose.error} /> : null}
      {propose.isSuccess ? <StatusMessage tone="success" title={t("organizations.retention.purge.proposed")} /> : null}
      <div>
        <Button busy={propose.isPending} disabled={selected.length === 0 || reason.trim().length < 10} onClick={() => propose.mutate()}>
          {t("organizations.retention.purge.propose")}
        </Button>
      </div>
    </Section>
  );
}

function ProposalsCard({ proposals }: { proposals: RetentionPurgeProposalResponse[] }) {
  const t = useText();
  const api = useApi();
  const formatter = useFormatter();
  const queryClient = useQueryClient();
  const categoryText = useCategoryText();
  const [deciding, setDeciding] = useState<RetentionPurgeProposalResponse | null>(null);
  const withdraw = useMutation({
    mutationFn: (id: string) => api.organization.withdrawRetentionPurge(id).then((r) => r.result),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: QUERY_KEY }),
  });
  return (
    <Section id="retention-proposals" title={t("organizations.retention.proposals.title")}>
      {withdraw.isError ? <ErrorPanel error={withdraw.error} /> : null}
      {proposals.length === 0 ? (
        <EmptyState title={t("organizations.retention.proposals.empty")} />
      ) : (
        <DataTable
          caption={t("organizations.retention.proposals.caption")}
          rows={proposals}
          rowKey={(proposal) => proposal.retentionPurgeProposalId}
          columns={[
            {
              key: "categories",
              header: t("organizations.retention.purge.categories"),
              isRowHeader: true,
              render: (proposal) => (
                <div>
                  <p>{proposal.categoryNames.map(categoryText).join(", ")}</p>
                  <p className="text-help text-muted">{proposal.proposalReasonText}</p>
                </div>
              ),
            },
            { key: "proposer", header: t("organizations.retention.proposals.proposedBy"), render: (proposal) => `${proposal.proposedByDisplayName ?? "—"} (${formatter.date(proposal.proposedOn)})` },
            { key: "items", header: t("organizations.retention.proposals.items"), render: (proposal) => formatter.number(Number(proposal.estimatedItemCount)) },
            { key: "status", header: t("organizations.retention.proposals.status"), render: (proposal) => <Badge tone={proposal.proposalStatusName === "Approved" ? "success" : proposal.proposalStatusName === "Proposed" ? "warning" : "neutral"}>{codeText("organizations.retention.proposals.status", proposal.proposalStatusName)}</Badge> },
            {
              key: "actions",
              header: <span className="sr-only">{t("organizations.retention.proposals.status")}</span>,
              isActions: true,
              render: (proposal) =>
                proposal.proposalStatusName !== "Proposed" ? null : proposal.isCallerProposer ? (
                  // eslint-disable-next-line no-restricted-syntax -- a table actions cell: end-aligns a note above its button (no field row)
                  <div className="flex flex-col items-end gap-1">
                    <span className="text-help text-muted">{t("organizations.retention.proposals.yours")}</span>
                    <Button variant="secondary" busy={withdraw.isPending} onClick={() => withdraw.mutate(proposal.retentionPurgeProposalId)}>
                      {t("organizations.retention.proposals.withdraw")}
                    </Button>
                  </div>
                ) : (
                  <Button variant="secondary" onClick={() => setDeciding(proposal)}>
                    {t("organizations.retention.proposals.decideTitle")}
                  </Button>
                ),
            },
          ]}
        />
      )}
      {deciding ? <DecideDialog proposal={deciding} onClose={() => setDeciding(null)} /> : null}
    </Section>
  );
}

function DecideDialog({ proposal, onClose }: { proposal: RetentionPurgeProposalResponse; onClose: () => void }) {
  const t = useText();
  const api = useApi();
  const queryClient = useQueryClient();
  const [reason, setReason] = useState("");
  const [stepUp, setStepUp] = useState(false);
  const formatter = useFormatter();
  const categoryText = useCategoryText();
  // C16-AIR-R04: the approver sees the scope the Authority holds; approval is possible only when it is the proposal's scope.
  const held = useQuery({
    queryKey: [...QUERY_KEY, "authority-scope", proposal.retentionPurgeProposalId],
    queryFn: ({ signal }) => api.organization.retentionAuthorityScope(proposal.retentionPurgeProposalId, signal).then((r) => r.result),
  });
  const scopeMatches = held.data?.matchesProposal === true;
  const decide = useMutation({
    mutationFn: (approve: boolean) =>
      api.organization.decideRetentionPurge(proposal.retentionPurgeProposalId, { approve, decisionReasonText: reason.trim() || null, useDevelopmentStepUp: approve ? stepUp : null }).then((r) => r.result),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: QUERY_KEY });
      onClose();
    },
  });
  return (
    <Dialog
      open
      onOpenChange={(next) => (next ? undefined : onClose())}
      title={t("organizations.retention.proposals.decideTitle")}
      description={t("organizations.retention.proposals.decideBody")}
      locked={decide.isPending}
      footer={
        <div className="flex flex-wrap gap-2">
          <Button variant="secondary" busy={decide.isPending} onClick={() => decide.mutate(false)}>
            {t("organizations.retention.proposals.reject")}
          </Button>
          <Button busy={decide.isPending} disabled={!stepUp || !scopeMatches} onClick={() => decide.mutate(true)}>
            {t("organizations.retention.proposals.approve")}
          </Button>
        </div>
      }
    >
      <p>{proposal.proposalReasonText}</p>
      <section aria-labelledby="retention-authority-scope" className="flex flex-col gap-1">
        <h3 id="retention-authority-scope" className="font-semibold">{t("organizations.retention.proposals.authorityScope")}</h3>
        {held.isPending ? <LoadingBlock /> : null}
        {held.isError ? <ErrorPanel error={held.error} onRetry={() => void held.refetch()} /> : null}
        {held.data ? (
          <>
            <p>
              {held.data.scopeKind === "Form"
                ? t("organizations.retention.proposals.authorityScopeForm", { form: held.data.formDefinitionName ?? held.data.formDefinitionId ?? "—" })
                : t("organizations.retention.proposals.authorityScopeOrganization")}
            </p>
            <ul className="list-disc ps-5">
              {held.data.cutoffs.map((cutoff) => (
                <li key={cutoff.categoryName}>{t("organizations.retention.proposals.authorityCutoff", { category: categoryText(cutoff.categoryName), date: formatter.date(cutoff.cutoffOn) })}</li>
              ))}
            </ul>
            {held.data.matchesProposal ? null : <StatusMessage tone="warning" title={t("organizations.retention.proposals.authorityScopeMismatch")} />}
          </>
        ) : null}
      </section>
      <TextArea label={t("organizations.retention.proposals.decisionReason")} value={reason} rows={2} maxLength={500} onChange={(event) => setReason(event.target.value)} />
      <Checkbox label={t("organizations.retention.proposals.stepUp")} helpText={t("organizations.retention.proposals.stepUpHelp")} checked={stepUp} onCheckedChange={(checked) => setStepUp(checked === true)} />
      {decide.isError ? <ErrorPanel error={decide.error} /> : null}
    </Dialog>
  );
}

function RunsCard({ runs }: { runs: RetentionPurgeRunResponse[] }) {
  const t = useText();
  const formatter = useFormatter();
  const [open, setOpen] = useState<RetentionPurgeRunResponse | null>(null);
  const totals = (run: RetentionPurgeRunResponse) => {
    const rows = run.categories.filter((c) => c.retentionCategoryName !== "ImmutableSecurityEvidence");
    const sum = (pick: (c: (typeof rows)[number]) => number | string) => rows.reduce((total, c) => total + Number(pick(c)), 0);
    return t("organizations.retention.runs.totals", {
      deleted: formatter.number(sum((c) => c.deletedCount)),
      held: formatter.number(sum((c) => c.retainedByLegalHoldCount)),
      review: formatter.number(sum((c) => c.exceptionRequiresManualReviewCount)),
    });
  };
  return (
    <Section id="retention-runs" title={t("organizations.retention.runs.title")}>
      {runs.length === 0 ? (
        <EmptyState title={t("organizations.retention.runs.empty")} />
      ) : (
        <DataTable
          caption={t("organizations.retention.runs.caption")}
          rows={runs}
          rowKey={(run) => run.retentionPurgeRunId}
          columns={[
            { key: "queued", header: t("organizations.retention.runs.queued"), isRowHeader: true, render: (run) => formatter.date(run.runQueuedOn) },
            { key: "status", header: t("organizations.retention.runs.status"), render: (run) => <Badge tone={run.runStatusName === "Completed" ? "success" : run.runStatusName === "Failed" ? "danger" : "info"}>{codeText("organizations.retention.runs.status", run.runStatusName)}</Badge> },
            { key: "totals", header: t("organizations.retention.report.outcome"), render: totals },
            {
              key: "actions",
              header: <span className="sr-only">{t("organizations.retention.runs.report")}</span>,
              isActions: true,
              render: (run) => (
                <Button variant="secondary" aria-label={t("organizations.retention.runs.reportNamed", { date: formatter.date(run.runQueuedOn) })} onClick={() => setOpen(run)}>
                  {t("organizations.retention.runs.report")}
                </Button>
              ),
            },
          ]}
        />
      )}
      {open ? <RunReportDialog run={open} onClose={() => setOpen(null)} /> : null}
    </Section>
  );
}

function RunReportDialog({ run, onClose }: { run: RetentionPurgeRunResponse; onClose: () => void }) {
  const t = useText();
  const api = useApi();
  const formatter = useFormatter();
  const categoryText = useCategoryText();
  const report = useQuery({ queryKey: [...QUERY_KEY, "run", run.retentionPurgeRunId], queryFn: ({ signal }) => api.organization.retentionRunReport(run.retentionPurgeRunId, signal).then((r) => r.result) });
  const outcomeText = (outcome: string) => codeText("organizations.retention.outcome", outcome);
  return (
    <Dialog open onOpenChange={(next) => (next ? undefined : onClose())} title={t("organizations.retention.report.title")} size="large" footer={<Button variant="secondary" onClick={onClose}>{t("organizations.retention.report.close")}</Button>}>
      <DataTable
        caption={t("organizations.retention.report.caption")}
        rows={run.categories}
        rowKey={(row) => row.retentionCategoryName}
        columns={[
          { key: "category", header: t("organizations.retention.report.category"), isRowHeader: true, render: (row) => categoryText(row.retentionCategoryName) },
          { key: "deleted", header: outcomeText("Deleted"), render: (row) => formatter.number(Number(row.deletedCount)) },
          { key: "held", header: outcomeText("RetainedByLegalHold"), render: (row) => formatter.number(Number(row.retainedByLegalHoldCount)) },
          { key: "evidence", header: outcomeText("RetainedByImmutableAuditPolicy"), render: (row) => formatter.number(Number(row.retainedByImmutableAuditPolicyCount)) },
          { key: "review", header: outcomeText("ExceptionRequiresManualReview"), render: (row) => formatter.number(Number(row.exceptionRequiresManualReviewCount)) },
        ]}
      />
      {report.isPending ? <LoadingBlock label={t("organizations.retention.loading")} /> : null}
      {report.isError ? <ErrorPanel error={report.error} onRetry={() => void report.refetch()} /> : null}
      {report.data ? (
        <>
          <DataTable
            caption={t("organizations.retention.report.itemsCaption")}
            rows={report.data.items}
            rowKey={(item) => `${item.retentionCategoryName}:${item.disposedEntityId}`}
            columns={[
              { key: "category", header: t("organizations.retention.report.category"), isRowHeader: true, render: (item) => categoryText(item.retentionCategoryName) },
              { key: "item", header: t("organizations.retention.report.item"), render: (item) => <span className="font-mono text-label">{item.disposedEntityId}</span> },
              { key: "outcome", header: t("organizations.retention.report.outcome"), render: (item) => outcomeText(item.dispositionOutcomeName) },
              { key: "reason", header: t("organizations.retention.report.reasonCode"), render: (item) => item.dispositionReasonCode ?? "—" },
            ]}
          />
          {report.data.itemsTruncated ? <StatusMessage tone="info">{t("organizations.retention.report.truncated")}</StatusMessage> : null}
        </>
      ) : null}
    </Dialog>
  );
}
