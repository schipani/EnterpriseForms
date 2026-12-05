import { presentError } from "@enterpriseforms/app-runtime";
import { globalListText, statementText, useRenderedLanguage } from "@enterpriseforms/i18n";
import { ActionIcons, Badge, Button, Dialog, EmptyState, FieldRow, KpiTile, LoadingBlock, Pager, Select, StatusMessage, Switch, TextInput, ToggleButtonGroup, VisuallyHidden, useDebouncedValue, useFormatter } from "@enterpriseforms/ui";
import { keepPreviousData, useQuery, useQueryClient } from "@tanstack/react-query";
import { useCallback, useEffect, useId, useMemo, useRef, useState, type ReactNode } from "react";
import { ErrorPanel } from "../../../../support";
import { useCatalogueApi, type CatalogOptionPolicyResponse } from "../../../api/catalogueApi";
import { useText } from "../../../i18n";
import { useCatalogLists, useFilterChoices } from "../CatalogueCards";
import { ListConfigurationCard } from "../ListConfigurationCard";
import { PreviewList } from "../PickerPreview";
import { CATALOG_CODES, availabilityText, useOrganizationKey } from "../catalogText";
import { ALL_CHOICES, PAGE_SIZES, isLockedEntry, useCatalogueWorkspace, useOrganizationSettings, type PageSize, type StatusFilter } from "./catalogueWorkspace";
import { catalogueSectionByKey, type CatalogueSectionKey } from "./catalogueSections";

const AWAITING = "AwaitingEnablement";
const AWAITING_PAGE_SIZE = 100;

/**
 * One section of Catalogues and Availability: the compact administration of a single catalogue type (BL-UX-02). It reads the server's
 * policy of that type (search, enabled/disabled filter and cursor paging are the server's) and stages every availability choice in the
 * workspace; nothing is sent until the owner reviews and saves. The server decides every permission, revision, default and
 * emptiness question; this only presents them.
 */
