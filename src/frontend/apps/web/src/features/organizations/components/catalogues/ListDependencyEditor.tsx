import { useRenderedLanguage } from "@enterpriseforms/i18n";
import { ActionIcons, Badge, Button, EmptyState, LoadingBlock, Select, StatusMessage, TextArea, VisuallyHidden } from "@enterpriseforms/ui";
import { useApi } from "@enterpriseforms/app-runtime";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useId, useMemo, useRef, useState } from "react";
import { ErrorPanel } from "../../../support";
import { readListOptions } from "../../../user-preferences";
import { useText } from "../../i18n";
import { newIdempotencyKey, useCatalogueApi, type ListOptionDependencyResponse, type UpdateListDependenciesRequest } from "../../api/catalogueApi";
import { CardFrame } from "./CardFrame";
import { CatalogWriteProblem } from "./CatalogWriteProblem";
import { useReportUnsavedChanges } from "./unsavedChanges";
import { availabilityText, isTransientFailure, useOrganizationKey } from "./catalogText";
import { PreviewList } from "./PickerPreview";

const PAGE_SIZE = 200;
const MAX_PAGES = 50;

type OrganizationRow = { parentItemId: string; parentLabel: string; childItemId: string; childLabel: string; childAvailabilityStatus: string };

/** Every dependency of one map (all pages, bounded): the PUT replaces the organization's rows of the map, so all of them must be known. */
async function readAllDependencies(api: ReturnType<typeof useCatalogueApi>, parentOptionListId: string, childOptionListId: string, languageCode: string, signal: AbortSignal) {
  const dependencies: ListOptionDependencyResponse[] = [];
  let cursor: string | undefined;
  let revision: number | null = null;
  for (let page = 0; page < MAX_PAGES; page += 1) {
    const response = await api.listDependencies({ parentOptionListId, childOptionListId, languageCode, cursor, pageSize: PAGE_SIZE }, signal);
    if (revision !== null && Number(response.policyRevision) !== revision) {
      throw new Error("LIST_DEPENDENCY head moved while reading");
    }
    revision = Number(response.policyRevision);
    dependencies.push(...response.dependencies);
    if (!response.nextCursor) {
      return { revision, dependencies, complete: true };
    }
    cursor = response.nextCursor;
  }
  return { revision: revision ?? 0, dependencies, complete: false };
}

/**
 * PG-045 organization list dependency editor: for one parent list → child list map, the built-in (global) associations are shown
 * read-only and the organization's own associations can be added, removed and reordered (`dependency_sort_order`, keyboard buttons),
 * then saved as one Authority-anchored command (If-Match on the LIST_DEPENDENCY head, Idempotency-Key, mandatory reason). Cycles and
 * associations across scopes are refused by the server (`DEPENDENCY_CYCLE`, `DEPENDENCY_SCOPE_INVALID`). Stored record values never change.
 * A preview shows the dependent picker for a chosen parent, with the children disabled by the organization marked.
 */
