import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { render } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { ConditionSummary } from "./ConditionSummary";
import { OPERATOR_LABEL, describeCondition, describeConditionParts, type RuleCondition } from "./rules";

/** R-WEB1-3 (Phase C14): rule summaries are worded in the interface language; field names and option labels keep their own language. */

const KIND = "0199a2b3-c4d5-7e6f-8123-456789abcd01";
const COMPANY = "0199a2b3-c4d5-7e6f-8123-456789abcd02";
const fieldsById = new Map([
  [KIND, { fieldDefinitionId: KIND, fieldKey: "kind", fieldDataType: "Option", optionSelectionMode: "Single", fieldDisplayName: "Sorte" }],
  [COMPANY, { fieldDefinitionId: COMPANY, fieldKey: "company", fieldDataType: "String", fieldDisplayName: "Empresa" }],
]);
const condition: RuleCondition = { op: "and", conditions: [{ op: "equals", fieldDefinitionId: KIND, value: "company" }, { op: "not", conditions: [{ op: "isEmpty", fieldDefinitionId: COMPANY }] }] };
const optionLabel = (_id: string, key: string) => (key === "company" ? "Compañía" : key);

afterEach(() => resetLanguageSource());

describe("rule summaries", () => {
  it("word operators and connectives in the interface language (English and French)", () => {
    expect(describeCondition(condition, fieldsById, optionLabel)).toBe("(Sorte is Compañía and not (Empresa is empty))");
    setLanguageSource({ getLanguage: () => "fr-CA", subscribe: () => () => undefined });
    expect(describeCondition(condition, fieldsById, optionLabel)).toBe("(Sorte est Compañía et non (Empresa est vide))");
    expect(OPERATOR_LABEL.greaterThan).toBe("est supérieur à");
    expect(describeConditionParts(condition, fieldsById, optionLabel).filter((part) => part.kind !== "interface").map((part) => part.text)).toEqual(["Sorte", "Compañía", "Empresa"]);
  });

  it("marks the summary with the interface language and each field name or option label with its own language", () => {
    setLanguageSource({ getLanguage: () => "fr", subscribe: () => () => undefined });
    const { container } = render(<ConditionSummary condition={condition} fieldsById={fieldsById} optionLabel={optionLabel} contentLanguage="es" fieldLabel={(id) => (id === COMPANY ? { text: "Entreprise", lang: "fr", dir: "ltr", fallback: false } : null)} data-testid="summary" />);
    const summary = container.querySelector("[data-testid=summary]")!;
    expect(summary).toHaveAttribute("lang", "fr");
    expect(summary.textContent).toBe("(Sorte est Compañía et non (Entreprise est vide))");
    const marked = [...summary.querySelectorAll("[lang]")].map((element) => [element.textContent, element.getAttribute("lang")]);
    // "Entreprise" is in the interface language, so it needs no own marking.
    expect(marked).toEqual([
      ["Sorte", "es"],
      ["Compañía", "es"],
    ]);
  });

  it("marks right-to-left field names with their direction", () => {
    const { container } = render(<ConditionSummary condition={{ op: "isNotEmpty", fieldDefinitionId: KIND }} fieldsById={new Map([[KIND, { fieldDefinitionId: KIND, fieldKey: "kind", fieldDataType: "String", fieldDisplayName: "النوع" }]])} contentLanguage="ar" />);
    const name = container.querySelector("[lang=ar]")!;
    expect(name).toHaveAttribute("dir", "rtl");
    expect(name.textContent).toBe("النوع");
  });
});
