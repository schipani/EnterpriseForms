import type { OptionListResponse } from "@enterpriseforms/api-client";
import { useApi } from "@enterpriseforms/app-runtime";
import { globalListText } from "@enterpriseforms/i18n";
import { ActionIcons, Badge, Button, Checkbox, Dialog, LoadingBlock, Select, TextArea, TextInput } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";
import { toKey } from "./AddFieldDialog";

/** Built-in (global) lists are named from the catalogue by their stable key; organization lists are user content and shown as saved. */
const listName = (list: OptionListResponse) => globalListText(list.globalListKey, "name", list.optionListName);
const listDescription = (list: OptionListResponse) => globalListText(list.globalListKey, "description", list.optionListDescription);

interface ItemRow {
  optionListItemId: string | null;
  optionKey: string;
  label: string;
  isActive: boolean;
}

const rowsOf = (list: OptionListResponse): ItemRow[] =>
  [...list.items].sort((a, b) => Number(a.optionSortOrder) - Number(b.optionSortOrder)).map((item) => ({ optionListItemId: item.optionListItemId, optionKey: item.optionKey, label: item.optionDisplayText, isActive: item.isActive }));

/**
 * Shared option lists (Phase C2): reusable sets of dropdown choices. A list is copied into a field when the field is
 * created from it, so editing a list never changes a published form or a stored record; each field pulls list changes in
 * with “Sync from list”. Keys are permanent and items are deactivated, never deleted.
 */
