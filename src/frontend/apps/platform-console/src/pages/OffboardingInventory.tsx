import { Badge, Card, Checkbox, DescriptionList } from "@enterpriseforms/ui";
import type { OffboardingCaseDetail, OffboardingExclusionInventoryView } from "../api/offboardingTypes";
import { formatNumber, type StateTone } from "../app/format";
import { lookup, useText } from "../i18n";
import { prettyJson } from "./DecisionParts";

/**
 * BL-DOCSEC-01 DS-2b (C-255): the exclusion inventory the Authority computes for an offboarding case. It lists what a governance export
 * withheld or excluded and what the disposition would destroy without transfer. Everything shown is a display of the Authority's answer;
 * the approvals bind the digest, never this screen. Counts, classifications and identifiers only; no document content.
 */

export const fidelityTone = (fidelity: string): StateTone => (fidelity === "Full" ? "success" : fidelity === "Partial" ? "warning" : "danger");

/** The inventory the case currently shows: the open stage's, else the stored binding inventory, else the verification preview. */
export function inventoryOf(data: OffboardingCaseDetail): { inventory: OffboardingExclusionInventoryView | null; unavailableCode: string | null } {
  const inventory = data.openStageInventory ?? data.exclusionInventory ?? data.verificationPreview ?? null;
  const unavailableCode = inventory ? null : (data.openStageInventoryUnavailableCode ?? data.exclusionInventoryUnavailableCode ?? null);
  return { inventory, unavailableCode };
}

/** True while the Authority has not verified the export's retained document versions: Export, Revoke and AuthorizeDisposition are refused. */
export const retainedEvidenceUnverified = (inventory: OffboardingExclusionInventoryView | null): boolean =>
  inventory !== null && inventory.inventoryKind !== "VerificationPreview" && inventory.retainedVersionEvidence !== "AuthorityVerified";

const count = (value: number | string | null | undefined, t: ReturnType<typeof useText>): string => (value === null || value === undefined ? t("console.offboarding.inventory.notVerifiedCount") : formatNumber(value));

