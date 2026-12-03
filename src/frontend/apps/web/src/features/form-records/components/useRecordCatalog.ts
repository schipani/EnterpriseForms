import { useApi } from "@enterpriseforms/app-runtime";
import { dependencyRequests, optionKeysForListItems, valueStatusesOf, type FormLayout, type GroupValueMap, type RendererCatalog, type RendererField, type ValueMap } from "@enterpriseforms/form-renderer";
import { useQueries } from "@tanstack/react-query";
import { useMemo } from "react";
import { CATALOG_STALE_TIME, enabledKeysOf, readListOptions, useActiveOrganizationId, useCatalog } from "../../user-preferences";

type RecordValues = ReadonlyArray<{ fieldKey: string; stringValue: string; formRecordGroupId?: string | null | undefined; availabilityStatus?: string | null | undefined }>;

/**
 * The organization catalogue state of a record view or editor (Phase C14b WP-0 §3.4, §3.6): for every list-bound dropdown the
 * organization's enabled items and list default, for every catalogue-dependent dropdown (layout v3 `optionDependency`) the
 * children of each parent option currently selected (in the record and in every entry), the server's availability statuses of the
 * stored values and the catalogue types the server could not verify. A lookup that fails is ignored (the server alone filters and
 * enforces; nothing is guessed), and nothing here changes a stored value.
 */
export function useRecordCatalog(layout: FormLayout | null | undefined, fields: readonly RendererField[] | undefined, values: ValueMap, groups: GroupValueMap, record?: { values: RecordValues; catalogIntegrityUnverifiedTypes?: readonly string[] | null | undefined } | undefined): { catalog: RendererCatalog | undefined; ready: boolean; enabledLanguages: ReadonlySet<string> | undefined } {
  const api = useApi();
  const organizationId = useActiveOrganizationId() ?? "none";
  const languages = useCatalog("languages");
  const listIds = useMemo(() => [...new Set((fields ?? []).filter((field) => field.fieldDataType === "Option" && field.optionListId).map((field) => field.optionListId!))], [fields]);
  const lists = useQueries({
    queries: listIds.map((optionListId) => ({ queryKey: ["catalog", organizationId, "list-options", optionListId, ""], queryFn: ({ signal }: { signal: AbortSignal }) => readListOptions(api, optionListId, undefined, signal), staleTime: CATALOG_STALE_TIME, retry: false })),
  });
  // A field still empty may be preselected with its list default (new records): its dependent children are looked up for it too.
  const defaultsByKey: ValueMap = {};
  listIds.forEach((optionListId, index) => {
    const defaultId = lists[index]?.data?.defaultOptionId;
    for (const field of (fields ?? []).filter((candidate) => candidate.optionListId === optionListId && !values[candidate.fieldKey])) {
      const key = defaultId ? optionKeysForListItems(field, [defaultId])[0] : undefined;
      if (key) {
        defaultsByKey[field.fieldKey] = key;
      }
    }
  });
  const lookupValues = JSON.stringify(defaultsByKey) === "{}" ? values : { ...values, ...defaultsByKey };
  // Dependent lookups are keyed by the policy revision the list read reported (design §8): a policy change refetches them.
  const listRevision = (optionListId: string) => {
    const index = listIds.indexOf(optionListId);
    return index < 0 ? null : (lists[index]?.data?.policyRevision ?? null);
  };
  const requests = useMemo(() => (layout && fields ? dependencyRequests(layout, fields, lookupValues, groups) : []), [layout, fields, lookupValues, groups]);
  const children = useQueries({
    queries: requests.map((request) => ({ queryKey: ["catalog", organizationId, "list-options", request.childOptionListId, request.parentOptionListItemId, listRevision(request.childOptionListId)], queryFn: ({ signal }: { signal: AbortSignal }) => readListOptions(api, request.childOptionListId, request.parentOptionListItemId, signal), staleTime: CATALOG_STALE_TIME, retry: false })),
  });
  const listsSettled = lists.every((query) => !query.isPending);
  // The query result arrays are recreated on each render; this signature of their states keeps the catalogue stable between changes.
  const signature = JSON.stringify([listIds, lists.map((query) => `${query.status}:${query.dataUpdatedAt}`), requests.map((request) => `${request.childFieldDefinitionId}|${request.parentOptionKey}`), children.map((query) => `${query.status}:${query.dataUpdatedAt}`)]);
  const catalog = useMemo<RendererCatalog | undefined>(() => {
    if (!fields) {
      return undefined;
    }
    const disabledOptionKeys: Record<string, string[]> = {};
    const organizationDefaults: Record<string, string> = {};
    listIds.forEach((optionListId, index) => {
      const data = lists[index]?.data;
      if (!data) {
        return;
      }
      const enabled = new Set(data.effectiveOptions.filter((option) => !option.availabilityStatus || option.availabilityStatus === "Available").map((option) => option.id));
      for (const field of fields.filter((candidate) => candidate.optionListId === optionListId)) {
        disabledOptionKeys[field.fieldDefinitionId] = field.options.filter((option) => option.optionListItemId && !enabled.has(option.optionListItemId)).map((option) => option.optionKey);
        const defaultKey = data.defaultOptionId ? optionKeysForListItems(field, [data.defaultOptionId])[0] : undefined;
        if (defaultKey) {
          organizationDefaults[field.fieldDefinitionId] = defaultKey;
        }
      }
    });
    const dependentChoices: Record<string, Record<string, string[]>> = {};
    const pendingParentKeys: Record<string, string[]> = {};
    const failedChildren = new Set<string>();
    requests.forEach((request, index) => {
      const query = children[index];
      const child = fields.find((field) => field.fieldDefinitionId === request.childFieldDefinitionId);
      if (!query || !child) {
        return;
      }
      if (query.isError) {
        failedChildren.add(request.childFieldDefinitionId);
      } else if (query.data) {
        (dependentChoices[request.childFieldDefinitionId] ??= {})[request.parentOptionKey] = optionKeysForListItems(child, query.data.effectiveOptions.map((option) => option.id));
      } else {
        (pendingParentKeys[request.childFieldDefinitionId] ??= []).push(request.parentOptionKey);
      }
    });
    for (const childId of failedChildren) {
      delete dependentChoices[childId];
      delete pendingParentKeys[childId];
    }
    return {
      disabledOptionKeys,
      organizationDefaults,
      dependentChoices,
      pendingParentKeys,
      valueStatuses: record ? valueStatusesOf(record.values) : {},
      integrityUnverifiedTypes: record?.catalogIntegrityUnverifiedTypes ?? [],
    };
    // `signature` stands for the query states read above (lists, requests and children).
  }, [fields, record, signature]);
  return { catalog, ready: listsSettled, enabledLanguages: enabledKeysOf(languages.data) };
}