export function OptionListsDialog({ open, onOpenChange, canDesign }: { open: boolean; onOpenChange: (open: boolean) => void; canDesign: boolean }) {
  const api = useApi();
  const t = useText();
  const queryClient = useQueryClient();
  const lists = useQuery({ queryKey: ["option-lists"], queryFn: () => api.optionLists.list().then((r) => r.result), enabled: open });
  const [selectedId, setSelectedId] = useState<string>("");
  const selected = lists.data?.find((list) => list.optionListId === selectedId);
  // Phase C14b (OD-C14b-2): built-in global lists (countries, subdivisions, …) are seeded reference data: designers bind them but
  // never edit them; the organization can only narrow their availability.
  const canEditSelected = canDesign && selected?.listScopeName !== "Global";
  const [name, setName] = useState("");
  const [description, setDescription] = useState("");
  const [rows, setRows] = useState<ItemRow[]>([]);
  const [newLabel, setNewLabel] = useState("");
  const [creating, setCreating] = useState(false);
  const [createName, setCreateName] = useState("");
  const [createItems, setCreateItems] = useState("");
  const signature = selected ? `${selected.optionListId}:${selected.optionListRevision}` : "";
  useEffect(() => {
    if (selected) {
      setName(listName(selected));
      setDescription(listDescription(selected));
      setRows(rowsOf(selected));
    }
    // Reset only when the stored data actually changes (signature), not on every render.
  }, [signature]);

  const refresh = () => queryClient.invalidateQueries({ queryKey: ["option-lists"] });
  const create = useMutation({
    mutationFn: () =>
      api.optionLists
        .create({ optionListName: createName.trim(), optionListDescription: null, items: createItems.split("\n").map((line) => line.trim()).filter(Boolean).map((line) => ({ optionKey: toKey(line), optionDisplayText: line })) })
        .then((r) => r.result),
    onSuccess: async (list) => {
      setCreating(false);
      setCreateName("");
      setCreateItems("");
      await refresh();
      setSelectedId(list.optionListId);
    },
  });
  const save = useMutation({
    mutationFn: () =>
      api.optionLists
        .update(selected!.optionListId, {
          expectedOptionListRevision: Number(selected!.optionListRevision),
          optionListName: name.trim(),
          optionListDescription: description.trim(),
          changes: rows.map((row, index) => ({ optionListItemId: row.optionListItemId, optionKey: row.optionKey, optionDisplayText: row.label.trim(), optionSortOrder: index, isActive: row.isActive })),
        })
        .then((r) => r.result),
    onSuccess: refresh,
  });

  const dirty = selected ? name !== listName(selected) || description !== listDescription(selected) || JSON.stringify(rows) !== JSON.stringify(rowsOf(selected)) : false;
  const move = (index: number, delta: number) =>
    setRows((current) => {
      const target = index + delta;
      if (target < 0 || target >= current.length) {
        return current;
      }
      const next = [...current];
      [next[index], next[target]] = [next[target]!, next[index]!];
      return next;
    });
  const addItem = () => {
    const base = toKey(newLabel);
    if (!newLabel.trim() || !base) {
      return;
    }
    let key = base;
    for (let suffix = 2; rows.some((row) => row.optionKey === key); suffix++) {
      key = `${base.slice(0, 60)}_${suffix}`;
    }
    setRows((current) => [...current, { optionListItemId: null, optionKey: key, label: newLabel.trim(), isActive: true }]);
    setNewLabel("");
  };

  return (
    <Dialog
      open={open}
      onOpenChange={onOpenChange}
      title={t("designer.optionLists.title")}
      description={t("designer.optionLists.description")}
      footer={
        <Button variant="secondary" onClick={() => onOpenChange(false)}>
          {t("designer.optionLists.close")}
        </Button>
      }
    >
      {lists.isPending ? <LoadingBlock label={t("designer.optionLists.loading")} /> : null}
      {lists.isError ? <ErrorPanel error={lists.error} onRetry={() => void lists.refetch()} /> : null}
      {lists.data ? (
        <div className="flex flex-col gap-4">
          <div>
            <div>
              <Select actions={canDesign ? <Button variant="secondary" icon={ActionIcons.add} onClick={() => { setCreating(true); setSelectedId(""); }}>{t("designer.optionLists.newList")}</Button> : undefined} label={t("designer.optionLists.optionList")} value={selectedId || undefined} placeholder={t(lists.data.length === 0 ? "designer.optionLists.noLists" : "designer.optionLists.chooseList")} options={lists.data.map((list) => { const active = String(list.items.filter((item) => item.isActive).length); return { value: list.optionListId, label: list.boundFieldCount ? t("designer.optionLists.choiceUsed", { name: listName(list), active, count: Number(list.boundFieldCount) }) : t("designer.optionLists.choiceActive", { name: listName(list), active }) }; })} onValueChange={(value) => { setCreating(false); setSelectedId(value); }} />
            </div>
          </div>

          {creating ? (
            <section aria-label={t("designer.optionLists.newListAria")} className="flex flex-col gap-2 rounded-control border border-line bg-page p-3">
              <TextInput label={t("designer.optionLists.listName")} value={createName} required maxLength={200} onChange={(event) => setCreateName(event.target.value.replace(/[<>]/g, ""))} />
              <TextArea label={t("designer.optionLists.options")} value={createItems} rows={5} helpText={t("designer.optionLists.optionsHelp")} onChange={(event) => setCreateItems(event.target.value.replace(/[<>]/g, ""))} />
              <div className="flex gap-2">
                <Button busy={create.isPending} disabled={createName.trim() === "" || createItems.trim() === ""} onClick={() => create.mutate()}>
                  {t("designer.optionLists.create")}
                </Button>
                <Button variant="secondary" onClick={() => setCreating(false)}>
                  {t("designer.optionLists.cancel")}
                </Button>
              </div>
              {create.isError ? <ErrorPanel error={create.error} /> : null}
            </section>
          ) : null}

          {selected ? (
            <section aria-label={t("designer.optionLists.editAria", { name: listName(selected) })} className="flex flex-col gap-3 rounded-control border border-line bg-page p-3">
              <div className="flex flex-wrap items-center gap-2">
                <Badge tone="neutral">{t("designer.optionLists.revision", { revision: String(selected.optionListRevision) })}</Badge>
                {selected.listScopeName === "Global" ? <Badge tone="info">{t("designer.optionLists.globalList")}</Badge> : null}
                {selected.isListEnabled === false ? <Badge tone="warning">{t("designer.optionLists.disabledList")}</Badge> : null}
                <span className="text-xs text-muted">{t("designer.optionLists.keepCopy")}</span>
              </div>
              <TextInput label={t("designer.optionLists.listName")} value={name} maxLength={200} disabled={!canEditSelected} onChange={(event) => setName(event.target.value.replace(/[<>]/g, ""))} />
              <TextArea label={t("designer.optionLists.listDescription")} value={description} rows={2} maxLength={1000} disabled={!canEditSelected} onChange={(event) => setDescription(event.target.value.replace(/[<>]/g, ""))} />
              <ol className="flex flex-col gap-2" aria-label={t("designer.optionLists.itemsAria")}>
                {rows.map((row, index) => (
                  <li key={row.optionKey} className="flex flex-col gap-1 rounded-control border border-line bg-surface p-2">
                    <TextInput label={t("designer.optionLists.labelOf", { number: index + 1 })} value={row.label} maxLength={200} disabled={!canEditSelected} onChange={(event) => setRows((current) => current.map((candidate, at) => (at === index ? { ...candidate, label: event.target.value.replace(/[<>]/g, "") } : candidate)))} />
                    <p className="text-xs text-muted">
                      {t("designer.options.key")} <code>{row.optionKey}</code>
                      {row.optionListItemId === null ? t("designer.optionLists.notSavedYet") : ""}
                    </p>
                    <div className="flex flex-wrap items-center gap-3">
                      <Checkbox label={t("designer.optionLists.active")} checked={row.isActive} disabled={!canEditSelected} onCheckedChange={(checked) => setRows((current) => current.map((candidate, at) => (at === index ? { ...candidate, isActive: checked } : candidate)))} />
                      {canEditSelected ? (
                        <>
                          <Button size="sm" variant="secondary" disabled={index === 0} aria-label={t("designer.options.moveEarlierAria", { name: row.label })} onClick={() => move(index, -1)}>
                            {t("designer.inspector.moveEarlier")}
                          </Button>
                          <Button size="sm" variant="secondary" disabled={index === rows.length - 1} aria-label={t("designer.options.moveLaterAria", { name: row.label })} onClick={() => move(index, 1)}>
                            {t("designer.inspector.moveLater")}
                          </Button>
                        </>
                      ) : null}
                    </div>
                  </li>
                ))}
              </ol>
              {canEditSelected ? (
                <>
                  <TextInput label={t("designer.optionLists.newItem")} value={newLabel} maxLength={200} actions={<Button variant="secondary" icon={ActionIcons.add} disabled={newLabel.trim() === ""} onClick={addItem}>{t("designer.optionLists.addItem")}</Button>} onChange={(event) => setNewLabel(event.target.value.replace(/[<>]/g, ""))} onKeyDown={(event) => { if (event.key === "Enter") { event.preventDefault(); addItem(); } }} />
                  <div className="flex flex-wrap gap-2">
                    <Button size="sm" busy={save.isPending} disabled={!dirty || name.trim() === "" || rows.some((row) => row.label.trim() === "")} onClick={() => save.mutate()}>
                      {t("designer.optionLists.save")}
                    </Button>
                  </div>
                </>
              ) : null}
              {save.isError ? <ErrorPanel error={save.error} /> : null}
            </section>
          ) : null}
        </div>
      ) : null}
    </Dialog>
  );
}
