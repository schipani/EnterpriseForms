import { Badge, Button, Dialog, EmptyState, helpTextClass, LoadingBlock, StatusMessage, TextInput } from "@enterpriseforms/ui";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { ErrorPanel } from "../../support";
import { organizationFieldConceptsQueryKey, useFieldConceptsApi, type FieldConcept } from "./fieldConceptsApi";
import { useText } from "./i18n";

/** Catalogue keys of the concept data types (a type this client does not know is shown as its code). */
const TYPE_KEYS = {
  String: "designer.fieldConcepts.type.String",
  Integer: "designer.fieldConcepts.type.Integer",
  Decimal: "designer.fieldConcepts.type.Decimal",
  Date: "designer.fieldConcepts.type.Date",
  DateTime: "designer.fieldConcepts.type.DateTime",
  Boolean: "designer.fieldConcepts.type.Boolean",
} as const;

/**
 * Phase C16 (CLAUDE.md §2.2): administration of the organization's search concepts — list, rename, retire and reactivate — for holders
 * of the organization design permission (the server refuses everyone else with 403). Keys and data types are permanent; a retired concept
 * keeps its links but is no longer offered for search or new links. Concepts are search metadata only and confer no permission.
 */
export function FieldConceptsDialog({ open, onOpenChange }: { open: boolean; onOpenChange: (open: boolean) => void }) {
  const t = useText();
  const api = useFieldConceptsApi();
  const concepts = useQuery({ queryKey: organizationFieldConceptsQueryKey, queryFn: ({ signal }) => api.listAll(signal), enabled: open, retry: false });
  return (
    <Dialog open={open} onOpenChange={onOpenChange} title={t("designer.fieldConcepts.title")} description={t("designer.fieldConcepts.description")} footer={<Button variant="secondary" onClick={() => onOpenChange(false)}>{t("designer.fieldConcepts.close")}</Button>}>
      {concepts.isPending ? <LoadingBlock label={t("designer.fieldConcept.loading")} /> : null}
      {concepts.isError ? <ErrorPanel error={concepts.error} onRetry={() => void concepts.refetch()} /> : null}
      {concepts.data && concepts.data.concepts.length === 0 ? <EmptyState title={t("designer.fieldConcepts.empty")}>{t("designer.fieldConcepts.emptyBody")}</EmptyState> : null}
      {concepts.data && concepts.data.concepts.length > 0 ? (
        <ul className="m-0 flex list-none flex-col gap-3 p-0">
          {concepts.data.concepts.map((concept) => (
            <li key={concept.fieldConceptId}>
              <ConceptRow concept={concept} canManage={concepts.data.canManage} />
            </li>
          ))}
        </ul>
      ) : null}
    </Dialog>
  );
}

function ConceptRow({ concept, canManage }: { concept: FieldConcept; canManage: boolean }) {
  const t = useText();
  const api = useFieldConceptsApi();
  const queryClient = useQueryClient();
  const [name, setName] = useState(concept.conceptDisplayName);
  useEffect(() => setName(concept.conceptDisplayName), [concept.conceptDisplayName, concept.fieldConceptRevision]);
  const retired = concept.conceptLifecycleStatus === "Retired";
  const update = useMutation({
    mutationFn: (change: { conceptDisplayName?: string; conceptLifecycleStatus?: "Active" | "Retired" }) => api.update(concept.fieldConceptId, { expectedFieldConceptRevision: Number(concept.fieldConceptRevision), ...change }),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: organizationFieldConceptsQueryKey }),
  });
  const typeKey = TYPE_KEYS[concept.conceptDataType as keyof typeof TYPE_KEYS];
  const trimmed = name.trim();
  return (
    <div className="flex flex-col gap-2 rounded-control border border-input p-3">
      <div className="flex flex-wrap items-center gap-2">
        <span className="font-semibold">
          <bdi dir="auto">{concept.conceptDisplayName}</bdi>
        </span>
        <Badge tone={retired ? "neutral" : "success"}>{retired ? t("designer.fieldConcepts.retired") : t("designer.fieldConcepts.active")}</Badge>
      </div>
      <p className={helpTextClass}>
        {t("designer.fieldConcepts.details", { key: concept.conceptKey, type: typeKey ? t(typeKey) : concept.conceptDataType, count: Number(concept.mappedFieldCount ?? 0) })}
      </p>
      {canManage ? (
        <>
          <TextInput
            label={t("designer.fieldConcepts.nameLabel", { key: concept.conceptKey })}
            value={name}
            maxLength={200}
            disabled={update.isPending}
            onChange={(event) => setName(event.target.value)}
            actions={
              <Button size="sm" variant="secondary" busy={update.isPending} disabled={trimmed === "" || trimmed === concept.conceptDisplayName} onClick={() => update.mutate({ conceptDisplayName: trimmed })}>
                {t("designer.fieldConcepts.rename")}
              </Button>
            }
          />
          <div>
            <Button size="sm" variant="secondary" busy={update.isPending} onClick={() => update.mutate({ conceptLifecycleStatus: retired ? "Active" : "Retired" })}>
              {retired ? t("designer.fieldConcepts.reactivate") : t("designer.fieldConcepts.retire")}
            </Button>
          </div>
          {!retired ? <p className={helpTextClass}>{t("designer.fieldConcepts.retireHelp")}</p> : null}
        </>
      ) : null}
      {update.isSuccess ? <p role="status" className={helpTextClass}>{t("designer.fieldConcepts.saved")}</p> : null}
      {update.isError ? <ErrorPanel error={update.error} /> : null}
      {!canManage ? <StatusMessage tone="info" title={t("designer.fieldConcepts.readOnly")}>{t("designer.fieldConcepts.readOnlyBody")}</StatusMessage> : null}
    </div>
  );
}