export function CatalogueSectionPage({ sectionKey }: { sectionKey: CatalogueSectionKey }) {
  const section = catalogueSectionByKey(sectionKey);
  const type = section.catalogTypeKey;
  const ws = useCatalogueWorkspace();
  const t = useText();
  const language = useRenderedLanguage();
  const formatter = useFormatter();
  const api = useCatalogueApi();
  const organization = useOrganizationKey();
  const queryClient = useQueryClient();
  const headingRef = useRef<HTMLHeadingElement>(null);
  const [announcement, setAnnouncement] = useState("");
  const [previewOpen, setPreviewOpen] = useState(false);
  const [forms, setForms] = useState<Map<string, string>>(new Map());

  const title = t(section.titleKey);
  const view = ws.view(sectionKey);

  // The primary filter of the section: a region (countries), a country (provinces), a list or a form.
  const regions = useFilterChoices("REGION", section.filter === "region");
  const countries = useFilterChoices("COUNTRY", section.filter === "country");
  const lists = useCatalogLists(section.filter === "list");
  const settings = useOrganizationSettings(section.filter === "country");
  const choices = section.filter === "region" ? regions : countries;
  const choiceOptions = choices.data?.effectiveOptions ?? [];
  const organizationCountry = settings.data?.defaultCountryCode;

  // Until the owner chooses, provinces start on the organization's own country (when it is offered), never on a mixed list.
  const parentKey: string | undefined =
    section.filter === "region" || section.filter === "country"
      ? view.parentKey === undefined
        ? section.filter === "country" && organizationCountry && choiceOptions.some((option) => option.key === organizationCountry)
          ? organizationCountry
          : undefined
        : view.parentKey === ALL_CHOICES
          ? undefined
          : view.parentKey
      : undefined;
  const optionListId = section.filter === "list" ? view.optionListId : undefined;
  const formDefinitionId = section.filter === "form" ? view.formDefinitionId : undefined;
  const ready = section.filter === "country" ? settings.isFetched && choices.isFetched : section.filter === "list" ? optionListId !== undefined : true;

  const settledSearch = useDebouncedValue(view.search.trim(), 300);
  const firstSearch = useRef(true);
  useEffect(() => {
    if (firstSearch.current) {
      firstSearch.current = false;
      return;
    }
    ws.patchView(sectionKey, {}, true);
  }, [settledSearch]);

  const status = view.status === "enabled" ? "Enabled" : view.status === "disabled" ? "Disabled" : undefined;
  const cursor = view.cursors[view.cursors.length - 1];
  const filter = { parentKey, optionListId, formDefinitionId };
  const pageSize = view.status === "awaiting" ? AWAITING_PAGE_SIZE : view.pageSize;
  const policies = useQuery({
    queryKey: ["organization", organization, "catalog-policies", type, filter, settledSearch, status, pageSize, cursor, language],
    queryFn: ({ signal }) => api.policies(type, { ...filter, search: settledSearch || undefined, status, languageCode: language, cursor, pageSize }, signal),
    enabled: ready,
    placeholderData: keepPreviousData,
  });
  // The whole catalogue (within the chosen country, region, list or form): what the counts above the list are about.
  const summary = useQuery({
    queryKey: ["organization", organization, "catalog-policies", type, "summary", filter, language],
    queryFn: ({ signal }) => api.policies(type, { ...filter, languageCode: language, pageSize: 1 }, signal),
    enabled: ready,
    placeholderData: keepPreviousData,
  });

  const data = policies.data;
  const revision = data ? Number(data.policyRevision) : null;
  const entries = useMemo(() => {
    const all = data?.policies ?? [];
    return view.status === "awaiting" ? all.filter((entry) => entry.availabilityStatus === AWAITING) : all;
  }, [data, view.status]);

  // Remember the forms the server returned (it lists only forms the caller may read) as the form filter's choices.
  useEffect(() => {
    if (section.filter !== "form") {
      return;
    }
    setForms((current) => {
      let next: Map<string, string> | null = null;
      for (const entry of data?.policies ?? []) {
        if (entry.formDefinitionId && !current.has(entry.formDefinitionId)) {
          next ??= new Map(current);
          next.set(entry.formDefinitionId, entry.formName || t("organizations.catalogs.fieldOption.formUnnamed"));
        }
      }
      return next ?? current;
    });
  }, [data, section.filter, t]);

  // Changes chosen at another revision of this catalogue (someone else changed it) would no longer apply to what is shown.
  const stagedRevision = ws.stagedRevision(type);
  const { dropStale } = ws;
  const saving = ws.save.isPending;
  useEffect(() => {
    if (stagedRevision !== null && revision !== null && !policies.isPlaceholderData && !saving && revision !== stagedRevision) {
      dropStale(type);
    }
  }, [stagedRevision, revision, policies.isPlaceholderData, saving, dropStale, type]);

  // A page cursor is bound to the head revision it was issued at: when the catalogue changes (someone else saved), start again at page 1.
  const cursorRevision = useRef<number | null>(null);
  useEffect(() => {
    if (revision === null || policies.isPlaceholderData) {
      return;
    }
    if (cursorRevision.current !== null && cursorRevision.current !== revision && view.cursors.length > 1) {
      ws.patchView(sectionKey, {}, true);
    }
    cursorRevision.current = revision;
  }, [revision, policies.isPlaceholderData]);

  const stageShown = (value: boolean) => {
    if (revision === null) {
      return;
    }
    const applicable = entries.filter((entry) => value || !isLockedEntry(type, entry));
    ws.stage(type, applicable.map((entry) => ({ entry, enabled: value })), revision);
    setAnnouncement(value ? t("organizations.catalogs.bulk.markedEnabled", { count: applicable.length }) : t("organizations.catalogs.bulk.markedDisabled", { count: applicable.length }));
  };

  const toggle = useCallback(
    (entry: CatalogOptionPolicyResponse, value: boolean) => {
      if (revision !== null) {
        ws.stage(type, [{ entry, enabled: value }], revision);
      }
    },
    [revision, type, ws.stage],
  );

  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: ["organization", organization, "catalog-policies", type] });
  };

  // ---- the controls above the list ----
  const primaryFilter: ReactNode = (() => {
    if (section.filter === "region" || section.filter === "country") {
      if (!choices.isSuccess || choiceOptions.length === 0) {
        return null;
      }
      const isCountry = section.filter === "country";
      return (
        <Select
          label={isCountry ? t("organizations.catalogs.filter.country") : t("organizations.catalogs.filter.region")}
          value={parentKey ?? ALL_CHOICES}
          onValueChange={(value) => ws.patchView(sectionKey, { parentKey: value })}
          options={[{ value: ALL_CHOICES, label: isCountry ? t("organizations.catalogs.filter.allCountries") : t("organizations.catalogs.filter.allRegions") }, ...choiceOptions.map((option) => ({ value: option.key, label: option.label, textValue: option.label }))]}
        />
      );
    }
    if (section.filter === "list") {
      const listChoices = lists.data?.lists ?? [];
      return (
        <Select
          label={t("organizations.catalogs.filter.list")}
          value={view.optionListId}
          onValueChange={(value) => ws.patchView(sectionKey, { optionListId: value })}
          placeholder={lists.isPending ? t("organizations.catalogs.filter.listsLoading") : t("organizations.catalogs.filter.chooseListPlaceholder")}
          disabled={listChoices.length === 0}
          options={listChoices.map((list) => ({ value: list.optionListId, label: globalListText(list.globalListKey, "name", list.optionListName), textValue: globalListText(list.globalListKey, "name", list.optionListName) }))}
        />
      );
    }
    if (section.filter === "form" && forms.size > 0) {
      return (
        <Select
          label={t("organizations.catalogs.fieldOption.formFilter")}
          value={view.formDefinitionId ?? ALL_CHOICES}
          onValueChange={(value) => ws.patchView(sectionKey, { formDefinitionId: value === ALL_CHOICES ? undefined : value })}
          options={[{ value: ALL_CHOICES, label: t("organizations.catalogs.fieldOption.allForms") }, ...[...forms.entries()].map(([id, name]) => ({ value: id, label: name, textValue: name }))]}
        />
      );
    }
    return null;
  })();

  const prompt =
    section.filter === "list" && optionListId === undefined ? (lists.isPending ? t("organizations.catalogs.filter.listsLoading") : (lists.data?.lists ?? []).length === 0 ? t("organizations.catalogs.filter.noLists") : t("organizations.catalogs.filter.chooseList")) : undefined;

  const statusOptions = [
    { value: "all" as const, label: t("organizations.catalogs.workspace.filter.all") },
    { value: "enabled" as const, label: t("organizations.catalogs.workspace.filter.enabled") },
    { value: "disabled" as const, label: t("organizations.catalogs.workspace.filter.disabled") },
    ...(type === "LANGUAGE" ? [{ value: "awaiting" as const, label: t("organizations.catalogs.workspace.filter.awaiting") }] : []),
  ];

  const matching = view.status === "awaiting" ? entries.length : data ? Number(data.enabledCount) + Number(data.disabledCount) : 0;
  const catalogueTotal = summary.data ? Number(summary.data.enabledCount) + Number(summary.data.disabledCount) : null;
  const narrowed = settledSearch !== "" || view.status !== "all";
  const pageStart = (view.cursors.length - 1) * pageSize + 1;
  const failedClosed = policies.isError && presentError(policies.error).code === CATALOG_CODES.integrityUnverified;
  const previewCountry = type === "ADMINISTRATIVE_DIVISION" ? parentKey : undefined;
  const canPreview = type !== "FIELD_OPTION" && (type !== "ADMINISTRATIVE_DIVISION" || previewCountry !== undefined) && (type !== "LIST_OPTION" || optionListId !== undefined);
  const droppedNotice = ws.droppedTypes.has(type);
  const unreadable = data?.unreadableFormRestrictionCount === null || data?.unreadableFormRestrictionCount === undefined ? null : Number(data.unreadableFormRestrictionCount);
  const Icon = section.icon;
  const headingId = useId();

  return (
    <div className="flex min-w-0 flex-col gap-4" data-testid={`catalog-section-${section.path}`}>
      <header className="flex flex-col gap-2">
        <nav aria-label={t("organizations.catalogs.workspace.breadcrumb")}>
          <p className="m-0 text-help text-muted">{t("organizations.layout.item.catalogs")}</p>
        </nav>
        <div className="flex flex-wrap items-start justify-between gap-3">
          <h1 id={headingId} ref={headingRef} tabIndex={-1} className="m-0 flex items-center gap-2 text-2xl font-semibold leading-tight outline-none focus-visible:ring-2 focus-visible:ring-focus">
            <Icon aria-hidden="true" focusable="false" size={24} strokeWidth={2} className="shrink-0" />
            <span>{title}</span>
          </h1>
          <div className="flex flex-wrap gap-2">
            <Button size="sm" variant="secondary" icon={ActionIcons.refresh} busy={(policies.isFetching && !policies.isPlaceholderData) || summary.isFetching} aria-label={t("organizations.catalogs.card.refresh", { title })} onClick={refresh} disabled={!ready}>
              {t("organizations.catalogs.card.refreshShort")}
            </Button>
            {canPreview ? (
              <Button size="sm" variant="secondary" onClick={() => setPreviewOpen(true)}>
                {t("organizations.catalogs.workspace.preview")}
              </Button>
            ) : null}
          </div>
        </div>
        <p className="m-0 max-w-prose text-control text-muted">{t(section.descriptionKey)}</p>
      </header>

      {droppedNotice ? (
        <StatusMessage tone="warning" title={t("organizations.catalogs.card.draftDroppedTitle")}>
          <p className="m-0">{t("organizations.catalogs.card.draftDroppedBody")}</p>
        </StatusMessage>
      ) : null}

      {failedClosed ? (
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
      ) : policies.isError ? (
        <ErrorPanel error={policies.error} onRetry={() => void policies.refetch()} />
      ) : (
        <>
          <div className="grid grid-cols-2 gap-3" data-testid="catalog-counts">
            <KpiTile label={t("organizations.catalogs.workspace.enabled")} value={summary.data ? formatter.number(Number(summary.data.enabledCount)) : "…"} loading={summary.isPending && ready} failed={summary.isError} />
            <KpiTile label={t("organizations.catalogs.workspace.disabled")} value={summary.data ? formatter.number(Number(summary.data.disabledCount)) : "…"} loading={summary.isPending && ready} failed={summary.isError} />
          </div>
          {data?.impactStatementCode ? <p className="m-0 text-help text-muted">{statementText(data.impactStatementCode) ?? t("organizations.catalogs.impact.statementFallback")}</p> : null}
          {unreadable !== null && unreadable > 0 ? (
            <StatusMessage tone="info" title={t("organizations.catalogs.fieldOption.unreadableTitle", { count: unreadable })}>
              <p className="m-0" data-testid="unreadable-restrictions">
                {statementText("FIELD_OPTION_RESTRICTIONS_ON_UNREADABLE_FORMS") ?? t("organizations.catalogs.fieldOption.unreadableFallback")}
              </p>
            </StatusMessage>
          ) : null}

          <FieldRow columns={primaryFilter ? 2 : 1}>
            {primaryFilter}
            <TextInput type="search" label={t("organizations.catalogs.card.search", { title })} value={view.search} onChange={(event) => ws.patchView(sectionKey, { search: event.target.value }, false)} autoComplete="off" />
          </FieldRow>

          {prompt !== undefined ? (
            <p className="m-0 text-control">{prompt}</p>
          ) : (
            <>
              <div className="flex flex-wrap items-start justify-between gap-3">
                <ToggleButtonGroup<StatusFilter> legend={t("organizations.catalogs.workspace.filter.legend")} hideLegend value={view.status} onValueChange={(value) => ws.patchView(sectionKey, { status: value })} options={statusOptions} />
                <div role="group" aria-label={t("organizations.catalogs.bulk.label", { title })} className="flex flex-wrap items-center gap-2">
                  <Button size="sm" variant="secondary" disabled={entries.length === 0} aria-label={t("organizations.catalogs.workspace.enableShownNamed", { count: entries.length })} onClick={() => stageShown(true)}>
                    {t("organizations.catalogs.workspace.enableShown")}
                  </Button>
                  <Button size="sm" variant="secondary" disabled={entries.length === 0} aria-label={t("organizations.catalogs.workspace.disableShownNamed", { count: entries.length })} onClick={() => stageShown(false)}>
                    {t("organizations.catalogs.workspace.disableShown")}
                  </Button>
                </div>
              </div>
              <VisuallyHidden>
                <span aria-live="polite">{announcement}</span>
              </VisuallyHidden>

              <p className="m-0 text-help text-muted" data-testid="catalog-scope">
                {narrowed && catalogueTotal !== null ? t("organizations.catalogs.workspace.scopeNarrowed", { matching: formatter.number(matching), total: formatter.number(catalogueTotal) }) : t("organizations.catalogs.workspace.scopeAll", { total: formatter.number(catalogueTotal ?? matching) })}{" "}
                {t("organizations.catalogs.workspace.shownScope", { count: entries.length })}
              </p>

              {policies.isPending ? (
                <LoadingBlock label={t("organizations.catalogs.card.loading", { title })} />
              ) : entries.length === 0 ? (
                <EmptyState title={narrowed ? t("organizations.catalogs.card.noMatch") : t("organizations.catalogs.card.empty")} />
              ) : (
                <div aria-busy={policies.isPlaceholderData || undefined} className={policies.isPlaceholderData ? "opacity-70" : ""}>
                  <EntryList section={section.key} entries={entries} grouped={type === "FIELD_OPTION"} title={title} onToggle={toggle} />
                </div>
              )}

              <div className="flex flex-wrap items-start justify-between gap-3">
                <Pager
                  label={t("organizations.catalogs.workspace.pagerLabel", { title })}
                  noun={t("organizations.catalogs.workspace.noun")}
                  pageStart={pageStart}
                  itemCount={entries.length}
                  totalCount={matching}
                  pageSize={pageSize}
                  hasPrevious={view.cursors.length > 1}
                  hasNext={Boolean(data?.nextCursor) && view.status !== "awaiting"}
                  busy={policies.isFetching}
                  onPrevious={() => ws.patchView(sectionKey, { cursors: view.cursors.slice(0, -1) }, false)}
                  onNext={() => ws.patchView(sectionKey, { cursors: [...view.cursors, data?.nextCursor ?? undefined] }, false)}
                />
                <Select
                  label={t("organizations.catalogs.workspace.pageSize")}
                  value={String(view.pageSize)}
                  onValueChange={(value) => ws.patchView(sectionKey, { pageSize: Number(value) as PageSize })}
                  options={PAGE_SIZES.map((size) => ({ value: String(size), label: formatter.number(size) }))}
                  className="min-w-32"
                />
              </div>
            </>
          )}

          {section.filter === "list" ? <ListConfigurationCard /> : null}
        </>
      )}

      {previewOpen ? (
        <Dialog
          open
          onOpenChange={(open) => (open ? undefined : setPreviewOpen(false))}
          title={t("organizations.catalogs.workspace.previewTitle", { title })}
          footer={
            <Button variant="secondary" onClick={() => setPreviewOpen(false)}>
              {t("organizations.catalogs.workspace.close")}
            </Button>
          }
        >
          <div className="flex flex-col gap-3">
            <StatusMessage tone={ws.pendingCount > 0 ? "warning" : "info"} announce={false} title={ws.pendingCount > 0 ? t("organizations.catalogs.workspace.previewPendingTitle") : t("organizations.catalogs.workspace.previewSavedTitle")}>
              <p className="m-0">{ws.pendingCount > 0 ? t("organizations.catalogs.workspace.previewPending", { count: ws.pendingCount }) : t("organizations.catalogs.workspace.previewSaved")}</p>
            </StatusMessage>
            <PreviewList catalogTypeKey={type} policyRevision={revision} countryCode={previewCountry} optionListId={optionListId} includeUnavailable={false} />
          </div>
        </Dialog>
      ) : null}
    </div>
  );
}

