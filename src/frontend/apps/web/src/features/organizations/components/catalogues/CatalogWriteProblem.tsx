import { ErrorPanel } from "../../../support";
import { useText } from "../../i18n";
import { classifyWriteFailure } from "./catalogText";

/**
 * A refused or failed catalogue write (PG-043/044/045). The code's and reason's catalogue sentences come from the shared error catalogue
 * (`REQUIRED_FIELD_WOULD_HAVE_NO_OPTION` names a field only when the server named it; otherwise "a form you cannot read"); the guidance
 * below says what to do next: reload after a stale revision (412/428, `CATALOG_POLICY_CHANGED`), try again later while another change
 * is applied (`CATALOG_POLICY_PENDING`), or choose a replacement default (`ORGANIZATION_DEFAULT_DISABLED`).
 */
export function CatalogWriteProblem({ error, onReload, onRetry }: { error: unknown; onReload: () => void; onRetry: () => void }) {
  const t = useText();
  const kind = classifyWriteFailure(error);
  return (
    <div className="flex flex-col gap-2" data-testid="catalog-write-problem" data-kind={kind}>
      <ErrorPanel
        error={error}
        {...(kind === "stale" ? { onRetry: onReload, retryLabel: t("organizations.catalogs.write.reload") } : kind === "pending" ? { onRetry, retryLabel: t("organizations.catalogs.write.tryAgain") } : {})}
      />
      {kind === "stale" ? <p className="m-0 text-sm">{t("organizations.catalogs.write.staleGuidance")}</p> : null}
      {kind === "pending" ? <p className="m-0 text-sm">{t("organizations.catalogs.write.pendingGuidance")}</p> : null}
      {kind === "defaultReplacement" ? <p className="m-0 text-sm">{t("organizations.catalogs.write.defaultGuidance")}</p> : null}
      {kind === "integrity" ? <p className="m-0 text-sm">{t("organizations.catalogs.write.integrityGuidance")}</p> : null}
    </div>
  );
}
