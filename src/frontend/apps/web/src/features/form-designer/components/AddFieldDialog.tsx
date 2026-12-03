import type { AddFieldDefinitionRequest, OrganizationSecurityPolicyResponse } from "@enterpriseforms/api-client";
import { useApi } from "@enterpriseforms/app-runtime";
import { useQuery } from "@tanstack/react-query";
import { useEffect } from "react";
import { FieldSecuritySection, defaultClassification, resolveEncryption } from "./FieldSecuritySection";
import { FIELD_DATA_TYPES } from "@enterpriseforms/form-renderer";
import { Button, Dialog, Select, TextArea, TextInput } from "@enterpriseforms/ui";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { globalListText, type MessagePlaceholders } from "@enterpriseforms/i18n";
import { useText, type DesignerPageText, type DesignerPageTextKey } from "../i18n";
import type { en } from "../i18n/en";

const KEY = /^[a-z][a-z0-9_]{0,63}$/;

/** User-facing field types. A dropdown is stored as the permanent "Option" storage type; the user picks single or multi select here. */
const DROPDOWN_SINGLE = "DropdownSingle";
const DROPDOWN_MULTI = "DropdownMulti";

/** A catalog key whose message has no parameters (the label of a code). */
export type PlainTextKey = { [K in DesignerPageTextKey]: [MessagePlaceholders<(typeof en)[K]>] extends [never] ? K : never }[DesignerPageTextKey];

/**
 * The label of a stable code shown to people (a status, kind or type code): the catalog message mapped to the code, or the raw
 * code itself for a code this client does not know. Codes stay identifiers; the label is never used to classify anything.
 */
export function codeLabel(t: DesignerPageText, keys: Readonly<Record<string, PlainTextKey>>, code: string): string {
  const key = Object.prototype.hasOwnProperty.call(keys, code) ? keys[code] : undefined;
  return key ? t(key) : code;
}

/** Catalog keys of the storage-type labels, keyed by the stable `FieldDataType` code. */
const DATA_TYPE_LABEL_KEY: Readonly<Record<string, PlainTextKey>> = {
  String: "designer.fields.dataType.String",
  Integer: "designer.fields.dataType.Integer",
  Decimal: "designer.fields.dataType.Decimal",
  Date: "designer.fields.dataType.Date",
  DateTime: "designer.fields.dataType.DateTime",
  Guid: "designer.fields.dataType.Guid",
  Boolean: "designer.fields.dataType.Boolean",
  Option: "designer.fields.dataType.Option",
  File: "designer.fields.dataType.File",
};

/**
 * The user-facing label of a field's storage type (Phase C14): a dropdown (stored as `Option`) shows its selection mode, any
 * other type its catalog label — or the raw code for a type this client does not know. Never used as an identifier.
 */
export function fieldTypeLabel(t: DesignerPageText, dataType: string, optionSelectionMode?: string | null): string {
  if (dataType === "Option") {
    return t(optionSelectionMode === "Multiple" ? "designer.fields.dropdownMulti" : "designer.fields.dropdownSingle");
  }
  return codeLabel(t, DATA_TYPE_LABEL_KEY, dataType);
}

function typeChoices(t: DesignerPageText): Array<{ value: string; label: string }> {
  return [
    ...FIELD_DATA_TYPES.filter((type) => type !== "Option").map((type) => ({ value: type, label: fieldTypeLabel(t, type) })),
    { value: DROPDOWN_SINGLE, label: t("designer.fields.dropdownSingle") },
    { value: DROPDOWN_MULTI, label: t("designer.fields.dropdownMulti") },
  ];
}

export function toKey(text: string): string {
  return text
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, "_")
    .replace(/^_+|_+$/g, "")
    .replace(/^[^a-z]+/, "")
    .slice(0, 64);
}

/**
 * Adds a stable field identity (storage type is immutable after creation). Option fields need at least one option.
 * `kind="documents"` adds a File field — the identity behind a document collection; its upload limits are set on the
 * `documentCollection` element on the Design canvas (immutable per published version).
 */
