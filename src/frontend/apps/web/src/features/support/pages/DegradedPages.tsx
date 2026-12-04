import { Button, EmptyState, PageHeader, StatusMessage } from "@enterpriseforms/ui";
import { Link, useRouter, useSearch } from "@tanstack/react-router";
import { useText } from "../i18n";
import { parseConflictSearch, parseUnavailableSearch, unavailableVariant, type ConflictSearch, type UnavailableSearch } from "../routeSearch";

/**
 * PG-062 service degraded / integrity quarantine. Only the stable code and the correlation identifier arrive (route search, validated
 * as safe tokens); no server text, record name or internal detail is ever shown here.
 */
export function UnavailablePage({ search }: { search: UnavailableSearch }) {
  const t = useText();
  const router = useRouter();
  const variant = unavailableVariant(search.code);
  return (
    <>
      <PageHeader title={t("support.unavailable.pageTitle")} />
      <StatusMessage tone={variant === "quarantine" ? "danger" : "warning"} title={t(`support.unavailable.${variant}Heading`)}>
        <p>{t(`support.unavailable.${variant}Body`)}</p>
        <p className="mt-3 text-sm font-semibold">{t("support.unavailable.diagnostics")}</p>
        {search.code || search.correlation ? (
          <ul className="text-sm">
            {search.code ? <li>{t("support.unavailable.code", { code: search.code })}</li> : null}
            {search.correlation ? <li>{t("support.unavailable.correlation", { correlationId: search.correlation })}</li> : null}
          </ul>
        ) : (
          <p className="text-sm">{t("support.unavailable.noDiagnostics")}</p>
        )}
      </StatusMessage>
      <div className="mt-4 flex flex-wrap gap-2">
        <Button variant="secondary" onClick={() => router.history.back()}>
          {t("support.unavailable.tryAgain")}
        </Button>
        <Link to="/app/dashboard">
          <Button variant="secondary">{t("support.unavailable.dashboard")}</Button>
        </Link>
      </div>
    </>
  );
}

/**
 * PG-063 concurrent edit conflict. The three-way merge itself lives in the record editor (`editMerge.ts`, which keeps both people's
 * non-overlapping changes and asks the user to choose for each field both changed); this page explains what happened and sends the
 * person back to the record or the editor. It reads nothing from the record.
 */
export function ConflictPage({ search }: { search: ConflictSearch }) {
  const t = useText();
  return (
    <>
      <PageHeader title={t("support.conflict.pageTitle")} />
      <EmptyState
        title={t("support.conflict.heading")}
        actions={
          search.record ? (
            <>
              <Link to="/app/records/$formRecordId" params={{ formRecordId: search.record }}>
                <Button>{t("support.conflict.reload")}</Button>
              </Link>
              <Link to="/app/records/$formRecordId/edit" params={{ formRecordId: search.record }}>
                <Button variant="secondary">{t("support.conflict.edit")}</Button>
              </Link>
            </>
          ) : (
            <Link to="/app/records" search={{}}>
              <Button>{t("support.conflict.records")}</Button>
            </Link>
          )
        }
      >
        {t("support.conflict.body")}
      </EmptyState>
      <section aria-labelledby="conflict-steps" className="mt-4">
        <h2 id="conflict-steps" className="text-base font-semibold">
          {t("support.conflict.steps")}
        </h2>
        <ul className="mt-2 list-disc ps-5 text-sm">
          <li>{t("support.conflict.stepReload")}</li>
          <li>{t("support.conflict.stepCompare")}</li>
          <li>{t("support.conflict.stepKeep")}</li>
        </ul>
      </section>
    </>
  );
}

/** Route entrypoints: the (already route-validated) search is parsed again here so the page never trusts the address bar. */
export function UnavailableRoutePage() {
  return <UnavailablePage search={parseUnavailableSearch(useSearch({ strict: false }) as Record<string, unknown>)} />;
}

export function ConflictRoutePage() {
  return <ConflictPage search={parseConflictSearch(useSearch({ strict: false }) as Record<string, unknown>)} />;
}
