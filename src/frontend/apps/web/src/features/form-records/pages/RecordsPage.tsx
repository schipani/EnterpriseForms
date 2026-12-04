import { presentError, useApi, useSession } from "@enterpriseforms/app-runtime";
import type { FieldSearchRequest, FieldSearchResponse, RecordListItemResponse, RecordListQuery, RecordListResponse } from "@enterpriseforms/api-client";
import { ActionIcons, Badge, Button, Card, Checkbox, DataTable, EmptyState, helpTextClass, LoadingBlock, OverflowMenu, PageHeader, RowActions, Select, StatusMessage, TextInput, type DataTableColumn, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery } from "@tanstack/react-query";
import { Link, useNavigate, useSearch } from "@tanstack/react-router";
import { useEffect, useState, type FormEvent } from "react";
import { MAXIMUM_EXPORT_RECORD_IDS, exportScopeState } from "../../exports";
import { AdvancedFieldSearch, CrossFormSearch, crossFormCapabilitiesQueryKey, FieldSearchScopeStatement, presentSearchFailure, resultBasisCopy, toFieldSearchRequest, useCrossFormSearchApi, type ConditionDraft, type CrossFormSearchRequest, type SearchFailure } from "../../search";
import { FORM_NAME_SLOT, FormName, FormNameMessage, formNameText, usePreferenceLanguage } from "../../form-catalog";
import { ErrorPanel } from "../../support";
import { formatDateTime, parseLookupInput, recordStatusLabel, referenceFor, RECORD_STATUSES, SORT_CHOICES, sortChoiceFor, sortChoiceLabel, type RecordsSearch } from "../components/recordList";
import { t as text, useText } from "../i18n";

/** One advanced search: over the selected form (Phase C7) or, with no form selected, across forms (Phase C16). */
type SearchRun = { kind: "form"; body: FieldSearchRequest } | { kind: "crossForm"; body: CrossFormSearchRequest };

function withPageSize(run: SearchRun, pageSize: number): SearchRun {
  return run.kind === "form" ? { kind: "form", body: { ...run.body, pageSize } } : { kind: "crossForm", body: { ...run.body, pageSize } };
}

/** Errors that mean "this page position is no longer meaningful": the list restarts from the first page. */
const RESTART_CODES = new Set(["LIST_CHANGED", "CURSOR_INVALID", "CURSOR_SCOPE_MISMATCH"]);

/**
 * PG-015 My Records (C-29). The server lists every record the authority lets the user discover (all of them, at one
 * authorization revision), then filters, sorts and pages that set; this page only renders what it returns. Row details
 * are application-database information and are checked when a record is opened.
 */
