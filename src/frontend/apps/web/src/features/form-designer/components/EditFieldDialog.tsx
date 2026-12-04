import type { FieldDefinitionResponse, StrengthenFieldProtectionRequest } from "@enterpriseforms/api-client";
import { CurrentProtectionSection } from "./FieldSecuritySection";
import { FieldConceptSection } from "../fieldConcepts/FieldConceptSection";
import { FieldLifecycleSection } from "../lifecycle/FieldLifecycleSection";
import { applyEditValues, toEditValues, validateEditValues, type FieldEditValues, type FieldEditErrors, type FieldLocation } from "@enterpriseforms/form-designer";
import type { LayoutElement } from "@enterpriseforms/form-renderer";
import { Button, Checkbox, Dialog, StatusMessage, Tabs, TextArea, TextInput, type TabItem } from "@enterpriseforms/ui";
import { useState } from "react";
import { ErrorPanel } from "../../support";
import { useText, type DesignerPageText } from "../i18n";
import { codeLabel, fieldTypeLabel, type PlainTextKey } from "./AddFieldDialog";

export interface FieldEditSubmission {
  displayName: string;
  description: string;
  /** Present when the field is placed on the draft layout: the element with the edited presentation. */
  element: LayoutElement | null;
  catalogChanged: boolean;
}

const GENERAL_KEYS: (keyof FieldEditValues)[] = ["label", "helpText"];
const VALIDATION_KEYS: (keyof FieldEditValues)[] = ["minLength", "maxLength", "minimum", "maximum", "minDate", "maxDate", "maxFiles", "maxFileSizeMb"];

/** Catalog keys of the field lifecycle codes; an unknown code is shown as is. */
const LIFECYCLE_LABEL_KEY: Readonly<Record<string, PlainTextKey>> = {
  Available: "designer.fields.lifecycle.Available",
  Deprecated: "designer.fields.lifecycle.Deprecated",
  Retired: "designer.fields.lifecycle.Retired",
};

/** The label of a field lifecycle status code (the raw code for a status this client does not know). */
export function fieldLifecycleLabel(t: DesignerPageText, status: string): string {
  return codeLabel(t, LIFECYCLE_LABEL_KEY, status);
}

function tabLabel(text: string, hasErrors: boolean, errorsText: string) {
  return hasErrors ? (
    <span className="inline-flex items-center gap-1.5">
      {text}
      <span aria-hidden="true" className="inline-block h-2 w-2 rounded-full bg-danger" />
      <span className="sr-only">{errorsText}</span>
    </span>
  ) : (
    text
  );
}

/**
 * Edit Field / Edit document collection (C1-UX §C): a stable-tab dialog — General, Validation, Rules, Security &amp;
 * Encryption, Advanced — backed by one lifted form-state object, so switching tabs never loses unsaved input.
 * Validation errors mark their own tab with a dot. The key and storage type are permanent and shown read-only;
 * presentation edits go to the draft layout (published versions stay immutable). Security & Encryption reuses the
 * existing Authority-backed strengthen/declassify/downgrade workflow unchanged — this dialog never invents its own
 * encryption toggle.
 */