/** The options of one page: grouped by form and field for form dropdowns (server order, no entry moves), otherwise one list. */
function EntryList({ section, entries, grouped, title, onToggle }: { section: CatalogueSectionKey; entries: CatalogOptionPolicyResponse[]; grouped: boolean; title: string; onToggle: (entry: CatalogOptionPolicyResponse, value: boolean) => void }) {
  const t = useText();
  const type = catalogueSectionByKey(section).catalogTypeKey;
  const header = (
    <div aria-hidden="true" className="flex items-center justify-between gap-4 border-b border-line bg-page px-3 py-2 text-label font-semibold">
      <span>{t("organizations.catalogs.workspace.column.name")}</span>
      <span>{t("organizations.catalogs.workspace.column.availability")}</span>
    </div>
  );
  if (!grouped) {
    return (
      <div className="overflow-hidden rounded-control border border-line">
        {header}
        <ul className="m-0 flex list-none flex-col divide-y divide-line p-0" aria-label={t("organizations.catalogs.card.listLabel", { title })}>
          {entries.map((entry) => (
            <CatalogueRow key={entry.catalogOptionId} type={type} entry={entry} onToggle={onToggle} />
          ))}
        </ul>
      </div>
    );
  }
  const runs: { key: string; heading: string; entries: CatalogOptionPolicyResponse[] }[] = [];
  const unnamedField = t("organizations.catalogs.fieldOption.fieldUnnamed");
  for (const entry of entries) {
    const key = `${entry.formDefinitionId ?? ""}/${entry.fieldDefinitionId ?? ""}`;
    const last = runs[runs.length - 1];
    if (last && last.key === key) {
      last.entries.push(entry);
    } else {
      runs.push({
        key,
        heading: t("organizations.catalogs.fieldOption.groupHeading", { form: entry.formName || t("organizations.catalogs.fieldOption.formUnnamed"), field: entry.fieldLabel || entry.fieldKey || unnamedField }),
        entries: [entry],
      });
    }
  }
  return (
    <div className="flex flex-col gap-4">
      {runs.map((run, index) => (
        <section key={`${run.key}#${index}`} className="overflow-hidden rounded-control border border-line" data-testid="catalog-group">
          <h2 className="m-0 border-b border-line bg-page px-3 py-2 text-base font-semibold">{run.heading}</h2>
          <ul className="m-0 flex list-none flex-col divide-y divide-line p-0" aria-label={run.heading}>
            {run.entries.map((entry) => (
              <CatalogueRow key={entry.catalogOptionId} type={type} entry={entry} onToggle={onToggle} />
            ))}
          </ul>
        </section>
      ))}
    </div>
  );
}

