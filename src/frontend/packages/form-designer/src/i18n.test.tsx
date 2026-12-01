import { emptyLayout, type FormLayout, type LayoutElement, type RendererField } from "@enterpriseforms/form-renderer";
import { resetLanguageSource, setLanguageSource, type LanguageSource } from "@enterpriseforms/i18n";
import { act, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { DesignerCanvas } from "./DesignerCanvas";
import { validateEditValues, toEditValues } from "./fieldEdit";
import { refusalMessage } from "./gridEdits";
import { en } from "./i18n/en";
import { fr } from "./i18n/fr";
import { duplicateSection } from "./layoutEdits";
import { GRID_OPERATION_LABEL, planGridOperation } from "./rowColumnEdits";
import { operandProblem } from "./ruleEdit";

/** Phase C14: the package's interface text follows the rendered interface language; identifiers and stored layout data do not. */

function switchable(initial: string): LanguageSource & { set(language: string): void } {
  let language = initial;
  const listeners = new Set<() => void>();
  return {
    getLanguage: () => language,
    subscribe: (listener) => (listeners.add(listener), () => listeners.delete(listener)),
    set(next) {
      language = next;
      for (const listener of listeners) listener();
    },
  };
}

const FIELD = "0199a2b3-c4d5-7e6f-8123-456789abcdef";
const fields: RendererField[] = [{ fieldDefinitionId: FIELD, fieldDisplayName: "Given name", fieldDataType: "String" } as RendererField];

function layout(): FormLayout {
  const base = emptyLayout("Accused");
  base.sections[0]!.elements.push({ kind: "field", fieldDefinitionId: FIELD, control: "text", label: "Given name", required: true, layout: { columnSpan: 2, startOnNewRow: false } } as LayoutElement);
  return base;
}

function Canvas({ value }: { value: FormLayout }) {
  return (
    <DesignerCanvas
      layout={value}
      onChange={vi.fn()}
      fields={fields}
      relationships={[]}
      selection={null}
      onSelect={vi.fn()}
      collapsed={new Set()}
      onToggleCollapse={vi.fn()}
      renamingSectionKey={null}
      onRenamingSectionChange={vi.fn()}
      onRequestRemoveSection={vi.fn()}
    />
  );
}

afterEach(() => resetLanguageSource());

describe("form designer interface text", () => {
  it("has a complete French catalog", () => {
    expect(Object.keys(fr).sort()).toEqual(Object.keys(en).sort());
  });

  it("renders the canvas in French and switches back to English without remounting; user-authored labels are unchanged", () => {
    const source = switchable("fr-CA");
    setLanguageSource(source);
    render(<Canvas value={layout()} />);
    expect(screen.getAllByRole("button", { name: /^Ajouter un champ dans Accused, rangée 1, colonne [34]$/ })).toHaveLength(2);
    expect(screen.getByRole("list", { name: "Champs de Accused" })).toBeTruthy();
    expect(screen.getByText(/^Champ de type Texte, largeur de 2 sur 4 colonnes, rangée 1, colonne 1, obligatoire, dans Accused$/)).toBeTruthy();
    expect(screen.getByRole("button", { name: /^Given name/ })).toBeTruthy();
    act(() => source.set("en"));
    expect(screen.getAllByRole("button", { name: /^Add Field to Accused, row 1, column [34]$/ })).toHaveLength(2);
    expect(screen.getByText("Text field, 2 of 4 columns, row 1, column 1, required, in Accused")).toBeTruthy();
  });

  it("returns validation, rule, grid and refusal messages in the rendered language", () => {
    setLanguageSource(switchable("fr"));
    const values = { ...toEditValues(layout().sections[0]!.elements[0]! as Parameters<typeof toEditValues>[0], "Given name"), label: "", maxLength: "5000" };
    expect(validateEditValues(values, "String")).toMatchObject({ label: "Entrez un libellé de 1 à 200 caractères", maxLength: "Entrez un nombre entier de 1 à 4000" });
    expect(operandProblem({ op: "equals", fieldDefinitionId: FIELD, value: "x" }, { fieldDefinitionId: FIELD, fieldDataType: "Integer" } as never)).toBe("Entrez un nombre entier");
    expect(refusalMessage("occupied")).toBe("Cette cellule est déjà occupée. Choisissez une cellule vide ou déplacez d'abord l'autre champ.");
    expect(GRID_OPERATION_LABEL.deleteRow).toBe("Supprimer la rangée");
    const plan = planGridOperation(layout(), { kind: "clearRow", sectionKey: layout().sections[0]!.sectionKey, row: 1 });
    expect(plan.ok && plan.affected).toBe("rangée 1");
    setLanguageSource(switchable("es"));
    // Any other preference language renders the English interface.
    expect(GRID_OPERATION_LABEL.deleteRow).toBe("Delete row");
    expect(Object.keys(GRID_OPERATION_LABEL)).toEqual(["clearRow", "deleteRow", "clearColumn", "deleteColumn"]);
  });

  it("names a duplicated section in the designer's interface language without touching identifiers", () => {
    setLanguageSource(switchable("fr"));
    const copied = duplicateSection(layout(), 0, "copy-key");
    expect(copied.sections[1]).toMatchObject({ sectionKey: "copy-key", title: `${layout().sections[0]!.title ?? layout().sections[0]!.sectionKey} (copie)` });
  });
});
