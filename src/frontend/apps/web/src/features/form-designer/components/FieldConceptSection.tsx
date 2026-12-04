import type { FieldDefinitionResponse } from "@enterpriseforms/api-client";
import { Button, helpTextClass, LoadingBlock, Select, StatusMessage, TextInput } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useId, useState } from "react";
import { ErrorPanel } from "../../support";
import { fieldConceptsQueryKey, useFieldConceptsApi } from "../api/fieldConceptsApi";
import { useText } from "../i18n";

/** Storage types a concept may have (option ids are per field and are never shared across forms). */
const CONCEPT_TYPES = new Set(["String", "Integer", "Decimal", "Date", "DateTime", "Boolean"]);
const NONE = "none";

/** Suggests a concept key from a name: lower case, letters and digits joined by underscores (the person can change it). */
export function suggestConceptKey(name: string): string {
  const key = name
    .normalize("NFD")
    .replace(/[\u0300-\u036f]/g, "")
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, "_")
    .replace(/^_+|_+$/g, "")
    .slice(0, 64);
  return /^[a-z]/.test(key) ? key : key === "" ? "" : `c_${key}`.slice(0, 64);
}

/**
 * Phase C16 (CLAUDE.md §2.2 FieldConcepts): links a field to an organization concept (for example "Email address") so search across
 * forms can find the same meaning in different forms. Only concepts of the field's storage type are offered, and only a Public or
 * Internal field in standard storage can be linked: Confidential, Restricted and encrypted fields are never searchable (ADR-PB-004),
 * and the server refuses them too. A link confers nothing: a field still takes part in search only once a Security Administrator has
 * approved it. The link is saved at once (it is not part of the draft layout).
 */
export function FieldConceptSection({ formDefinitionId, field, canEdit }: { formDefinitionId: string; field: FieldDefinitionResponse; canEdit: boolean }) {
  const t = useText();
  const headingId = useId();
  const api = useFieldConceptsApi();
  const queryClient = useQueryClient();
  const [creating, setCreating] = useState(false);
  const [name, setName] = useState("");
  const [key, setKey] = useState("");
  const [keyEdited, setKeyEdited] = useState(false);
  const typeSupported = CONCEPT_TYPES.has(field.fieldDataType);
  const protectedField = !(field.fieldClassification === "Public" || field.fieldClassification === "Internal") || field.fieldProtectionMode !== "Standard";
  const catalogue = useQuery({ queryKey: fieldConceptsQueryKey(formDefinitionId), queryFn: ({ signal }) => api.list(formDefinitionId, signal), enabled: typeSupported, retry: false });
  const refresh = () =>
    Promise.all([queryClient.invalidateQueries({ queryKey: fieldConceptsQueryKey(formDefinitionId), exact: true }), queryClient.invalidateQueries({ queryKey: ["forms", formDefinitionId], exact: true })]);
  const mapping = catalogue.data?.mappings?.find((m) => m.fieldDefinitionId === field.fieldDefinitionId);
  const setConcept = useMutation({
    mutationFn: (fieldConceptId: string | null) => api.setFieldConcept(formDefinitionId, field.fieldDefinitionId, fieldConceptId, Number(mapping?.fieldDefinitionRevision ?? field.fieldDefinitionRevision)),
    onSuccess: () => refresh(),
  });
  const create = useMutation({
    mutationFn: () => api.create({ conceptKey: key, conceptDisplayName: name.trim(), conceptDataType: field.fieldDataType }),
    onSuccess: async (concept) => {
      setCreating(false);
      setName("");
      setKey("");
      setKeyEdited(false);
      await refresh();
      setConcept.mutate(concept.fieldConceptId);
    },
  });

  if (!typeSupported) {
    return null;
  }
  const current = mapping?.fieldConceptId ?? null;
  const concepts = catalogue.data?.concepts ?? [];
  // Concepts of this storage type that can receive a link, plus the current one even if it was retired since (shown as retired).
  const choices = concepts.filter((c) => c.conceptDataType === field.fieldDataType && (c.conceptLifecycleStatus === "Active" || c.fieldConceptId === current));
  const busy = setConcept.isPending || create.isPending;

  return (
    <section aria-labelledby={headingId} className="flex flex-col gap-3 border-t border-input pt-3">
      <h4 id={headingId} className="m-0 text-sm font-semibold">
        {t("designer.fieldConcept.heading")}
      </h4>
      <p className={helpTextClass}>{t("designer.fieldConcept.intro")}</p>
      {protectedField ? (
        <StatusMessage tone="info" title={t("designer.fieldConcept.protectedTitle")}>
          {t("designer.fieldConcept.protectedBody")}
        </StatusMessage>
      ) : catalogue.isPending ? (
        <LoadingBlock label={t("designer.fieldConcept.loading")} />
      ) : catalogue.isError ? (
        <ErrorPanel error={catalogue.error} onRetry={() => void catalogue.refetch()} />
      ) : (
        <>
          <Select
            label={t("designer.fieldConcept.label")}
            value={current ?? NONE}
            options={[
              { value: NONE, label: t("designer.fieldConcept.none") },
              ...choices.map((c) => ({ value: c.fieldConceptId, label: c.conceptLifecycleStatus === "Active" ? c.conceptDisplayName : t("designer.fieldConcept.retiredChoice", { concept: c.conceptDisplayName }) })),
            ]}
            disabled={!canEdit || busy}
            helpText={t("designer.fieldConcept.help")}
            onValueChange={(value) => {
              if (value === "") return;
              const next = value === NONE ? null : value;
              if (next !== current) setConcept.mutate(next);
            }}
          />
          {setConcept.isSuccess ? <p role="status" className={helpTextClass}>{t("designer.fieldConcept.saved")}</p> : null}
          {setConcept.isError ? <ErrorPanel error={setConcept.error} /> : null}
          {catalogue.data?.canManage && canEdit ? (
            creating ? (
              <div className="flex flex-col gap-3 rounded-control border border-input p-3">
                <TextInput
                  label={t("designer.fieldConcept.newName")}
                  value={name}
                  maxLength={200}
                  onChange={(event) => {
                    setName(event.target.value);
                    if (!keyEdited) setKey(suggestConceptKey(event.target.value));
                  }}
                />
                <TextInput
                  label={t("designer.fieldConcept.newKey")}
                  value={key}
                  maxLength={64}
                  helpText={t("designer.fieldConcept.newKeyHelp")}
                  onChange={(event) => {
                    setKey(event.target.value);
                    setKeyEdited(true);
                  }}
                />
                <p className={helpTextClass}>{t("designer.fieldConcept.newTypeNote")}</p>
                {create.isError ? <ErrorPanel error={create.error} /> : null}
                <div className="flex flex-wrap gap-2">
                  <Button size="sm" busy={create.isPending} disabled={name.trim() === "" || key === ""} onClick={() => create.mutate()}>
                    {t("designer.fieldConcept.createAndLink")}
                  </Button>
                  <Button size="sm" variant="secondary" disabled={create.isPending} onClick={() => setCreating(false)}>
                    {t("designer.fieldConcept.cancel")}
                  </Button>
                </div>
              </div>
            ) : (
              <div>
                <Button size="sm" variant="secondary" disabled={busy} onClick={() => setCreating(true)}>
                  {t("designer.fieldConcept.newConcept")}
                </Button>
              </div>
            )
          ) : null}
        </>
      )}
    </section>
  );
}
