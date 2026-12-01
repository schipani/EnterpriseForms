import { GRID_OPERATION_LABEL, type GridOperationPlan } from "@enterpriseforms/form-designer";
import type { LayoutElement } from "@enterpriseforms/form-renderer";
import { ActionIcons, Button, Dialog, StatusMessage } from "@enterpriseforms/ui";
import { useText, type DesignerPageText } from "../i18n";

type ReadyPlan = Extract<GridOperationPlan, { ok: true }>;

/**
 * Confirmation for Clear/Delete row and Clear/Delete column (FD-01 row management) whenever the operation would remove a
 * field from the layout. It names the affected row or column (and the full span of a wider field), says how many fields
 * are removed and which, and states the difference between clearing (the empty cells stay) and deleting (the row or column
 * position goes). Removing only un-places fields from this draft — definitions, stored values and documents are kept —
 * and the change can be undone. When a remaining field still reads a removed field (a rule or dependent dropdown), the
 * operation is blocked here, exactly as the server would reject the saved layout.
 */
export function GridOperationDialog({ plan, sectionTitle, fieldName, onConfirm, onClose }: { plan: ReadyPlan; sectionTitle: string; fieldName: (fieldDefinitionId: string) => string; onConfirm: () => void; onClose: () => void }) {
  const t = useText();
  const { operation, removed, affected, shifted, dependencies } = plan;
  const label = GRID_OPERATION_LABEL[operation.kind];
  const blocked = dependencies.length > 0;
  const explanation = {
    clearRow: t("designer.grid.explainClearRow", { affected }),
    deleteRow: t("designer.grid.explainDeleteRow", { affected }),
    clearColumn: removed[0] && removed[0].layout.columnSpan > 1 ? t("designer.grid.explainClearCells", { affected }) : t("designer.grid.explainClearCell", { affected }),
    deleteColumn: shifted > 0 ? t("designer.grid.explainDeleteColumnShift", { affected, count: shifted }) : t("designer.grid.explainDeleteColumn", { affected }),
  }[operation.kind];
  return (
    <Dialog
      open
      onOpenChange={(open) => (open ? undefined : onClose())}
      title={t("designer.grid.title", { label, affected: capitalize(affected), section: sectionTitle })}
      description={explanation}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            {t("designer.grid.cancel")}
          </Button>
          <Button variant="danger" icon={operation.kind.startsWith("clear") ? ActionIcons.clear : ActionIcons.delete} disabled={blocked} onClick={onConfirm}>
            {label}
          </Button>
        </>
      }
    >
      <div className="flex flex-col gap-3 text-sm">
        <p className="font-medium" data-testid="grid-operation-count">
          {t("designer.grid.count", { count: removed.length })}
        </p>
        <ul className="list-disc pl-5">
          {removed.map((element) => (
            <li key={key(element)}>
              {nameOf(element, fieldName, t)}
              {element.layout.columnSpan > 1 ? <span className="text-muted"> {t("designer.grid.spans", { columns: element.layout.columnSpan })}</span> : null}
            </li>
          ))}
        </ul>
        {blocked ? (
          <StatusMessage tone="danger" title={t("designer.grid.unavailableTitle", { label })}>
            <p>{t("designer.grid.dependsIntro", { count: removed.length })}</p>
            <ul className="mt-1 list-disc pl-5">
              {dependencies.map((dependency) => (
                <li key={`${dependency.dependentFieldDefinitionId}:${dependency.sourceFieldDefinitionId}:${dependency.reference}`}>
                  {dependency.reference === "rule"
                    ? t("designer.grid.dependencyRule", { dependent: fieldName(dependency.dependentFieldDefinitionId), source: fieldName(dependency.sourceFieldDefinitionId) })
                    : t("designer.grid.dependencyChoices", { dependent: fieldName(dependency.dependentFieldDefinitionId), source: fieldName(dependency.sourceFieldDefinitionId) })}
                </li>
              ))}
            </ul>
          </StatusMessage>
        ) : (
          <p className="text-muted">{t("designer.grid.keepNote")}</p>
        )}
      </div>
    </Dialog>
  );
}

function key(element: LayoutElement): string {
  return element.kind === "relatedFormList" ? element.formRelationshipDefinitionId : element.fieldDefinitionId;
}

function nameOf(element: LayoutElement, fieldName: (id: string) => string, t: DesignerPageText): string {
  if (element.label.trim()) {
    return element.label.trim();
  }
  return element.kind === "relatedFormList" ? t("designer.grid.relatedList") : fieldName(element.fieldDefinitionId);
}

function capitalize(text: string): string {
  return text.charAt(0).toUpperCase() + text.slice(1);
}