export function RecordsPage() {
  const t = useText();
  const preference = usePreferenceLanguage();
  const api = useApi();
  const session = useSession();
  const navigate = useNavigate();
  const search = useSearch({ from: "/app/records" });
  const [cursor, setCursor] = useState<string | undefined>(undefined);
  const [restarted, setRestarted] = useState(false);
  // The search box holds what the person is typing; only Enter or Search turns it into the filter in the address (search.q).
  const [searchText, setSearchText] = useState(search.q ?? "");
  const [searchError, setSearchError] = useState<string | null>(null);
  useEffect(() => {
    setSearchText(search.q ?? "");
    setSearchError(null);
  }, [search.q]);
  const sort = sortChoiceFor(search.sort);
  const pageSize = search.size ?? 25;
  const query: RecordListQuery = {
    ...(search.form ? { formDefinitionId: search.form } : {}),
    ...(search.status ? { recordStatus: search.status } : {}),
    ...(search.children ? { includeChildren: true } : {}),
    ...(search.archived ? { includeArchived: true } : {}),
    ...(search.q ? { q: search.q } : {}),
    sortBy: sort.sortBy,
    sortDirection: sort.sortDirection,
    pageSize,
    ...(cursor ? { continuationToken: cursor } : {}),
  };
  const records = useQuery<RecordListResponse>({
    queryKey: ["records", "list", query],
    queryFn: ({ signal }) => api.records.list(query, signal).then((r) => r.result),
    // Keep showing the current page while the next one loads (no flash of an empty table).
    placeholderData: (previous) => previous,
  });
  // Forms this user may create records with (the authority decides; the list is complete even for large catalogs, C-27).
  const forms = useQuery({ queryKey: ["forms"], queryFn: () => api.forms.list().then((r) => r.result) });
  const creatable = (forms.data ?? []).filter((form) => form.canCreateRecord && form.currentVersionNumber !== null);
  // Phase C7 Advanced Search: only the server says which fields of the selected form can be searched (M0: none — trusted
  // execution is not enabled). Nothing is inferred from field types and nothing is read from the form's design.
  const capabilities = useQuery({
    queryKey: ["search", "capabilities", search.form],
    queryFn: ({ signal }) => api.search.capabilities(search.form!, signal).then((r) => r.result),
    enabled: Boolean(search.form),
  });
  // A field-search result (or failure) replaces the list in the same table until cleared. Predicate values stay in memory
  // and in the POST body only — never in the address bar.
  const [fieldSearch, setFieldSearch] = useState<{ result?: FieldSearchResponse; failure?: SearchFailure; request: SearchRun } | null>(null);
  // Phase C16: with no form selected, search across the forms this person may search (all text fields or a field concept). Later pages
  // of either kind of result come from the same paging endpoint.
  const crossFormApi = useCrossFormSearchApi();
  const crossFormCapabilities = useQuery({ queryKey: crossFormCapabilitiesQueryKey, queryFn: ({ signal }) => crossFormApi.capabilities(signal), enabled: !search.form });
  const execute = (run: SearchRun) => (run.kind === "form" ? api.search.fieldSearch(run.body).then((r) => r.result) : crossFormApi.search(run.body));
  const runFieldSearch = useMutation({
    mutationFn: execute,
    onSuccess: (result, request) => setFieldSearch({ result, request }),
    onError: (error, request) => setFieldSearch({ failure: presentSearchFailure(error), request }),
  });
  const pageFieldSearch = useMutation({
    mutationFn: (cursor: string) => api.search.page({ cursor }).then((r) => r.result),
    onSuccess: (result) => setFieldSearch((current) => (current ? { result, request: current.request } : current)),
    onError: (error) => setFieldSearch((current) => (current ? { failure: presentSearchFailure(error), request: current.request } : current)),
  });
  // Phase C12 (PG-015 "initiate authorized export"): the verified result ids go to PG-068 in navigation state (never in the address).
  // A result on one page is used as shown; a longer one is collected again page by page (at most 500 ids, the export bound).
  const exportResults = useMutation({
    mutationFn: async (state: { result: FieldSearchResponse; request: SearchRun }) => {
      if (Number(state.result.totalCount) === state.result.items.length) {
        return state.result.items.map((item) => item.formRecordId);
      }
      const ids = new Set<string>();
      let page = await execute(withPageSize(state.request, 100));
      for (;;) {
        page.items.forEach((item) => ids.add(item.formRecordId));
        if (ids.size > MAXIMUM_EXPORT_RECORD_IDS) {
          throw new Error("TOO_MANY_RESULTS");
        }
        if (!page.continuationToken) {
          return [...ids];
        }
        page = (await api.search.page({ cursor: page.continuationToken })).result;
      }
    },
    // The handoff names this organization; PG-068 ignores it in any other one (review finding 13).
    onSuccess: (formRecordIds) => {
      const organizationId = session.session?.organizationId;
      if (organizationId) {
        void navigate({ to: "/app/exports/new", state: exportScopeState(organizationId, formRecordIds, "search") });
      }
    },
  });
  const fieldSearchAvailable = Boolean(search.form) && capabilities.data?.fieldValueSearchAvailable === true;
  const startFieldSearch = (conditions: ConditionDraft[]) => {
    if (search.form && capabilities.data) {
      runFieldSearch.mutate({ kind: "form", body: toFieldSearchRequest(search.form, conditions, capabilities.data, { recordStatus: search.status, includeArchived: search.archived, includeChildren: search.children, sortBy: sort.sortBy, sortDirection: sort.sortDirection, pageSize }) });
    }
  };

  const errorCode = records.isError ? presentError(records.error).code : null;
  useEffect(() => {
    if (errorCode && RESTART_CODES.has(errorCode) && cursor) {
      setCursor(undefined);
      setRestarted(true);
    }
  }, [errorCode, cursor]);

  const update = (next: Partial<RecordsSearch>) => {
    setCursor(undefined);
    setRestarted(false);
    // Any filter change ends an advanced search: its result was verified for the previous form and filters.
    setFieldSearch(null);
    void navigate({ to: "/app/records", search: (current: RecordsSearch) => clean({ ...current, ...next }) });
  };
  const filtered = Boolean(search.form || search.status || search.children || search.archived || search.q);
  const data = records.data;
  const rows = data?.items ?? [];
  const formOptions = data?.availableForms ?? [];
  const selectedFormMissing = search.form && !formOptions.some((form) => form.formDefinitionId === search.form);
  const total = Number(data?.totalCount ?? 0);
  const unavailable = Number(data?.unavailableRecordCount ?? 0);
  const submitSearch = (event: FormEvent) => {
    event.preventDefault();
    if (searchText.trim() === "") {
      // An empty box means "no search": it behaves like Clear for the search filter only.
      setSearchError(null);
      update({ q: undefined });
      return;
    }
    const parsed = parseLookupInput(searchText);
    if (parsed === null) {
      setSearchError(t("formRecords.list.searchInvalid"));
      return;
    }
    setSearchError(null);
    setSearchText(parsed.value);
    update({ q: parsed.value });
  };
  const clearSearch = () => {
    setSearchText("");
    setSearchError(null);
    update({ q: undefined });
  };
  const clearAll = () => {
    setSearchText("");
    setSearchError(null);
    update({ q: undefined, form: undefined, status: undefined, children: undefined, archived: undefined, sort: undefined, size: undefined });
  };
  const first = total > 0 ? Number(data!.pageStart) : 0;
  const last = total > 0 ? first + rows.length - 1 : 0;

  return (
    <>
      <PageHeader
        title={t("formRecords.list.title")}
        lead={t("formRecords.list.lead")}
        actions={
          <>
            <Button variant="secondary" aria-label={t("formRecords.list.refreshLabel")} busy={records.isFetching} onClick={() => void records.refetch()}>
              {t("formRecords.common.refresh")}
            </Button>
            {creatable.length > 0 ? (
              <OverflowMenu
                label={t("formRecords.list.newRecord")}
                trigger={<Button icon={ActionIcons.add}>{t("formRecords.list.newRecord")}</Button>}
                items={creatable.map((form) => ({
                  key: form.formDefinitionId,
                  content: (
                    <Link to="/app/forms/$formDefinitionId/records/new" params={{ formDefinitionId: form.formDefinitionId }}>
                      <FormName form={form} />
                    </Link>
                  ),
                }))}
              />
            ) : null}
          </>
        }
      />
      <div className="records-search">
        <div className="records-search__panels">
      <Card title={t("formRecords.list.findTitle")} aria-label={t("formRecords.list.findTitle")} className="records-search__panel">
        <form role="search" aria-label={t("formRecords.list.searchForm")} onSubmit={submitSearch} noValidate>
          <TextInput
            label={t("formRecords.list.searchLabel")}
            helpText={t("formRecords.list.searchHelp")}
            value={searchText}
            autoComplete="off"
            spellCheck={false}
            onChange={(event) => {
              setSearchText(event.target.value);
              setSearchError(null);
            }}
            error={searchError ?? undefined}
            actions={
              <>
                <Button type="submit" icon={ActionIcons.search} busy={records.isFetching && Boolean(search.q)}>
                  {t("formRecords.list.search")}
                </Button>
                {search.q || searchText ? (
                  <Button type="button" variant="secondary" icon={ActionIcons.reset} onClick={clearSearch}>
                    {t("formRecords.list.clear")}
                  </Button>
                ) : null}
              </>
            }
          />
        </form>
        <div className="flex flex-col gap-3" role="group" aria-label={t("formRecords.list.filterGroup")}>
          <div className="grid items-start gap-x-4 gap-y-3 sm:grid-cols-2">
            <Select
              label={t("formRecords.list.form")}
              value={search.form ?? "all"}
              options={[{ value: "all", label: t("formRecords.list.allForms") }, ...(selectedFormMissing ? [{ value: search.form!, label: t("formRecords.list.selectedFormMissing") }] : []), ...formOptions.map((form) => ({ value: form.formDefinitionId, label: formNameText(form, preference) || t("formRecords.common.unnamedForm") }))]}
              onValueChange={(value) => update({ form: value === "all" ? undefined : value })}
            />
            <Select label={t("formRecords.list.status")} value={search.status ?? "all"} options={[{ value: "all", label: t("formRecords.list.allStatuses") }, ...RECORD_STATUSES.map((status) => ({ value: status, label: recordStatusLabel(status) }))]} onValueChange={(value) => update({ status: value === "all" ? undefined : value })} />
          </div>
          <div className="grid items-start gap-x-4 gap-y-3 sm:grid-cols-2">
            <Select label={t("formRecords.list.sortBy")} value={sort.key} options={SORT_CHOICES.map((choice) => ({ value: choice.key, label: sortChoiceLabel(choice) }))} onValueChange={(value) => update({ sort: value === SORT_CHOICES[0]!.key ? undefined : value })} />
            <Select label={t("formRecords.list.pageSize")} value={String(pageSize)} options={["10", "25", "50", "100"].map((size) => ({ value: size, label: size }))} onValueChange={(value) => update({ size: value === "25" ? undefined : Number(value) })} />
          </div>
        </div>
        <div className="flex flex-col gap-2">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div className="flex flex-wrap gap-x-6 gap-y-1">
              <Checkbox label={t("formRecords.list.includeChildren")} checked={Boolean(search.children)} onCheckedChange={(checked) => update({ children: checked ? true : undefined })} />
              <Checkbox label={t("formRecords.list.includeArchived")} checked={Boolean(search.archived) || search.status === "Archived"} disabled={search.status === "Archived"} onCheckedChange={(checked) => update({ archived: checked ? true : undefined })} />
            </div>
            {filtered || search.sort || search.size ? (
              <Button variant="ghost" size="sm" icon={ActionIcons.reset} onClick={clearAll}>
                {t("formRecords.list.clearFilters")}
              </Button>
            ) : null}
          </div>
          <p className={helpTextClass}>{t("formRecords.list.filterHelp")}</p>
        </div>
      </Card>
      <Card as="div" className="records-search__panel">
        {search.form ? (
          <AdvancedFieldSearch
            collapsible={false}
            formSelected
            capabilities={capabilities.data}
            loading={capabilities.isPending}
            loadFailed={capabilities.isError}
            onRetryLoad={() => void capabilities.refetch()}
            onSearch={fieldSearchAvailable ? startFieldSearch : undefined}
            searching={runFieldSearch.isPending}
          />
        ) : (
          <CrossFormSearch
            capabilities={crossFormCapabilities.data}
            loading={crossFormCapabilities.isPending}
            loadFailed={crossFormCapabilities.isError}
            onRetryLoad={() => void crossFormCapabilities.refetch()}
            filters={{ recordStatus: search.status, includeArchived: search.archived, includeChildren: search.children, sortBy: sort.sortBy, sortDirection: sort.sortDirection, pageSize }}
            onSearch={crossFormCapabilities.data?.available ? (body) => runFieldSearch.mutate({ kind: "crossForm", body }) : undefined}
            searching={runFieldSearch.isPending}
          />
        )}
      </Card>
        </div>
      </div>

      <Card className="records-results">
        {fieldSearch ? (
          <FieldSearchResults
            state={fieldSearch}
            busy={runFieldSearch.isPending || pageFieldSearch.isPending}
            onRetry={() => runFieldSearch.mutate(fieldSearch.request)}
            onPage={(cursor) => pageFieldSearch.mutate(cursor)}
            onClear={() => setFieldSearch(null)}
            onExport={fieldSearch.result ? () => exportResults.mutate({ result: fieldSearch.result!, request: fieldSearch.request }) : undefined}
            exporting={exportResults.isPending}
            exportError={exportResults.isError ? (exportResults.error instanceof Error && exportResults.error.message === "TOO_MANY_RESULTS" ? t("formRecords.list.exportTooMany", { max: MAXIMUM_EXPORT_RECORD_IDS }) : presentError(exportResults.error).detail) : null}
          />
        ) : (
          <>
            {restarted ? (
              <StatusMessage tone="info" title={t("formRecords.list.reloadedTitle")}>
                {t("formRecords.list.reloadedBody")}
              </StatusMessage>
            ) : null}
            {records.isPending ? <LoadingBlock label={t("formRecords.list.loading")} /> : null}
            {records.isError && !(errorCode && RESTART_CODES.has(errorCode) && cursor) ? <ErrorPanel error={records.error} onRetry={() => void records.refetch()} /> : null}
            {data && unavailable > 0 ? (
              <StatusMessage tone="warning" title={t("formRecords.list.unavailableTitle", { count: unavailable })}>
                {t("formRecords.list.unavailableBody", { count: unavailable })}{" "}
                {(data.unavailableRecordIds ?? []).map((id, index) => (
                  <span key={id}>
                    {index > 0 ? ", " : null}
                    <Link to="/app/records/$formRecordId" params={{ formRecordId: id }} className="underline underline-offset-4">
                      {referenceFor(id)}
                    </Link>
                  </span>
                ))}
                {unavailable > (data.unavailableRecordIds?.length ?? 0) ? " …" : null}
              </StatusMessage>
            ) : null}
            {data && total === 0 ? (
              filtered ? (
                <EmptyState title={search.q ? t("formRecords.list.noRecordFound") : t("formRecords.list.noMatch")} actions={<Button variant="secondary" icon={ActionIcons.reset} onClick={clearAll}>{t("formRecords.list.clearFilters")}</Button>}>
                  {search.q ? (search.q.startsWith("REC-") ? t("formRecords.list.noReferenceMatch", { query: search.q }) : t("formRecords.list.noIdMatch", { query: search.q })) : t("formRecords.list.tryOther")}
                </EmptyState>
              ) : (
                <EmptyState
                  title={t("formRecords.list.noRecordsTitle")}
                  actions={creatable.length === 1 ? (
                    <Link to="/app/forms/$formDefinitionId/records/new" params={{ formDefinitionId: creatable[0]!.formDefinitionId }}>
                      <Button>
                        <FormNameMessage message={t("formRecords.list.newOfForm", { name: FORM_NAME_SLOT })} form={creatable[0]!} />
                      </Button>
                    </Link>
                  ) : null}
                >
                  {t("formRecords.list.noRecordsBody")}
                  {creatable.length > 1 ? ` ${t("formRecords.list.noRecordsMany")}` : null}
                </EmptyState>
              )
            ) : null}
            {data && total > 0 ? (
              <>
                <p className="mb-2 text-sm text-muted">{t("formRecords.list.detailsNote")}</p>
                <DataTable
                  caption={t("formRecords.list.title")}
                  rowKey={(row) => row.formRecordId}
                  rows={rows}
                  stickyActions
                  columns={recordColumns()}
                />
                <nav aria-label={t("formRecords.list.pages")} className="mt-3 flex flex-wrap items-center justify-between gap-3">
                  <p className="text-sm" aria-live="polite">
                    {t("formRecords.list.showing", { first: String(first), last: String(last), count: total })}
                  </p>
                  <div className="flex gap-2">
                    <Button variant="secondary" size="sm" disabled={!data.previousToken || records.isFetching} onClick={() => setCursor(data.previousToken ?? undefined)}>
                      {t("formRecords.list.previous")}
                    </Button>
                    <Button variant="secondary" size="sm" disabled={!data.continuationToken || records.isFetching} onClick={() => setCursor(data.continuationToken ?? undefined)}>
                      {t("formRecords.list.next")}
                    </Button>
                  </div>
                </nav>
              </>
            ) : null}
          </>
        )}
      </Card>
    </>
  );
}