/** One option: its name and code, what it means for people, and the availability switch with its status in words. */
function CatalogueRow({ type, entry, onToggle }: { type: ReturnType<typeof catalogueSectionByKey>["catalogTypeKey"]; entry: CatalogOptionPolicyResponse; onToggle: (entry: CatalogOptionPolicyResponse, value: boolean) => void }) {
  const t = useText();
  const language = useRenderedLanguage();
  const ws = useCatalogueWorkspace();
  const statusId = useId();
  const helpId = useId();
  const locked = isLockedEntry(type, entry);
  const awaiting = entry.availabilityStatus === AWAITING;
  const desired = ws.desired(type, entry);
  const changed = ws.isChanged(type, entry);
  const counts = [
    entry.recordReferenceCount === null || entry.recordReferenceCount === undefined ? null : t("organizations.catalogs.impact.records", { count: Number(entry.recordReferenceCount) }),
    entry.preferenceReferenceCount === null || entry.preferenceReferenceCount === undefined ? null : t("organizations.catalogs.impact.preferences", { count: Number(entry.preferenceReferenceCount) }),
    entry.formBindingCount === null || entry.formBindingCount === undefined ? null : t("organizations.catalogs.impact.forms", { count: Number(entry.formBindingCount) }),
  ].filter((count): count is string => count !== null);
  // Why a switch cannot or should not simply be turned off, in words next to the option (never only a greyed-out control).
  const help = locked ? t("organizations.catalogs.row.englishLocked") : awaiting && !desired ? t("organizations.catalogs.row.awaitingEnablementHelp") : entry.isDefault && desired ? t("organizations.catalogs.workspace.row.defaultHelp") : null;
  return (
    <li className="flex flex-wrap items-center justify-between gap-x-4 gap-y-1 px-3 py-2" data-testid="catalog-entry" data-entry-key={entry.optionKey} data-changed={changed || undefined}>
      <div className="flex min-w-0 flex-1 basis-56 flex-col gap-1">
        <span className="text-control font-medium text-body">{entry.label}</span>
        <span className="flex flex-wrap items-center gap-2 text-help text-muted">
          <code dir="ltr">{entry.optionKey}</code>
          {entry.isDefault ? <Badge tone="info">{t("organizations.catalogs.row.default")}</Badge> : null}
          {!entry.isGloballyActive ? <Badge tone="neutral">{type === "FIELD_OPTION" ? t("organizations.catalogs.row.designerInactive") : t("organizations.catalogs.row.globallyInactive")}</Badge> : null}
          {changed ? <Badge tone="warning">{desired ? t("organizations.catalogs.row.willEnable") : t("organizations.catalogs.row.willDisable")}</Badge> : null}
          {counts.length > 0 ? <span>{counts.join(", ")}</span> : null}
        </span>
        {help ? (
          <p id={helpId} className="m-0 text-help text-muted">
            {help}
          </p>
        ) : null}
      </div>
      <Switch
        label={t("organizations.catalogs.workspace.row.switchLabel", { label: entry.label })}
        checked={desired}
        onCheckedChange={(value) => onToggle(entry, value)}
        onText={t("organizations.catalogs.workspace.row.enabled")}
        offText={awaiting && !changed ? availabilityText(AWAITING, language) : t("organizations.catalogs.workspace.row.disabled")}
        disabled={locked}
        describedBy={help ? helpId : undefined}
        statusId={statusId}
      />
    </li>
  );
}
