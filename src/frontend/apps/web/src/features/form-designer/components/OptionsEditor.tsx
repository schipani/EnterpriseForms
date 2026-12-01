import type { FieldDefinitionResponse } from "@enterpriseforms/api-client";
import { useApi } from "@enterpriseforms/app-runtime";
import type { FieldElement } from "@enterpriseforms/form-renderer";
import { ActionIcons, Badge, Button, Checkbox, StatusMessage, TextInput } from "@enterpriseforms/ui";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useEffect, useMemo, useState } from "react";
import { ErrorPanel } from "../../support";
import { useText } from "../i18n";
import { toKey } from "./AddFieldDialog";

interface OptionRow {
  fieldOptionId: string | null;
  optionKey: string;
  label: string;
  isActive: boolean;
  fromList: boolean;
}

const fromServer = (field: FieldDefinitionResponse): OptionRow[] =>
  [...field.options]
    .sort((a, b) => Number(a.optionSortOrder) - Number(b.optionSortOrder) || a.optionKey.localeCompare(b.optionKey))
    .map((option) => ({ fieldOptionId: option.fieldOptionId, optionKey: option.optionKey, label: option.optionDisplayText, isActive: option.isActive, fromList: option.optionListItemId != null }));

/**
 * Option editor of the Field Properties inspector (Phase C2, priority 1): add, relabel, reorder and deactivate the
 * choices of a dropdown or multi-select, and choose the default selection. Options have permanent ids and keys that
 * are independent of their labels; nothing is ever deleted, so stored selections can never silently lose their option.
 * Option changes are saved to the field catalog explicitly (Save options); the default selection is part of the draft
 * layout like every other presentation setting.
 */
