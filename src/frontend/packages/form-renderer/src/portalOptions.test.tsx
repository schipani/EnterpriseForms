import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { fireEvent, render, screen } from "@testing-library/react";
import { afterEach, beforeAll, describe, expect, it } from "vitest";
import { FormRenderer } from "./FormRenderer";
import type { FormLayout } from "./layout";
import type { RendererField } from "./validation";

/**
 * R-PW-3 (AC-C14-05): the dropdown list renders in a portal outside the form region, so every form-content option carries its
 * actual language itself — never inherited from <html> (the interface language).
 */

const STATUS = "0199a2b3-c4d5-7e6f-8123-456789abce21";
const OPEN = "0199a2b3-c4d5-7e6f-8123-456789abce31";
const CLOSED = "0199a2b3-c4d5-7e6f-8123-456789abce32";
const RETIRED = "0199a2b3-c4d5-7e6f-8123-456789abce33";

const fields: RendererField[] = [
  {
    fieldDefinitionId: STATUS,
    fieldKey: "status",
    fieldDisplayName: "Status",
    fieldDataType: "Option",
    options: [
      { fieldOptionId: OPEN, optionKey: "open", optionDisplayText: "Open", optionSortOrder: 1, isActive: true },
      { fieldOptionId: CLOSED, optionKey: "closed", optionDisplayText: "Closed", optionSortOrder: 2, isActive: true },
      { fieldOptionId: RETIRED, optionKey: "retired", optionDisplayText: "Retired", optionSortOrder: 3, isActive: false },
    ],
  },
];

const layout: FormLayout = {
  layoutSchemaVersion: 3,
  sourceLanguage: "en",
  title: "Case",
  sections: [
    {
      sectionKey: "main",
      gridColumns: 4,
      elements: [
        {
          kind: "field",
          fieldDefinitionId: STATUS,
          control: "select",
          label: "Status",
          required: false,
          layout: { columnSpan: 4, startOnNewRow: false },
          options: [
            { fieldOptionId: OPEN, optionKey: "open", label: "Open", sortOrder: 1, isActive: true, translations: { fr: { text: "Ouvert" } } },
            { fieldOptionId: CLOSED, optionKey: "closed", label: "Closed", sortOrder: 2, isActive: true },
            { fieldOptionId: RETIRED, optionKey: "retired", label: "Retired", sortOrder: 3, isActive: true, translations: { fr: { text: "Retiré" } } },
          ],
        },
      ],
    },
  ],
};

beforeAll(() => {
  // jsdom lacks the pointer-capture and scrolling APIs Radix Select calls while opening.
  Element.prototype.hasPointerCapture ??= () => false;
  Element.prototype.releasePointerCapture ??= () => undefined;
  Element.prototype.scrollIntoView ??= () => undefined;
});

afterEach(() => resetLanguageSource());

describe("dropdown options in the portal", () => {
  it("carry the form display language (or their fallback language) on every option, under an English interface", () => {
    setLanguageSource({ getLanguage: () => "en", subscribe: () => () => undefined });
    render(<FormRenderer layout={layout} fields={fields} values={{ status: "retired" }} displayLanguage="fr" breakpoint="desktop" />);
    fireEvent.keyDown(screen.getByRole("combobox"), { key: "ArrowDown" });
    const options = screen.getAllByRole("option");
    const itemText = (name: string) => options.find((option) => option.textContent?.startsWith(name))!.querySelector("[lang]")!;
    // "Ouvert" is in the form language: marked fr even though the list is outside the form region.
    expect(itemText("Ouvert")).toHaveAttribute("lang", "fr");
    // "Closed" has no French translation: it falls back to the English source and says so.
    expect(itemText("Closed")).toHaveAttribute("lang", "en");
    // The retired option's label is French, its notice is interface (English) text, marked as such inside the French item.
    const retired = itemText("Retiré");
    expect(retired).toHaveAttribute("lang", "fr");
    expect(retired.querySelector("[lang=en]")).toHaveTextContent("(no longer available)");
  });
});
