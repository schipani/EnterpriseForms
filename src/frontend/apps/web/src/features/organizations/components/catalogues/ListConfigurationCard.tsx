import { useApi } from "@enterpriseforms/app-runtime";
import { globalListText } from "@enterpriseforms/i18n";
import { ActionIcons, Badge, Button, Card, CatalogOptionPicker, Checkbox, EmptyState, LoadingBlock, StatusMessage, TextArea, useFormatter } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useId, useRef, useState } from "react";
import { ErrorPanel } from "../../../support";
import { readListOptions } from "../../../user-preferences";
import { useText } from "../../i18n";
import { newIdempotencyKey, useCatalogueApi, type CatalogListResponse } from "../../api/catalogueApi";
import { CatalogWriteProblem } from "./CatalogWriteProblem";
import { useCatalogLists } from "./CatalogueCards";
import { isTransientFailure, useOrganizationKey } from "./catalogText";

const NO_DEFAULT = "none";

/** Built-in lists are named from the catalogue by their stable key; an organization's own list names are user content, shown as saved. */
const listDisplayName = (list: CatalogListResponse) => globalListText(list.globalListKey, "name", list.optionListName);

/**
 * Organization list configuration (PG-044, WP-0 §3.2): for every list the OrganizationOwner governs, whether it is available for new
 * form fields (`is_list_enabled`; disabling never erases item policies and never changes fields already bound) and the organization's
 * default item. One Authority-anchored command per list (`PUT /organization/list-configurations`): If-Match on the ORGANIZATION_DEFAULTS
 * head, the LIST_OPTION head in `expectedHeadRevisions`, an Idempotency-Key and an optional, audited reason.
 */
export function ListConfigurationCard() {
  const t = useText();
  const formatter = useFormatter();
  const headingId = useId();
  const lists = useCatalogLists();
  const [editing, setEditing] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);
  const savedRef = useRef<HTMLDivElement>(null);
  const changeButtons = useRef(new Map<string, HTMLButtonElement>());
  const [focusTarget, setFocusTarget] = useState<string | null>(null);

  useEffect(() => {
    if (focusTarget === "saved") {
      savedRef.current?.focus();
    } else if (focusTarget) {
      changeButtons.current.get(focusTarget)?.focus();
    }
    if (focusTarget) {
      setFocusTarget(null);
    }
  }, [focusTarget]);

  return (
    <Card
      title={<span id={headingId}>{t("organizations.catalogs.listConfig.title")}</span>}
      aria-labelledby={headingId}
      actions={
        <Button size="sm" variant="ghost" icon={ActionIcons.refresh} busy={lists.isFetching} aria-label={t("organizations.catalogs.card.refresh", { title: t("organizations.catalogs.listConfig.title") })} onClick={() => void lists.refetch()}>
          {t("organizations.catalogs.card.refreshShort")}
        </Button>
      }
    >
      <div className="flex min-w-0 flex-col gap-4" data-testid="list-configuration-card">
        <p className="m-0 text-sm text-muted">{t("organizations.catalogs.listConfig.description")}</p>
        {saved ? (
          <div ref={savedRef} tabIndex={-1} className="outline-none" data-testid="list-configuration-saved">
            <StatusMessage tone="success" title={t("organizations.catalogs.listConfig.saved")} />
          </div>
        ) : null}
        {lists.isPending ? (
          <LoadingBlock label={t("organizations.catalogs.filter.listsLoading")} />
        ) : lists.isError ? (
          <ErrorPanel error={lists.error} onRetry={() => void lists.refetch()} />
        ) : lists.data.lists.length === 0 ? (
          <EmptyState title={t("organizations.catalogs.filter.noLists")} />
        ) : (
          <ul className="m-0 flex list-none flex-col divide-y divide-border p-0" aria-label={t("organizations.catalogs.listConfig.listLabel")}>
            {lists.data.lists.map((list) => (
              <li key={list.optionListId} className="flex flex-col gap-2 py-2" data-testid="list-configuration">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div className="flex min-w-0 flex-wrap items-center gap-2">
                    <span className="font-medium">{listDisplayName(list)}</span>
                    <Badge tone="neutral">{list.listScope === "Global" ? t("organizations.catalogs.listConfig.builtIn") : t("organizations.catalogs.listConfig.organization")}</Badge>
                    <Badge tone={list.isListEnabled ? "success" : "warning"}>{list.isListEnabled ? t("organizations.catalogs.listConfig.enabled") : t("organizations.catalogs.listConfig.disabled")}</Badge>
                    <span className="text-sm text-muted">{t("organizations.catalogs.listConfig.counts", { items: formatter.number(Number(list.itemCount)), fields: formatter.number(Number(list.boundFieldCount)) })}</span>
                  </div>
                  {editing === list.optionListId ? null : (
                    <Button
                      size="sm"
                      variant="secondary"
                      icon={ActionIcons.configure}
                      ref={(el) => void (el ? changeButtons.current.set(list.optionListId, el) : changeButtons.current.delete(list.optionListId))}
                      aria-label={t("organizations.catalogs.listConfig.changeNamed", { list: listDisplayName(list) })}
                      onClick={() => {
                        setSaved(false);
                        setEditing(list.optionListId);
                      }}
                    >
                      {t("organizations.catalogs.listConfig.change")}
                    </Button>
                  )}
                </div>
                {editing === list.optionListId ? (
                  <ListConfigurationEditor
                    list={list}
                    headRevision={Number(lists.data.policyRevision)}
                    listOptionRevision={Number(lists.data.listOptionPolicyRevision)}
                    onDone={(outcome) => {
                      setEditing(null);
                      if (outcome === "saved") {
                        setSaved(true);
                        setFocusTarget("saved");
                      } else {
                        setFocusTarget(list.optionListId);
                      }
                    }}
                  />
                ) : null}
              </li>
            ))}
          </ul>
        )}
      </div>
    </Card>
  );
}