export function OptionsEditor({ formDefinitionId, field, element, canDesign, onElementChange }: { formDefinitionId: string; field: FieldDefinitionResponse; element: FieldElement; canDesign: boolean; onElementChange: (next: FieldElement) => void }) {
  const api = useApi();
  const t = useText();
  const queryClient = useQueryClient();
  const multiple = field.optionSelectionMode === "Multiple";
  const serverRows = useMemo(() => fromServer(field), [field]);
  const signature = JSON.stringify(serverRows);
  const [rows, setRows] = useState<OptionRow[]>(serverRows);
  const [newLabel, setNewLabel] = useState("");
  // Notices are kept as what happened (not as text) so they follow the interface language.
  const [problem, setProblem] = useState(false);
  const [saved, setSaved] = useState<"saved" | "synced" | null>(null);
  useEffect(() => {
    setRows(serverRows);
    // Reset only when the stored data actually changes (signature), not on every render.
  }, [signature]);

  const dirty = JSON.stringify(rows) !== signature;
  const defaults = element.defaultOptionKeys ?? [];
  const invalidate = () => Promise.all([queryClient.invalidateQueries({ queryKey: ["forms", formDefinitionId] }), queryClient.invalidateQueries({ queryKey: ["option-lists"] })]);

  const save = useMutation({
    mutationFn: () =>
      api.forms
        .updateOptions(formDefinitionId, field.fieldDefinitionId, {
          changes: rows.map((row, index) => ({ fieldOptionId: row.fieldOptionId, optionKey: row.optionKey, optionDisplayText: row.label.trim(), optionSortOrder: index, isActive: row.isActive })),
        })
        .then((r) => r.result),
    onSuccess: async () => {
      // A default that was just deactivated can no longer be offered: drop it from the draft so publishing is not refused.
      const inactive = new Set(rows.filter((row) => !row.isActive).map((row) => row.optionKey));
      if (defaults.some((key) => inactive.has(key))) {
        setDefaults(defaults.filter((key) => !inactive.has(key)));
      }
      setSaved("saved");
      await invalidate();
    },
  });
  const sync = useMutation({
    mutationFn: () => api.forms.syncOptions(formDefinitionId, field.fieldDefinitionId).then((r) => r.result),
    onSuccess: async () => {
      setSaved("synced");
      await invalidate();
    },
  });

  function setDefaults(keys: string[]) {
    const next: FieldElement = { ...element };
    if (keys.length > 0) {
      next.defaultOptionKeys = keys;
    } else {
      delete next.defaultOptionKeys;
    }
    onElementChange(next);
  }

  function update(index: number, patch: Partial<OptionRow>) {
    setSaved(null);
    setRows((current) => current.map((row, at) => (at === index ? { ...row, ...patch } : row)));
  }

  function move(index: number, delta: number) {
    setSaved(null);
    setRows((current) => {
      const target = index + delta;
      if (target < 0 || target >= current.length) {
        return current;
      }
      const next = [...current];
      [next[index], next[target]] = [next[target]!, next[index]!];
      return next;
    });
  }

  function add() {
    const label = newLabel.trim();
    const base = toKey(label);
    if (!label || !base) {
      setProblem(true);
      return;
    }
    let key = base;
    for (let suffix = 2; rows.some((row) => row.optionKey === key); suffix++) {
      key = `${base.slice(0, 60)}_${suffix}`;
    }
    setProblem(false);
    setSaved(null);
    setRows((current) => [...current, { fieldOptionId: null, optionKey: key, label, isActive: true, fromList: false }]);
    setNewLabel("");
  }

  const toggleDefault = (key: string, checked: boolean) => {
    if (multiple) {
      setDefaults(checked ? [...defaults, key] : defaults.filter((candidate) => candidate !== key));
    } else {
      setDefaults(checked ? [key] : []);
    }
  };
  const emptyLabel = rows.some((row) => row.label.trim() === "");

  return (
    <section aria-label={t("designer.options.sectionAria", { name: field.fieldDisplayName })} className="flex flex-col gap-3 rounded-control border border-line bg-page p-3">
      <div className="flex flex-wrap items-center gap-2">
        <h3 className="text-sm font-semibold">{t("designer.options.title")}</h3>
        <Badge tone="neutral">{t(multiple ? "designer.options.multiSelect" : "designer.options.chooseOne")}</Badge>
        {field.optionListId ? <Badge tone="neutral">{t("designer.options.sharedList")}</Badge> : null}
      </div>
      <p className="text-xs text-muted">{t("designer.options.intro")}</p>
      {field.optionListId ? (
        <div className="flex flex-wrap items-center gap-2 text-sm">
          <span>{t("designer.options.fromSharedList")}</span>
          {canDesign ? (
            <Button size="sm" variant="secondary" busy={sync.isPending} disabled={dirty} onClick={() => sync.mutate()}>
              {t("designer.options.syncFromList")}
            </Button>
          ) : null}
        </div>
      ) : null}
      {rows.length === 0 ? <p className="text-sm text-muted">{t("designer.options.none")}</p> : null}
      <ol className="flex flex-col gap-2" aria-label={t("designer.options.listAria")}>
        {rows.map((row, index) => (
          <li key={row.optionKey} className="flex flex-col gap-1 rounded-control border border-line bg-surface p-2" data-option-key={row.optionKey}>
            <TextInput label={t("designer.options.labelOf", { number: index + 1 })} value={row.label} maxLength={200} disabled={!canDesign || row.fromList} error={row.label.trim() === "" ? t("designer.options.enterLabel") : undefined} onChange={(event) => update(index, { label: event.target.value.replace(/[<>]/g, "") })} />
            <p className="text-xs text-muted">
              {t("designer.options.key")} <code>{row.optionKey}</code>
              {row.fromList ? t("designer.options.managedByList") : ""}
              {row.fieldOptionId === null ? t("designer.options.notSavedYet") : ""}
            </p>
            <div className="flex flex-wrap items-center gap-x-4 gap-y-1">
              <Checkbox label={t("designer.options.active")} checked={row.isActive} disabled={!canDesign} onCheckedChange={(checked) => update(index, { isActive: checked })} />
              <Checkbox label={t("designer.options.default")} checked={defaults.includes(row.optionKey)} disabled={!canDesign || !row.isActive || row.fieldOptionId === null || dirty} onCheckedChange={(checked) => toggleDefault(row.optionKey, checked)} />
            </div>
            {canDesign ? (
              <div className="flex flex-wrap gap-2" role="group" aria-label={t("designer.options.orderOf", { name: row.label || row.optionKey })}>
                <Button size="sm" variant="secondary" disabled={index === 0} aria-label={t("designer.options.moveEarlierAria", { name: row.label || row.optionKey })} onClick={() => move(index, -1)}>
                  {t("designer.inspector.moveEarlier")}
                </Button>
                <Button size="sm" variant="secondary" disabled={index === rows.length - 1} aria-label={t("designer.options.moveLaterAria", { name: row.label || row.optionKey })} onClick={() => move(index, 1)}>
                  {t("designer.inspector.moveLater")}
                </Button>
              </div>
            ) : null}
          </li>
        ))}
      </ol>
      {canDesign ? (
        <div className="flex flex-col gap-2 border-t border-line pt-3">
          <TextInput label={t("designer.options.newOption")} value={newLabel} maxLength={200} error={problem ? t("designer.options.labelProblem") : undefined} helpText={t("designer.options.newOptionHelp")} actions={<Button variant="secondary" icon={ActionIcons.add} disabled={newLabel.trim() === ""} onClick={add}>{t("designer.options.addOption")}</Button>} onChange={(event) => setNewLabel(event.target.value.replace(/[<>]/g, ""))} onKeyDown={(event) => { if (event.key === "Enter") { event.preventDefault(); add(); } }} />
          <div className="flex flex-wrap gap-2">
            <Button size="sm" busy={save.isPending} disabled={!dirty || emptyLabel} onClick={() => save.mutate()}>
              {t("designer.options.save")}
            </Button>
            <Button size="sm" variant="ghost" disabled={!dirty || save.isPending} onClick={() => { setRows(serverRows); setSaved(null); }}>
              {t("designer.options.discard")}
            </Button>
          </div>
          {dirty ? <p className="text-xs text-muted">{t("designer.options.unsaved")}</p> : null}
        </div>
      ) : null}
      {defaults.length > 0 ? <p className="text-xs text-muted">{t("designer.options.defaultNote")}</p> : null}
      {saved ? (
        <p role="status" className="text-sm">
          {t(saved === "saved" ? "designer.options.saved" : "designer.options.synced")}
        </p>
      ) : null}
      {save.isError ? <ErrorPanel error={save.error} /> : null}
      {sync.isError ? <ErrorPanel error={sync.error} /> : null}
      {rows.length > 0 && rows.every((row) => !row.isActive) ? <StatusMessage tone="warning" title={t("designer.options.noActiveTitle")}>{t("designer.options.noActiveBody")}</StatusMessage> : null}
    </section>
  );
}
