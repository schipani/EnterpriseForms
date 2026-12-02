import { langAttributes, useRenderedLanguage } from "@enterpriseforms/i18n";
import { Badge, LoadingBlock } from "@enterpriseforms/ui";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorPanel } from "../../../support";
import { useText } from "../../i18n";
import { useCatalogueApi, type CatalogTypeKey, type CatalogOptionResponse } from "../../api/catalogueApi";
import { availabilityText, contextReasonText, useOrganizationKey } from "./catalogText";

const PREVIEW_PAGE_SIZE = 50;

/**
 * What members will see in the picker of one catalogue (PG-044/045): the server's effective options in the server's order — globally
 * active AND organization-enabled AND parent-compatible, ordered by context tier, database sort order and key (WP-0 §3.5). The client
 * never re-sorts; it only shows a heading where the context tier changes. Loaded only when opened, keyed by organization and policy
 * revision so an applied change shows at once.
 */
export function PickerPreview({ catalogTypeKey, policyRevision, countryCode, optionListId, parentOptionId, includeUnavailable = false, title }: {
  catalogTypeKey: CatalogTypeKey;
  policyRevision: number | null;
  countryCode?: string | undefined;
  optionListId?: string | undefined;
  parentOptionId?: string | undefined;
  includeUnavailable?: boolean;
  title?: string | undefined;
}) {
  const [open, setOpen] = useState(false);
  const t = useText();
  return (
    <details className="rounded-control border border-border p-3" onToggle={(event) => setOpen((event.currentTarget as HTMLDetailsElement).open)}>
      <summary className="min-h-control cursor-pointer py-2 font-medium">{title ?? t("organizations.catalogs.preview.summary")}</summary>
      {open ? <PreviewList catalogTypeKey={catalogTypeKey} policyRevision={policyRevision} countryCode={countryCode} optionListId={optionListId} parentOptionId={parentOptionId} includeUnavailable={includeUnavailable} /> : null}
    </details>
  );
}

export function PreviewList({ catalogTypeKey, policyRevision, countryCode, optionListId, parentOptionId, includeUnavailable }: {
  catalogTypeKey: CatalogTypeKey;
  policyRevision: number | null;
  countryCode?: string | undefined;
  optionListId?: string | undefined;
  parentOptionId?: string | undefined;
  includeUnavailable: boolean;
}) {
  const api = useCatalogueApi();
  const t = useText();
  const language = useRenderedLanguage();
  const organization = useOrganizationKey();
  const preview = useQuery({
    queryKey: ["catalog", "preview", organization, catalogTypeKey, { countryCode, optionListId, parentOptionId, includeUnavailable }, language, policyRevision],
    queryFn: ({ signal }) =>
      catalogTypeKey === "LIST_OPTION" && optionListId
        ? api.listOptions(optionListId, { languageCode: language, includeUnavailable, parentOptionId, pageSize: PREVIEW_PAGE_SIZE }, signal)
        : api.lookup(catalogTypeKey, { languageCode: language, includeUnavailable, countryCode, pageSize: PREVIEW_PAGE_SIZE }, signal),
  });
  if (preview.isPending) {
    return <LoadingBlock label={t("organizations.catalogs.preview.loading")} />;
  }
  if (preview.isError) {
    return <ErrorPanel error={preview.error} onRetry={() => void preview.refetch()} />;
  }
  const options = preview.data.effectiveOptions;
  if (options === null) {
    return <p className="m-0 text-sm text-muted">{t("organizations.catalogs.preview.notAvailable")}</p>;
  }
  if (options.length === 0) {
    return <p className="m-0 text-sm text-muted">{t("organizations.catalogs.preview.empty")}</p>;
  }
  return (
    <div className="flex flex-col gap-2">
      <p className="m-0 text-sm text-muted">{t("organizations.catalogs.preview.intro")}</p>
      <ol className="m-0 flex list-none flex-col gap-1 p-0" aria-label={t("organizations.catalogs.preview.listLabel")} data-testid="picker-preview">
        {options.map((option, index) => (
          <PreviewItem key={option.id} option={option} showTier={index === 0 || options[index - 1]!.contextReason !== option.contextReason} />
        ))}
      </ol>
      {preview.data.nextCursor ? <p className="m-0 text-sm text-muted">{t("organizations.catalogs.preview.firstChoices", { count: options.length })}</p> : null}
    </div>
  );
}

function PreviewItem({ option, showTier }: { option: CatalogOptionResponse; showTier: boolean }) {
  const t = useText();
  const language = useRenderedLanguage();
  const unavailable = option.availabilityStatus !== "Available";
  return (
    <li className="flex flex-col gap-1" aria-disabled={unavailable || undefined}>
      {showTier ? <span className="text-xs font-semibold uppercase text-muted">{contextReasonText(option.contextReason, language)}</span> : null}
      <span className="flex flex-wrap items-center gap-2">
        <span className={unavailable ? "text-muted line-through" : ""} {...(option.labelLanguageCode ? langAttributes(option.labelLanguageCode) : {})}>
          {option.label}
        </span>
        <code className="text-xs text-muted" dir="ltr">
          {option.key}
        </code>
        {option.isDefault ? <Badge tone="success">{t("organizations.catalogs.row.default")}</Badge> : null}
        {unavailable ? <Badge tone="warning">{availabilityText(option.availabilityStatus, language)}</Badge> : null}
      </span>
    </li>
  );
}