function ListConfigurationEditor({ list, headRevision, listOptionRevision, onDone }: { list: CatalogListResponse; headRevision: number; listOptionRevision: number; onDone: (outcome: "saved" | "cancelled") => void }) {
  const t = useText();
  const api = useCatalogueApi();
  const sharedApi = useApi();
  const organization = useOrganizationKey();
  const queryClient = useQueryClient();
  const [enabled, setEnabled] = useState(list.isListEnabled);
  const [defaultItem, setDefaultItem] = useState<string>(list.defaultOptionListItemId ?? NO_DEFAULT);
  const [reason, setReason] = useState("");
  const idempotency = useRef<{ payload: string; key: string; reusable: boolean } | null>(null);
  // Every enabled item of the list (all pages, shared client), keyed by organization and the LIST_OPTION head revision.
  const items = useQuery({
    queryKey: ["catalog", "list-items", organization, list.optionListId, "enabled", listOptionRevision],
    queryFn: ({ signal }) => readListOptions(sharedApi, list.optionListId, undefined, signal),
  });

  const save = useMutation({
    mutationFn: () => {
      const request = {
        optionListId: list.optionListId,
        isListEnabled: enabled,
        defaultOptionListItemId: defaultItem === NO_DEFAULT ? null : defaultItem,
        ...(reason.trim() ? { reasonText: reason.trim() } : {}),
        expectedHeadRevisions: { LIST_OPTION: listOptionRevision },
      };
      const payload = JSON.stringify([headRevision, request]);
      const previous = idempotency.current;
      const key = previous && previous.payload === payload && previous.reusable ? previous.key : newIdempotencyKey();
      idempotency.current = { payload, key, reusable: false };
      return api.updateListConfiguration(request, headRevision, key);
    },
    onSuccess: async () => {
      idempotency.current = null;
      await Promise.all([queryClient.invalidateQueries({ queryKey: ["organization", organization, "catalog-lists"] }), queryClient.invalidateQueries({ queryKey: ["catalog"] })]);
      onDone("saved");
    },
    onError: (error) => {
      if (idempotency.current) {
        idempotency.current.reusable = isTransientFailure(error);
      }
    },
  });

  const options = [{ value: NO_DEFAULT, label: t("organizations.catalogs.listConfig.noDefault") }, ...(items.data?.effectiveOptions ?? []).map((o) => ({ value: o.id, label: o.label, textValue: o.label, isDefault: o.isDefault }))];

  return (
    <div className="flex flex-col gap-3 rounded-control border border-border p-3" data-testid="list-configuration-editor">
      <Checkbox label={t("organizations.catalogs.listConfig.enabledLabel")} helpText={t("organizations.catalogs.listConfig.enabledHelp")} checked={enabled} onCheckedChange={setEnabled} />
      {items.isError ? <ErrorPanel error={items.error} onRetry={() => void items.refetch()} /> : null}
      <CatalogOptionPicker
        label={t("organizations.catalogs.listConfig.default", { list: listDisplayName(list) })}
        value={defaultItem}
        onValueChange={setDefaultItem}
        options={options}
        historical={{ label: t("organizations.catalogs.listConfig.currentDefault"), status: "DisabledByOrganization" }}
        disabled={items.isPending}
        helpText={t("organizations.catalogs.listConfig.defaultHelp")}
      />
      <TextArea label={t("organizations.regional.reason")} helpText={t("organizations.catalogs.review.reasonHelp")} rows={2} maxLength={500} value={reason} onChange={(event) => setReason(event.target.value)} />
      {save.isError ? (
        <CatalogWriteProblem
          error={save.error}
          onReload={() => {
            save.reset();
            void queryClient.invalidateQueries({ queryKey: ["organization", organization, "catalog-lists"] });
            onDone("cancelled");
          }}
          onRetry={() => save.mutate()}
        />
      ) : null}
      <div className="flex flex-wrap gap-2">
        <Button busy={save.isPending} icon={ActionIcons.save} onClick={() => save.mutate()}>
          {t("organizations.catalogs.listConfig.save")}
        </Button>
        <Button variant="secondary" onClick={() => onDone("cancelled")}>
          {t("organizations.common.cancel")}
        </Button>
      </div>
    </div>
  );
}
