import { SUPPORTED_LANGUAGES } from "@enterpriseforms/i18n";
import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { FormRenderer } from "./FormRenderer";
import { validateGroups } from "./groups";
import type { FormLayout } from "./layout";
import { validateValues, type RendererField } from "./validation";
import { VALIDATION_CATALOGS, validationText, type ValidationMessage } from "./validationCatalog";

/** AC-C14-23 / CF-C14-1: the built-in validation messages exist in all ten form languages and render in the display language. */

const placeholders = (message: ValidationMessage): string[] => {
  const texts = typeof message === "string" ? [message] : Object.values(message).filter((value): value is string => typeof value === "string");
  const names = new Set<string>(typeof message === "string" ? [] : ["count"]);
  for (const text of texts) {
    for (const match of text.matchAll(/\{([A-Za-z]+)\}/g)) {
      names.add(match[1]!);
    }
  }
  return [...names].sort();
};

describe("ten-language validation catalog", () => {
  it("has a catalog for every supported language", () => {
    expect(Object.keys(VALIDATION_CATALOGS).sort()).toEqual([...SUPPORTED_LANGUAGES].sort());
  });

  it("every language has every message key, nothing empty, and the same placeholders as English (parity)", () => {
    const en = VALIDATION_CATALOGS["en"]!;
    for (const language of SUPPORTED_LANGUAGES) {
      const catalog = VALIDATION_CATALOGS[language]!;
      expect(Object.keys(catalog).sort(), language).toEqual(Object.keys(en).sort());
      for (const key of Object.keys(en) as Array<keyof typeof en>) {
        const message = catalog[key];
        const texts = typeof message === "string" ? [message] : Object.values(message).filter((value): value is string => typeof value === "string");
        expect(texts.every((text) => text.trim().length > 0), `${language}.${key}`).toBe(true);
        // A language may use a plain string where English is plural, but it must still insert {count}.
        const expected = placeholders(en[key]);
        expect(placeholders(message).filter((name) => name !== "count").sort(), `${language}.${key}`).toEqual(expected.filter((name) => name !== "count"));
        if (expected.includes("count")) {
          expect(texts.every((text) => text.includes("{count}")), `${language}.${key} inserts {count}`).toBe(true);
        }
        if (typeof message !== "string") {
          expect(message.one !== undefined && message.other !== undefined, `${language}.${key}`).toBe(true);
        }
      }
    }
  });

  it("contains no bidirectional control characters (direction comes from the language)", () => {
    for (const [language, catalog] of Object.entries(VALIDATION_CATALOGS)) {
      for (const message of Object.values(catalog)) {
        const texts = typeof message === "string" ? [message] : Object.values(message).filter((value): value is string => typeof value === "string");
        expect(texts.some((text) => /[؜‎‏‪-‮⁦-⁩]/.test(text)), language).toBe(false);
      }
    }
  });

  it("renders a message in the requested language with its lang/dir and selects plural forms of that language", () => {
    expect(validationText("fr", "required", { label: "Nom" })).toEqual({ text: "Nom est obligatoire", lang: "fr", dir: "ltr" });
    expect(validationText("ar", "required", { label: "الاسم" })).toMatchObject({ lang: "ar", dir: "rtl" });
    expect(validationText("en", "maxLength", { label: "Name", count: 1 }).text).toBe("Name must be at most 1 character");
    expect(validationText("en", "maxLength", { label: "Name", count: 5 }).text).toBe("Name must be at most 5 characters");
    expect(validationText("ru", "entriesMinimum", { title: "Люди", count: 2 }).text).toBe("В разделе «Люди» нужно как минимум 2 записи");
    expect(validationText("ru", "entriesMinimum", { title: "Люди", count: 5 }).text).toBe("В разделе «Люди» нужно как минимум 5 записей");
    // A regional tag falls back to its base language; an unknown language to English.
    expect(validationText("fr-CA", "required", { label: "Nom" }).lang).toBe("fr");
    expect(validationText("ja", "required", { label: "Name" })).toMatchObject({ lang: "en", text: "Name is required" });
  });
});

const NAME = "0199a2b3-c4d5-7e6f-8123-456789abd101";
const GROUP = "0199a2b3-c4d5-7e6f-8123-456789abd1ff";
const fields: RendererField[] = [{ fieldDefinitionId: NAME, fieldKey: "given_name", fieldDisplayName: "Given name", fieldDataType: "String", options: [] }];
const layout: FormLayout = {
  layoutSchemaVersion: 3,
  sourceLanguage: "en",
  title: "Intake",
  sections: [{ sectionKey: "main", title: "Person", gridColumns: 4, elements: [{ kind: "field", fieldDefinitionId: NAME, control: "text", label: "Given name", required: true, layout: { columnSpan: 4, startOnNewRow: false }, validation: { maxLength: 3 }, translations: { fr: { label: { text: "Prénom" } }, ar: { label: { text: "الاسم" } } } }] }],
};

describe("validation in the form display language", () => {
  it("validateValues words messages in the display language with the display-language label", () => {
    expect(validateValues(layout, fields, {}, "create", { applyRules: true, language: "fr" })).toEqual({ given_name: "Prénom est obligatoire" });
    expect(validateValues(layout, fields, { given_name: "Averyl" }, "create", { applyRules: true, language: "fr" })).toEqual({ given_name: "Prénom doit comporter au plus 3 caractères" });
    expect(validateValues(layout, fields, {}, "create", { applyRules: true, language: "ar" })).toEqual({ given_name: "الحقل «الاسم» مطلوب" });
    // Without a language: the viewer's default display language (English here).
    expect(validateValues(layout, fields, {})).toEqual({ given_name: "Given name is required" });
  });

  it("validateGroups words entry counts in the display language", () => {
    const repeating: FormLayout = { ...layout, sections: [{ sectionKey: "people", title: "People", gridColumns: 4, repeat: { groupDefinitionId: GROUP, minOccurrences: 2, maxOccurrences: 5, allowAdd: true, allowRemove: true, allowReorder: true }, translations: { fr: { title: { text: "Personnes" } } }, elements: [] }] };
    expect(validateGroups(repeating, fields, {}, { people: [] }, [{ groupDefinitionId: GROUP, groupKey: "people" }], "create", true, "fr")).toEqual({ people: "Personnes exige au moins 2 entrées" });
  });

  it("a message shown by the renderer inherits the form region's language and direction", () => {
    const { container } = render(<FormRenderer layout={layout} fields={fields} values={{}} errors={validateValues(layout, fields, {}, "create", { applyRules: true, language: "ar" })} displayLanguage="ar" breakpoint="phone" />);
    expect(container.querySelector("[data-form-language]")).toHaveAttribute("dir", "rtl");
    const alert = screen.getByRole("alert");
    expect(alert).toHaveTextContent("الحقل «الاسم» مطلوب");
    expect(alert.closest("[lang]")).toHaveAttribute("lang", "ar");
  });

  it("an interface-language (server) error is marked with the interface language inside a form in another language", () => {
    render(<FormRenderer layout={layout} fields={fields} values={{}} errors={{ given_name: "Server says no" }} interfaceErrorKeys={new Set(["given_name"])} displayLanguage="fr" breakpoint="phone" />);
    expect(screen.getByText("Server says no")).toHaveAttribute("lang", "en");
  });
});