export function AddFieldDialog({ open, onOpenChange, onSubmit, pending, error, kind = "field", group }: { open: boolean; onOpenChange: (open: boolean) => void; onSubmit: (request: AddFieldDefinitionRequest) => void; pending: boolean; error: unknown; kind?: "field" | "documents"; group?: { groupDefinitionId: string; sectionTitle: string } | undefined }) {
  const t = useText();
  // A field created for a section that allows multiple entries belongs to that group for life (one value per entry).
  const documents = kind === "documents" && !group;
  const [displayName, setDisplayName] = useState("");
  const [key, setKey] = useState("");
  const [keyTouched, setKeyTouched] = useState(false);
  const [typeChoice, setTypeChoice] = useState<string>(documents ? "File" : "String");
  const isDropdown = typeChoice === DROPDOWN_SINGLE || typeChoice === DROPDOWN_MULTI;
  const dataType = isDropdown ? "Option" : typeChoice;
  const setDataType = setTypeChoice;
  const [description, setDescription] = useState("");
  const api = useApi();
  const policyQuery = useQuery({ queryKey: ["organization", "security-policy"], queryFn: () => api.organization.securityPolicy().then((r) => r.result), enabled: open });
  const policy: OrganizationSecurityPolicyResponse | undefined = policyQuery.data;
  const [classification, setClassification] = useState<string>(defaultClassification(documents ? "File" : "String"));
  const [encryptChoice, setEncryptChoice] = useState<boolean>(true);
  // Changing the storage type re-applies the secure defaults (free text and documents are Confidential + encrypted).
  useEffect(() => {
    setClassification(defaultClassification(dataType));
    setEncryptChoice(dataType === "String" || dataType === "File");
  }, [dataType]);
  const security = resolveEncryption(dataType, classification, encryptChoice, policy);
  const [optionsText, setOptionsText] = useState("");
  // Dropdown choices: either entered here or copied from an existing shared list.
  const selectionMode = typeChoice === DROPDOWN_MULTI ? "Multiple" : "Single";
  const [useList, setUseList] = useState(false);
  const [optionListId, setOptionListId] = useState<string>("");
  const listsQuery = useQuery({ queryKey: ["option-lists"], queryFn: () => api.optionLists.list().then((r) => r.result), enabled: open && dataType === "Option" });
  const lists = (listsQuery.data ?? []).filter((list) => list.lifecycleStatus === "Active" && list.items.some((item) => item.isActive));
  const effectiveKey = keyTouched ? key : toKey(displayName);
  const options = optionsText
    .split("\n")
    .map((line) => line.trim())
    .filter(Boolean)
    .map((line) => ({ optionKey: toKey(line), optionDisplayText: line }));
  // Phase C14b (m11): a list the organization disabled cannot be newly bound (the server refuses with LIST_DISABLED_BY_ORGANIZATION);
  // it is shown, marked and not selectable (`OptionListResponse.isListEnabled`).
  const chosenDisabled = lists.some((list) => list.optionListId === optionListId && listDisabled(list));
  const valid = !chosenDisabled && KEY.test(effectiveKey) && displayName.trim().length > 0 && (dataType !== "Option" || (useList ? optionListId !== "" : options.length > 0)) && security.allowed;
  return (
    <Dialog
      open={open}
      onOpenChange={onOpenChange}
      title={documents ? t("designer.addField.titleDocuments") : t("designer.addField.titleField")}
      description={documents ? t("designer.addField.descriptionDocuments") : t("designer.addField.descriptionField")}
      locked={pending}
      footer={
        <>
          <Button variant="secondary" onClick={() => onOpenChange(false)} disabled={pending}>
            {t("designer.addField.cancel")}
          </Button>
          <Button busy={pending} disabled={!valid} onClick={() => onSubmit({ fieldKey: effectiveKey, fieldDisplayName: displayName.trim(), fieldDescription: description.trim(), fieldDataType: documents ? "File" : dataType, options: dataType === "Option" && !useList ? options : null, fieldClassification: classification, fieldProtectionMode: security.protectionMode, ...(dataType === "Option" ? { optionSelectionMode: selectionMode, ...(useList && optionListId ? { optionListId } : {}) } : {}), ...(group ? { groupDefinitionId: group.groupDefinitionId } : {}) })}>
            {documents ? t("designer.addField.titleDocuments") : t("designer.addField.titleField")}
          </Button>
        </>
      }
    >
      {group ? <p className="rounded-control border border-line bg-page p-2 text-sm">{t("designer.addField.groupNote", { section: group.sectionTitle })}</p> : null}
      <TextInput label={t("designer.addField.displayName")} value={displayName} required maxLength={200} onChange={(event) => setDisplayName(event.target.value)} />
      <TextInput label={t("designer.addField.fieldKey")} value={effectiveKey} required helpText={t("designer.addField.fieldKeyHelp")} error={effectiveKey && !KEY.test(effectiveKey) ? t("designer.addField.fieldKeyError") : undefined} onChange={(event) => { setKeyTouched(true); setKey(event.target.value); }} />
      {documents ? (
        <TextInput label={t("designer.addField.storageType")} value={fieldTypeLabel(t, "File")} readOnly helpText={t("designer.addField.storageTypeDocumentsHelp")} />
      ) : (
        <Select label={t("designer.addField.storageType")} value={typeChoice} required options={group ? typeChoices(t).filter((choice) => choice.value !== "File") : typeChoices(t)} onValueChange={setDataType} />
      )}
      <TextArea label={t("designer.addField.description")} value={description} maxLength={1000} rows={2} onChange={(event) => setDescription(event.target.value)} />
      {isDropdown ? (
        <>
          <p className="text-sm text-muted">{selectionMode === "Multiple" ? t("designer.addField.selectionMultiple") : t("designer.addField.selectionSingle")}</p>
          <Select
            label={t("designer.addField.choices")}
            value={useList ? "list" : "own"}
            options={[
              { value: "own", label: t("designer.addField.choicesOwn") },
              { value: "list", label: t("designer.addField.choicesList") },
            ]}
            onValueChange={(value) => setUseList(value === "list")}
          />
          {useList ? (
            <Select
              label={t("designer.addField.existingList")}
              value={optionListId || undefined}
              required
              placeholder={lists.length === 0 ? t("designer.addField.noLists") : t("designer.addField.chooseList")}
              disabled={lists.length === 0}
              options={lists.map((list) => (listDisabled(list) ? { value: list.optionListId, label: t("designer.addField.listDisabled", { name: globalListText(list.globalListKey, "name", list.optionListName) }), disabled: true } : { value: list.optionListId, label: t("designer.addField.listChoice", { name: globalListText(list.globalListKey, "name", list.optionListName), count: list.items.filter((item) => item.isActive).length }) }))}
              onValueChange={setOptionListId}
              helpText={lists.some(listDisabled) ? `${t("designer.addField.listHelp")} ${t("designer.addField.listDisabledHelp")}` : t("designer.addField.listHelp")}
            />
          ) : (
            <TextArea label={t("designer.addField.options")} value={optionsText} required helpText={t("designer.addField.optionsHelp")} onChange={(event) => setOptionsText(event.target.value)} />
          )}
        </>
      ) : null}
      <FieldSecuritySection dataType={documents ? "File" : dataType} classification={classification} encryptChoice={encryptChoice} policy={policy} policyPending={policyQuery.isPending} onClassificationChange={setClassification} onEncryptChoiceChange={setEncryptChoice} />
      {error ? <ErrorPanel error={error} /> : null}
    </Dialog>
  );
}

/** Whether the organization disabled a list for new bindings (Phase C14b, OD-C14b-2/m11). */
function listDisabled(list: { isListEnabled?: boolean | null | undefined }): boolean {
  return list.isListEnabled === false;
}
