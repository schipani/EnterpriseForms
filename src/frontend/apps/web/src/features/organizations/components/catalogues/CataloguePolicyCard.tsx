import { presentError, useApi } from "@enterpriseforms/app-runtime";
import { statementText, useRenderedLanguage } from "@enterpriseforms/i18n";
import { ActionIcons, Badge, Button, Checkbox, EmptyState, LoadingBlock, Select, StatusMessage, TextArea, TextInput, VisuallyHidden, useDebouncedValue, useFormatter } from "@enterpriseforms/ui";
import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useId, useMemo, useRef, useState, type ReactNode } from "react";
import { ErrorPanel } from "../../../support";
import { useText } from "../../i18n";
import {
  ORGANIZATION_DEFAULTS_HEAD,
  newIdempotencyKey,
  useCatalogueApi,
  type CatalogOptionPolicyResponse,
  type CatalogPolicyBulkUpdateRequest,
  type CatalogTypeKey,
  type UpdateCatalogOptionPoliciesRequest,
} from "../../api/catalogueApi";
import { CardFrame } from "./CardFrame";
import { CatalogWriteProblem } from "./CatalogWriteProblem";
import { useReportUnsavedChanges } from "./unsavedChanges";
import { CATALOG_CODES, availabilityText, catalogTypeText, classifyWriteFailure, isTransientFailure, useOrganizationKey } from "./catalogText";
import { PickerPreview } from "./PickerPreview";

const PAGE_SIZE = 100;

/** The policy filters a card is showing (a parent code, a list or a form); part of the query key. */
export type CataloguePolicyFilter = { parentKey?: string | undefined; optionListId?: string | undefined; formDefinitionId?: string | undefined };

export interface CataloguePolicyCardProps {
  catalogTypeKey: CatalogTypeKey;
  /** Overrides the catalogue type name as the card title (for example "Countries by region" on PG-045). */
  title?: string | undefined;
  description: ReactNode;
  filter?: CataloguePolicyFilter | undefined;
  /** Filter controls shown above the search field (region, country, list, form). */
  filterControl?: ReactNode;
  /** When set, the list is not loaded and this prompt is shown instead (a required filter has no value yet). */
  filterPrompt?: string | undefined;
  /** Extra context under an entry's label (for example the form of a field option). */
  entryContext?: ((entry: CatalogOptionPolicyResponse) => ReactNode) | undefined;
  /** Picker preview parameters; `false` hides the preview (field options appear in their forms). */
  preview?: false | { countryCode?: string | undefined; optionListId?: string | undefined };
  /** Notices shown above the list (for example the count of restrictions on forms the caller cannot read). */
  notices?: (response: { unreadableFormRestrictionCount: number | null }) => ReactNode;
  /**
   * Groups consecutive entries under a heading (for example form and field of a field option). Presentation only: runs follow the
   * server's order and no entry ever moves.
   */
  groupOf?: ((entry: CatalogOptionPolicyResponse) => { key: string; heading: ReactNode }) | undefined;
  /** Receives the loaded entries (for example to build a filter from the forms the server returned). */
  onEntries?: ((entries: CatalogOptionPolicyResponse[]) => void) | undefined;
  /** The page already shows the title and description (a section of Catalogue Dependencies): the card renders without its own title frame. */
  embedded?: boolean | undefined;
}

type DraftEntry = { entry: CatalogOptionPolicyResponse; enabled: boolean };

/** English is every form's translation fallback and cannot be disabled (WP-0 §3.10; refused server-side with CATALOG_WOULD_BE_EMPTY). */
function isLocked(catalogTypeKey: CatalogTypeKey, entry: CatalogOptionPolicyResponse): boolean {
  return catalogTypeKey === "LANGUAGE" && entry.optionKey === "en" && entry.isOptionEnabled;
}

