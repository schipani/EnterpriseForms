import { useApi } from "@enterpriseforms/app-runtime";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { createContext, useCallback, useContext, useMemo, useRef, useState, type ReactNode } from "react";
import {
  ORGANIZATION_DEFAULTS_HEAD,
  newIdempotencyKey,
  useCatalogueApi,
  type CatalogOptionPolicyResponse,
  type CatalogPolicyBulkUpdateRequest,
  type CatalogTypeKey,
} from "../../../api/catalogueApi";
import { classifyWriteFailure, isTransientFailure, useOrganizationKey } from "../catalogText";
import type { CatalogueSectionKey } from "./catalogueSections";

/** "All" for a primary filter (a country or region), which is also the value of the filter before the owner has chosen. */
export const ALL_CHOICES = "all";

export type StatusFilter = "all" | "enabled" | "disabled" | "awaiting";
export const PAGE_SIZES = [25, 50, 100] as const;
export type PageSize = (typeof PAGE_SIZES)[number];

/** What one section shows: kept by the workspace, so switching sections and coming back finds the search, filter, country and page as left. */
export interface SectionView {
  search: string;
  status: StatusFilter;
  pageSize: PageSize;
  /** A region (countries) or country (provinces); `undefined` until chosen, then the organization's country is proposed. */
  parentKey: string | undefined;
  optionListId: string | undefined;
  formDefinitionId: string | undefined;
  /** The cursor of every page visited, first page first (`undefined` for the first page): the last one is the page shown. */
  cursors: (string | undefined)[];
}

const INITIAL_VIEW: SectionView = { search: "", status: "all", pageSize: 50, parentKey: undefined, optionListId: undefined, formDefinitionId: undefined, cursors: [undefined] };

/** One change that is chosen but not yet saved. */
export interface StagedChange {
  entry: CatalogOptionPolicyResponse;
  enabled: boolean;
}

/** The unsaved changes of one catalogue type, with the head revision of that type they were chosen at. */
export interface StagedType {
  revision: number;
  changes: Map<string, StagedChange>;
}

export interface SaveInput {
  reason: string;
  /** The chosen replacement default of each type whose default is being disabled. */
  replacements: ReadonlyArray<{ type: CatalogTypeKey; optionListId: string | undefined; entry: CatalogOptionPolicyResponse }>;
  /** The ORGANIZATION_DEFAULTS head revision, needed only with a replacement. */
  defaultsRevision: number | null;
}

export interface CatalogueWorkspace {
  /** Unsaved changes by catalogue type, in the order the types were first changed. */
  staged: ReadonlyMap<CatalogTypeKey, StagedType>;
  pendingCount: number;
  /** The availability shown for an entry: its staged choice, else its saved state. */
  desired: (type: CatalogTypeKey, entry: CatalogOptionPolicyResponse) => boolean;
  isChanged: (type: CatalogTypeKey, entry: CatalogOptionPolicyResponse) => boolean;
  /** Stages (or, when it equals the saved state, unstages) the given choices of one type, chosen at `revision`. */
  stage: (type: CatalogTypeKey, changes: readonly StagedChange[], revision: number) => void;
  /** The head revision the unsaved changes of a type were chosen at, or null when it has none. */
  stagedRevision: (type: CatalogTypeKey) => number | null;
  /** Drops the unsaved changes of one type (its catalogue changed after they were chosen) and remembers to say so. */
  dropStale: (type: CatalogTypeKey) => void;
  droppedTypes: ReadonlySet<CatalogTypeKey>;
  discardAll: () => void;
  view: (key: CatalogueSectionKey) => SectionView;
  patchView: (key: CatalogueSectionKey, patch: Partial<SectionView>, resetPage?: boolean) => void;
  save: {
    run: (input: SaveInput) => void;
    isPending: boolean;
    error: unknown;
    reset: () => void;
  };
  /** The number of changes the last successful save applied (shown until the next change is chosen), or null. */
  applied: number | null;
  dismissApplied: () => void;
  /** After a refused save that asked for a replacement default the client could not foresee. */
  serverAskedForReplacement: boolean;
}

const WorkspaceContext = createContext<CatalogueWorkspace | null>(null);

export function useCatalogueWorkspace(): CatalogueWorkspace {
  const value = useContext(WorkspaceContext);
  if (!value) {
    throw new Error("useCatalogueWorkspace must be used inside the Catalogues and Availability workspace");
  }
  return value;
}