export function EditFieldDialog({ field, location, canEdit, pending, error, onSave, onClose, formDefinitionId, onStrengthen, strengthenPending, strengthenError }: { field: FieldDefinitionResponse; location: FieldLocation | null; canEdit: boolean; pending: boolean; error: unknown; onSave: (submission: FieldEditSubmission) => void; onClose: () => void; formDefinitionId: string; onStrengthen: (request: StrengthenFieldProtectionRequest) => void; strengthenPending: boolean; strengthenError: unknown }) {
  const t = useText();
  const [values, setValues] = useState<FieldEditValues>(() => toEditValues(location?.element ?? null, field.fieldDisplayName));
  const [description, setDescription] = useState(field.fieldDescription);
  const [tab, setTab] = useState("general");
  const errors: FieldEditErrors = validateEditValues(values, field.fieldDataType);
  const set = <K extends keyof FieldEditValues>(key: K, value: FieldEditValues[K]) => setValues((current) => ({ ...current, [key]: value }));
  const isDocuments = field.fieldDataType === "File";
  const catalogChanged = values.label.trim() !== field.fieldDisplayName || description.trim() !== field.fieldDescription;
  const invalid = Object.keys(errors).length > 0;
  const errorFor = (name: keyof FieldEditValues) => errors[name];
  const hasAny = (keys: (keyof FieldEditValues)[]) => keys.some((key) => Boolean(errors[key]));

  const generalContent = (
    <div className="flex flex-col gap-3">
      <TextInput label={t("designer.editField.displayLabel")} value={values.label} required maxLength={200} disabled={!canEdit} error={errorFor("label")} helpText={t("designer.editField.displayLabelHelp")} onChange={(event) => set("label", event.target.value)} />
      <TextInput label={t("designer.addField.fieldKey")} value={field.fieldKey} readOnly helpText={t("designer.editField.fieldKeyHelp")} />
      <TextInput label={t("designer.addField.storageType")} value={fieldTypeLabel(t, field.fieldDataType, field.optionSelectionMode)} readOnly helpText={t("designer.editField.storageTypeHelp")} />
      <TextArea label={t("designer.addField.description")} value={description} rows={2} maxLength={1000} disabled={!canEdit} onChange={(event) => setDescription(event.target.value)} />
      {location ? (
        <TextInput label={t("designer.editField.helpText")} value={values.helpText} maxLength={1000} disabled={!canEdit} error={errorFor("helpText")} onChange={(event) => set("helpText", event.target.value)} />
      ) : (
        <StatusMessage tone="info" title={t("designer.editField.notOnLayoutTitle")}>
          {t("designer.editField.notOnLayoutGeneral")}
        </StatusMessage>
      )}
      <FieldConceptSection formDefinitionId={formDefinitionId} field={field} canEdit={canEdit} />
    </div>
  );

  const validationContent = location ? (
    <div className="flex flex-col gap-3">
      <Checkbox label={t("designer.editField.required")} checked={values.required} disabled={!canEdit} onCheckedChange={(checked) => set("required", checked === true)} />
      {field.fieldDataType === "String" ? (
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <TextInput label={t("designer.editField.minLength")} type="text" inputMode="numeric" value={values.minLength} disabled={!canEdit} error={errorFor("minLength")} onChange={(event) => set("minLength", event.target.value)} />
          <TextInput label={t("designer.editField.maxLength")} type="text" inputMode="numeric" value={values.maxLength} disabled={!canEdit} error={errorFor("maxLength")} onChange={(event) => set("maxLength", event.target.value)} />
        </div>
      ) : null}
      {field.fieldDataType === "Integer" || field.fieldDataType === "Decimal" ? (
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <TextInput label={t("designer.editField.minValue")} type="text" inputMode="decimal" value={values.minimum} disabled={!canEdit} error={errorFor("minimum")} onChange={(event) => set("minimum", event.target.value)} />
          <TextInput label={t("designer.editField.maxValue")} type="text" inputMode="decimal" value={values.maximum} disabled={!canEdit} error={errorFor("maximum")} onChange={(event) => set("maximum", event.target.value)} />
        </div>
      ) : null}
      {field.fieldDataType === "Date" || field.fieldDataType === "DateTime" ? (
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <TextInput label={t("designer.editField.earliestDate")} type="date" value={values.minDate} disabled={!canEdit} error={errorFor("minDate")} onChange={(event) => set("minDate", event.target.value)} />
          <TextInput label={t("designer.editField.latestDate")} type="date" value={values.maxDate} disabled={!canEdit} error={errorFor("maxDate")} onChange={(event) => set("maxDate", event.target.value)} />
        </div>
      ) : null}
      {isDocuments ? (
        <>
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <TextInput label={t("designer.editField.maxFiles")} type="text" inputMode="numeric" value={values.maxFiles} disabled={!canEdit} error={errorFor("maxFiles")} onChange={(event) => set("maxFiles", event.target.value)} />
            <TextInput label={t("designer.editField.maxFileSize")} type="text" inputMode="numeric" value={values.maxFileSizeMb} disabled={!canEdit} error={errorFor("maxFileSizeMb")} onChange={(event) => set("maxFileSizeMb", event.target.value)} />
          </div>
          <TextInput label={t("designer.editField.allowedTypes")} value={values.allowedContentTypes} disabled={!canEdit} helpText={t("designer.editField.allowedTypesHelp")} onChange={(event) => set("allowedContentTypes", event.target.value)} />
        </>
      ) : null}
      <p className="text-xs text-muted">{t("designer.editField.validationNote")}</p>
    </div>
  ) : (
    <StatusMessage tone="info" title={t("designer.editField.notOnLayoutTitle")}>
      {t("designer.editField.notOnLayoutValidation")}
    </StatusMessage>
  );

  const rulesContent = (
    <StatusMessage tone="info" title={t("designer.editField.rulesTitle")}>
      {t("designer.editField.rulesBody")}
    </StatusMessage>
  );

  const securityContent = <CurrentProtectionSection formDefinitionId={formDefinitionId} field={field} canEdit={canEdit} onStrengthen={onStrengthen} pending={strengthenPending} error={strengthenError} />;

  const advancedContent = (
    <div className="flex flex-col gap-3 text-sm">
      <TextInput label={t("designer.editField.fieldId")} value={field.fieldDefinitionId} readOnly helpText={t("designer.editField.fieldIdHelp")} />
      <TextInput label={t("designer.editField.fieldRevision")} value={String(field.fieldDefinitionRevision)} readOnly />
      <TextInput label={t("designer.editField.protectionRevision")} value={String(field.protectionPolicyRevision)} readOnly />
      <TextInput label={t("designer.editField.lifecycleStatus")} value={fieldLifecycleLabel(t, field.lifecycleStatus)} readOnly />
      <p className="text-xs text-muted">{t("designer.editField.diagnosticNote")}</p>
      {/* Phase C16 (OD-AI-8): deprecate, retire or reinstate the field (also for a field that is not on the layout). */}
      <FieldLifecycleSection formDefinitionId={formDefinitionId} field={field} canDesign={canEdit} placed={location !== null && location !== undefined} />
    </div>
  );

  const errorsText = t("designer.editField.hasErrors");
  const items: TabItem[] = [
    { value: "general", label: tabLabel(t("designer.editField.tabGeneral"), hasAny(GENERAL_KEYS), errorsText), content: generalContent },
    { value: "validation", label: tabLabel(t("designer.editField.tabValidation"), hasAny(VALIDATION_KEYS), errorsText), content: validationContent },
    { value: "rules", label: t("designer.editField.tabRules"), content: rulesContent },
    { value: "security", label: t("designer.editField.tabSecurity"), content: securityContent },
    { value: "advanced", label: t("designer.editField.tabAdvanced"), content: advancedContent },
  ];

  return (
    <Dialog
      open
      onOpenChange={(open) => (open ? undefined : onClose())}
      title={isDocuments ? t("designer.editField.titleDocuments") : t("designer.editField.titleField")}
      description={t("designer.editField.description")}
      locked={pending}
      footer={
        <>
          <Button variant="secondary" onClick={onClose} disabled={pending}>
            {t("designer.editField.cancel")}
          </Button>
          <Button
            busy={pending}
            disabled={!canEdit || invalid}
            onClick={() => onSave({ displayName: values.label.trim(), description: description.trim(), catalogChanged, element: location ? applyEditValues(location.element, values, field.fieldDataType) : null })}
          >
            {t("designer.editField.save")}
          </Button>
        </>
      }
    >
      <Tabs label={isDocuments ? t("designer.editField.tabsDocuments") : t("designer.editField.tabsField")} value={tab} onValueChange={setTab} items={items} />
      {error ? <ErrorPanel error={error} /> : null}
    </Dialog>
  );
}
