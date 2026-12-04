import { resetLanguageSource, setLanguageSource } from "@enterpriseforms/i18n";
import { fireEvent, render, screen, within } from "@testing-library/react";
import { afterEach, beforeAll, beforeEach, describe, expect, it } from "vitest";
import { FormLanguageSelector } from "./FormLanguageSelector";
import { FormRenderer } from "./FormRenderer";
import { listNode } from "./languageMarks";
import type { FormLayout } from "./layout";
import type { RendererField } from "./validation";

/**
 * C14 phase 3 (AI accessibility review M1, M2, m1, m7, m8): with an English interface and an Arabic form, interface text inside
 * the form region carries lang="en", form text carries lang="ar" dir="rtl", and user values carry no language (lang="").
 */

const NAME = "0199a2b3-c4d5-7e6f-8123-456789abcf41";
const STATUS = "0199a2b3-c4d5-7e6f-8123-456789abcf42";
const NOTE = "0199a2b3-c4d5-7e6f-8123-456789abcf43";
const GROUP = "0199a2b3-c4d5-7e6f-8123-456789abcf4f";
const OPEN = "0199a2b3-c4d5-7e6f-8123-456789abcf51";
const OLD = "0199a2b3-c4d5-7e6f-8123-456789abcf52";

const fields: RendererField[] = [
  { fieldDefinitionId: NAME, fieldKey: "person_name", fieldDisplayName: "Name", fieldDataType: "String", options: [] },
  {
    fieldDefinitionId: STATUS,
    fieldKey: "status",
    fieldDisplayName: "Status",
    fieldDataType: "Option",
    options: [
      { fieldOptionId: OPEN, optionKey: "open", optionDisplayText: "Open", optionSortOrder: 1, isActive: true },
      { fieldOptionId: OLD, optionKey: "old", optionDisplayText: "Old", optionSortOrder: 2, isActive: false },
    ],
  },
  { fieldDefinitionId: NOTE, fieldKey: "note", fieldDisplayName: "Note", fieldDataType: "String", options: [], groupDefinitionId: GROUP },
];

const layout: FormLayout = {
  layoutSchemaVersion: 3,
  sourceLanguage: "en",
  title: "Case",
  sections: [
    {
      sectionKey: "main",
      title: "Case",
      gridColumns: 4,
      translations: { ar: { title: { text: "القضية" } } },
      elements: [
        { kind: "field", fieldDefinitionId: NAME, control: "text", label: "Name", required: true, layout: { columnSpan: 2, startOnNewRow: false }, translations: { ar: { label: { text: "الاسم" } } } },
        {
          kind: "field",
          fieldDefinitionId: STATUS,
          control: "select",
          label: "Status",
          required: false,
          layout: { columnSpan: 2, startOnNewRow: false },
          options: [
            { fieldOptionId: OPEN, optionKey: "open", label: "Open", sortOrder: 1, isActive: true, translations: { ar: { text: "مفتوح" } } },
            { fieldOptionId: OLD, optionKey: "old", label: "Old", sortOrder: 2, isActive: true, translations: { ar: { text: "قديم" } } },
          ],
          translations: { ar: { label: { text: "الحالة" } } },
        },
      ],
    },
    {
      sectionKey: "notes",
      title: "Notes",
      gridColumns: 4,
      repeat: { groupDefinitionId: GROUP, minOccurrences: 0, maxOccurrences: 5, allowAdd: true, allowRemove: true, allowReorder: true },
      translations: { ar: { title: { text: "ملاحظات" } } },
      elements: [{ kind: "field", fieldDefinitionId: NOTE, control: "text", label: "Note", required: false, layout: { columnSpan: 4, startOnNewRow: false }, translations: { ar: { label: { text: "ملاحظة" } } } }],
    },
  ],
};

const groups = {
  [GROUP]: [
    { clientKey: "a", formRecordGroupId: null, values: { note: "first" } },
    { clientKey: "b", formRecordGroupId: null, values: { note: "second" } },
  ],
};

beforeAll(() => {
  Element.prototype.hasPointerCapture ??= () => false;
  Element.prototype.releasePointerCapture ??= () => undefined;
  Element.prototype.scrollIntoView ??= () => undefined;
});
beforeEach(() => setLanguageSource({ getLanguage: () => "en", subscribe: () => () => undefined }));
afterEach(() => resetLanguageSource());

/** The element that gives `element` its accessible name through aria-labelledby. */
const labelOf = (element: Element) => document.getElementById(element.getAttribute("aria-labelledby") ?? "")!;