export function ExclusionInventoryCard({ data }: { data: OffboardingCaseDetail }) {
  const t = useText();
  const { inventory, unavailableCode } = inventoryOf(data);
  const evidenceState = data.dispositionEvidenceState;
  const evidenceRows =
    evidenceState !== "NotBound"
      ? [
          { term: t("console.offboarding.inventory.evidenceState"), detail: lookup(`console.offboarding.inventory.evidence.${evidenceState}`) ?? evidenceState },
          { term: t("console.offboarding.inventory.evidenceGeneration"), detail: formatNumber(data.dispositionEvidenceGeneration) },
          ...(data.dispositionEvidenceInvalidationCode ? [{ term: t("console.offboarding.inventory.evidenceInvalidation"), detail: <code>{data.dispositionEvidenceInvalidationCode}</code> }] : []),
        ]
      : [];
  if (!inventory) {
    return (
      <Card title={t("console.offboarding.inventory.title")}>
        <p className="m-0 text-sm text-muted" role="status">
          {unavailableCode ? t("console.offboarding.inventory.unavailable") : t("console.offboarding.inventory.none")}
        </p>
        {unavailableCode ? <p className="m-0 text-sm">{t("console.offboarding.inventory.unavailableCode")} <code>{unavailableCode}</code></p> : null}
        {evidenceRows.length > 0 ? <DescriptionList items={evidenceRows} /> : null}
      </Card>
    );
  }
  const preview = inventory.inventoryKind === "VerificationPreview";
  return (
    <Card title={t("console.offboarding.inventory.title")}>
      <div className="flex flex-wrap gap-2">
        <Badge tone={preview ? "neutral" : "info"}>{preview ? t("console.offboarding.inventory.kind.VerificationPreview") : t("console.offboarding.inventory.kind.Binding")}</Badge>
        <Badge tone={fidelityTone(inventory.exportFidelity)}>{t("console.offboarding.inventory.fidelityLabel", { fidelity: lookup(`console.offboarding.inventory.fidelity.${inventory.exportFidelity}`) ?? inventory.exportFidelity })}</Badge>
        <Badge tone={inventory.fullFidelityPreservation ? "success" : "warning"}>{inventory.fullFidelityPreservation ? t("console.offboarding.inventory.preservation.FullFidelity") : t("console.offboarding.inventory.preservation.NotFullFidelity")}</Badge>
      </div>
      {preview ? <p className="m-0 text-sm">{t("console.offboarding.inventory.previewNotice")}</p> : null}
      {retainedEvidenceUnverified(inventory) ? (
        <p className="m-0 text-sm font-semibold" role="status">
          {t("console.offboarding.inventory.unverifiedNotice")}
        </p>
      ) : null}
      <DescriptionList
        items={[
          { term: t("console.offboarding.inventory.retainedEvidence"), detail: lookup(`console.offboarding.inventory.retained.${inventory.retainedVersionEvidence}`) ?? inventory.retainedVersionEvidence },
          { term: t("console.offboarding.inventory.includedRecords"), detail: formatNumber(inventory.includedRecordCount) },
          { term: t("console.offboarding.inventory.includedDocuments"), detail: formatNumber(inventory.includedDocumentVersionCount) },
          { term: t("console.offboarding.inventory.includedRetained"), detail: count(inventory.includedRetainedVersionCount, t) },
          { term: t("console.offboarding.inventory.withheldDocuments"), detail: t("console.offboarding.inventory.withheldDocumentsValue", { documents: formatNumber(inventory.withheldProtectedDocumentCount), versions: formatNumber(inventory.withheldProtectedDocumentVersionCount) }) },
          { term: t("console.offboarding.inventory.withheldRetained"), detail: count(inventory.withheldRetainedVersionCount, t) },
          { term: t("console.offboarding.inventory.excludedChallenged"), detail: formatNumber(inventory.excludedChallengedRecordCount) },
          { term: t("console.offboarding.inventory.quarantined"), detail: formatNumber(inventory.quarantinedRecordCount) },
          { term: t("console.offboarding.inventory.unexportable"), detail: formatNumber(inventory.unexportableDocumentVersionCount) },
          { term: t("console.offboarding.inventory.deletedRecords"), detail: formatNumber(inventory.organizationDeletedRecordCount) },
          { term: t("console.offboarding.inventory.valueHistory"), detail: t("console.offboarding.inventory.valueHistoryValue", { records: formatNumber(inventory.recordValueHistoryRecordCount), revisions: formatNumber(inventory.recordValueHistoryRevisionCount) }) },
          { term: t("console.offboarding.inventory.destroyed"), detail: <strong>{formatNumber(inventory.destroyedWithoutTransferCount)}</strong> },
          { term: t("console.offboarding.inventory.digest"), detail: <code className="break-all">{inventory.inventorySha256}</code> },
          ...evidenceRows,
        ]}
      />
      <details className="text-sm">
        <summary className="cursor-pointer underline underline-offset-4">{t("console.offboarding.inventory.showJson")}</summary>
        <pre className="mt-2 max-h-80 overflow-auto whitespace-pre-wrap break-all rounded-control border border-line p-2 text-xs" tabIndex={0} aria-label={t("console.offboarding.inventory.jsonLabel")}>
          {prettyJson(inventory.inventoryJson)}
        </pre>
      </details>
    </Card>
  );
}

/**
 * The independent acknowledgement of destruction without transfer (AuthorizeDisposition). Each of the two approvers gives it for themselves:
 * it is bound to the inventory digest shown, and clears when the inventory (so its digest) changes.
 */
export function DestructionAcknowledgement({
  inventory,
  acknowledged,
  onChange,
  disabled,
}: {
  inventory: OffboardingExclusionInventoryView;
  acknowledged: boolean;
  onChange: (value: boolean) => void;
  disabled?: boolean;
}) {
  const t = useText();
  return (
    <div className="flex flex-col gap-2 rounded-control border border-line p-3">
      <p className="m-0 text-sm font-semibold">{t("console.offboarding.ack.heading", { count: formatNumber(inventory.destroyedWithoutTransferCount) })}</p>
      <p className="m-0 text-sm">{t("console.offboarding.ack.independent")}</p>
      <Checkbox
        label={t("console.offboarding.ack.label", { count: formatNumber(inventory.destroyedWithoutTransferCount) })}
        checked={acknowledged}
        disabled={disabled === true}
        onCheckedChange={onChange}
        helpText={t("console.offboarding.ack.help", { digest: inventory.inventorySha256 })}
      />
    </div>
  );
}