/**
 * Advanced-search outcome in the My Records table (Phase C7). A result is shown only when the server returned a complete answer;
 * a failure is explained and is never presented as "no records match". IX-4: an indexed result (resultBasis
 * AuthorityAcceptedContent) is never described as verified; its scope statement says what was checked (design §6.2, §6.6).
 */
function FieldSearchResults({
  state,
  busy,
  onRetry,
  onPage,
  onClear,
  onExport,
  exporting = false,
  exportError = null,
}: {
  state: { result?: FieldSearchResponse; failure?: SearchFailure };
  busy: boolean;
  onRetry: () => void;
  onPage: (cursor: string) => void;
  onClear: () => void;
  onExport?: (() => void) | undefined;
  exporting?: boolean;
  exportError?: string | null;
}) {
  useFormatter();
  const t = useText();
  const clear = (
    <Button variant="secondary" size="sm" icon={ActionIcons.reset} onClick={onClear}>
      {t("formRecords.list.clearAdvanced")}
    </Button>
  );
  if (state.failure) {
    return (
      <StatusMessage
        tone={state.failure.code === "SEARCH_VERIFICATION_UNAVAILABLE" && !state.failure.canRetry ? "info" : "warning"}
        title={state.failure.title}
        actions={
          <>
            {state.failure.canRetry ? (
              <Button size="sm" icon={ActionIcons.search} busy={busy} onClick={onRetry}>
                {t("formRecords.list.runAgain")}
              </Button>
            ) : null}
            {clear}
          </>
        }
      >
        {state.failure.message}
      </StatusMessage>
    );
  }
  const result = state.result!;
  const total = Number(result.totalCount);
  const first = total > 0 ? Number(result.pageStart) : 0;
  const last = total > 0 ? first + result.items.length - 1 : 0;
  return (
    <>
      <div className="mb-2 flex flex-wrap items-start justify-between gap-3">
        {/* Phase C14: the scope statement by its code with its counts; a cursor issued before C14 has no code (server English, marked). */}
        <p className="text-sm text-muted" data-result-basis={result.resultBasis ?? "VerifiedScan"}>
          <FieldSearchScopeStatement result={result} />
        </p>
        <div className="flex flex-wrap gap-2">
          {onExport && total > 0 ? (
            <Button variant="secondary" size="sm" busy={exporting} disabled={total > MAXIMUM_EXPORT_RECORD_IDS || exporting} onClick={onExport}>
              {t("formRecords.list.exportResults")}
            </Button>
          ) : null}
          {clear}
        </div>
      </div>
      {onExport && total > MAXIMUM_EXPORT_RECORD_IDS ? <p className="mb-2 text-sm text-muted">{t("formRecords.list.exportTooManyNote", { max: MAXIMUM_EXPORT_RECORD_IDS })}</p> : null}
      {exportError ? (
        <div className="mb-2">
          <StatusMessage tone="danger" title={t("formRecords.list.exportFailed")}>
            {exportError}
          </StatusMessage>
        </div>
      ) : null}
      {total === 0 ? (
        <EmptyState title={t("formRecords.list.noConditionMatch")}>{resultBasisCopy(result.resultBasis).emptyMessage}</EmptyState>
      ) : (
        <>
          <DataTable caption={t("formRecords.list.title")} rowKey={(row) => row.formRecordId} rows={[...result.items]} stickyActions columns={recordColumns()} />
          <nav aria-label={t("formRecords.list.searchPages")} className="mt-3 flex flex-wrap items-center justify-between gap-3">
            <p className="text-sm" aria-live="polite">
              {t("formRecords.list.showingMatches", { first: String(first), last: String(last), count: total })}
            </p>
            <div className="flex gap-2">
              <Button variant="secondary" size="sm" disabled={!result.previousToken || busy} onClick={() => onPage(result.previousToken!)}>
                {t("formRecords.list.previous")}
              </Button>
              <Button variant="secondary" size="sm" disabled={!result.continuationToken || busy} onClick={() => onPage(result.continuationToken!)}>
                {t("formRecords.list.next")}
              </Button>
            </div>
          </nav>
        </>
      )}
    </>
  );
}