describe("English interface, Arabic form", () => {
  it("marks the required marker and the select placeholder with the interface language; form text with Arabic", () => {
    const { container } = render(<FormRenderer layout={layout} fields={fields} values={{ person_name: "Ada" }} groups={groups} displayLanguage="ar" breakpoint="desktop" />);
    const region = container.querySelector("[data-form-language]")!;
    expect(region).toHaveAttribute("lang", "ar");
    expect(region).toHaveAttribute("dir", "rtl");
    const required = within(region as HTMLElement).getAllByText("(required)")[0]!;
    expect(required.closest("[lang]")).toHaveAttribute("lang", "en");
    const placeholder = screen.getByText("Select an option");
    expect(placeholder.closest("[lang]")).toHaveAttribute("lang", "en");
    // Form text keeps the form language (inherited from the Arabic region).
    expect(screen.getByText("الاسم").closest("[lang]")).toHaveAttribute("lang", "ar");
  });

  it("gives repeating-entry controls interface-language accessible names with the section title in Arabic", () => {
    render(<FormRenderer layout={layout} fields={fields} values={{}} groups={groups} displayLanguage="ar" breakpoint="desktop" />);
    const list = screen.getByRole("list", { name: "ملاحظات entries" });
    const listLabel = labelOf(list);
    expect(listLabel).toHaveAttribute("lang", "en");
    expect(within(listLabel).getByText("ملاحظات")).toHaveAttribute("lang", "ar");
    expect(within(listLabel).getByText("ملاحظات")).toHaveAttribute("dir", "rtl");
    const entry = document.querySelector("[data-entry-index=\"2\"]")!;
    expect(labelOf(entry).textContent).toBe("ملاحظات, entry 2 of 2");
    expect(labelOf(entry)).toHaveAttribute("lang", "en");
    for (const name of ["Move up, ملاحظات 2", "Move down, ملاحظات 1", "Remove ملاحظات 1"]) {
      const button = screen.getByRole("button", { name });
      expect(button).toHaveAttribute("lang", "en");
      expect(labelOf(button)).toHaveAttribute("lang", "en");
    }
  });

  it("gives user values no language: inputs and read-only values carry lang=\"\"", () => {
    const { rerender } = render(<FormRenderer layout={layout} fields={fields} values={{ person_name: "Ada" }} groups={groups} displayLanguage="ar" breakpoint="desktop" />);
    expect(screen.getByDisplayValue("Ada")).toHaveAttribute("lang", "");
    rerender(<FormRenderer layout={layout} fields={fields} values={{ person_name: "Ada" }} groups={groups} displayLanguage="ar" readOnly breakpoint="desktop" />);
    const value = screen.getByText("Ada");
    expect(value.tagName).toBe("BDI");
    expect(value).toHaveAttribute("lang", "");
  });

  it("marks a not-available notice shown in the closed select with the interface language (m1)", () => {
    render(<FormRenderer layout={layout} fields={fields} values={{ status: "old" }} displayLanguage="ar" breakpoint="desktop" />);
    const trigger = screen.getByRole("combobox");
    const notice = within(trigger).getByText("(no longer available)");
    expect(notice).toHaveAttribute("lang", "en");
    fireEvent.keyDown(trigger, { key: "ArrowDown" });
    const option = screen.getAllByRole("option").find((candidate) => candidate.textContent?.startsWith("قديم"))!;
    expect(option.querySelector("[lang=ar]")).not.toBeNull();
  });
});

describe("cleared announcement and the language selector", () => {
  it("joins form-language labels with the interface list format, keeping each label's marking (m7)", () => {
    const { container } = render(
      <p>
        {listNode(
          ["الاسم", "الحالة", "ملاحظة"].map((label) => (
            <span key={label} lang="ar" dir="rtl">
              {label}
            </span>
          )),
          "en",
        )}
      </p>,
    );
    expect(container.textContent).toBe("الاسم, الحالة, and ملاحظة");
    expect(container.querySelectorAll("[lang=ar]")).toHaveLength(3);
    const { container: french } = render(<p>{listNode(["a", "b"], "fr")}</p>);
    expect(french.textContent).toBe("a et b");
  });

  it("marks the selector with the selected language (m8)", () => {
    render(<FormLanguageSelector offered={["en", "ar"]} value="ar" onChange={() => undefined} />);
    // The shared Select marks its closed control's shown value with the selected option's language and direction.
    const select = screen.getByRole("combobox", { name: "Form language" });
    const shown = within(select).getByText("العربية").closest("[lang]");
    expect(shown).toHaveAttribute("lang", "ar");
    expect(shown).toHaveAttribute("dir", "rtl");
  });
});