/**
 * One independently loading and refreshing card of PG-044/PG-045 (ADR-PB-007): the OrganizationOwner's availability policy of one
 * catalogue type. Searchable (server-side), paged in server order, with per-entry enable/disable toggles and keyboard-operable bulk
 * selection; changes are collected, reviewed with a mandatory audit reason and applied as one Authority-anchored command (If-Match on
 * the type's head revision, Idempotency-Key). Disabling is never deleting: stored values, published versions and ids are untouched.
 * A configured default can only be disabled together with its replacement, which is offered here and sent in the same bulk command.
 * Every decision (permission, availability, counts, emptiness, required fields) is the server's; the card only presents it.
 */
export function CataloguePolicyCard({ catalogTypeKey, title, description, filter = {}, filterControl, filterPrompt, entryContext, preview, notices, groupOf, onEntries, embedded }: CataloguePolicyCardProps) {
  const api = useCatalogueApi();
  const sharedApi = useApi();
  const t = useText();
  const language = useRenderedLanguage();
  const formatter = useFormatter();
  const organization = useOrganizationKey();
  const queryClient = useQueryClient();
  const headingId = useId();

  const cardTitle = title ?? catalogTypeText(catalogTypeKey, language);

  const [search, setSearch] = useState("");
  const settledSearch = useDebouncedValue(search.trim(), 300);
  const [draft, setDraft] = useState<Map<string, DraftEntry>>(new Map());
  const [selected, setSelected] = useState<Map<string, CatalogOptionPolicyResponse>>(new Map());
  const [reason, setReason] = useState("");
  const [reasonMissing, setReasonMissing] = useState(false);
  const [replacementId, setReplacementId] = useState<string | undefined>(undefined);
  const [replacementMissing, setReplacementMissing] = useState(false);
  const [serverAskedForReplacement, setServerAskedForReplacement] = useState(false);
  const [applied, setApplied] = useState<number | null>(null);
  const [announcement, setAnnouncement] = useState("");
  // The head revision the unapplied changes were chosen at (review M-4): they are sent with it, and dropped with a notice when the
  // card shows another revision (after a refresh, a search or a filter change), so changes chosen at N are never sent as of N+1.
  const [draftRevision, setDraftRevision] = useState<number | null>(null);
  const [draftDropped, setDraftDropped] = useState(false);
  const [focusTarget, setFocusTarget] = useState<"heading" | "applied" | null>(null);
  const headingRef = useRef<HTMLSpanElement>(null);
  const appliedRef = useRef<HTMLDivElement>(null);
  const idempotency = useRef<{ payload: string; key: string; reusable: boolean } | null>(null);

  const enabled = filterPrompt === undefined;
  const policies = useInfiniteQuery({
    queryKey: ["organization", organization, "catalog-policies", catalogTypeKey, filter, settledSearch, language],
    queryFn: ({ pageParam, signal }) => api.policies(catalogTypeKey, { ...filter, search: settledSearch || undefined, languageCode: language, cursor: pageParam, pageSize: PAGE_SIZE }, signal),
    initialPageParam: undefined as string | undefined,
    getNextPageParam: (last) => last.nextCursor ?? undefined,
    enabled,
  });

  const pages = useMemo(() => policies.data?.pages ?? [], [policies.data]);
  const first = pages[0];
  const revision = first ? Number(first.policyRevision) : null;
  const revisionDrift = pages.some((page) => Number(page.policyRevision) !== revision);
  const entries = useMemo(() => pages.flatMap((page) => page.policies), [pages]);
  useEffect(() => {
    onEntries?.(entries);
  }, [entries, onEntries]);

  const pending = [...draft.values()].filter((d) => d.enabled !== d.entry.isOptionEnabled);
  useReportUnsavedChanges(`policy-${catalogTypeKey}`, pending.length);
  const disablesDefault = catalogTypeKey !== "FIELD_OPTION" && pending.some((d) => !d.enabled && d.entry.isDefault);
  const needsReplacement = disablesDefault || serverAskedForReplacement;
  const effectiveEnabled = (entry: CatalogOptionPolicyResponse) => draft.get(entry.catalogOptionId)?.enabled ?? entry.isOptionEnabled;
  const replacementCandidates = entries.filter((e) => e.isGloballyActive && effectiveEnabled(e) && !e.isDefault);

  // The ORGANIZATION_DEFAULTS head revision, needed only when a default is replaced in the same command (multi-head CAS, M6). A
  // replacement is never sent without it (review M-5).
  const settings = useQuery({ queryKey: ["organization", organization, "settings"], queryFn: ({ signal }) => sharedApi.regional.settings(signal).then((r) => r.result), enabled: needsReplacement });
  const defaultsHead = settings.data?.headRevisions?.[ORGANIZATION_DEFAULTS_HEAD];
  const defaultsRevision = defaultsHead === undefined || defaultsHead === null || !Number.isFinite(Number(defaultsHead)) ? null : Number(defaultsHead);
  const defaultsUnknown = needsReplacement && defaultsRevision === null;

  useEffect(() => {
    if (draftRevision !== null && revision !== null && revision !== draftRevision) {
      setDraft(new Map());
      setSelected(new Map());
      setDraftRevision(null);
      setServerAskedForReplacement(false);
      setReplacementId(undefined);
      setDraftDropped(true);
    }
  }, [revision, draftRevision]);

  useEffect(() => {
    if (focusTarget === "heading") {
      headingRef.current?.focus();
    } else if (focusTarget === "applied") {
      appliedRef.current?.focus();
    }
    if (focusTarget) {
      setFocusTarget(null);
    }
  }, [focusTarget]);

  const resetChanges = () => {
    setDraft(new Map());
    setDraftRevision(null);
    setSelected(new Map());
    setReason("");
    setReasonMissing(false);
    setReplacementId(undefined);
    setReplacementMissing(false);
    setServerAskedForReplacement(false);
  };

  const apply = useMutation({
    mutationFn: async () => {
      const chosenAt = draftRevision ?? revision;
      if (chosenAt === null) {
        throw new Error("no revision");
      }
      const replacement = needsReplacement ? entries.find((e) => e.catalogOptionId === replacementId) : undefined;
      if (replacement) {
        if (defaultsRevision === null) {
          throw new Error("ORGANIZATION_DEFAULTS head revision unknown");
        }
        const request: CatalogPolicyBulkUpdateRequest = {
          changes: pending.map((d) => ({ catalogTypeKey, entryId: d.entry.catalogOptionId, isOptionEnabled: d.enabled })),
          reasonText: reason.trim(),
          expectedHeadRevisions: { [catalogTypeKey]: chosenAt, [ORGANIZATION_DEFAULTS_HEAD]: defaultsRevision },
          defaultReplacements: [{ catalogTypeKey, defaultOptionId: replacement.catalogOptionId, ...(replacement.optionListId ? { optionListId: replacement.optionListId } : {}) }],
        };
        return api.bulkUpdatePolicies(request, keyFor(JSON.stringify(["bulk", request])));
      }
      const request: UpdateCatalogOptionPoliciesRequest = { changes: pending.map((d) => ({ entryId: d.entry.catalogOptionId, isOptionEnabled: d.enabled })), reasonText: reason.trim() };
      return api.updatePolicies(catalogTypeKey, request, chosenAt, keyFor(JSON.stringify(["put", catalogTypeKey, chosenAt, request])));
    },
    onSuccess: async () => {
      idempotency.current = null;
      setApplied(pending.length);
      resetChanges();
      // The review section disappears: focus moves to the confirmation (WCAG 2.4.3, review M-3).
      setFocusTarget("applied");
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ["organization", organization, "catalog-policies"] }),
        // Every picker cache of every feature holds effective options: they must be read again.
        queryClient.invalidateQueries({ queryKey: ["catalog"] }),
        queryClient.invalidateQueries({ queryKey: ["organization", organization, "settings"] }),
      ]);
    },
    onError: (error) => {
      if (idempotency.current) {
        idempotency.current.reusable = isTransientFailure(error);
      }
      if (classifyWriteFailure(error) === "defaultReplacement") {
        setServerAskedForReplacement(true);
      }
    },
  });

  // One Idempotency-Key per intended command: a transport retry of the same payload reuses it; anything else gets a new key.
  function keyFor(payload: string): string {
    const previous = idempotency.current;
    if (previous && previous.payload === payload && previous.reusable) {
      return previous.key;
    }
    const key = newIdempotencyKey();
    idempotency.current = { payload, key, reusable: false };
    return key;
  }

  const startDraft = () => {
    setApplied(null);
    setDraftDropped(false);
    if (draftRevision === null) {
      setDraftRevision(revision);
    }
  };

  const setEntry = (entry: CatalogOptionPolicyResponse, value: boolean) => {
    startDraft();
    setDraft((current) => {
      const next = new Map(current);
      if (value === entry.isOptionEnabled) {
        next.delete(entry.catalogOptionId);
      } else {
        next.set(entry.catalogOptionId, { entry, enabled: value });
      }
      return next;
    });
  };

  const applyToSelection = (value: boolean) => {
    const applicable = [...selected.values()].filter((entry) => value || !isLocked(catalogTypeKey, entry));
    startDraft();
    setDraft((current) => {
      const next = new Map(current);
      for (const entry of applicable) {
        if (value === entry.isOptionEnabled) {
          next.delete(entry.catalogOptionId);
        } else {
          next.set(entry.catalogOptionId, { entry, enabled: value });
        }
      }
      return next;
    });
    setAnnouncement(value ? t("organizations.catalogs.bulk.markedEnabled", { count: applicable.length }) : t("organizations.catalogs.bulk.markedDisabled", { count: applicable.length }));
  };

  const submit = () => {
    const missingReason = reason.trim().length === 0;
    const missingReplacement = needsReplacement && !replacementCandidates.some((e) => e.catalogOptionId === replacementId);
    setReasonMissing(missingReason);
    setReplacementMissing(missingReplacement);
    if (!missingReason && !missingReplacement && !defaultsUnknown && pending.length > 0) {
      apply.mutate();
    }
  };

  const reload = () => {
    idempotency.current = null;
    resetChanges();
    apply.reset();
    void queryClient.invalidateQueries({ queryKey: ["organization", organization, "catalog-policies", catalogTypeKey] });
  };

  const renderRow = (entry: CatalogOptionPolicyResponse) => (
    <PolicyRow
      key={entry.catalogOptionId}
      catalogTypeKey={catalogTypeKey}
      entry={entry}
      selected={selected.has(entry.catalogOptionId)}
      onSelectedChange={(value) =>
        setSelected((current) => {
          const next = new Map(current);
          if (value) {
            next.set(entry.catalogOptionId, entry);
          } else {
            next.delete(entry.catalogOptionId);
          }
          return next;
        })
      }
      desired={effectiveEnabled(entry)}
      onToggle={() => setEntry(entry, !effectiveEnabled(entry))}
      approximate={first?.impactCountsAreApproximate === true}
      context={entryContext?.(entry)}
    />
  );

  const refreshButton = (
    <Button size="sm" variant="ghost" icon={ActionIcons.refresh} busy={policies.isFetching && !policies.isFetchingNextPage} aria-label={t("organizations.catalogs.card.refresh", { title: cardTitle })} onClick={() => void policies.refetch()} disabled={!enabled}>
      {t("organizations.catalogs.card.refreshShort")}
    </Button>
  );

  return (
    <CardFrame embedded={embedded} headingId={headingId} headingRef={headingRef} title={cardTitle} actions={refreshButton}>
      <div className="flex min-w-0 flex-col gap-4" data-testid={`catalog-card-${catalogTypeKey}`}>
        {embedded ? null : <p className="m-0 text-sm text-muted">{description}</p>}
        {filterControl}
        {filterPrompt !== undefined ? (
          <p className="m-0 text-sm">{filterPrompt}</p>
        ) : policies.isPending ? (
          <LoadingBlock label={t("organizations.catalogs.card.loading", { title: cardTitle })} />
        ) : policies.isError ? (
          presentError(policies.error).code === CATALOG_CODES.integrityUnverified ? (
            <StatusMessage
              tone="danger"
              title={t("organizations.catalogs.failClosed.title")}
              actions={
                <Button size="sm" variant="secondary" onClick={() => void policies.refetch()}>
                  {t("organizations.catalogs.write.tryAgain")}
                </Button>
              }
            >
              <p className="m-0">{t("organizations.catalogs.failClosed.body")}</p>
            </StatusMessage>
          ) : (
            <ErrorPanel error={policies.error} onRetry={() => void policies.refetch()} />
          )
        ) : (
          <>
            <TextInput type="search" label={t("organizations.catalogs.card.search", { title: cardTitle })} value={search} onChange={(event) => setSearch(event.target.value)} autoComplete="off" />
            {draftDropped ? (
              <StatusMessage tone="warning" title={t("organizations.catalogs.card.draftDroppedTitle")}>
                <p className="m-0">{t("organizations.catalogs.card.draftDroppedBody")}</p>
              </StatusMessage>
            ) : null}
            {revisionDrift ? (
              <StatusMessage tone="warning" title={t("organizations.catalogs.card.driftTitle")} actions={<Button size="sm" variant="secondary" onClick={reload}>{t("organizations.catalogs.write.reload")}</Button>}>
                <p className="m-0">{t("organizations.catalogs.card.driftBody")}</p>
              </StatusMessage>
            ) : null}
            <p className="m-0 text-sm" data-testid="catalog-counts">
              {t("organizations.catalogs.card.counts", { enabled: formatter.number(Number(first?.enabledCount ?? 0)), disabled: formatter.number(Number(first?.disabledCount ?? 0)) })}
            </p>
            {first?.impactStatementCode ? <p className="m-0 text-sm text-muted">{statementText(first.impactStatementCode) ?? t("organizations.catalogs.impact.statementFallback")}</p> : null}
            {notices?.({ unreadableFormRestrictionCount: first?.unreadableFormRestrictionCount === null || first?.unreadableFormRestrictionCount === undefined ? null : Number(first.unreadableFormRestrictionCount) })}
            {entries.length === 0 ? (
              <EmptyState title={settledSearch ? t("organizations.catalogs.card.noMatch") : t("organizations.catalogs.card.empty")} />
            ) : (
              <>
                <div role="group" aria-label={t("organizations.catalogs.bulk.label", { title: cardTitle })} className="flex flex-wrap items-center gap-2">
                  <Button size="sm" variant="secondary" onClick={() => setSelected(new Map(entries.map((e) => [e.catalogOptionId, e])))}>
                    {t("organizations.catalogs.bulk.selectShown", { count: entries.length })}
                  </Button>
                  <Button size="sm" variant="ghost" disabled={selected.size === 0} onClick={() => setSelected(new Map())}>
                    {t("organizations.catalogs.bulk.clear")}
                  </Button>
                  <Button size="sm" variant="secondary" disabled={selected.size === 0} onClick={() => applyToSelection(true)}>
                    {t("organizations.catalogs.bulk.enable")}
                  </Button>
                  <Button size="sm" variant="secondary" disabled={selected.size === 0} onClick={() => applyToSelection(false)}>
                    {t("organizations.catalogs.bulk.disable")}
                  </Button>
                  <span className="text-sm" aria-live="polite" data-testid="catalog-selection">
                    {t("organizations.catalogs.bulk.selected", { count: selected.size })}
                  </span>
                </div>
                <VisuallyHidden>
                  <span aria-live="polite">{announcement}</span>
                </VisuallyHidden>
                <ul className="m-0 flex list-none flex-col divide-y divide-border p-0" aria-label={t("organizations.catalogs.card.listLabel", { title: cardTitle })}>
                  {groupOf
                    ? groupRuns(entries, groupOf).map((run) => (
                        <li key={run.key} className="py-2" data-testid="catalog-group">
                          <h3 className="m-0 text-base font-semibold">{run.heading}</h3>
                          <ul className="m-0 flex list-none flex-col divide-y divide-border p-0">{run.entries.map(renderRow)}</ul>
                        </li>
                      ))
                    : entries.map(renderRow)}
                </ul>
                {policies.hasNextPage ? (
                  <div>
                    <Button size="sm" variant="secondary" busy={policies.isFetchingNextPage} onClick={() => void policies.fetchNextPage()}>
                      {t("organizations.catalogs.card.loadMore")}
                    </Button>
                  </div>
                ) : null}
              </>
            )}
            {applied !== null ? (
              <div ref={appliedRef} tabIndex={-1} className="outline-none" data-testid="catalog-applied">
                <StatusMessage tone="success" title={t("organizations.catalogs.write.applied", { count: applied })} />
              </div>
            ) : null}
            {pending.length > 0 || needsReplacement ? (
              <section className="flex flex-col gap-3 rounded-control border border-border p-3" aria-labelledby={`${headingId}-review`}>
                <h3 id={`${headingId}-review`} className="m-0 text-base font-semibold">
                  {t("organizations.catalogs.review.title")}
                </h3>
                <p className="m-0 text-sm" data-testid="catalog-pending">
                  {t("organizations.catalogs.review.pending", { count: pending.length })}
                </p>
                <p className="m-0 text-sm text-muted">{t("organizations.catalogs.review.unchanged")}</p>
                {needsReplacement ? (
                  <Select
                    label={t("organizations.catalogs.review.replacement")}
                    helpText={t("organizations.catalogs.review.replacementHelp")}
                    value={replacementId}
                    onValueChange={(value) => {
                      setReplacementId(value);
                      setReplacementMissing(false);
                    }}
                    required
                    error={replacementMissing ? t("organizations.catalogs.review.replacementMissing") : undefined}
                    options={replacementCandidates.map((e) => ({ value: e.catalogOptionId, label: e.label, textValue: e.label }))}
                  />
                ) : null}
                <TextArea
                  label={t("organizations.catalogs.review.reason")}
                  helpText={t("organizations.catalogs.review.reasonHelp")}
                  required
                  rows={2}
                  maxLength={500}
                  value={reason}
                  error={reasonMissing ? t("organizations.catalogs.review.reasonMissing") : undefined}
                  onChange={(event) => {
                    setReason(event.target.value);
                    setReasonMissing(false);
                  }}
                />
                {defaultsUnknown && settings.isError ? <ErrorPanel error={settings.error} onRetry={() => void settings.refetch()} /> : null}
                {defaultsUnknown && !settings.isFetching ? (
                  <StatusMessage tone="warning" title={t("organizations.catalogs.review.defaultsUnknownTitle")}>
                    <p className="m-0">{t("organizations.catalogs.review.defaultsUnknownBody")}</p>
                  </StatusMessage>
                ) : null}
                {apply.isError ? <CatalogWriteProblem error={apply.error} onReload={reload} onRetry={submit} /> : null}
                <div className="flex flex-wrap gap-2">
                  <Button busy={apply.isPending || (needsReplacement && settings.isFetching)} disabled={pending.length === 0 || (defaultsUnknown && !settings.isFetching)} onClick={submit}>
                    {t("organizations.catalogs.review.apply", { count: pending.length })}
                  </Button>
                  <Button
                    variant="secondary"
                    onClick={() => {
                      resetChanges();
                      apply.reset();
                      // The review section disappears: focus returns to the card heading (WCAG 2.4.3, review M-3).
                      setFocusTarget("heading");
                    }}
                  >
                    {t("organizations.catalogs.review.discard")}
                  </Button>
                </div>
              </section>
            ) : null}
            {preview === false ? null : (
              <PickerPreview catalogTypeKey={catalogTypeKey} policyRevision={revision} countryCode={preview?.countryCode} optionListId={preview?.optionListId} />
            )}
          </>
        )}
      </div>
    </CardFrame>
  );
}