export function ListDependencyEditor({ embedded }: { embedded?: boolean } = {}) {
  const api = useCatalogueApi();
  const sharedApi = useApi();
  const t = useText();
  const language = useRenderedLanguage();
  const organization = useOrganizationKey();
  const queryClient = useQueryClient();
  const headingId = useId();
  const [mapKey, setMapKey] = useState<string | undefined>(undefined);
  const [rows, setRows] = useState<OrganizationRow[] | null>(null);
  const [loadedFrom, setLoadedFrom] = useState<string | null>(null);
  const [newParent, setNewParent] = useState<string | undefined>(undefined);
  const [newChild, setNewChild] = useState<string | undefined>(undefined);
  const [addProblem, setAddProblem] = useState<string | null>(null);
  const [reason, setReason] = useState("");
  const [reasonMissing, setReasonMissing] = useState(false);
  const [saved, setSaved] = useState(false);
  const [announcement, setAnnouncement] = useState("");
  const [focusTarget, setFocusTarget] = useState<string | null>(null);
  const [previewParent, setPreviewParent] = useState<string | undefined>(undefined);
  const buttons = useRef(new Map<string, HTMLButtonElement>());
  const headingRef = useRef<HTMLSpanElement>(null);
  const addHeadingRef = useRef<HTMLHeadingElement>(null);
  const savedRef = useRef<HTMLDivElement>(null);
  const idempotency = useRef<{ payload: string; key: string; reusable: boolean } | null>(null);

  const maps = useQuery({ queryKey: ["organization", organization, "list-dependency-maps", language], queryFn: ({ signal }) => api.listDependencies({ languageCode: language }, signal) });
  const map = maps.data?.maps.find((m) => `${m.parentOptionListId}:${m.childOptionListId}` === mapKey);
  const dependencies = useQuery({
    queryKey: ["organization", organization, "list-dependencies", map?.parentOptionListId, map?.childOptionListId, language],
    queryFn: ({ signal }) => readAllDependencies(api, map!.parentOptionListId, map!.childOptionListId, language, signal),
    enabled: map !== undefined,
  });
  // Every enabled item of each list (all pages, shared client): disabled items cannot be newly associated.
  const parentItems = useQuery({
    queryKey: ["catalog", "list-items", organization, map?.parentOptionListId, "enabled"],
    queryFn: ({ signal }) => readListOptions(sharedApi, map!.parentOptionListId, undefined, signal),
    enabled: map !== undefined,
  });
  const childItems = useQuery({
    queryKey: ["catalog", "list-items", organization, map?.childOptionListId, "enabled"],
    queryFn: ({ signal }) => readListOptions(sharedApi, map!.childOptionListId, undefined, signal),
    enabled: map !== undefined,
  });

  const sourceKey = dependencies.data ? `${mapKey}:${dependencies.data.revision}` : null;
  useEffect(() => {
    if (dependencies.data && sourceKey !== loadedFrom) {
      setRows(
        dependencies.data.dependencies
          .filter((d) => d.dependencyScope !== "Global")
          .map((d) => ({ parentItemId: d.parentOptionListItemId, parentLabel: d.parentLabel, childItemId: d.childOptionListItemId, childLabel: d.childLabel, childAvailabilityStatus: d.childAvailabilityStatus })),
      );
      setLoadedFrom(sourceKey);
    }
  }, [dependencies.data, sourceKey, loadedFrom]);

  useEffect(() => {
    if (!focusTarget) {
      return;
    }
    if (focusTarget === "heading") {
      headingRef.current?.focus();
    } else if (focusTarget === "add") {
      addHeadingRef.current?.focus();
    } else if (focusTarget === "saved") {
      savedRef.current?.focus();
    } else {
      buttons.current.get(focusTarget)?.focus();
    }
    setFocusTarget(null);
  }, [focusTarget, rows, saved]);

  const globalRows = useMemo(() => (dependencies.data?.dependencies ?? []).filter((d) => d.dependencyScope === "Global"), [dependencies.data]);
  const original = useMemo(() => (dependencies.data?.dependencies ?? []).filter((d) => d.dependencyScope !== "Global").map((d) => `${d.parentOptionListItemId}>${d.childOptionListItemId}`), [dependencies.data]);
  const dirty = rows !== null && JSON.stringify(rows.map((r) => `${r.parentItemId}>${r.childItemId}`)) !== JSON.stringify(original);

  useReportUnsavedChanges("dependent-list", dirty ? 1 : 0);

  const save = useMutation({
    mutationFn: () => {
      const request: UpdateListDependenciesRequest = {
        parentOptionListId: map!.parentOptionListId,
        childOptionListId: map!.childOptionListId,
        dependencies: sortOrders(rows ?? []),
        reasonText: reason.trim(),
        ...(parentItems.data?.policyRevision !== null && parentItems.data?.policyRevision !== undefined ? { expectedHeadRevisions: { LIST_OPTION: Number(parentItems.data.policyRevision) } } : {}),
      };
      const revision = dependencies.data!.revision;
      const payload = JSON.stringify([revision, request]);
      const previous = idempotency.current;
      const key = previous && previous.payload === payload && previous.reusable ? previous.key : newIdempotencyKey();
      idempotency.current = { payload, key, reusable: false };
      return api.updateListDependencies(request, revision, key);
    },
    onSuccess: async () => {
      idempotency.current = null;
      setSaved(true);
      setReason("");
      setLoadedFrom(null);
      // The save section disappears: focus moves to the confirmation (WCAG 2.4.3, review M-3).
      setFocusTarget("saved");
      await Promise.all([queryClient.invalidateQueries({ queryKey: ["organization", organization, "list-dependencies"] }), queryClient.invalidateQueries({ queryKey: ["organization", organization, "list-dependency-maps"] }), queryClient.invalidateQueries({ queryKey: ["catalog"] })]);
    },
    onError: (error) => {
      if (idempotency.current) {
        idempotency.current.reusable = isTransientFailure(error);
      }
    },
  });

  const reload = () => {
    idempotency.current = null;
    save.reset();
    setLoadedFrom(null);
    setFocusTarget("heading");
    void queryClient.invalidateQueries({ queryKey: ["organization", organization, "list-dependencies"] });
  };

  const submit = () => {
    const missing = reason.trim().length === 0;
    setReasonMissing(missing);
    if (!missing && dirty && dependencies.data?.complete === true) {
      save.mutate();
    }
  };

  const move = (row: OrganizationRow, direction: -1 | 1) => {
    if (!rows) {
      return;
    }
    const siblings = rows.filter((r) => r.parentItemId === row.parentItemId);
    const index = siblings.indexOf(row);
    const target = siblings[index + direction];
    if (!target) {
      return;
    }
    const next = [...rows];
    const a = next.indexOf(row);
    const b = next.indexOf(target);
    next[a] = target;
    next[b] = row;
    setSaved(false);
    setRows(next);
    setAnnouncement(t("organizations.dependencies.editor.moved", { label: row.childLabel, position: index + direction + 1, total: siblings.length }));
    const edge = index + direction === 0 ? "down" : index + direction === siblings.length - 1 ? "up" : direction === -1 ? "up" : "down";
    setFocusTarget(`${row.parentItemId}>${row.childItemId}:${edge}`);
  };

  const remove = (row: OrganizationRow) => {
    const siblings = (rows ?? []).filter((r) => r.parentItemId === row.parentItemId);
    const index = siblings.indexOf(row);
    // Focus moves to the next row's Remove button, else the previous one, else the "Add an association" heading (WCAG 2.4.3).
    const neighbour = siblings[index + 1] ?? siblings[index - 1];
    setFocusTarget(neighbour ? `${neighbour.parentItemId}>${neighbour.childItemId}:remove` : "add");
    setSaved(false);
    setRows((current) => (current ?? []).filter((r) => r !== row));
    setAnnouncement(t("organizations.dependencies.editor.removed", { label: row.childLabel }));
  };

  const add = () => {
    const parent = parentItems.data?.effectiveOptions?.find((o) => o.id === newParent);
    const child = childItems.data?.effectiveOptions?.find((o) => o.id === newChild);
    if (!parent || !child || !rows) {
      setAddProblem(t("organizations.dependencies.editor.chooseBoth"));
      return;
    }
    if (rows.some((r) => r.parentItemId === parent.id && r.childItemId === child.id) || globalRows.some((g) => g.parentOptionListItemId === parent.id && g.childOptionListItemId === child.id)) {
      setAddProblem(t("organizations.dependencies.editor.duplicate"));
      return;
    }
    setAddProblem(null);
    setSaved(false);
    setRows([...rows, { parentItemId: parent.id, parentLabel: parent.label, childItemId: child.id, childLabel: child.label, childAvailabilityStatus: child.availabilityStatus }]);
    setAnnouncement(t("organizations.dependencies.editor.added", { parent: parent.label, child: child.label }));
  };

  const parents = useMemo(() => {
    const order: { id: string; label: string }[] = [];
    const seen = new Set<string>();
    for (const g of globalRows) {
      if (!seen.has(g.parentOptionListItemId)) {
        seen.add(g.parentOptionListItemId);
        order.push({ id: g.parentOptionListItemId, label: g.parentLabel });
      }
    }
    for (const r of rows ?? []) {
      if (!seen.has(r.parentItemId)) {
        seen.add(r.parentItemId);
        order.push({ id: r.parentItemId, label: r.parentLabel });
      }
    }
    return order;
  }, [globalRows, rows]);

  return (
    <CardFrame
      embedded={embedded}
      headingId={headingId}
      headingRef={headingRef}
      title={t("organizations.dependencies.editor.title")}
      actions={
        <Button size="sm" variant="ghost" icon={ActionIcons.refresh} busy={maps.isFetching || dependencies.isFetching} aria-label={t("organizations.catalogs.card.refresh", { title: t("organizations.dependencies.editor.title") })} onClick={() => void Promise.all([maps.refetch(), map ? dependencies.refetch() : Promise.resolve()])}>
          {t("organizations.catalogs.card.refreshShort")}
        </Button>
      }
    >
      <div className="flex min-w-0 flex-col gap-4" data-testid="list-dependency-editor">
        {embedded ? null : <p className="m-0 text-sm text-muted">{t("organizations.dependencies.editor.description")}</p>}
        {maps.isPending ? (
          <LoadingBlock label={t("organizations.dependencies.editor.loading")} />
        ) : maps.isError ? (
          <ErrorPanel error={maps.error} onRetry={() => void maps.refetch()} />
        ) : maps.data.maps.length === 0 ? (
          <EmptyState title={t("organizations.dependencies.editor.noMaps")} />
        ) : (
          <>
            <Select
              label={t("organizations.dependencies.editor.map")}
              value={mapKey}
              placeholder={t("organizations.dependencies.editor.mapPlaceholder")}
              onValueChange={(value) => {
                setMapKey(value);
                setRows(null);
                setLoadedFrom(null);
                setSaved(false);
                setPreviewParent(undefined);
                save.reset();
              }}
              options={maps.data.maps.map((m) => {
                const label = t("organizations.dependencies.editor.mapLabel", { parent: m.parentListName, child: m.childListName });
                return { value: `${m.parentOptionListId}:${m.childOptionListId}`, label, textValue: label };
              })}
            />
            {map === undefined ? null : dependencies.isPending || rows === null ? (
              dependencies.isError ? <ErrorPanel error={dependencies.error} onRetry={() => void dependencies.refetch()} /> : <LoadingBlock label={t("organizations.dependencies.editor.loading")} />
            ) : dependencies.isError ? (
              <ErrorPanel error={dependencies.error} onRetry={() => void dependencies.refetch()} />
            ) : (
              <>
                {!dependencies.data.complete ? (
                  <StatusMessage tone="warning" title={t("organizations.dependencies.editor.tooLarge")}>
                    <p className="m-0">{t("organizations.dependencies.editor.tooLargeBody")}</p>
                  </StatusMessage>
                ) : null}
                {parents.length === 0 ? <p className="m-0 text-sm">{t("organizations.dependencies.editor.none")}</p> : null}
                <ul className="m-0 flex list-none flex-col gap-4 p-0" aria-label={t("organizations.dependencies.editor.listLabel")}>
                  {parents.map((parent) => {
                    const own = (rows ?? []).filter((r) => r.parentItemId === parent.id);
                    const builtIn = globalRows.filter((g) => g.parentOptionListItemId === parent.id);
                    return (
                      <li key={parent.id} className="flex flex-col gap-2">
                        <h3 className="m-0 text-base font-semibold">{parent.label}</h3>
                        <ol className="m-0 flex list-none flex-col gap-1 p-0" aria-label={t("organizations.dependencies.editor.childrenOf", { parent: parent.label })}>
                          {builtIn.map((g) => (
                            <li key={g.listOptionDependencyId} className="flex flex-wrap items-center gap-2" data-testid="global-dependency">
                              <span>{g.childLabel}</span>
                              <Badge tone="neutral">{t("organizations.dependencies.editor.builtIn")}</Badge>
                              {g.childAvailabilityStatus !== "Available" ? <Badge tone="warning">{availabilityText(g.childAvailabilityStatus, language)}</Badge> : null}
                            </li>
                          ))}
                          {own.map((row, index) => {
                            const id = `${row.parentItemId}>${row.childItemId}`;
                            return (
                              <li key={id} className="flex flex-wrap items-center gap-2" data-testid="organization-dependency">
                                <span className="min-w-0 flex-1">
                                  {row.childLabel} {row.childAvailabilityStatus !== "Available" ? <Badge tone="warning">{availabilityText(row.childAvailabilityStatus, language)}</Badge> : null}
                                </span>
                                <Button size="sm" variant="secondary" disabled={index === 0} ref={(el) => void (el ? buttons.current.set(`${id}:up`, el) : buttons.current.delete(`${id}:up`))} aria-label={t("organizations.dependencies.editor.moveUpNamed", { label: row.childLabel })} onClick={() => move(row, -1)}>
                                  {t("organizations.dependencies.editor.moveUp")}
                                </Button>
                                <Button size="sm" variant="secondary" disabled={index === own.length - 1} ref={(el) => void (el ? buttons.current.set(`${id}:down`, el) : buttons.current.delete(`${id}:down`))} aria-label={t("organizations.dependencies.editor.moveDownNamed", { label: row.childLabel })} onClick={() => move(row, 1)}>
                                  {t("organizations.dependencies.editor.moveDown")}
                                </Button>
                                <Button size="sm" variant="ghost" icon={ActionIcons.delete} ref={(el) => void (el ? buttons.current.set(`${id}:remove`, el) : buttons.current.delete(`${id}:remove`))} aria-label={t("organizations.dependencies.editor.removeNamed", { label: row.childLabel })} onClick={() => remove(row)}>
                                  {t("organizations.dependencies.editor.remove")}
                                </Button>
                              </li>
                            );
                          })}
                        </ol>
                      </li>
                    );
                  })}
                </ul>
                <VisuallyHidden>
                  <span aria-live="polite">{announcement}</span>
                </VisuallyHidden>
                <section className="flex flex-col gap-3 rounded-control border border-border p-3" aria-labelledby={`${headingId}-add`}>
                  <h3 id={`${headingId}-add`} ref={addHeadingRef} tabIndex={-1} className="m-0 text-base font-semibold outline-none focus-visible:ring-2 focus-visible:ring-focus">
                    {t("organizations.dependencies.editor.addTitle")}
                  </h3>
                  {parentItems.isError ? <ErrorPanel error={parentItems.error} onRetry={() => void parentItems.refetch()} /> : null}
                  {childItems.isError ? <ErrorPanel error={childItems.error} onRetry={() => void childItems.refetch()} /> : null}
                  <div className="grid grid-cols-1 gap-3 md:grid-cols-2">
                    <Select label={t("organizations.dependencies.editor.parentItem", { list: map.parentListName })} value={newParent} onValueChange={setNewParent} options={(parentItems.data?.effectiveOptions ?? []).map((o) => ({ value: o.id, label: o.label, textValue: o.label }))} />
                    <Select label={t("organizations.dependencies.editor.childItem", { list: map.childListName })} value={newChild} onValueChange={setNewChild} options={(childItems.data?.effectiveOptions ?? []).map((o) => ({ value: o.id, label: o.label, textValue: o.label }))} />
                  </div>
                  {addProblem ? <p className="m-0 text-sm text-danger" role="alert">{addProblem}</p> : null}
                  <div>
                    <Button size="sm" variant="secondary" icon={ActionIcons.add} onClick={add}>
                      {t("organizations.dependencies.editor.add")}
                    </Button>
                  </div>
                </section>
                {dirty ? (
                  <section className="flex flex-col gap-3" aria-labelledby={`${headingId}-save`}>
                    <h3 id={`${headingId}-save`} className="m-0 text-base font-semibold">
                      {t("organizations.dependencies.editor.saveTitle")}
                    </h3>
                    <TextArea label={t("organizations.catalogs.review.reason")} helpText={t("organizations.catalogs.review.reasonHelp")} required rows={2} maxLength={500} value={reason} error={reasonMissing ? t("organizations.catalogs.review.reasonMissing") : undefined} onChange={(event) => {
                      setReason(event.target.value);
                      setReasonMissing(false);
                    }} />
                    {save.isError ? <CatalogWriteProblem error={save.error} onReload={reload} onRetry={submit} /> : null}
                    <div className="flex flex-wrap gap-2">
                      <Button busy={save.isPending} icon={ActionIcons.save} disabled={!dependencies.data.complete} onClick={submit}>
                        {t("organizations.dependencies.editor.save")}
                      </Button>
                      <Button variant="secondary" onClick={reload}>
                        {t("organizations.catalogs.review.discard")}
                      </Button>
                    </div>
                  </section>
                ) : null}
                {saved ? (
                  <div ref={savedRef} tabIndex={-1} className="outline-none" data-testid="dependencies-saved">
                    <StatusMessage tone="success" title={t("organizations.dependencies.editor.saved")} />
                  </div>
                ) : null}
                <section className="flex flex-col gap-3" aria-labelledby={`${headingId}-preview`}>
                  <h3 id={`${headingId}-preview`} className="m-0 text-base font-semibold">
                    {t("organizations.dependencies.preview.title")}
                  </h3>
                  <p className="m-0 text-sm text-muted">{t("organizations.dependencies.preview.intro")}</p>
                  <Select label={t("organizations.dependencies.preview.parent", { list: map.parentListName })} value={previewParent} onValueChange={setPreviewParent} options={(parentItems.data?.effectiveOptions ?? []).map((o) => ({ value: o.id, label: o.label, textValue: o.label }))} />
                  {previewParent ? <PreviewList catalogTypeKey="LIST_OPTION" optionListId={map.childOptionListId} parentOptionId={previewParent} includeUnavailable policyRevision={dependencies.data.revision} /> : null}
                </section>
              </>
            )}
          </>
        )}
      </div>
    </CardFrame>
  );
}

/** `dependency_sort_order` of the organization's rows: 1-based position within each parent, in the edited order. */
export function sortOrders(rows: OrganizationRow[]) {
  const positions = new Map<string, number>();
  return rows.map((row) => {
    const position = (positions.get(row.parentItemId) ?? 0) + 1;
    positions.set(row.parentItemId, position);
    return { parentOptionListItemId: row.parentItemId, childOptionListItemId: row.childItemId, dependencySortOrder: position };
  });
}
