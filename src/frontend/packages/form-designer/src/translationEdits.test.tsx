import { canonicalDraft, emptyLayout, parseLayout, serializeLayout, sourceDigest, translatableTexts, type FieldElement, type FormLayout, type LayoutElement, type RendererField } from "@enterpriseforms/form-renderer";
import { fireEvent, render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { DesignerCanvas, canvasContentLanguage, columnDeltaForArrow } from "./DesignerCanvas";
import { applyEditValues, toEditValues } from "./fieldEdit";
import { moveElement, updateSection } from "./layoutEdits";
import { changeSourceLanguage, confirmTranslation, languageCompleteness, pruneOptionTranslations, setTranslation, translationState } from "./translationEdits";

/** Phase C14 (L-PG036): the designer's layout round trip keeps, prunes and flags translations; RTL canvas keyboard moves. */

const NAME = "0199a2b3-c4d5-7e6f-8123-456789abce01";
const STATUS = "0199a2b3-c4d5-7e6f-8123-456789abce02";
const OPEN = "0199a2b3-c4d5-7e6f-8123-456789abce11";
const GONE = "0199a2b3-c4d5-7e6f-8123-456789abce12";

function draft(): FormLayout {
  const layout = emptyLayout("Intake");
  layout.titleTranslations = { fr: { text: "Accueil", sourceDigest: sourceDigest("Intake") } };
  layout.sections[0]!.translations = { fr: { title: { text: "Accueil" } } };
  layout.sections[0]!.elements.push(
    { kind: "field", fieldDefinitionId: NAME, control: "text", label: "Given name", helpText: "As on the document", placeholder: "Ada", required: true, layout: { columnSpan: 2, startOnNewRow: false }, translations: { fr: { label: { text: "Prénom", sourceDigest: sourceDigest("Given name") }, helpText: { text: "Comme sur le document" } } } } as LayoutElement,
    { kind: "field", fieldDefinitionId: STATUS, control: "select", label: "Status", required: false, layout: { columnSpan: 2, startOnNewRow: false }, optionTranslations: { [OPEN]: { fr: { text: "Ouvert" } }, [GONE]: { fr: { text: "Disparu" } } } } as LayoutElement,
  );
  return layout;
}

const options = (id: string) => (id === STATUS ? [{ fieldOptionId: OPEN, label: "Open" }] : undefined);
const textOf = (layout: FormLayout, key: string) => translatableTexts(layout, options).find((text) => text.key === key)!;

describe("designer round trip of translations", () => {
  it("keeps sourceLanguage, titleTranslations, element translations and draft optionTranslations through ordinary edits", () => {
    let layout = draft();
    layout = moveElement(layout, 0, 0, 1);
    layout = updateSection(layout, 0, { description: "About the person" });
    const field = layout.sections[0]!.elements.find((element) => element.kind === "field" && element.fieldDefinitionId === NAME) as FieldElement;
    layout = { ...layout, sections: [{ ...layout.sections[0]!, elements: layout.sections[0]!.elements.map((element) => (element === field ? applyEditValues(element, { ...toEditValues(field, "Given name"), required: false }, "String") : element)) }] };
    const reread = parseLayout(serializeLayout(layout));
    expect(reread.sourceLanguage).toBe("en");
    expect(reread.titleTranslations?.fr?.text).toBe("Accueil");
    expect(reread.sections[0]!.translations?.fr?.title?.text).toBe("Accueil");
    const name = reread.sections[0]!.elements.find((element) => element.kind === "field" && element.fieldDefinitionId === NAME) as FieldElement;
    expect(name.translations?.fr?.label?.text).toBe("Prénom");
    const status = reread.sections[0]!.elements.find((element) => element.kind === "field" && element.fieldDefinitionId === STATUS) as FieldElement;
    expect(status.optionTranslations?.[OPEN]?.fr?.text).toBe("Ouvert");
  });

  it("writes option translations of a draft carrying option snapshot entries to optionTranslations, never onto the entries", () => {
    const layout = draft();
    const status = layout.sections[0]!.elements[1] as FieldElement;
    status.options = [{ fieldOptionId: OPEN, label: "Open", sortOrder: 1, translations: { ar: { text: "مفتوح" } } }] as FieldElement["options"];
    delete status.optionTranslations;
    const edited = setTranslation(layout, textOf(layout, `option|${STATUS}|${OPEN}`), "fr", "Ouvert");
    const field = edited.sections[0]!.elements[1] as FieldElement;
    expect(field.options?.[0]?.translations).toBeUndefined();
    expect(field.optionTranslations?.[OPEN]?.fr?.text).toBe("Ouvert");
    expect(field.optionTranslations?.[OPEN]?.ar?.text).toBe("مفتوح");
    expect(textOf(edited, `option|${STATUS}|${OPEN}`).translations.fr?.text).toBe("Ouvert");
  });

  it("prunes translations whose source text was removed (help text deleted) and keeps the others", () => {
    const layout = draft();
    const field = layout.sections[0]!.elements[0] as FieldElement;
    const edited = applyEditValues(field, { ...toEditValues(field, "Given name"), helpText: "" }, "String");
    const written = canonicalDraft({ ...layout, sections: [{ ...layout.sections[0]!, elements: [edited, layout.sections[0]!.elements[1]!] }] });
    const element = written.sections[0]!.elements[0] as FieldElement;
    expect(element.helpText).toBeUndefined();
    expect(element.translations).toEqual({ fr: { label: { text: "Prénom", sourceDigest: sourceDigest("Given name") } } });
  });

  it("flags a translation as source-changed when the source label is edited, without clearing it", () => {
    const layout = draft();
    expect(translationState(textOf(layout, `element|${NAME}|label`), "fr")).toBe("current");
    const field = layout.sections[0]!.elements[0] as FieldElement;
    const renamed = { ...layout, sections: [{ ...layout.sections[0]!, elements: [{ ...field, label: "First name" }, layout.sections[0]!.elements[1]!] }] };
    const text = textOf(renamed, `element|${NAME}|label`);
    expect(translationState(text, "fr")).toBe("sourceChanged");
    expect(text.translations.fr?.text).toBe("Prénom");
    // Marking it reviewed records the current source's digest.
    const reviewed = confirmTranslation(renamed, text, "fr");
    expect(translationState(textOf(reviewed, `element|${NAME}|label`), "fr")).toBe("current");
    expect(translationState(textOf(layout, `element|${NAME}|helpText`), "fr")).toBe("unverified");
    expect(translationState(textOf(layout, `element|${NAME}|placeholder`), "fr")).toBe("missing");
  });

  it("sets and removes translations of every kind with the source digest, refusing the source language", () => {
    let layout = draft();
    layout = setTranslation(layout, textOf(layout, `element|${NAME}|placeholder`), "ar", "آدا");
    layout = setTranslation(layout, textOf(layout, `option|${STATUS}|${OPEN}`), "ar", "مفتوح");
    layout = setTranslation(layout, textOf(layout, "section|main|title"), "de", "Aufnahme");
    layout = setTranslation(layout, textOf(layout, "form|title"), "fr", null);
    expect(setTranslation(layout, textOf(layout, "form|title"), "en", "Same")).toBe(layout);
    const field = layout.sections[0]!.elements[0] as FieldElement;
    expect(field.translations?.ar?.placeholder).toEqual({ text: "آدا", sourceDigest: sourceDigest("Ada") });
    expect((layout.sections[0]!.elements[1] as FieldElement).optionTranslations?.[OPEN]?.ar).toEqual({ text: "مفتوح", sourceDigest: sourceDigest("Open") });
    expect(layout.sections[0]!.translations?.de?.title?.text).toBe("Aufnahme");
    expect(layout.titleTranslations).toBeUndefined();
    const completeness = languageCompleteness(translatableTexts(layout, options), "fr");
    expect(completeness).toMatchObject({ translated: 4, total: 7 });
  });

  it("drops option translations of options that left the catalog and translations in a new source language", () => {
    const pruned = pruneOptionTranslations(draft(), (id) => (id === STATUS ? new Set([OPEN]) : undefined));
    expect(Object.keys((pruned.sections[0]!.elements[1] as FieldElement).optionTranslations!)).toEqual([OPEN]);
    const changed = changeSourceLanguage(draft(), "fr", options);
    expect(changed.removedTranslations).toBe(5);
    expect(changed.layout.sourceLanguage).toBe("fr");
    expect(JSON.stringify(changed.layout)).not.toContain("Prénom");
  });
});

describe("right-to-left canvas", () => {
  it("maps arrow keys to visual moves: in RTL ArrowLeft moves toward the inline end", () => {
    expect(columnDeltaForArrow("ArrowLeft", "ltr")).toBe(-1);
    expect(columnDeltaForArrow("ArrowRight", "ltr")).toBe(1);
    expect(columnDeltaForArrow("ArrowLeft", "rtl")).toBe(1);
    expect(columnDeltaForArrow("ArrowRight", "rtl")).toBe(-1);
    expect(canvasContentLanguage({ ...emptyLayout("t"), sourceLanguage: "ar" })).toEqual({ lang: "ar", dir: "rtl" });
  });

  it("an Arabic-source canvas mirrors the grid, marks source texts and announces keyboard moves logically", () => {
    const layout = emptyLayout("استمارة", "ar");
    layout.sections[0]!.elements.push({ kind: "field", fieldDefinitionId: NAME, control: "text", label: "الاسم", required: false, layout: { columnSpan: 1, startOnNewRow: false, columnStart: 1 } } as LayoutElement);
    const onChange = vi.fn();
    const announce = vi.fn();
    const fields: RendererField[] = [{ fieldDefinitionId: NAME, fieldKey: "name", fieldDisplayName: "Name", fieldDataType: "String", options: [] }];
    render(<DesignerCanvas layout={layout} onChange={onChange} fields={fields} relationships={[]} selection={null} onSelect={vi.fn()} collapsed={new Set()} onToggleCollapse={vi.fn()} renamingSectionKey={null} onRenamingSectionChange={vi.fn()} onRequestRemoveSection={vi.fn()} announce={announce} />);
    expect(screen.getByRole("list", { name: /استمارة/ })).toHaveAttribute("dir", "rtl");
    const label = screen.getByText("الاسم");
    expect(label).toHaveAttribute("lang", "ar");
    // Visual left in RTL = inline end: column 1 → column 2.
    fireEvent.keyDown(label.closest("button")!, { key: "ArrowLeft", altKey: true });
    const moved = onChange.mock.calls.at(-1)![0] as FormLayout;
    expect(moved.sections[0]!.elements[0]!.layout).toMatchObject({ columnStart: 2 });
    expect(announce).toHaveBeenLastCalledWith("الاسم moved to column 2 of 4 from the start");
  });
});