/** The My Records columns (C-29); advanced-search results reuse them so there is one results table. */
function recordColumns(): DataTableColumn<RecordListItemResponse>[] {
  const t = text;
  return [
    {
      key: "record",
      header: t("formRecords.column.record"),
      isRowHeader: true,
      render: (row) => (
        <span className="flex flex-col">
          <Link to="/app/records/$formRecordId" params={{ formRecordId: row.formRecordId }} className="underline-offset-4 hover:underline">
            {row.formDefinitionName ? <FormName form={row} /> : t("formRecords.common.unnamedForm")}
          </Link>
          <span className="text-xs font-normal text-muted">
            {row.recordReference}
            {row.parentFormRecordId ? <> · {t("formRecords.row.relatedTo", { reference: referenceFor(row.parentFormRecordId) })}</> : null}
          </span>
        </span>
      ),
    },
    { key: "status", header: t("formRecords.column.status"), render: (row) => <Badge tone="neutral">{recordStatusLabel(row.recordStatus)}</Badge> },
    { key: "created", header: t("formRecords.column.created"), render: (row) => <CreatedCell row={row} /> },
    { key: "modified", header: t("formRecords.column.lastChanged"), render: (row) => formatDateTime(row.modifiedOn) },
    {
      key: "actions",
      header: t("formRecords.column.actions"),
      isActions: true,
      render: (row) => (
        <RowActions
          overflowLabel={t("formRecords.row.more", { name: formNameText(row), reference: row.recordReference })}
          primary={
            <>
              <Link to="/app/records/$formRecordId" params={{ formRecordId: row.formRecordId }} aria-label={t("formRecords.row.openLabel", { name: formNameText(row), reference: row.recordReference })}>
                <Button size="sm" variant="secondary">
                  {t("formRecords.row.open")}
                </Button>
              </Link>
              {row.canEdit && row.recordStatus === "Draft" ? (
                <Link to="/app/records/$formRecordId/edit" params={{ formRecordId: row.formRecordId }} aria-label={t("formRecords.row.editLabel", { name: formNameText(row), reference: row.recordReference })}>
                  <Button size="sm" variant="secondary" icon={ActionIcons.edit}>
                    {t("formRecords.row.edit")}
                  </Button>
                </Link>
              ) : null}
            </>
          }
          overflow={row.parentFormRecordId ? [{ key: "parent", content: <Link to="/app/records/$formRecordId" params={{ formRecordId: row.parentFormRecordId }}>{t("formRecords.row.openParent")}</Link> }] : []}
        />
      ),
    },
  ];
}

function CreatedCell({ row }: { row: RecordListItemResponse }) {
  useFormatter();
  const t = useText();
  return (
    <span className="flex flex-col">
      <span>{formatDateTime(row.createdOn)}</span>
      {row.createdByCurrentUser ? <span className="text-xs text-muted">{t("formRecords.row.byYou")}</span> : row.createdByDisplayName ? <span className="text-xs text-muted">{t("formRecords.row.byPerson", { name: row.createdByDisplayName })}</span> : null}
    </span>
  );
}

function clean(search: RecordsSearch): RecordsSearch {
  return Object.fromEntries(Object.entries(search).filter(([, value]) => value !== undefined)) as RecordsSearch;
}