function PolicyRow({ catalogTypeKey, entry, selected, onSelectedChange, desired, onToggle, approximate, context }: {
  catalogTypeKey: CatalogTypeKey;
  entry: CatalogOptionPolicyResponse;
  selected: boolean;
  onSelectedChange: (value: boolean) => void;
  desired: boolean;
  onToggle: () => void;
  approximate: boolean;
  context: ReactNode;
}) {
  const t = useText();
  const language = useRenderedLanguage();
  const statusId = useId();
  const locked = isLocked(catalogTypeKey, entry);
  // BL-LANG-01: a language the platform permitted that the organization has not yet enabled.
  const awaiting = entry.availabilityStatus === "AwaitingEnablement";
  const changed = desired !== entry.isOptionEnabled;
  const counts = [
    entry.recordReferenceCount === null || entry.recordReferenceCount === undefined ? null : t("organizations.catalogs.impact.records", { count: Number(entry.recordReferenceCount) }),
    entry.preferenceReferenceCount === null || entry.preferenceReferenceCount === undefined ? null : t("organizations.catalogs.impact.preferences", { count: Number(entry.preferenceReferenceCount) }),
    entry.formBindingCount === null || entry.formBindingCount === undefined ? null : t("organizations.catalogs.impact.forms", { count: Number(entry.formBindingCount) }),
  ].filter((c): c is string => c !== null);
  const label = (
    <span>
      <VisuallyHidden>{t("organizations.catalogs.row.selectPrefix")} </VisuallyHidden>
      {entry.label}
    </span>
  );
  return (
    <li className="flex flex-wrap items-start justify-between gap-x-4 gap-y-2 py-2" data-testid="catalog-entry" data-entry-key={entry.optionKey}>
      <div className="flex min-w-0 flex-1 flex-col gap-1">
        <Checkbox label={label} checked={selected} onCheckedChange={onSelectedChange} describedBy={statusId} />
        <div id={statusId} className="flex flex-wrap items-center gap-2 ps-9 text-sm">
          <code className="text-xs text-muted" dir="ltr">
            {entry.optionKey}
          </code>
          <Badge tone={entry.availabilityStatus === "Available" ? "success" : awaiting ? "info" : "warning"}>{availabilityText(entry.availabilityStatus, language)}</Badge>
          {entry.isDefault ? <Badge tone="info">{t("organizations.catalogs.row.default")}</Badge> : null}
          {!entry.isGloballyActive ? <Badge tone="neutral">{catalogTypeKey === "FIELD_OPTION" ? t("organizations.catalogs.row.designerInactive") : t("organizations.catalogs.row.globallyInactive")}</Badge> : null}
          {changed ? <Badge tone="warning">{desired ? t("organizations.catalogs.row.willEnable") : t("organizations.catalogs.row.willDisable")}</Badge> : null}
          {counts.length > 0 ? <span className="text-muted">{approximate ? t("organizations.catalogs.impact.approximate", { counts: counts.join(", ") }) : counts.join(", ")}</span> : null}
        </div>
        {context ? <div className="ps-9 text-sm text-muted">{context}</div> : null}
        {locked ? <p className="m-0 ps-9 text-sm text-muted">{t("organizations.catalogs.row.englishLocked")}</p> : null}
        {awaiting ? <p className="m-0 ps-9 text-sm text-muted">{t("organizations.catalogs.row.awaitingEnablementHelp")}</p> : null}
      </div>
      <Button size="sm" variant={desired ? "secondary" : "primary"} disabled={locked && desired} aria-label={desired ? t("organizations.catalogs.row.disableNamed", { label: entry.label }) : t("organizations.catalogs.row.enableNamed", { label: entry.label })} onClick={onToggle}>
        {desired ? t("organizations.catalogs.row.disable") : t("organizations.catalogs.row.enable")}
      </Button>
    </li>
  );
}

/** Consecutive entries of the same group, in the server's order (no entry moves). */
function groupRuns(entries: CatalogOptionPolicyResponse[], groupOf: (entry: CatalogOptionPolicyResponse) => { key: string; heading: ReactNode }) {
  const runs: { key: string; heading: ReactNode; entries: CatalogOptionPolicyResponse[] }[] = [];
  for (const entry of entries) {
    const group = groupOf(entry);
    const last = runs[runs.length - 1];
    if (last && last.key.startsWith(`${group.key}#`)) {
      last.entries.push(entry);
    } else {
      runs.push({ key: `${group.key}#${runs.length}`, heading: group.heading, entries: [entry] });
    }
  }
  return runs;
}