const savedEnabled = (entry: CatalogOptionPolicyResponse) => entry.isOptionEnabled;

/**
 * The state of Catalogues and Availability that outlives a section (BL-UX-02): the unsaved availability changes of every catalogue
 * type, each section's search, filter and page, and the one save. Changes are staged here, never sent one by one; saving sends them as
 * the existing atomic bulk command (one reason, the expected head revision of every changed type, an Idempotency-Key, default
 * replacements in the same command), so the server applies all of them or none (language acceptance is its separate last step).
 * The server decides every permission, revision, default and emptiness question; this only collects and presents.
 */
export function CatalogueWorkspaceProvider({ children }: { children: ReactNode }) {
  const api = useCatalogueApi();
  const organization = useOrganizationKey();
  const queryClient = useQueryClient();
  const [staged, setStaged] = useState<ReadonlyMap<CatalogTypeKey, StagedType>>(new Map());
  const [dropped, setDropped] = useState<ReadonlySet<CatalogTypeKey>>(new Set());
  const [views, setViews] = useState<Partial<Record<CatalogueSectionKey, SectionView>>>({});
  const [applied, setApplied] = useState<number | null>(null);
  const [serverAskedForReplacement, setServerAskedForReplacement] = useState(false);
  const idempotency = useRef<{ payload: string; key: string; reusable: boolean } | null>(null);

  const pendingCount = useMemo(() => [...staged.values()].reduce((sum, type) => sum + type.changes.size, 0), [staged]);

  const desired = useCallback(
    (type: CatalogTypeKey, entry: CatalogOptionPolicyResponse) => staged.get(type)?.changes.get(entry.catalogOptionId)?.enabled ?? savedEnabled(entry),
    [staged],
  );
  const isChanged = useCallback((type: CatalogTypeKey, entry: CatalogOptionPolicyResponse) => staged.get(type)?.changes.has(entry.catalogOptionId) ?? false, [staged]);

  const stage = useCallback((type: CatalogTypeKey, changes: readonly StagedChange[], revision: number) => {
    setApplied(null);
    setDropped((current) => (current.has(type) ? new Set([...current].filter((t) => t !== type)) : current));
    setStaged((current) => {
      const existing = current.get(type);
      // Changes chosen at another revision are never merged with these: the type starts again from what is now shown.
      const base = existing && existing.revision === revision ? new Map(existing.changes) : new Map<string, StagedChange>();
      for (const change of changes) {
        if (change.enabled === savedEnabled(change.entry)) {
          base.delete(change.entry.catalogOptionId);
        } else {
          base.set(change.entry.catalogOptionId, change);
        }
      }
      const next = new Map(current);
      if (base.size === 0) {
        next.delete(type);
      } else {
        next.set(type, { revision, changes: base });
      }
      return next;
    });
  }, []);

  const stagedRevision = useCallback((type: CatalogTypeKey) => staged.get(type)?.revision ?? null, [staged]);

  const dropStale = useCallback((type: CatalogTypeKey) => {
    setStaged((current) => {
      if (!current.has(type)) {
        return current;
      }
      const next = new Map(current);
      next.delete(type);
      return next;
    });
    setDropped((current) => new Set([...current, type]));
  }, []);

  const view = useCallback((key: CatalogueSectionKey): SectionView => views[key] ?? INITIAL_VIEW, [views]);
  const patchView = useCallback((key: CatalogueSectionKey, patch: Partial<SectionView>, resetPage = true) => {
    setViews((current) => ({ ...current, [key]: { ...(current[key] ?? INITIAL_VIEW), ...patch, ...(resetPage ? { cursors: [undefined] } : {}) } }));
  }, []);

  // One Idempotency-Key per intended command: a transport retry of the same payload reuses it; anything else gets a new key.
  const keyFor = (payload: string): string => {
    const previous = idempotency.current;
    if (previous && previous.payload === payload && previous.reusable) {
      return previous.key;
    }
    const key = newIdempotencyKey();
    idempotency.current = { payload, key, reusable: false };
    return key;
  };

  const mutation = useMutation({
    mutationFn: async (input: SaveInput) => {
      const changes = [...staged.entries()].flatMap(([type, state]) => [...state.changes.values()].map((c) => ({ catalogTypeKey: type, entryId: c.entry.catalogOptionId, isOptionEnabled: c.enabled })));
      if (changes.length === 0) {
        throw new Error("no changes");
      }
      const expectedHeadRevisions: Record<string, number> = {};
      for (const [type, state] of staged.entries()) {
        expectedHeadRevisions[type] = state.revision;
      }
      const replacements = input.replacements;
      if (replacements.length > 0) {
        if (input.defaultsRevision === null) {
          throw new Error("ORGANIZATION_DEFAULTS head revision unknown");
        }
        expectedHeadRevisions[ORGANIZATION_DEFAULTS_HEAD] = input.defaultsRevision;
      }
      const request: CatalogPolicyBulkUpdateRequest = {
        changes,
        reasonText: input.reason.trim(),
        expectedHeadRevisions,
        ...(replacements.length > 0
          ? { defaultReplacements: replacements.map(({ type, optionListId, entry }) => ({ catalogTypeKey: type, defaultOptionId: entry.catalogOptionId, ...(optionListId ? { optionListId } : {}) })) }
          : {}),
      };
      return api.bulkUpdatePolicies(request, keyFor(JSON.stringify(request)));
    },
    onSuccess: async () => {
      const count = pendingCount;
      idempotency.current = null;
      setServerAskedForReplacement(false);
      // Page cursors are bound to the head revision they were issued at: after a save every section starts again at its first page.
      setViews((current) => Object.fromEntries(Object.entries(current).map(([key, v]) => [key, { ...v, cursors: [undefined] }])) as typeof current);
      await Promise.all([
        queryClient.invalidateQueries({ queryKey: ["organization", organization, "catalog-policies"] }),
        // Every picker cache of every feature holds effective options: they must be read again.
        queryClient.invalidateQueries({ queryKey: ["catalog"] }),
        queryClient.invalidateQueries({ queryKey: ["organization", organization, "settings"] }),
      ]);
      // Only now, with the fresh state read, are the saved changes released (the mutation stays pending until here, so no section
      // mistakes them for outdated ones, and the rows never flip back to their old state).
      setStaged(new Map());
      setDropped(new Set());
      setApplied(count);
    },
    onError: (error) => {
      if (idempotency.current) {
        idempotency.current.reusable = isTransientFailure(error);
      }
      if (classifyWriteFailure(error) === "defaultReplacement") {
        setServerAskedForReplacement(true);
      }
      // The server may have moved a head before it refused (a language confirmation is the last, separate step): read again, so a
      // type that changed shows its current state and its now outdated unsaved changes are dropped with a notice.
      void queryClient.invalidateQueries({ queryKey: ["organization", organization, "catalog-policies"] });
    },
  });

  const resetMutation = mutation.reset;
  const discardAll = useCallback(() => {
    setStaged(new Map());
    setDropped(new Set());
    idempotency.current = null;
    setServerAskedForReplacement(false);
    resetMutation();
  }, [resetMutation]);

  const value = useMemo<CatalogueWorkspace>(
    () => ({
      staged,
      pendingCount,
      desired,
      isChanged,
      stage,
      stagedRevision,
      dropStale,
      droppedTypes: dropped,
      discardAll,
      view,
      patchView,
      save: {
        run: (input) => mutation.mutate(input),
        isPending: mutation.isPending,
        error: mutation.error,
        reset: () => {
          idempotency.current = null;
          setServerAskedForReplacement(false);
          resetMutation();
        },
      },
      applied,
      dismissApplied: () => setApplied(null),
      serverAskedForReplacement,
    }),
    [staged, pendingCount, desired, isChanged, stage, stagedRevision, dropStale, dropped, discardAll, view, patchView, mutation.isPending, mutation.error, applied, serverAskedForReplacement],
  );

  return <WorkspaceContext.Provider value={value}>{children}</WorkspaceContext.Provider>;
}

/** The organization defaults head revision and country, read only when something needs them (a default replacement or the first country). */
export function useOrganizationSettings(enabled: boolean) {
  const shared = useApi();
  const organization = useOrganizationKey();
  return useQuery({ queryKey: ["organization", organization, "settings"], queryFn: ({ signal }) => shared.regional.settings(signal).then((r) => r.result), enabled });
}

/** English is every form's translation fallback and cannot be disabled (refused server-side with CATALOG_WOULD_BE_EMPTY). */
export function isLockedEntry(type: CatalogTypeKey, entry: CatalogOptionPolicyResponse): boolean {
  return type === "LANGUAGE" && entry.optionKey === "en" && entry.isOptionEnabled;
}
