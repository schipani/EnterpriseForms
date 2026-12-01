import { removeSection, sameScope, type SectionRemoval } from "@enterpriseforms/form-designer";
import type { FormLayout } from "@enterpriseforms/form-renderer";
import { Button, Dialog, RadioGroup, Select } from "@enterpriseforms/ui";
import { useId, useState } from "react";
import { useText } from "../i18n";

/**
 * Removing a section (UX-08): an empty section is removed after confirmation; a section that still holds placements
 * requires an explicit choice — move them into another section, or un-place them from this draft layout. Un-placing is
 * presentation only: field definitions, stored values, child-record links and documents are untouched, and the items
 * stay available to place again. Nothing is deleted silently, and the change is undoable until the draft is saved.
 */
export function RemoveSectionDialog({ layout, sectionIndex, onConfirm, onClose }: { layout: FormLayout; sectionIndex: number; onConfirm: (next: FormLayout, message: string) => void; onClose: () => void }) {
  const t = useText();
  const section = layout.sections[sectionIndex];
  // Placements can only move to a section of the same scope (a section that allows multiple entries keeps its group's fields).
  const others = layout.sections.map((candidate, index) => ({ candidate, index })).filter(({ candidate, index }) => index !== sectionIndex && (!section || sameScope(candidate, section)));
  const [choice, setChoice] = useState<"move" | "unplace" | null>(null);
  const [target, setTarget] = useState<string | undefined>(others[Math.max(0, sectionIndex - 1)]?.candidate.sectionKey ?? others[0]?.candidate.sectionKey);
  const groupName = useId();
  if (!section) {
    return null;
  }
  const title = section.title?.trim() || section.sectionKey;
  const count = section.elements.length;
  const empty = count === 0;
  const targetIndex = layout.sections.findIndex((candidate) => candidate.sectionKey === target);
  const disposition: SectionRemoval | null = empty ? { kind: "empty" } : choice === "move" && targetIndex >= 0 ? { kind: "moveTo", targetSectionIndex: targetIndex } : choice === "unplace" ? { kind: "unplace" } : null;
  return (
    <Dialog
      open
      onOpenChange={(open) => (open ? undefined : onClose())}
      title={t("designer.removeSection.title", { title })}
      description={empty ? t("designer.removeSection.descriptionEmpty") : t("designer.removeSection.description", { count })}
      footer={
        <>
          <Button variant="secondary" onClick={onClose}>
            {t("designer.removeSection.cancel")}
          </Button>
          <Button
            variant="danger"
            disabled={!disposition}
            onClick={() => {
              if (!disposition) {
                return;
              }
              const message =
                disposition.kind === "moveTo"
                  ? t("designer.removeSection.announceMoved", { title, count, target: layout.sections[targetIndex]?.title ?? "" })
                  : disposition.kind === "unplace"
                    ? t("designer.removeSection.announceUnplaced", { title, count })
                    : t("designer.removeSection.announceEmpty", { title });
              onConfirm(removeSection(layout, sectionIndex, disposition), message);
            }}
          >
            {empty ? t("designer.removeSection.confirmEmpty") : t("designer.removeSection.confirm")}
          </Button>
        </>
      }
    >
      {empty ? null : (
        <RadioGroup
          legend={t("designer.removeSection.legend", { count })}
          name={groupName}
          value={choice ?? undefined}
          onValueChange={(value) => setChoice(value as typeof choice)}
          options={[
            {
              value: "move",
              disabled: others.length === 0,
              label: others.length === 0 ? `${t("designer.removeSection.move", { count })} ${t("designer.removeSection.noCompatible")}` : t("designer.removeSection.move", { count }),
              details: <Select label={t("designer.removeSection.moveTo")} value={target} onValueChange={setTarget} options={others.map(({ candidate }) => ({ value: candidate.sectionKey, label: candidate.title?.trim() || candidate.sectionKey }))} />,
            },
            { value: "unplace", label: t("designer.removeSection.unplace", { count }) },
          ]}
        />
      )}
    </Dialog>
  );
}
